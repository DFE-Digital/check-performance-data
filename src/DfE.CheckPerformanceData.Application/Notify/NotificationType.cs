namespace DfE.CheckPerformanceData.Application.Notify;

public enum NotificationType
{
    SubmissionConfirmed,
    BulkSubmissionConfirmed,
    DataCheckConfirmed,
    AmendmentWithdrawn,
    DataCheckWithdrawn,
    // AB#296648: confirmation that a 16-19 results enquiry was submitted. Appended last so existing
    // stored/serialised values are unmoved.
    ResultsEnquirySubmitted
}
