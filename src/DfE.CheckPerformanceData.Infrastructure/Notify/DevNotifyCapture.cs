using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>One email that the console fake was given, as the development capture keeps it.</summary>
public sealed record DevCapturedEmail(
    DateTime CapturedAtUtc,
    string TemplateId,
    string? ClientReference,
    IReadOnlyDictionary<string, string?> Personalisation,
    string? OneClickUnsubscribeUrl);

/// <summary>
/// Keeps the last emails the console fake was given for each address, with their real links, so
/// an end-to-end test can follow them. The email log masks every token, so it cannot do this.
/// </summary>
public interface IDevNotifyCapture
{
    bool IsEnabled { get; }

    Task RecordAsync(
        string email,
        string templateId,
        IReadOnlyDictionary<string, object>? personalisation,
        string? clientReference,
        string? oneClickUnsubscribeUrl,
        CancellationToken cancellationToken);

    /// <summary>The kept emails for the address, newest first.</summary>
    Task<IReadOnlyList<DevCapturedEmail>> ReadAsync(string email, CancellationToken cancellationToken);
}

/// <summary>
/// The development capture. The confirmation emails go out from the web host and the page-change
/// emails from the worker, so the capture writes to the PostgreSQL-backed distributed cache that
/// both hosts share. It is on only where dev tools are on, the host is not Production and the
/// configuration chooses the fake (<see cref="IsAllowed"/>). The runtime also gives it to the
/// fake only while no real key is in use. It keeps only addresses on the reserved <c>.test</c>
/// domain, so it never holds a live link for a real person. Each address keeps its last
/// <see cref="MaxEmailsPerAddress"/> emails for one hour after the newest.
/// </summary>
public sealed class DevNotifyCapture : IDevNotifyCapture
{
    public const int MaxEmailsPerAddress = 10;
    private const string KeyPrefix = "dev-notify-capture:";
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(1);

    private readonly IDistributedCache? _cache;
    private readonly TimeProvider _clock;

    public DevNotifyCapture(IDistributedCache cache, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _cache = cache;
        _clock = clock;
    }

    private DevNotifyCapture()
    {
        _clock = TimeProvider.System;
    }

    /// <summary>The capture that keeps nothing: every host where <see cref="IsAllowed"/> is false.</summary>
    public static DevNotifyCapture Disabled { get; } = new();

    public bool IsEnabled => _cache is not null;

    /// <summary>Dev tools on, not Production, and the fake chosen by configuration. No host environment means no.</summary>
    public static bool IsAllowed(IConfiguration configuration, IHostEnvironment? environment) =>
        environment is not null
        && !environment.IsProduction()
        && configuration.GetValue<bool>(SettingKeys.DevToolsEnabled)
        && NotifyServiceRegistration.ShouldUseFake(configuration);

    public async Task RecordAsync(
        string email,
        string templateId,
        IReadOnlyDictionary<string, object>? personalisation,
        string? clientReference,
        string? oneClickUnsubscribeUrl,
        CancellationToken cancellationToken)
    {
        if (_cache is null || !IsReservedTestAddress(email)) return;

        var captured = new DevCapturedEmail(
            _clock.GetUtcNow().UtcDateTime,
            templateId,
            clientReference,
            (personalisation ?? new Dictionary<string, object>())
                .ToDictionary(kv => kv.Key, kv => kv.Value?.ToString()),
            oneClickUnsubscribeUrl);

        var kept = await ReadAsync(email, cancellationToken);
        var updated = new[] { captured }.Concat(kept).Take(MaxEmailsPerAddress).ToList();

        await _cache.SetAsync(
            Key(email),
            JsonSerializer.SerializeToUtf8Bytes(updated),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = KeepFor },
            cancellationToken);
    }

    public async Task<IReadOnlyList<DevCapturedEmail>> ReadAsync(string email, CancellationToken cancellationToken)
    {
        if (_cache is null) return [];

        var bytes = await _cache.GetAsync(Key(email), cancellationToken);
        return bytes is not { Length: > 0 }
            ? []
            : JsonSerializer.Deserialize<List<DevCapturedEmail>>(bytes) ?? [];
    }

    private static string Key(string email) => KeyPrefix + EmailAddressNormaliser.Normalise(email);

    private static bool IsReservedTestAddress(string email)
    {
        var at = email.LastIndexOf('@');
        return at > 0 && email.Trim().EndsWith(".test", StringComparison.OrdinalIgnoreCase);
    }
}
