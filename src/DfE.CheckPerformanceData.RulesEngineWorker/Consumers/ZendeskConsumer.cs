using System.Globalization;
using System.Text;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.Dashboard;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Observability;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Consumers;

/// <summary>
/// Consumes ticket messages and turns each into a Zendesk ticket, attaching any
/// evidence the school uploaded. Creation is idempotent: the matching
/// <see cref="ChangeRequest"/>'s CRM id is checked before creating, so a redelivery
/// or redrive of the same message never opens a duplicate ticket.
/// </summary>
public sealed class ZendeskConsumer : ConsumerBase
{
    // Matches the folder EvidenceBlobStorageService writes uploads to.
    private const string EvidenceFolder = "evidence-uploads";

    // The Add flows' "Admission date" question (Add_KS4June.json, Add_KS4Autumn.json). Egress
    // reads the same answer. Question roles (docs/technical/journeys/journey-config-first.md, step 3) replace this.
    private const string AdmissionDateQuestionId = "admission-date";

    // Scoped collaborators. In the hosting path they are rebound from the
    // per-message scope before each message is processed (the consumer loop is
    // strictly sequential, so there is no concurrent access); in the unit-test
    // path they are the directly-injected instances.
    private IZendeskService _zendeskService;
    private IPortalDbContext _dbContext;
    private IZendeskAttachmentService? _zendeskAttachmentService;

    private readonly IZendeskTicketFieldService? _ticketFieldService;
    private readonly BlobServiceClient? _blobServiceClient;
    private readonly SchoolCheckingExerciseSettings? _checkingExerciseSettings;
    private readonly ILogger _logger;

    // Test constructor: collaborators are injected directly. Internal so the DI
    // container only ever sees the public hosting constructor below.
    internal ZendeskConsumer(
        IQueueService queueService,
        IZendeskService zendeskService,
        IPortalDbContext dbContext)
        : base(queueService, Options.Create(new QueueOptions()), NullLogger<ZendeskConsumer>.Instance)
    {
        _zendeskService = zendeskService;
        _dbContext = dbContext;
        _logger = NullLogger<ZendeskConsumer>.Instance;
    }

    // Test constructor for ticket-composition assertions: also wires the singleton
    // ticket-field service and settings so the built ticket's custom and pupil
    // fields can be exercised directly. Internal so DI never sees it.
    internal ZendeskConsumer(
        IQueueService queueService,
        IZendeskService zendeskService,
        IPortalDbContext dbContext,
        IZendeskTicketFieldService ticketFieldService,
        SchoolCheckingExerciseSettings checkingExerciseSettings)
        : base(queueService, Options.Create(new QueueOptions()), NullLogger<ZendeskConsumer>.Instance)
    {
        _zendeskService = zendeskService;
        _dbContext = dbContext;
        _ticketFieldService = ticketFieldService;
        _checkingExerciseSettings = checkingExerciseSettings;
        _logger = NullLogger<ZendeskConsumer>.Instance;
    }

    // Hosting constructor: scoped collaborators (Zendesk service, attachment
    // service, DbContext, queue) are resolved per message from a fresh scope; the
    // ticket-field service, blob client and settings are singletons.
    public ZendeskConsumer(
        IServiceScopeFactory scopeFactory,
        IZendeskTicketFieldService ticketFieldService,
        BlobServiceClient blobServiceClient,
        IOptions<SchoolCheckingExerciseSettings> checkingExerciseSettings,
        IOptions<QueueOptions> options,
        ILogger<ZendeskConsumer> logger)
        : base(scopeFactory, options, logger)
    {
        _zendeskService = null!;
        _dbContext = null!;
        _ticketFieldService = ticketFieldService;
        _blobServiceClient = blobServiceClient;
        _checkingExerciseSettings = checkingExerciseSettings?.Value;
        _logger = logger;
    }

    protected override string QueueName => QueueOptions.ZendeskQueue;

    protected override MetricDescription? DescribeMetric(string payload, bool deadLettered)
    {
        var parsed = RequestDocumentParser.Parse(payload);
        return parsed is null
            ? null
            : new MetricDescription(MetricStages.TicketCreated, parsed.ReferenceNumber);
    }

    protected override Task ProcessMessageBodyAsync(
        string messageBody, IServiceProvider? services, CancellationToken cancellationToken)
    {
        if (services is not null)
        {
            _zendeskService = services.GetRequiredService<IZendeskService>();
            _dbContext = services.GetRequiredService<IPortalDbContext>();
            _zendeskAttachmentService = services.GetRequiredService<IZendeskAttachmentService>();
        }

        return ProcessMessageBodyAsync(messageBody, cancellationToken);
    }

