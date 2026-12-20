namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Whether the journey emails really go to GOV.UK Notify on this host, decided once from
/// configuration at startup. When <paramref name="IsMocked"/> is true the client is the console
/// fake, and <paramref name="MockReason"/> is the sentence the email log shows for every email
/// that was written to the application log instead of being sent.
/// </summary>
public sealed record JourneyNotifyMode(bool IsMocked, string? MockReason)
{
    public static JourneyNotifyMode Real { get; } = new(false, null);

    public static JourneyNotifyMode UseFakeIsOn { get; } = new(
        true, "Notify:UseFake is on, so journey emails are written to the application log instead of being sent.");

    public static JourneyNotifyMode NoUsableKey { get; } = new(
        true, "Journey emails use this environment's own GOV.UK Notify configuration, and it has no usable key.");
}
