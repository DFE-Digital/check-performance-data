using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.Settings;

public sealed class SettingService(ISettingRepository repository) : ISettingService
{
    public async Task<List<SettingViewItem>> GetAllWithValuesAsync()
    {
        var stored = await repository.GetAllAsync();

        return SettingDefinitions.All.Where(d => !d.ManagedElsewhere).Select(d =>
        {
            var hasStored = stored.TryGetValue(d.Key, out var value) && !string.IsNullOrWhiteSpace(value);
            return new SettingViewItem(
                Key: d.Key,
                Description: d.Description,
                Value: hasStored ? value! : d.DefaultValue,
                DefaultValue: d.DefaultValue,
                IsDefault: !hasStored,
                Kind: d.Kind);
        }).ToList();
    }

    public async Task<string> GetValueAsync(string key)
    {
        var definition = Require(key);
        var stored = await repository.GetValueAsync(key);
        return string.IsNullOrWhiteSpace(stored) ? definition.DefaultValue : stored!;
    }

    public async Task<int> GetIntAsync(string key)
    {
        var raw = await GetValueAsync(key);
        return int.TryParse(raw, out var parsed)
            ? parsed
            : int.Parse(Require(key).DefaultValue);
    }

    public async Task<double> GetDoubleAsync(string key)
    {
        var raw = await GetValueAsync(key);
        // InvariantCulture on the parse + the fallback so a "0.10" stored on one host
        // reads identically on a comma-decimal locale. GetValueAsync already resolves
        // the code-declared default when nothing is stored, so raw is never null.
        return double.TryParse(raw,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed)
            ? parsed
            : double.Parse(Require(key).DefaultValue,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<bool> GetBoolAsync(string key)
    {
        var definition = Require(key);
        var stored = await repository.GetValueAsync(key);
        // Unset / blank stored value falls straight back to the code-declared default so a
        // freshly provisioned environment behaves the same as one with the value cleared.
        // For non-blank stored values, bool.TryParse handles case-insensitive true/false;
        // anything else is treated as garbage and also falls back to the default rather
        // than being silently coerced to false.
        if (string.IsNullOrWhiteSpace(stored))
            return bool.Parse(definition.DefaultValue);

        return bool.TryParse(stored, out var parsed)
            ? parsed
            : bool.Parse(definition.DefaultValue);
    }

    public async Task SaveAsync(string key, string? value)
    {
        _ = Require(key); // reject unknown keys before touching the store
        CheckValue(key, value);
        await WriteAsync(key, value);
    }

    // Saves several settings as one unit: every value is written or, if any write fails, none is.
    // Each value is treated exactly as SaveAsync treats it.
    public async Task SaveManyAsync(IReadOnlyDictionary<string, string?> values)
    {
        foreach (var (key, value) in values)
        {
            _ = Require(key); // reject unknown keys before touching the store
            CheckValue(key, value);
        }

        await repository.ExecuteInTransactionAsync(async () =>
        {
            await repository.LockWritesAsync();
            foreach (var (key, value) in values)
                await WriteAsync(key, value);
        });
    }

    public async Task<bool> SaveManyIfUnchangedAsync(
        IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> values)
    {
        foreach (var key in expected.Keys.Concat(values.Keys))
        {
            _ = Require(key); // reject unknown keys before touching the store
        }

        foreach (var (key, value) in values)
        {
            CheckValue(key, value);
        }

        var saved = false;
        await repository.ExecuteInTransactionAsync(async () =>
        {
            // The work may run again after a transient fault, so the result starts clean each time.
            saved = false;
            await repository.LockWritesAsync();
            foreach (var (key, want) in expected)
            {
                var stored = await repository.GetValueAsync(key);
                var current = string.IsNullOrWhiteSpace(stored) ? Require(key).DefaultValue : stored!.Trim();
                if (!string.Equals(current, want?.Trim(), StringComparison.OrdinalIgnoreCase)) return;
            }

            foreach (var (key, value) in values)
                await WriteAsync(key, value);
            saved = true;
        });

        return saved;
    }

    private async Task WriteAsync(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            await repository.DeleteAsync(key); // clearing reverts to the code-declared default
        else
            await repository.UpsertAsync(key, value.Trim());
    }

    // Settings with a fixed range refuse a value outside it. A blank value is always allowed: it
    // restores the default.
    private static void CheckValue(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var trimmed = value.Trim();

        if (key == SettingKeys.NotificationsDigestHour
            && !(int.TryParse(trimmed, out var hour) && DigestSchedule.IsHourValid(hour)))
            throw new SettingValueException(key, "Enter a whole number from 0 to 23 for the hour");

        if (key == SettingKeys.NotificationsDigestWeekday
            && !(int.TryParse(trimmed, out var weekday) && DigestSchedule.IsWeekdayValid(weekday)))
            throw new SettingValueException(key, "Enter a whole number from 1 (Monday) to 7 (Sunday) for the day");

        // Below these values the purge jobs delete nothing, so the data would be kept for ever.
        CheckRetentionDays(key, SettingKeys.NotificationsSendRecipientRetentionDays, trimmed,
            NotificationRetention.SendRecipientLeastDays);
        CheckRetentionDays(key, SettingKeys.NotificationsHistoryRetentionDays, trimmed,
            NotificationRetention.HistoryLeastDays);
        CheckRetentionDays(key, SettingKeys.NotificationsEmailLogRetentionDays, trimmed,
            NotificationRetention.EmailLogLeastDays);

        // A link that never expires or is dead on arrival, or a value so large that the date sum
        // throws on every send, is refused here.
        if (key == SettingKeys.NotificationsLinkLifetimeMonths
            && !(int.TryParse(trimmed, out var months)
                 && months is >= 1 and <= NotificationRetention.LinkLifetimeMostMonths))
            throw new SettingValueException(key,
                $"Enter a whole number of months from 1 to {NotificationRetention.LinkLifetimeMostMonths}");
    }

    private static void CheckRetentionDays(string key, string retentionKey, string trimmed, int least)
    {
        if (key != retentionKey) return;

        if (!(int.TryParse(trimmed, out var days) && days >= least))
            throw new SettingValueException(key, $"Enter a whole number of days, {least} or more");

        // A huge number makes AddDays throw on every purge.
        if (days > NotificationRetention.MostDays)
            throw new SettingValueException(key, $"Enter a whole number of days, no more than {NotificationRetention.MostDays}");
    }

    private static SettingDefinition Require(string key) =>
        SettingDefinitions.Find(key)
        ?? throw new InvalidOperationException($"Unknown setting '{key}'.");
}