    public override async Task ProcessMessageBodyAsync(string messageBody, CancellationToken cancellationToken)
    {
        var message = RequestDocumentParser.Parse(messageBody)
            ?? throw new InvalidOperationException("Failed to parse message.");

        var changeRequest = await LoadChangeRequestAsync(message.ReferenceNumber, cancellationToken);

        // The query filters hide a request in a deleted window, so the load finds no row. Do not
        // send it, and complete the message: a retry finds the same nothing. A restore of the
        // window puts the request on the queue again (IDeletedWindowService). A row that is missing
        // for another reason, while its window exists, goes on to the claim below and reaches the
        // DLQ as before.
        if (changeRequest is null && !await WindowExistsAsync(message.CheckingWindowId, cancellationToken))
        {
            _logger.LogWarning(
                "Not sending Reference={Reference}: window {WindowId} is deleted or does not exist.",
                message.ReferenceNumber, message.CheckingWindowId);
            return;
        }

        // Check-before-create: a redelivery of a request whose ticket already exists
        // (CrmId persisted from a prior delivery) is a no-op, so at-least-once delivery never
        // double-creates a ticket — even across a worker restart. The durable guarantee below
        // does not depend on this read; it is the cheap path that avoids the claim round-trip.
        if (!string.IsNullOrEmpty(changeRequest?.CrmId))
        {
            return;
        }

        // #942: read before the claim, so a failed read cannot leave the row claimed. A read that
        // fails throws, and the queue retries: an unmarked ticket about sample data must not go out.
        var isSampleData = await IsSampleDataAsync(changeRequest, cancellationToken);

        // Durably claim the "ticket created" transition before calling Zendesk. The claim flips
        // the status out of TicketQueued in a single atomic UPDATE, so of two concurrent
        // deliveries that both saw CrmId == null only one flips a row — the loser gets zero rows
        // affected and never calls Zendesk, so no duplicate ticket is created. A failed attempt
        // hands its claim back (see the catch below) so its own redelivery can claim afresh.
        if (!await TryClaimTicketCreationAsync(message.ReferenceNumber, cancellationToken))
        {
            // A lost claim is only benign when a ticket now exists (a concurrent delivery won and
            // finished). Otherwise the row is stuck in TicketCreating — an attempt that died
            // mid-call, or another worker still in flight — and returning here would ACK the
            // message as handled and lose the request with nothing dead-lettered. Throw instead:
            // the queue retries, and a row that stays stuck reaches the DLQ with this reason.
            var current = await LoadChangeRequestAsync(message.ReferenceNumber, cancellationToken);
            if (!string.IsNullOrEmpty(current?.CrmId))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Could not claim ticket creation for Reference={message.ReferenceNumber}: " +
                $"ProcessingStatus={current?.ProcessingStatus?.ToString() ?? "null"}, row found={current is not null}.");
        }

        var decision = DeriveDecision(message, changeRequest);
        // A results enquiry has its own ticket (#859): its own form, group and fields, and no
        // decision. A pupil amendment uses BuildTicket.
        var ticket = message.Enquiry is null
            ? BuildTicket(message, decision)
            : new ResultsEnquiryTicketBuilder(_ticketFieldService, _checkingExerciseSettings, _logger).Build(message);
        if (isSampleData)
            MarkAsSampleData(ticket);

