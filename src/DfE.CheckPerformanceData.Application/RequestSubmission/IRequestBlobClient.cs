namespace DfE.CheckPerformanceData.Application.RequestSubmission;

/// <summary>
/// The <see cref="RequestDocument"/> saved when an amendment or a results enquiry is submitted. The
/// close sweep sends this saved copy to Zendesk rather than rebuilding it, so the ticket shows what
/// the school submitted, with the school name the sweep cannot know. A window restore sends it again
/// when the worker dropped its message while the window was deleted.
/// </summary>
public interface IRequestBlobClient
{
    Task SaveRequestAsync(Guid windowId, RequestDocument document);

    /// <summary>Null when no document was saved for the reference.</summary>
    Task<RequestDocument?> GetRequestAsync(Guid windowId, string referenceNumber);
}
