using DfE.CheckPerformanceData.Domain.Enums;

namespace DfE.CheckPerformanceData.Application.AdminRequests;

public interface IAdminRequestsService
{
    /// <summary>
    /// The change requests for one checking window, optionally narrowed to a single checking
    /// exercise, together with what the page needs to render its filter. Null when no window has
    /// that id — the caller reaches this from a URL segment, so a stale link must not 500.
    /// </summary>
    Task<WindowRequestsResult?> GetForWindowAsync(
        Guid windowId, CheckingExerciseType? exercise, CancellationToken cancellationToken);

    /// <summary>
    /// One request for the details page (#882): the database fields, the Zendesk link and the
    /// request document. Null when the window has no request with that reference. The document is
    /// null when its blob does not exist.
    /// </summary>
    Task<AdminRequestDetails?> GetDetailsAsync(
        Guid windowId, string referenceNumber, CancellationToken cancellationToken);

    /// <summary>
    /// The request document as indented JSON. Null when there is no request or no document.
    /// </summary>
    Task<string?> GetRequestDocumentJsonAsync(
        Guid windowId, string referenceNumber, CancellationToken cancellationToken);

    /// <summary>
    /// One evidence file of a request. Null unless the request document lists
    /// <paramref name="storedFileName"/>, so a URL cannot read a file of another request.
    /// </summary>
    Task<EvidenceFile?> GetEvidenceAsync(
        Guid windowId, string referenceNumber, string storedFileName, CancellationToken cancellationToken);
}
