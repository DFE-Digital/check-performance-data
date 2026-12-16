using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Queue;

// The durable idempotency guard for the "ticket created" transition. The process-local
// optimisation is gone, so a redelivery that lands on a fresh worker scope (a new DbContext,
// as happens after a restart or a redrive) must still create no second ticket — the guarantee
// rests on the database, not on in-memory state.
[Collection(nameof(PostgresCollection))]
public sealed class ZendeskConsumerIdempotencyTests
{
    private const string Reference = "REF-IDEM-001";

    private static readonly string Message = $$"""
    {
        "ChangeRequestId": "11111111-2222-3333-4444-555555555555",
        "ReferenceNumber": "{{Reference}}",
        "SubmittedAt": "2026-06-10T00:00:00Z",
        "SubmittedBy": { "UserId": "u1", "DisplayName": "Test User" },
        "CheckingWindowId": "11111111-1111-1111-1111-111111111111",
        "CheckingWindowType": "Spring",
        "RequestTypeCode": "not-on-roll",
        "School": { "Urn": "100000", "Name": "Test School" },
        "Pupil": {
            "Id": "p1", "CypmdId": "c1", "Firstname": "Ann", "Surname": "Bell",
            "DateOfBirth": "2015-01-01", "Sex": "F", "Age": 9, "Upn": "X123"
        },
        "Answers": []
    }
    """;

    private const string ChangeRequestId = "11111111-2222-3333-4444-555555555555";
    private const long FirstTicketId = 7200;
    private static readonly TimeSpan HostedRunLimit = TimeSpan.FromSeconds(30);

    private static readonly string EvidenceMessage = Message.Replace(
        "\"Answers\": []",
        """
        "Answers":[{"QuestionId":"evidence","QuestionTitle":"Evidence","Type":"FileUpload","Files":[{"OriginalFileName":"evidence.pdf","StoredFileName":"stored.pdf","PageCount":1,"FileSizeBytes":3}]}]
        """.Trim());

    private static readonly string EnquiryMessage = Message.Replace(
        "\"Answers\": []",
        """
        "Answers": [], "Enquiry": {"Type":"Remove","Qan":"60012345","QualificationName":"Test qualification"}
        """.Trim());

    private readonly PostgresFixture _fixture;

    public ZendeskConsumerIdempotencyTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RedeliveryAcrossScopes_CreatesNoSecondTicket_AndPersistsCrmIdOnce()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();

