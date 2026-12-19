namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What happened when an admin saved a mailing list. Saved is the default value.</summary>
public enum MailingListUpdateResult
{
    Saved = 0,
    NotFound,
    NameTaken,
    Invalid
}
