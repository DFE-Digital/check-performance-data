namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// Decides the effective GOV.UK Notify configuration and the two behaviours everything else in
/// the module acts on. A pure function — no I/O, no clock, no logging — so every combination of
/// inputs is tested with a table. NotifyRuntime is the only caller in production: it reads the
/// admin settings row and the bound configuration, builds <see cref="NotifyResolverInputs"/>, and
/// calls this once per scope.
/// </summary>
public static class NotifyModeResolver
{
    public static NotifyRuntimeState Resolve(NotifyResolverInputs inputs)
    {
        var warnings = new List<string>();

        var (keySource, keyName, keyLast4, keyUnreadableNoFallback, adminKeyUnreadable) =
            ResolveKey(inputs, warnings);
        var (templateId, templateSource) = ResolveGuidValue(
            inputs.AdminTemplateId, inputs.ConfiguredTemplateId, nameof(inputs.ConfiguredTemplateId), warnings);
        var (replyToId, replyToSource) = ResolveGuidValue(
            inputs.AdminReplyToId, inputs.ConfiguredReplyToId, nameof(inputs.ConfiguredReplyToId), warnings);

        var linkBaseValid = Uri.TryCreate(inputs.ConfiguredLinkBaseUrl, UriKind.Absolute, out var linkUri)
            && (linkUri.Scheme == Uri.UriSchemeHttp || linkUri.Scheme == Uri.UriSchemeHttps);

        var mode = ResolveMode(inputs, keySource, keyUnreadableNoFallback, templateSource, linkBaseValid);

        var directSends = mode == NotifyMode.Live ? DirectSendBehaviour.Send : DirectSendBehaviour.Mock;
        var outbox = mode switch
        {
            NotifyMode.Live => OutboxBehaviour.Send,
            NotifyMode.NoKey when inputs.UseFake => OutboxBehaviour.Simulate,
            _ => OutboxBehaviour.Hold
        };

        var serviceLabel = ResolveServiceLabel(inputs.ConfiguredServiceLabel, mode);

        return new NotifyRuntimeState(
            Mode: mode,
            KeySource: keySource,
            KeyName: keyName,
            KeyLast4: keyLast4,
            TemplateId: templateId,
            TemplateIdSource: templateSource,
            ReplyToId: replyToId,
            ReplyToIdSource: replyToSource,
            SendingEnabled: inputs.SendingEnabled,
            ServiceLabel: serviceLabel,
            ConfiguredValueWarnings: warnings,
            DirectSends: directSends,
            Outbox: outbox,
            LinkBaseValid: linkBaseValid,
            AdminKeyUnreadable: adminKeyUnreadable,
            ConfiguredKeyFallback: HasConfiguredKeyFallback(inputs),
            ConfiguredKey: ConfiguredKeyParts(inputs));
    }

    // Whether a configured key would take over with no admin key stored. The same rule as the
    // configured branch of ResolveKey, asked whatever the admin key's state is, so the remove-key
    // page can say what happens next.
    private static bool HasConfiguredKeyFallback(NotifyResolverInputs inputs) =>
        !inputs.UseFake && NotifyApiKeyFormat.IsValid(inputs.ConfiguredApiKey);

    // The configured key's own name and last 4, whatever the admin key's state is, so the API key
    // page can say which key a saved key overrides. Null under the same rule as the fallback.
    private static NotifyApiKeyParts? ConfiguredKeyParts(NotifyResolverInputs inputs) =>
        !inputs.UseFake && NotifyApiKeyFormat.TryParse(inputs.ConfiguredApiKey, out var parts) ? parts : null;

    private static (ValueSource Source, string? Name, string? Last4, bool UnreadableNoFallback, bool AdminKeyUnreadable)
        ResolveKey(NotifyResolverInputs inputs, List<string> warnings)
    {
        if (inputs.AdminKeyState == AdminKeyState.Readable && inputs.AdminKeyParts is { } parts)
        {
            return (ValueSource.Admin, parts.Name, parts.Last4, false, false);
        }

        // An unreadable admin key is worth surfacing even when a configuration fallback covers
        // for it — an admin who never looks past the "it's still sending" banner would otherwise
        // never learn the stored key needs re-entering. Carried as its own flag, not a
        // configuration-format warning: the admin-entered key is what's unreadable, and there is
        // nothing wrong with the environment's configuration.
        var adminKeyUnreadable = inputs.AdminKeyState == AdminKeyState.Unreadable;

        // The configuration fallback only applies when this environment isn't already using the
        // fake client — UseFake means "configuration provides no real Notify identity here".
        if (!inputs.UseFake && NotifyApiKeyFormat.TryParse(inputs.ConfiguredApiKey, out var configuredParts))
        {
            return (ValueSource.Configuration, configuredParts!.Name, configuredParts.Last4, false, adminKeyUnreadable);
        }

        if (inputs.AdminKeyState == AdminKeyState.Unreadable)
        {
            return (ValueSource.None, null, null, true, adminKeyUnreadable);
        }

        if (!inputs.UseFake && !string.IsNullOrWhiteSpace(inputs.ConfiguredApiKey) &&
            !NotifyApiKeyFormat.IsValid(inputs.ConfiguredApiKey))
        {
            warnings.Add(nameof(inputs.ConfiguredApiKey));
        }

        return (ValueSource.None, null, null, false, adminKeyUnreadable);
    }

    private static (string? Value, ValueSource Source) ResolveGuidValue(
        string? adminValue, string? configuredValue, string configuredValueName, List<string> warnings)
    {
        if (!string.IsNullOrWhiteSpace(adminValue))
        {
            return (adminValue, ValueSource.Admin);
        }

        if (!string.IsNullOrWhiteSpace(configuredValue))
        {
            if (Guid.TryParse(configuredValue, out _))
            {
                return (configuredValue, ValueSource.Configuration);
            }

            warnings.Add(configuredValueName);
        }

        return (null, ValueSource.None);
    }

    private static NotifyMode ResolveMode(
        NotifyResolverInputs inputs, ValueSource keySource, bool keyUnreadableNoFallback,
        ValueSource templateSource, bool linkBaseValid)
    {
        if (!inputs.SendingEnabled) return NotifyMode.SendingOff;
        if (keySource == ValueSource.None) return keyUnreadableNoFallback ? NotifyMode.KeyUnreadable : NotifyMode.NoKey;
        if (templateSource == ValueSource.None) return NotifyMode.NoTemplate;
        if (!linkBaseValid) return NotifyMode.NoLinkBase;
        return NotifyMode.Live;
    }

    private static string ResolveServiceLabel(string? configuredLabel, NotifyMode mode)
    {
        var trimmed = configuredLabel?.Trim();
        if (!string.IsNullOrEmpty(trimmed)) return trimmed;

        return mode == NotifyMode.Live
            ? NotifyRuntimeState.UnlabelledLiveLabel
            : NotifyRuntimeState.UnlabelledNotSendingLabel;
    }
}
