namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// One submitted request inside a bulk submission confirmation email.
/// Carried through the notification chain so the email can show the reference
/// number, the pupil name and the request type for each request.
/// </summary>
public sealed record BulkSubmissionReference
{
    /// <summary>The request's reference number.</summary>
    public required string ReferenceNumber { get; init; }

    /// <summary>
    /// The pupil name shown in the email. For a merge of duplicate pupil
    /// records this holds both names, joined " and ".
    /// </summary>
    public required string PupilName { get; init; }

    /// <summary>
    /// The stored request type description, for example "Data change request".
    /// </summary>
    public required string RequestType { get; init; }
}