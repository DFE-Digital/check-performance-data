using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>
/// What an admin is told about page-change emails for each outbox behaviour: sent, simulated
/// (marked sent, nobody emailed) or held. One place, so every page says the same thing.
/// </summary>
public static class OutboxWording
{
    /// <summary>The end of the banner after a page is published and followers are queued.</summary>
    public static string AfterPublish(OutboxBehaviour outbox) => outbox switch
    {
        OutboxBehaviour.Hold =>
            "Email sending is turned off, so their emails will wait until it is turned back on.",
        OutboxBehaviour.Simulate =>
            "Emails are simulated on this site, so nobody is emailed.",
        _ => "Each gets an email now or in their next summary email."
    };

    /// <summary>What turning the sending switch on does, given what the outbox will now do.</summary>
    public static string AfterSendingTurnedOn(OutboxBehaviour outbox) => outbox switch
    {
        OutboxBehaviour.Send =>
            "Page-change emails that were waiting will now be sent. Stop any you no longer want from the send history.",
        OutboxBehaviour.Simulate =>
            "Sending is on, but emails are simulated on this site, so nobody is emailed.",
        _ => "Sending is on, but emails are still held because the service is not fully configured yet."
    };
}
