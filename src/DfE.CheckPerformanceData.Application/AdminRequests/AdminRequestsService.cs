using System.Text.Json;
using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.FileStorage;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Domain.Enums;

namespace DfE.CheckPerformanceData.Application.AdminRequests;

public sealed class AdminRequestsService(
    IAdminRequestsRepository repository,
    IWindowService windowService,
    IZendeskTicketLinks ticketLinks,
    IRequestBlobClient requestBlobClient,
    IFileStorageService fileStorage) : IAdminRequestsService
{
    // The same shape as the saved blob (RequestBlobClient): indented, enums as names.
    private static readonly JsonSerializerOptions DocumentJsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<WindowRequestsResult?> GetForWindowAsync(
        Guid windowId, CheckingExerciseType? exercise, CancellationToken cancellationToken)
    {
        var window = await windowService.GetByIdAsync(windowId, cancellationToken);
        if (window is null)
            return null;

        // A display-only exercise has no kind to filter by, so it is not offered as a filter option
        // (it has no ChangeRequest rows stamped with a kind either).
        var exercises = window.Exercises
            .InTabOrder()
            .Select(e => e.ExerciseType)
            .OfType<CheckingExerciseType>()
            .ToList();

        // A filter naming an exercise this window does not run is dropped rather than honoured.
        // Honouring it would return an empty table that looks like "no requests" when the truthful
        // answer is "this window has no such exercise", and the option was never offered.
        CheckingExerciseType? selected =
            exercise is { } asked && exercises.Contains(asked) ? asked : null;

        var rows = await repository.GetForWindowAsync(windowId, selected, cancellationToken);

        return new WindowRequestsResult
        {
            WindowId = windowId,
            WindowTitle = window.Title,
            Exercises = exercises,
            SelectedExercise = selected,
            Rows = [.. rows.Select(r => r with { ZendeskTicketUrl = ticketLinks.TicketUrl(r.CrmId) })]
        };
    }

    public async Task<AdminRequestDetails?> GetDetailsAsync(
        Guid windowId, string referenceNumber, CancellationToken cancellationToken)
    {
        var details = await repository.GetDetailsAsync(windowId, referenceNumber, cancellationToken);
        if (details is null)
            return null;

        var document = await requestBlobClient.GetRequestAsync(windowId, details.ReferenceNumber);
        var trace = DecisionTraceJson.TryParse(details.DecisionTrace);
        return details with
        {
            ZendeskTicketUrl = ticketLinks.TicketUrl(details.CrmId),
            Document = document,
            Explanation = trace is null ? null : DecisionExplainer.Explain(trace),
            Narrative = trace is not null && details.Outcome is { } outcome
                ? DecisionNarrator.Narrate(trace, outcome, document?.Answers)
                : null
        };
    }

    public async Task<string?> GetRequestDocumentJsonAsync(
        Guid windowId, string referenceNumber, CancellationToken cancellationToken)
    {
        var details = await GetDetailsAsync(windowId, referenceNumber, cancellationToken);
        return details?.Document is { } document
            ? JsonSerializer.Serialize(document, DocumentJsonOptions)
            : null;
    }

    public async Task<EvidenceFile?> GetEvidenceAsync(
        Guid windowId, string referenceNumber, string storedFileName, CancellationToken cancellationToken)
    {
        // Serve only a file that this request lists. The stored name alone would reach any
        // evidence file in the window's container.
        var details = await GetDetailsAsync(windowId, referenceNumber, cancellationToken);
        var listed = details?.Document?.Answers
            .SelectMany(a => a.Files ?? [])
            .FirstOrDefault(f => string.Equals(f.StoredFileName, storedFileName, StringComparison.Ordinal));
        if (listed is null)
            return null;

        var content = await fileStorage.GetAsync(windowId, listed.StoredFileName);
        return content is null ? null : new EvidenceFile(listed.OriginalFileName, content);
    }
}