        CreateTicketResponseDto response;
        try
        {
            response = await _zendeskService.CreateTicketAsync(ticket);

            var files = message.Answers
                .Where(a => a.Files is not null)
                .SelectMany(a => a.Files!);
            foreach (var file in files)
            {
                await UploadAttachmentToTicketAsync(response.Ticket.Id, message.CheckingWindowId, file, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Hand the claim back so the redelivery can take it. Without this the retry finds the
            // row in TicketCreating, cannot claim it, and the request is lost — every one of
            // a 120-request preprod replay went this way after Zendesk returned 422.
            await ReleaseTicketCreationClaimAsync(message.ReferenceNumber, cancellationToken);
            throw;
        }

        var crmId = response.Ticket.Id.ToString(CultureInfo.InvariantCulture);

        // Record the ticket id only where it is still unset. The partial unique index on CrmId
        // is the final durable backstop against ever recording two ticket ids for one request.
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Ignores the query filters: an admin can delete the window while the ticket is made.
            // The ticket exists, so its id must be saved, or a restore finds the row stuck in
            // TicketCreating. The reference number is unique, so no other row matches.
            await _dbContext.ChangeRequests
                .IgnoreQueryFilters()
                .Where(r => r.ReferenceNumber == message.ReferenceNumber && r.CrmId == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.CrmId, crmId)
                    .SetProperty(r => r.ProcessingStatus, ProcessingStatus.TicketCreated),
                    cancellationToken);
        }, cancellationToken);

        _logger.LogInformation(
            "Created Zendesk ticket {TicketId} for Reference={Reference} (Decision={Status}, Rule={Rule}).",
            response.Ticket.Id, message.ReferenceNumber, decision.Status, decision.MatchedRuleId);
    }

    // Atomically claims the request for ticket creation. Returns true to the single delivery that
    // wins. The flip is exclusive: Postgres takes a row lock on the matching row, so of two
    // concurrent deliveries the second re-checks its WHERE against the winner's committed row —
    // now TicketCreating — and matches zero rows, so it never calls Zendesk and no duplicate
    // ticket is created. CrmId == null keeps an already-ticketed request from being re-claimed.
    //
    // Only TicketQueued is claimable (#536). The close sweep sets it on a decided amendment, and
    // submit sets it on a results enquiry; nothing else puts a message on the zendesk queue. A row
    // in any other state was not handed over, and must surface on the DLQ rather than be ticketed.
    // TicketCreating is deliberately NOT claimable — that is what makes the claim exclusive under
    // concurrency — so a failed attempt hands its claim back (ReleaseTicketCreationClaimAsync).
    private async Task<bool> TryClaimTicketCreationAsync(string referenceNumber, CancellationToken cancellationToken)
    {
        var claimed = 0;
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            claimed = await _dbContext.ChangeRequests
                .Where(r => r.ReferenceNumber == referenceNumber
                    && r.CrmId == null
                    && r.ProcessingStatus == ProcessingStatus.TicketQueued)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.ProcessingStatus, ProcessingStatus.TicketCreating),
                    cancellationToken);
        }, cancellationToken);

        return claimed == 1;
    }

    // Undoes TryClaimTicketCreationAsync after a failed create so the redelivery can claim again.
    // Guarded on CrmId == null and the Creating state so it can never disturb a row that a
    // concurrent delivery has since ticketed. Best effort: if this write itself fails, the original
    // exception is the one worth surfacing, and the row's stuck state surfaces on the next attempt.
    private async Task ReleaseTicketCreationClaimAsync(string referenceNumber, CancellationToken cancellationToken)
    {
        try
        {
            await _dbContext.ExecuteInTransactionAsync(async () =>
            {
                // Ignores the query filters, as the ticket id write does: a claim taken before the
                // window was deleted must go back to TicketQueued, so that a restore sends it again.
                await _dbContext.ChangeRequests
                    .IgnoreQueryFilters()
                    .Where(r => r.ReferenceNumber == referenceNumber
                        && r.CrmId == null
                        && r.ProcessingStatus == ProcessingStatus.TicketCreating)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.ProcessingStatus, ProcessingStatus.TicketQueued),
                        cancellationToken);
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Could not release the ticket-creation claim for Reference={Reference}; the next attempt will report the stuck row.",
                referenceNumber);
        }
    }

    // Reads through the query filter, so a deleted window does not exist here. A failed read
    // throws, and the queue retries.
    private Task<bool> WindowExistsAsync(Guid windowId, CancellationToken cancellationToken) =>
        _dbContext.CheckingWindows.AnyAsync(w => w.Id == windowId, cancellationToken);

    private async Task<ChangeRequest?> LoadChangeRequestAsync(string referenceNumber, CancellationToken cancellationToken)
    {
        try
        {
            return await _dbContext.ChangeRequests
                .FirstOrDefaultAsync(r => r.ReferenceNumber == referenceNumber, cancellationToken);
        }
        catch (Exception ex)
        {
            // A failed read must not become a duplicate ticket: the process-local
            // guard and the post-create CrmId write still hold idempotency.
            _logger.LogWarning(ex,
                "Could not load change request for Reference={Reference}; proceeding to create.", referenceNumber);
            return null;
        }
    }

    /// <summary>#942: the Zendesk tag of a ticket about sample data. Agents find these tickets by it.</summary>
    public const string SampleDataTag = "cpd_sample_data";

    /// <summary>#942: the start of the subject of a ticket about sample data.</summary>
    public const string SampleDataSubjectPrefix = "[SAMPLE DATA] ";

    // #942: a request is about sample data when the release it was made against gave sample data
    // to its school. The release's list never changes, so the answer is the same as at submit.
    private async Task<bool> IsSampleDataAsync(ChangeRequest? changeRequest, CancellationToken cancellationToken)
    {
        if (changeRequest?.CheckingExerciseReleaseId is not { } releaseId
            || LaestabNormaliser.Normalise(changeRequest.OrganisationLaestab) is not { Length: > 0 } laestab)
            return false;

        return await _dbContext.CheckingExercises
            .SelectMany(e => e.Releases)
            .AnyAsync(r => r.Id == releaseId && r.SampleLaestabs.Contains(laestab), cancellationToken);
    }

    internal static void MarkAsSampleData(CreateTicketRequestDto ticket)
    {
        ticket.Ticket.Subject = SampleDataSubjectPrefix + ticket.Ticket.Subject;
        ticket.Ticket.Tags = [.. ticket.Ticket.Tags ?? [], SampleDataTag];
    }

    private static Decision DeriveDecision(RequestDocument message, ChangeRequest? changeRequest)
    {
        // The decision the rules consumer reached is persisted on the change request.
        // A genuinely missing status falls back to Scrutiny so a fault never silently
        // produces an auto-approval or auto-rejection ticket.
        //
        // The trace is left empty on purpose. ChangeRequest.DecisionTrace holds it, but it is
        // admin-only and must not travel to Zendesk, so it is not read back here.
        var status = changeRequest?.Outcome ?? DecisionStatus.Scrutiny;
        var outcomeKey = string.IsNullOrEmpty(changeRequest?.OutcomeKey)
            ? message.RequestTypeCode
            : changeRequest.OutcomeKey;
        var matchedRuleId = changeRequest?.MatchedRuleId ?? string.Empty;
        return new Decision(status, outcomeKey, matchedRuleId, DecisionTrace.Empty);
    }

    internal CreateTicketRequestDto BuildTicket(RequestDocument message, Decision decision)
    {
        var subject = decision.Status switch
        {
            DecisionStatus.AutoApproved => $"CPMD Auto-Approved: {decision.OutcomeKey} ({message.ReferenceNumber})",
            DecisionStatus.AutoRejected => $"CPMD Auto-Rejected: {decision.OutcomeKey} ({message.ReferenceNumber})",
            DecisionStatus.Scrutiny     => $"CPMD Requires Scrutiny: {decision.OutcomeKey} ({message.ReferenceNumber})",
            _                           => $"CPMD: {decision.OutcomeKey} ({message.ReferenceNumber})",
        };

        var priority = decision.Status == DecisionStatus.Scrutiny ? "high" : "normal";
        // An auto decision needs no agent action, so its ticket is created solved. The Zendesk
        // "Decision made/solved" view shows only solved and closed tickets.
        var status = decision.Status == DecisionStatus.Scrutiny ? "new" : "solved";
        var type = decision.Status == DecisionStatus.Scrutiny ? "question" : "task";
        var groupId = decision.Status == DecisionStatus.Scrutiny
                      && _checkingExerciseSettings?.ScrutinyGroupId is > 0
            ? _checkingExerciseSettings.ScrutinyGroupId.Value
            : _checkingExerciseSettings?.GroupId ?? 0;

        var dto = new CreateTicketRequestDto
        {
            Ticket = new CreateTicketDto
            {
                Subject = subject,
                Comment = CreateTicketCommentDto.InternalNote(BuildDescription(message, decision)),
                Status = status,
                Priority = priority,
                Type = type,
                BrandId = _checkingExerciseSettings?.BrandId ?? 0,
                GroupId = groupId,
            }
        };

        AddDecisionCustomFields(dto, decision);
        MapPupilFields(dto, message);
        AddRequestFields(dto, message);
        AddCycleFields(dto, message);
        MapKeyStageField(dto, message);
        AddCorrectionFields(dto, message);
        MapLdsMatchedPupilIdField(dto, message);
        AddMergeFields(dto, message);
        MapPupilYearGroupField(dto, message);
        MapAdditionalCommentsField(dto, message);
        MapDfeEstablishmentNumberField(dto, message);
        MapAdmissionDateField(dto, message);
        AddDecisionReasonField(dto, decision);
        return dto;
    }

    // Adds a custom field when its ID is configured and the value is not empty.
    private void AddConfiguredField(CreateTicketRequestDto dto, string fieldName, string? value)
    {
        var fieldId = GetConfiguredFieldId(fieldName);
        if (!fieldId.HasValue || string.IsNullOrEmpty(value))
        {
            return;
        }

        dto.Ticket.CustomFields ??= new List<CustomFieldDto>();
        dto.Ticket.CustomFields.Add(new CustomFieldDto { Id = fieldId.Value, Value = value });
    }

    // Returns the configured field ID, or null when it is unset or 0. production.yml sets
    // every ZendeskTicketFields__*Id to 0 until the IDs are confirmed, and a custom field
    // with Id = 0 makes Zendesk reject the whole ticket (422), so a configured 0 is treated
    // exactly like "not configured" (FR-014). All field mappers must route through this.
    private long? GetConfiguredFieldId(string fieldName)
    {
        var fieldId = _ticketFieldService?.GetFieldIdFromConfig(fieldName);
        return fieldId is { } id && id > 0 ? id : null;
    }

    private static string BuildDescription(RequestDocument message, Decision decision)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Request {message.ReferenceNumber} for window {message.CheckingWindowId} ({message.CheckingWindowType}).");
        sb.AppendLine($"Outcome: {decision.OutcomeKey}");
        sb.AppendLine($"Decision: {decision.Status}");
        sb.AppendLine($"Matched rule: {decision.MatchedRuleId}");
        if (message.RequestTypeCode.StartsWith("Remove", StringComparison.OrdinalIgnoreCase)
            && IsAddBackPupil(message))
        {
            sb.AppendLine($"Pincl: {message.Pupil.Pincl}");
        }

        sb.AppendLine();

        // The evaluation trace is deliberately NOT rendered here. It is admin-only: it lives on
        // the change request row and is shown on the admin requests page
        // (admin/windows/{id}/requests). Do not add it back - DeriveDecision passes an empty
        // trace on purpose, and rendering it here would put rule
        // internals and the pupil field values they quote into a Zendesk ticket.
        var answers = message.Answers.Where(a => !string.IsNullOrWhiteSpace(a.Value)).ToList();
        if (answers.Count > 0)
        {
            sb.AppendLine("Answers:");
            foreach (var answer in answers)
            {
                sb.AppendLine($"  - {answer.QuestionTitle}: {answer.Value}");
            }
        }

        return sb.ToString();
    }

    private void AddDecisionCustomFields(CreateTicketRequestDto dto, Decision decision)
    {
        
        if (_ticketFieldService is null)
        {
            return;
        }
        
        dto.Ticket.CustomFields ??= new List<CustomFieldDto>();
        var decisionStatusCustomFieldId = _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionStatusName);
        if (decisionStatusCustomFieldId.HasValue && decisionStatusCustomFieldId.Value > 0)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = decisionStatusCustomFieldId,
                Value = _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionStatusName,decision.Status.ToString())
            });
        }
        
    }

    private void MapPupilFields(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        dto.Ticket.CustomFields ??= new List<CustomFieldDto>();

        var schoolUrnId = GetConfiguredFieldId(ZendeskTicketFieldConstants.SchoolUrnName);
        if (schoolUrnId.HasValue)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = schoolUrnId.Value,
                Value = message.School.Urn,
            });
        }

        // CYPMD_ID is an integer field in Zendesk, and a value that does not parse as one makes
        // Zendesk reject the whole ticket (422 "CYPMD ID: is invalid") — which is how a UAT seed
        // with "CY0045" ids sank an entire close-exercise replay. Losing the one field is the
        // lesser harm: the ticket still carries the UPN, name and DOB to identify the pupil.
        var cypmdFieldId = GetConfiguredFieldId(ZendeskTicketFieldConstants.CypmdName);
        if (cypmdFieldId.HasValue)
        {
            if (long.TryParse(message.Pupil.CypmdId, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = cypmdFieldId.Value,
                    Value = message.Pupil.CypmdId,
                });
            }
            else
            {
                _logger.LogWarning(
                    "CYPMD id for Reference={Reference} is not an integer; omitting the CYPMD_ID field from the ticket.",
                    message.ReferenceNumber);
            }
        }

        var upnId = GetConfiguredFieldId(ZendeskTicketFieldConstants.UpnName);
        if (upnId.HasValue)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = upnId.Value,
                Value = message.Pupil.Upn?.ToUpperInvariant(),
            });
        }

        var surnameId = GetConfiguredFieldId(ZendeskTicketFieldConstants.SurnameCypmdName);
        if (surnameId.HasValue && !string.IsNullOrEmpty(message.Pupil.Surname))
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = surnameId.Value,
                Value = message.Pupil.Surname.ToUpperInvariant(),
            });
        }

        var forenameId = GetConfiguredFieldId(ZendeskTicketFieldConstants.ForenameCypmdName);
        if (forenameId.HasValue && !string.IsNullOrEmpty(message.Pupil.Firstname))
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = forenameId.Value,
                Value = message.Pupil.Firstname.ToUpperInvariant(),
            });
        }

        var dobId = GetConfiguredFieldId(ZendeskTicketFieldConstants.DateOfBirthCypmdName);
        if (dobId.HasValue && !string.IsNullOrEmpty(message.Pupil.DateOfBirth))
        {
            if (DateTime.TryParseExact(message.Pupil.DateOfBirth, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dob))
            {
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = dobId.Value,
                    Value = dob.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                });
            }
            else
            {
                _logger.LogWarning("Unable to parse DateOfBirth '{DateOfBirth}' for pupil, skipping field.", message.Pupil.DateOfBirth);
            }
        }

        var sexId = GetConfiguredFieldId(ZendeskTicketFieldConstants.SexName);
        if (sexId.HasValue && !string.IsNullOrEmpty(message.Pupil.Sex))
        {
            var sexValue = _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.SexName, message.Pupil.Sex);
            if (sexValue != null)
            {
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = sexId.Value,
                    Value = sexValue,
                });
            }
        }
    }

    // FR-002 / FR-003: DCI Ref (CYPMD) from the request reference number; Age (CYPMD) from
    // the pupil's age. Omitted when the field ID is unset (FR-014). Age 0 = not supplied: an Add
    // request has no pupil record, so it has no age. The field is then omitted, not sent as 0.
    private void AddRequestFields(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        dto.Ticket.CustomFields ??= new List<CustomFieldDto>();

        var dciRefId = GetConfiguredFieldId(ZendeskTicketFieldConstants.DciRefCypmdName);
        if (dciRefId.HasValue && !string.IsNullOrEmpty(message.ReferenceNumber))
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = dciRefId.Value,
                Value = message.ReferenceNumber,
            });
        }

        var ageId = GetConfiguredFieldId(ZendeskTicketFieldConstants.AgeCypmdName);
        if (ageId.HasValue && message.Pupil.Age > 0)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = ageId.Value,
                Value = message.Pupil.Age.ToString(CultureInfo.InvariantCulture),
            });
        }
    }

    // FR-004 / FR-005: cycle year and month from the checking window's start date. LDS wants the
    // month that the exercise takes place, so a late submission keeps the window's month. Egress
    // reads both fields from the ticket. No start date on the message: both fields are left out.
    private void AddCycleFields(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        if (message.CheckingWindowStartDate is not { } start)
        {
            _logger.LogWarning(
                "No checking window start date for Reference={Reference}; omitting the cycle year and month fields.",
                message.ReferenceNumber);
            return;
        }

        AddConfiguredField(dto, ZendeskTicketFieldConstants.CycleYearName, start.Year.ToString(CultureInfo.InvariantCulture));
        AddConfiguredField(dto, ZendeskTicketFieldConstants.CycleMonthName, start.Month.ToString(CultureInfo.InvariantCulture));
    }

    // FR-006: key stage from the checking window type via the field's option map. Omitted
    // when no option exists for the window (e.g. KS4/Post16 until confirmed) — FR-014.
    private void MapKeyStageField(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        var keyStageId = GetConfiguredFieldId(ZendeskTicketFieldConstants.KeyStageName);
        if (keyStageId.HasValue && !string.IsNullOrEmpty(message.CheckingWindowType))
        {
            var keyStageValue = _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.KeyStageName, message.CheckingWindowType);
            if (!string.IsNullOrEmpty(keyStageValue))
            {
                dto.Ticket.CustomFields ??= new List<CustomFieldDto>();
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = keyStageId.Value,
                    Value = keyStageValue,
                });
            }
            else
            {
                _logger.LogWarning("No key stage option for checking window type '{WindowType}', skipping field.", message.CheckingWindowType);
            }
        }
    }

    // FR-009 / FR-010 / FR-011: correction type (10_ for Add, 31_ for Remove requests), correction
    // reason (via the removal-reason map, Remove only) and reason for removal (an amendment
    // category for Add, Merge and Include).
    // Omitted for other requests and when a removal reason maps to no correction code (logged
    // for review, FR-014 edge case).
    private void AddCorrectionFields(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        if (AmendmentCategoryFields.TryGetValue(message.RequestTypeCode, out var category))
        {
            AddAmendmentCategoryFields(dto, category.CorrectionType, category.ReasonForRemoval);
            return;
        }

        // Only the requests above and Remove requests carry these fields this phase.
        if (!message.RequestTypeCode.StartsWith("Remove", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        dto.Ticket.CustomFields ??= new List<CustomFieldDto>();

        var correctionTypeId = GetConfiguredFieldId(ZendeskTicketFieldConstants.CorrectionTypeName);
        if (correctionTypeId.HasValue)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = correctionTypeId.Value,
                Value = ZendeskTicketFieldOptions.CorrectionType.Correction31,
            });
        }

        // The removal reason is the RequestTypeCode suffix after "Remove - ", e.g. "pupil-died".
        var removalReason = message.RequestTypeCode.Length > "Remove".Length
            ? message.RequestTypeCode["Remove".Length..].TrimStart('-', ' ')
            : string.Empty;

        if (string.IsNullOrEmpty(removalReason))
        {
            return;
        }

        var correctionReasonId = GetConfiguredFieldId(ZendeskTicketFieldConstants.CorrectionReason31Name);
        if (correctionReasonId.HasValue)
        {
            var correctionReasonValue = ResolveCorrectionReason31Value(message, removalReason);
            if (!string.IsNullOrEmpty(correctionReasonValue))
            {
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = correctionReasonId.Value,
                    Value = correctionReasonValue,
                });
            }
            else
            {
                _logger.LogWarning("No correction reason (31) code for removal reason '{RemovalReason}', skipping field.", removalReason);
            }
        }

        var reasonForRemovalId = GetConfiguredFieldId(ZendeskTicketFieldConstants.ReasonForRemovalName);
        if (reasonForRemovalId.HasValue)
        {
            var reasonForRemovalValue = ResolveReasonForRemovalValue(message, removalReason);
            if (!string.IsNullOrEmpty(reasonForRemovalValue))
            {
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = reasonForRemovalId.Value,
                    Value = reasonForRemovalValue,
                });
            }
            else
            {
                _logger.LogWarning("No reason for removal option for removal reason '{RemovalReason}', skipping field.", removalReason);
            }
        }
    }

    // #778: an add-back pupil, the "other" reason and the 16-19 not-on-roll sub-reasons take their
    // code from the resolved "Reason for removal" value, so both fields use the same add-back and
    // evidence rules. The 16-19 not-on-roll codes are LDS spec v2.4 K11. Egress reads this field
    // from the ticket. Every other reason maps on the removal reason.
    private string? ResolveCorrectionReason31Value(RequestDocument message, string removalReason) =>
        ResolveReasonForRemovalValue(message, removalReason) switch
        {
            ZendeskTicketFieldOptions.ReasonForRemoval.AddBackRemoval => ZendeskTicketFieldOptions.CorrectionReason31.AddBackRemoval,
            ZendeskTicketFieldOptions.ReasonForRemoval.OtherWithEvidence => ZendeskTicketFieldOptions.CorrectionReason31.OtherWithEvidence,
            ZendeskTicketFieldOptions.ReasonForRemoval.OtherEvidenceNotRequired => ZendeskTicketFieldOptions.CorrectionReason31.OtherEvidenceNotRequired,
            ZendeskTicketFieldOptions.ReasonForRemoval.Post16NotOnRoll.InternationalStudent => ZendeskTicketFieldOptions.CorrectionReason31.NotOnRollInternationalStudent,
            ZendeskTicketFieldOptions.ReasonForRemoval.Post16NotOnRoll.ExternalCandidate => ZendeskTicketFieldOptions.CorrectionReason31.NotOnRollExternal,
            ZendeskTicketFieldOptions.ReasonForRemoval.Post16NotOnRoll.Apprentice => ZendeskTicketFieldOptions.CorrectionReason31.NotOnRollApprentice,
            ZendeskTicketFieldOptions.ReasonForRemoval.Post16NotOnRoll.OtherWithEvidence => ZendeskTicketFieldOptions.CorrectionReason31.OtherWithEvidence,
            ZendeskTicketFieldOptions.ReasonForRemoval.Post16NotOnRoll.OtherEvidenceNotRequired => ZendeskTicketFieldOptions.CorrectionReason31.OtherEvidenceNotRequired,
            _ => _ticketFieldService?.GetOptionValue(ZendeskTicketFieldConstants.CorrectionReason31Name, removalReason),
        };

    // Requests that are not removals still need a "Reason for removal": reports count cases by
    // it, and Arvato gives cases to advisors by it. These requests have no correction reason.
    // The correction types are the ones the previous system sent for each category: 10 for Add
    // (a new learner), 21 for Merge and 11 for Include.
    private static readonly Dictionary<string, (string CorrectionType, string ReasonForRemoval)> AmendmentCategoryFields =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(WhatToChange.Add)] = (ZendeskTicketFieldOptions.CorrectionType.Correction10, ZendeskTicketFieldOptions.ReasonForRemoval.Addition),
            [nameof(WhatToChange.Merge)] = (ZendeskTicketFieldOptions.CorrectionType.Correction21, ZendeskTicketFieldOptions.ReasonForRemoval.MergePupils),
            [nameof(WhatToChange.Include)] = (ZendeskTicketFieldOptions.CorrectionType.Correction11, ZendeskTicketFieldOptions.ReasonForRemoval.Inclusion),
        };

    private void AddAmendmentCategoryFields(CreateTicketRequestDto dto, string correctionType, string reasonForRemoval)
    {
        dto.Ticket.CustomFields ??= new List<CustomFieldDto>();

        var correctionTypeId = GetConfiguredFieldId(ZendeskTicketFieldConstants.CorrectionTypeName);
        if (correctionTypeId.HasValue)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = correctionTypeId.Value,
                Value = correctionType,
            });
        }

        var reasonForRemovalId = GetConfiguredFieldId(ZendeskTicketFieldConstants.ReasonForRemovalName);
        if (reasonForRemovalId.HasValue)
        {
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = reasonForRemovalId.Value,
                Value = reasonForRemoval,
            });
        }
    }

    // FR-001 (feature 457): the "Reason for removal" value for a Remove request.
    // The add-back category is decided on Pincl BEFORE the per-reason map, so an add-back pupil
    // (P_INCL 403) never resolves by journey reason. "other" resolves from evidence (FR-004); Post16
    // "not-on-roll" resolves from its sub-reason answer (FR-003, Phase 4c). Everything else falls
    // through to the static ReasonForRemovalHelpers map; unmapped -> null -> the caller omits the
    // field with a warning log (FR-014).
    // An add-back pupil has P_INCL 403. The journey condition pupil.isAddBack and the rules engine
    // fact isAddBack use the same code.
    private static bool IsAddBackPupil(RequestDocument message) =>
        message.Pupil.Pincl == AnswerFieldMap.AddBackPincl;

    private string? ResolveReasonForRemovalValue(RequestDocument message, string removalReason)
    {
        // FR-001: add-back category decided on Pincl BEFORE the per-reason map.
        if (IsAddBackPupil(message))
        {
            return ZendeskTicketFieldOptions.ReasonForRemoval.AddBackRemoval;
        }

        // FR-004: "other" is answer-aware. Evidence = at least one uploaded file.
        // No evidence-bearing answer at all on the document -> default _with_evidence (safer triage).
        if (removalReason == "other")
        {
            var hasEvidence = message.Answers.Any(a => a.Files is { Count: > 0 });
            var hasEvidenceAnswer = message.Answers.Any(a => string.Equals(a.Type, "FileUpload", StringComparison.OrdinalIgnoreCase));
            return hasEvidence || !hasEvidenceAnswer
                ? ZendeskTicketFieldOptions.ReasonForRemoval.OtherWithEvidence
                : ZendeskTicketFieldOptions.ReasonForRemoval.OtherEvidenceNotRequired;
        }

        // FR-003: Post16 "not-on-roll" has a sub-reason answer (Remove_Post16.json "not-on-roll-reason");
        // KS4 has none -> plain "not_on_roll". Sub-answer presence distinguishes the flows.
        if (removalReason == "not-on-roll")
        {
            var subReason = message.Answers.FirstOrDefault(a => a.QuestionId == "not-on-roll-reason")?.RawValue;
            if (string.IsNullOrWhiteSpace(subReason))
            {
                return ZendeskTicketFieldOptions.ReasonForRemoval.NotOnRoll;
            }

            // Same evidence predicate as the "other" reason (FR-004): no evidence-bearing answer
            // at all on the document -> _with_evidence (safer triage).
            var hasEvidence = message.Answers.Any(a => a.Files is { Count: > 0 });
            var hasEvidenceAnswer = message.Answers.Any(a => string.Equals(a.Type, "FileUpload", StringComparison.OrdinalIgnoreCase));
            var effectiveWithEvidence = hasEvidence || !hasEvidenceAnswer;
            return ZendeskTicketFieldOptions.GetPost16NotOnRollOption(subReason, effectiveWithEvidence)
                ?? ZendeskTicketFieldOptions.ReasonForRemoval.NotOnRoll; // unknown sub-reason -> fallback (FR-014)
        }

        return _ticketFieldService?.GetOptionValue(ZendeskTicketFieldConstants.ReasonForRemovalName, removalReason);
    }

    // FR-007: LDS matched pupil ID from the selected pupil. On a Merge, the second pupil's id goes
    // in "LDS matched pupil ID 2" (AddMergeFields), as the previous system sent it (#781).
    // 0 = not supplied, so the field is omitted (FR-014).
    private void MapLdsMatchedPupilIdField(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        AddConfiguredField(dto, ZendeskTicketFieldConstants.LdsMatchedPupilIdName, LdsId(message.Pupil));
    }

    // A Merge ticket also carries Correction reason (21) and the LDS id of the second pupil, as the
    // previous system sent them (#781). Only a Merge request has a matched pupil.
    private void AddMergeFields(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null
            || !string.Equals(message.RequestTypeCode, nameof(WhatToChange.Merge), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        AddConfiguredField(dto, ZendeskTicketFieldConstants.CorrectionReason21Name,
            ZendeskTicketFieldOptions.CorrectionReason21.MergePupils);
        AddConfiguredField(dto, ZendeskTicketFieldConstants.LdsMatchedPupilId2Name,
            message.MatchedPupil is { } matched ? LdsId(matched) : null);
    }

    private static string? LdsId(PupilDetails pupil) =>
        pupil.MatchRef > 0 ? pupil.MatchRef.ToString(CultureInfo.InvariantCulture) : null;

    // "Pupil year group (CYPMD)" is the year group that a year group change moves the pupil to,
    // as the previous system sent it (#781). The field is an integer, so a value that is not a
    // number is left out: Zendesk rejects the whole ticket for an invalid integer.
    private void MapPupilYearGroupField(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        var yearGroup = YearGroupChange.MovedTo(id => message.Answers.FirstOrDefault(a => a.QuestionId == id)?.RawValue);
        if (int.TryParse(yearGroup, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            AddConfiguredField(dto, ZendeskTicketFieldConstants.PupilYearGroupCypmdName,
                year.ToString(CultureInfo.InvariantCulture));
        }
    }

    // "Additional comments (CYPMD)" holds the text that the school typed, as the previous system
    // sent it (#781). This is every free-text (TextArea) answer, so no question id is named.
    private void MapAdditionalCommentsField(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        var comments = message.Answers
            .Where(a => string.Equals(a.Type, nameof(QuestionType.TextArea), StringComparison.Ordinal))
            .Select(a => a.RawValue?.Trim())
            .Where(v => !string.IsNullOrEmpty(v));
        AddConfiguredField(dto, ZendeskTicketFieldConstants.AdditionalCommentsCypmdName,
            string.Join(Environment.NewLine + Environment.NewLine, comments));
    }

    // FR-008: DfE Establishment Number from the requesting school's LAESTAB, as digits only.
    // The LAESTAB comes from the pupil record (9334070) or the DfE Sign-in claim (933/4070),
    // so normalise it here for every ticket. Empty = not supplied, so the field is omitted (FR-014).
    private void MapDfeEstablishmentNumberField(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        var fieldId = GetConfiguredFieldId(ZendeskTicketFieldConstants.DfeEstablishmentNumberName);
        var laestab = LaestabNormaliser.Normalise(message.School.Laestab);
        if (fieldId.HasValue && laestab.Length > 0)
        {
            dto.Ticket.CustomFields ??= new List<CustomFieldDto>();
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = fieldId.Value,
                Value = laestab,
            });
        }
    }

    // FR-012: admission date from the pupil record's ENTRYDAT (the same date the portal shows
    // as its "Admission date" column). ENTRYDAT is supplier-defined format, normalised to ISO
    // yyyy-MM-dd. Omitted + logged when absent/unparseable (FR-014). An Add request has no pupil
    // record, so the school's "Admission date" answer (RawValue yyyy-MM-dd) is the source.
    private void MapAdmissionDateField(CreateTicketRequestDto dto, RequestDocument message)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        var fieldId = GetConfiguredFieldId(ZendeskTicketFieldConstants.AdmissionDateName);
        if (fieldId.HasValue)
        {
            var answered = message.Answers
                .FirstOrDefault(a => a.QuestionId == AdmissionDateQuestionId)?.RawValue;
            var admissionDate = string.IsNullOrWhiteSpace(answered) ? message.Pupil.EntryDate : answered;
            if (PupilDateFormatter.TryToIsoDate(admissionDate, out var isoDate))
            {
                dto.Ticket.CustomFields ??= new List<CustomFieldDto>();
                dto.Ticket.CustomFields.Add(new CustomFieldDto
                {
                    Id = fieldId.Value,
                    Value = isoDate,
                });
            }
            else
            {
                _logger.LogWarning(
                    "Unable to parse admission date '{EntryDate}' for Reference={Reference}, skipping field.",
                    admissionDate, message.ReferenceNumber);
            }
        }
    }

    // FR-013: Decision Reason - Approved / Decision Reason - Rejected from the rules outcome key
    // via the curated tagger maps. AutoApproved decisions always populate the "Decision Reason -
    // Approved" field (the field records the reason an APPROVED decision met its criteria);
    // AutoRejected decisions populate the "Decision Reason - Rejected" field with the matching
    // criteria-not-met tag when the PopulateDecisionReasonForAutoRejected setting is enabled;
    // scrutiny never does. Omitted when the decision is excluded or has no mapping (FR-014).
    private void AddDecisionReasonField(CreateTicketRequestDto dto, Decision decision)
    {
        if (_ticketFieldService is null)
        {
            return;
        }

        if (decision.Status == DecisionStatus.AutoApproved)
        {
            AddDecisionReasonTag(dto, decision, ZendeskTicketFieldConstants.DecisionReasonApprovedName);
            return;
        }

        if (decision.Status == DecisionStatus.AutoRejected
            && _ticketFieldService.PopulateDecisionReasonForAutoRejected)
        {
            AddDecisionReasonTag(dto, decision, ZendeskTicketFieldConstants.DecisionReasonRejectedName);
            return;
        }

        _logger.LogDebug(
            "Decision reason not populated for {Status} decision (AutoRejected populates the Decision Reason - Rejected field only when {Setting} is enabled).",
            decision.Status, nameof(ZendeskTicketFieldSettings.PopulateDecisionReasonForAutoRejected));
    }

    private void AddDecisionReasonTag(CreateTicketRequestDto dto, Decision decision, string fieldName)
    {
        var fieldId = GetConfiguredFieldId(fieldName);
        if (!fieldId.HasValue)
        {
            return;
        }

        var option = _ticketFieldService!.GetOptionValue(fieldName, decision.OutcomeKey);
        if (!string.IsNullOrEmpty(option))
        {
            dto.Ticket.CustomFields ??= new List<CustomFieldDto>();
            dto.Ticket.CustomFields.Add(new CustomFieldDto
            {
                Id = fieldId.Value,
                Value = option,
            });
        }
        else
        {
            _logger.LogWarning("No {FieldName} option for outcome '{OutcomeKey}', skipping field.", fieldName, decision.OutcomeKey);
        }
    }

    private async Task UploadAttachmentToTicketAsync(long ticketId, Guid checkingWindowId, FileRecord file, CancellationToken token)
    {
        if (_blobServiceClient is null || _zendeskAttachmentService is null)
        {
            return;
        }

        try
        {
            var container = _blobServiceClient.GetBlobContainerClient(checkingWindowId.ToString());
            var blobClient = container.GetBlobClient($"{EvidenceFolder}/{file.StoredFileName}");
            using var stream = await blobClient.OpenReadAsync(cancellationToken: token);
            await _zendeskAttachmentService.AddAttachmentAsync(
                ticketId, file.OriginalFileName, stream, $"Evidence: {file.OriginalFileName}");

            _logger.LogInformation(
                "Uploaded attachment '{Filename}' (Stored={Stored}) to ticket {TicketId}.",
                file.OriginalFileName, file.StoredFileName, ticketId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to upload attachment '{Filename}' (Stored={Stored}) to ticket {TicketId}.",
                file.OriginalFileName, file.StoredFileName, ticketId);
        }
    }
}
