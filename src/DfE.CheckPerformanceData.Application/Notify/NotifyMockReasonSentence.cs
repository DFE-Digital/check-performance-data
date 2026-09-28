namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// One short sentence per <see cref="NotifyMockReason"/>, shared by every "logged, not sent"
/// result banner: the admin test-email form and the template test send. Distinct from the wording
/// in the status banner's copy table — that one is a heading read alongside its own explanatory
/// body text, this one is a single clause completing "{sentence} The email was written to the
/// application log instead."
/// </summary>
public static class NotifyMockReasonSentence
{
    public static string For(NotifyMockReason reason) => reason switch
    {
        NotifyMockReason.NoKey => "There is no GOV.UK Notify API key.",
        NotifyMockReason.SendingOff => "Email sending is turned off.",
        NotifyMockReason.KeyUnreadable => "The stored GOV.UK Notify API key cannot be read.",
        NotifyMockReason.NoTemplate => "There is no GOV.UK Notify email template ID.",
        NotifyMockReason.NoLinkBase => "Links in emails cannot be built.",
        _ => "Emails are not being sent."
    };
}