        var zendesk = Substitute.For<IZendeskService>();
        var ticketId = 0;
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>())
            .Returns(_ => new CreateTicketResponseDto
            {
                Ticket = new TicketDto { Id = Interlocked.Increment(ref ticketId) + 7000 }
            });

        // First delivery: a fresh scope (its own DbContext) creates the ticket and persists CrmId.
        await using (var ctx1 = _fixture.CreateContext())
        {
            var consumer = new ZendeskConsumer(Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx1);
            await consumer.ProcessMessageBodyAsync(Message, CancellationToken.None);
        }

        // Redelivery: a brand-new scope with NO shared in-memory state. The durable CrmId read
        // back from the database must make this a no-op.
        await using (var ctx2 = _fixture.CreateContext())
        {
            var consumer = new ZendeskConsumer(Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx2);
            await consumer.ProcessMessageBodyAsync(Message, CancellationToken.None);
        }

        await zendesk.Received(1).CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());

        await using var verify = _fixture.CreateContext();
        var saved = await verify.ChangeRequests.SingleAsync(r => r.ReferenceNumber == Reference);
        Assert.False(string.IsNullOrEmpty(saved.CrmId));
        Assert.Equal(ProcessingStatus.TicketCreated, saved.ProcessingStatus);
    }

    [Fact]
    public async Task ConcurrentDeliveries_PersistAtMostOneCrmId_DurableConstraint()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();

        var zendesk = Substitute.For<IZendeskService>();
        var ticketId = 0;
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>())
            .Returns(async _ =>
            {
                // A real Zendesk create takes time; the delay widens the TOCTOU window so two
                // deliveries that both saw CrmId == null can both reach the post-create write.
                await Task.Delay(50);
                return new CreateTicketResponseDto
                {
                    Ticket = new TicketDto { Id = Interlocked.Increment(ref ticketId) + 9000 }
                };
            });

        // Two concurrent deliveries, each its own DbContext (separate worker scopes). Without a
        // durable unique constraint over CrmId, both can write a (different) ticket id, leaving a
        // duplicate ticket recorded. The DB-level unique partial index must reject the second.
        async Task DeliverAsync()
        {
            await using var ctx = _fixture.CreateContext();
            var consumer = new ZendeskConsumer(
                Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx);
            await consumer.ProcessMessageBodyAsync(Message, CancellationToken.None);
        }

        // The loser of the claim throws so the queue retries it later (by which time the winner's
        // CrmId makes the retry a no-op) — it must never be acked as if handled. Either delivery
        // may lose, so both are awaited individually and at most one may throw.
        var outcomes = await Task.WhenAll(
            Task.Run(async () => { try { await DeliverAsync(); return true; } catch (InvalidOperationException) { return false; } }),
            Task.Run(async () => { try { await DeliverAsync(); return true; } catch (InvalidOperationException) { return false; } }));
        Assert.True(outcomes.Count(won => won) >= 1);

        // Only one delivery may win the "ticket created" transition; the loser must skip the
        // Zendesk call entirely. Exactly one ticket is created for the reference.
        await zendesk.Received(1).CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());

        await using var verify = _fixture.CreateContext();
        var saved = await verify.ChangeRequests.SingleAsync(r => r.ReferenceNumber == Reference);
        Assert.False(string.IsNullOrEmpty(saved.CrmId));
        Assert.Equal(ProcessingStatus.TicketCreated, saved.ProcessingStatus);
    }

    // The retry path. Attempt 1 claims the row (TicketQueued -> TicketCreating) and then
    // Zendesk fails. The redelivery must re-claim and create the ticket. It did not: the claim
    // insisted on a status the failed attempt had already left, so attempt 2 matched no row, returned as if handled, and the
    // message was acked away — 120 preprod requests vanished this way with nothing dead-lettered.
    [Fact]
    public async Task RedeliveryAfterFailedCreate_ReclaimsAndCreatesTheTicket()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();

        var zendesk = Substitute.For<IZendeskService>();
        var calls = 0;
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>())
            .Returns(_ => ++calls == 1
                ? throw new ZendeskApiException("Failed to create ticket.")
                : new CreateTicketResponseDto { Ticket = new TicketDto { Id = 7100 } });

        await using (var ctx1 = _fixture.CreateContext())
        {
            var consumer = new ZendeskConsumer(Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx1);
            await Assert.ThrowsAsync<ZendeskApiException>(
                () => consumer.ProcessMessageBodyAsync(Message, CancellationToken.None));
        }

        await using (var check = _fixture.CreateContext())
        {
            var released = await check.ChangeRequests.SingleAsync(r => r.ReferenceNumber == Reference);
            Assert.Equal(ProcessingStatus.TicketQueued, released.ProcessingStatus);
        }

        await using (var ctx2 = _fixture.CreateContext())
        {
            var consumer = new ZendeskConsumer(Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx2);
            await consumer.ProcessMessageBodyAsync(Message, CancellationToken.None);
        }

        await zendesk.Received(2).CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());

        await using var verify = _fixture.CreateContext();
        var saved = await verify.ChangeRequests.SingleAsync(r => r.ReferenceNumber == Reference);
        Assert.Equal("7100", saved.CrmId);
        Assert.Equal(ProcessingStatus.TicketCreated, saved.ProcessingStatus);
    }

    // #536: only a TicketQueued row is claimable. Undecided (null) and Decided rows have not been
    // handed over, so ticketing them would skip the close sweep. The message must not be acked
    // away either: throwing sends it to the DLQ with a reason.
    [Theory]
    [InlineData(null)]
    [InlineData(ProcessingStatus.Decided)]
    public async Task A_row_that_is_not_queued_is_not_claimed(ProcessingStatus? status)
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync(processingStatus: status);

        var zendesk = Substitute.For<IZendeskService>();

        await using var ctx = _fixture.CreateContext();
        var consumer = new ZendeskConsumer(Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => consumer.ProcessMessageBodyAsync(Message, CancellationToken.None));
        await zendesk.DidNotReceive().CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());
    }

    // A row stuck in TicketCreating with no ticket id is an earlier attempt that died
    // mid-call (or another worker still in flight). Returning quietly acks the message and
    // loses the request; throwing makes the queue retry and, if the row stays stuck, dead-letter
    // it with a reason an admin can see.
    [Fact]
    public async Task RowStuckInCreating_ThrowsSoTheMessageIsRetriedNotAcked()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync(processingStatus: ProcessingStatus.TicketCreating);

        var zendesk = Substitute.For<IZendeskService>();

        await using var ctx = _fixture.CreateContext();
        var consumer = new ZendeskConsumer(Substitute.For<DfE.CheckPerformanceData.Application.Queue.IQueueService>(), zendesk, ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => consumer.ProcessMessageBodyAsync(Message, CancellationToken.None));
        await zendesk.DidNotReceive().CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());
    }

    public static TheoryData<bool> NoAnswerFailures => new() { false, true };

    // A call with no answer gives a ZendeskApiException from the Refit 18.1.0 client, or a bare
    // cancellation. The consumer must be right for both.
    private static Exception NoAnswer(bool bareCancellation) => bareCancellation
        ? new TaskCanceledException("timeout", new TimeoutException())
        : new ZendeskApiException("Failed to create ticket.", new TimeoutException());

    // A Zendesk that remembers its tickets by external id. The first create fails, before or
    // after the ticket exists.
    private static (IZendeskService Service, List<CreateTicketRequestDto> Tickets) ZendeskThatFailsFirst(
        Exception failure, bool madeTicket)
    {
        var tickets = new List<CreateTicketRequestDto>();
        var zendesk = Substitute.For<IZendeskService>();
        var calls = 0;

        zendesk.FindTicketIdByExternalIdAsync(Arg.Any<string>()).Returns(ci =>
        {
            var index = tickets.FindIndex(t => t.Ticket.ExternalId == ci.Arg<string>());
            return index < 0 ? (long?)null : FirstTicketId + index;
        });
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>()).Returns(ci =>
        {
            var first = ++calls == 1;
            if (!first || madeTicket)
                tickets.Add(ci.Arg<CreateTicketRequestDto>());
            return first
                ? throw failure
                : new CreateTicketResponseDto { Ticket = new TicketDto { Id = FirstTicketId + tickets.Count - 1 } };
        });

        return (zendesk, tickets);
    }

    [Theory]
    [MemberData(nameof(NoAnswerFailures))]
    public async Task Timeout_with_no_ticket_made_hands_the_claim_back_and_the_retry_creates_the_ticket(
        bool bareCancellation)
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        var failure = NoAnswer(bareCancellation);
        var (zendesk, tickets) = ZendeskThatFailsFirst(failure, madeTicket: false);

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => DeliverAsync(zendesk));

        Assert.Same(failure, thrown);
        var afterFirst = await SavedRequestAsync();
        Assert.Equal(ProcessingStatus.TicketQueued, afterFirst.ProcessingStatus);
        Assert.Null(afterFirst.CrmId);

        await DeliverAsync(zendesk);

        var saved = await SavedRequestAsync();
        Assert.Equal("7200", saved.CrmId);
        Assert.Equal(ProcessingStatus.TicketCreated, saved.ProcessingStatus);
        Assert.Single(tickets);
    }

    [Theory]
    [MemberData(nameof(NoAnswerFailures))]
    public async Task Timeout_after_the_ticket_was_made_records_that_ticket_and_makes_no_second(
        bool bareCancellation)
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        var (zendesk, tickets) = ZendeskThatFailsFirst(NoAnswer(bareCancellation), madeTicket: true);

        await Assert.ThrowsAnyAsync<Exception>(() => DeliverAsync(zendesk));
        await DeliverAsync(zendesk);

        var saved = await SavedRequestAsync();
        Assert.Equal("7200", saved.CrmId);
        Assert.Equal(ProcessingStatus.TicketCreated, saved.ProcessingStatus);
        Assert.Single(tickets);
        await zendesk.Received(1).CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());
    }

    [Fact]
    public async Task The_ticket_carries_the_change_request_id_as_its_external_id()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        var zendesk = Substitute.For<IZendeskService>();
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>())
            .Returns(new CreateTicketResponseDto { Ticket = new TicketDto { Id = FirstTicketId } });

        await DeliverAsync(zendesk);

        await zendesk.Received(1).FindTicketIdByExternalIdAsync(ChangeRequestId);
        await zendesk.Received(1).CreateTicketAsync(
            Arg.Is<CreateTicketRequestDto>(t => t.Ticket.ExternalId == ChangeRequestId));
    }

    [Fact]
    public async Task A_lookup_that_fails_hands_the_claim_back_and_makes_no_ticket()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        var zendesk = Substitute.For<IZendeskService>();
        zendesk.FindTicketIdByExternalIdAsync(Arg.Any<string>())
            .Returns<Task<long?>>(_ => throw new ZendeskApiException("Failed to find a ticket."));

        await Assert.ThrowsAsync<ZendeskApiException>(() => DeliverAsync(zendesk));

        Assert.Equal(ProcessingStatus.TicketQueued, (await SavedRequestAsync()).ProcessingStatus);
        await zendesk.DidNotReceive().CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());
    }

    [Fact]
    public async Task A_ticket_id_that_cannot_be_recorded_hands_the_claim_back()
    {
        const string otherReference = "REF-IDEM-002";
        await ResetChangeRequestsAsync();
        await ResetChangeRequestsAsync(otherReference);
        await SeedChangeRequestAsync();
        await SeedChangeRequestAsync(reference: otherReference, crmId: FirstTicketId.ToString());
        var zendesk = Substitute.For<IZendeskService>();
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>())
            .Returns(new CreateTicketResponseDto { Ticket = new TicketDto { Id = FirstTicketId } });

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => DeliverAsync(zendesk));

            var saved = await SavedRequestAsync();
            Assert.Equal(ProcessingStatus.TicketQueued, saved.ProcessingStatus);
            Assert.Null(saved.CrmId);
        }
        finally
        {
            await ResetChangeRequestsAsync(otherReference);
        }
    }

    [Fact]
    public async Task A_failure_while_the_ticket_is_built_hands_the_claim_back()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        var zendesk = Substitute.For<IZendeskService>();

        await using (var ctx = _fixture.CreateContext())
        {
            var consumer = new ZendeskConsumer(
                Substitute.For<IQueueService>(),
                zendesk,
                ctx,
                Substitute.For<IZendeskTicketFieldService>(),
                new SchoolCheckingExerciseSettings { TargetViewTitle = "Test view" });

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => consumer.ProcessMessageBodyAsync(EnquiryMessage, CancellationToken.None));
            Assert.Contains("is not a results enquiry type", ex.Message);
        }

        Assert.Equal(ProcessingStatus.TicketQueued, (await SavedRequestAsync()).ProcessingStatus);
        Assert.Empty(zendesk.ReceivedCalls());
    }

    [Fact]
    public async Task A_message_without_a_change_request_id_is_refused_before_the_claim()
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        var zendesk = Substitute.For<IZendeskService>();

        await using (var ctx = _fixture.CreateContext())
        {
            var consumer = new ZendeskConsumer(Substitute.For<IQueueService>(), zendesk, ctx);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => consumer.ProcessMessageBodyAsync(
                    Message.Replace(ChangeRequestId, Guid.Empty.ToString()), CancellationToken.None));
            Assert.Contains(Reference, ex.Message);
        }

        Assert.Equal(ProcessingStatus.TicketQueued, (await SavedRequestAsync()).ProcessingStatus);
        Assert.Empty(zendesk.ReceivedCalls());
    }

    [Fact]
    public async Task A_stop_during_the_call_still_adds_the_evidence_and_records_the_ticket()
    {
        var attachments = await RunHostedAfterStopDuringCreateAsync(
            () => Task.FromResult(new CreateTicketResponseDto { Ticket = new TicketDto { Id = FirstTicketId } }));

        var saved = await SavedRequestAsync();
        Assert.Equal("7200", saved.CrmId);
        Assert.Equal(ProcessingStatus.TicketCreated, saved.ProcessingStatus);
        await attachments.Received(1).AddAttachmentAsync(
            FirstTicketId, "evidence.pdf", Arg.Any<Stream>(), Arg.Any<string>());
    }

    [Fact]
    public async Task A_stop_during_the_call_then_a_failure_still_hands_the_claim_back()
    {
        await RunHostedAfterStopDuringCreateAsync(
            () => Task.FromException<CreateTicketResponseDto>(
                new ZendeskApiException("Failed to create ticket.", new TimeoutException())));

        var saved = await SavedRequestAsync();
        Assert.Null(saved.CrmId);
        Assert.Equal(ProcessingStatus.TicketQueued, saved.ProcessingStatus);
    }

    // Runs the hosted consumer on one message. The create call stops the worker, then does
    // what afterStop says.
    private async Task<IZendeskAttachmentService> RunHostedAfterStopDuringCreateAsync(
        Func<Task<CreateTicketResponseDto>> afterStop)
    {
        await ResetChangeRequestsAsync();
        await SeedChangeRequestAsync();
        ZendeskConsumer? consumer = null;

        var queue = Substitute.For<IQueueService>();
        var delivered = false;
        queue.DequeueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (delivered)
                return Task.FromResult<QueueMessage?>(null);

            delivered = true;
            return Task.FromResult<QueueMessage?>(new QueueMessage
            {
                Id = Guid.NewGuid(),
                QueueName = QueueOptions.ZendeskQueue,
                Payload = EvidenceMessage,
                Attempts = 1,
            });
        });

        var zendesk = Substitute.For<IZendeskService>();
        zendesk.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>()).Returns(call =>
        {
            _ = consumer!.StopAsync(CancellationToken.None);
            return afterStop();
        });
        var attachments = Substitute.For<IZendeskAttachmentService>();

        var blobClient = Substitute.For<BlobClient>();
        blobClient.OpenReadAsync(
                Arg.Any<long>(), Arg.Any<int?>(), Arg.Any<BlobRequestConditions?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<CancellationToken>().IsCancellationRequested
                ? throw new OperationCanceledException()
                : Task.FromResult<Stream>(new MemoryStream([1, 2, 3])));
        var container = Substitute.For<BlobContainerClient>();
        container.GetBlobClient(Arg.Any<string>()).Returns(blobClient);
        var blobService = Substitute.For<BlobServiceClient>();
        blobService.GetBlobContainerClient(Arg.Any<string>()).Returns(container);

        var services = new ServiceCollection()
            .AddSingleton(queue)
            .AddSingleton(zendesk)
            .AddSingleton(attachments)
            .AddScoped<IPortalDbContext>(_ => _fixture.CreateContext())
            .BuildServiceProvider();
        consumer = new ZendeskConsumer(
            services.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IZendeskTicketFieldService>(),
            blobService,
            Options.Create(new SchoolCheckingExerciseSettings { TargetViewTitle = "Test view" }),
            Options.Create(new QueueOptions()),
            NullLogger<ZendeskConsumer>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await consumer.ExecuteTask!.WaitAsync(HostedRunLimit);

        return attachments;
    }

    private async Task DeliverAsync(IZendeskService zendesk)
    {
        await using var ctx = _fixture.CreateContext();
        var consumer = new ZendeskConsumer(Substitute.For<IQueueService>(), zendesk, ctx);
        await consumer.ProcessMessageBodyAsync(Message, CancellationToken.None);
    }

    private async Task<ChangeRequest> SavedRequestAsync()
    {
        await using var ctx = _fixture.CreateContext();
        return await ctx.ChangeRequests.SingleAsync(r => r.ReferenceNumber == Reference);
    }

    private async Task<Guid> SeedChangeRequestAsync(
        ProcessingStatus? processingStatus = ProcessingStatus.TicketQueued,
        RequestType requestType = RequestType.Amendment,
        string reference = Reference,
        string? crmId = null)
    {
        await using var ctx = _fixture.CreateContext();
        var window = new CheckingWindow
        {
            Id = Guid.NewGuid(),
            StartDate = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified),
            EndDate = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(30), DateTimeKind.Unspecified),
            KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4June,
            Title = "Idempotency window",
        };
        ctx.CheckingWindows.Add(window);

        ctx.ChangeRequests.Add(new ChangeRequest
        {
            Id = Guid.NewGuid(),
            WindowId = window.Id,
            OrganisationUrn = 100000,
            Submitted = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified),
            SubmittedById = Guid.NewGuid(),
            SubmittedByName = "Test User",
            ProcessingStatus = processingStatus,
            Status = RequestStatus.Submitted,
            ReferenceNumber = reference,
            CrmId = crmId,
            RequestType = requestType,
            RequestTypeDescription = "Not on roll",
            Outcome = DecisionStatus.Scrutiny,
        });
        await ctx.SaveChangesAsync();
        return window.Id;
    }

    private async Task ResetChangeRequestsAsync(string reference = Reference)
    {
        await using var ctx = _fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync(
            "DELETE FROM \"ChangeRequests\" WHERE \"ReferenceNumber\" = {0};", reference);
    }
}
