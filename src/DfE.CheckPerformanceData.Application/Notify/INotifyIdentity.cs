namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// Which GOV.UK Notify identity is behind outbound mail in this process. Computed once at
/// composition time from <see cref="NotifySettings"/> and the fake/real switch, and injected
/// wherever a surface needs to tell an operator (or itself) which service is in use — the
/// notification admin screens, the eventual test-send banner and health panel, and anything that
/// must not treat a fake send as a real delivery to reconcile.
/// </summary>
public interface INotifyIdentity
{
    /// <summary>True when the console fake is in use; emails are logged, not sent.</summary>
    bool IsFake { get; }

    /// <summary>
    /// Never null or blank. The configured <see cref="NotifySettings.ServiceLabel"/> when set,
    /// otherwise a fallback that still says whether the service is real or the fake.
    /// </summary>
    string ServiceLabel { get; }
}

/// <summary>
/// Immutable snapshot of <see cref="INotifyIdentity"/>, built once by
/// <see cref="Infrastructure.DependencyManager.AddNotifyService"/> and registered as a singleton —
/// the identity cannot change without restarting the process, because it is derived from
/// configuration read at startup.
/// </summary>
public sealed record NotifyIdentity(bool IsFake, string ServiceLabel) : INotifyIdentity
{
    /// <summary>Fallback label when the real client is selected but no label was configured.</summary>
    public const string UnlabelledRealLabel = "Unlabelled GOV.UK Notify service";

    /// <summary>Fallback label when the console fake is selected and no label was configured.</summary>
    public const string UnlabelledFakeLabel = "No GOV.UK Notify service";

    /// <summary>
    /// Builds the identity from bound settings and the composition-time fake/real switch. Trims the
    /// configured label and falls back to a mode-appropriate default when it is null, empty or
    /// whitespace-only.
    /// </summary>
    public static NotifyIdentity From(NotifySettings settings, bool isFake)
    {
        var label = settings.ServiceLabel?.Trim();
        if (string.IsNullOrEmpty(label))
        {
            label = isFake ? UnlabelledFakeLabel : UnlabelledRealLabel;
        }

        return new NotifyIdentity(isFake, label);
    }
}
