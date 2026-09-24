using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Previews a template through GOV.UK Notify's own renderer, coalescing concurrent requests for
/// the same (version, save, sample) onto one Notify call and caching the result briefly — a
/// server-side stand-in for a keystroke preview, since there is no client-side one.
/// </summary>
public sealed class NotifyTemplatePreviewService : IEmailTemplatePreviewService
{
    private static readonly TimeSpan SuccessExpiry = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DegradedExpiry = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly INotifyEmailClient _client;
    private readonly INotifyIdentity _identity;
    private readonly NotifySettings _settings;
    private readonly IMemoryCache _cache;
    private readonly ILogger<NotifyTemplatePreviewService> _logger;
    private readonly TimeSpan _timeout;

    public NotifyTemplatePreviewService(
        INotifyEmailClient client,
        INotifyIdentity identity,
        IOptions<NotifySettings> settings,
        IMemoryCache cache,
        ILogger<NotifyTemplatePreviewService> logger)
        : this(client, identity, settings, cache, logger, DefaultTimeout)
    {
    }

    // Internal so tests can shrink the timeout instead of waiting out the real one.
    internal NotifyTemplatePreviewService(
        INotifyEmailClient client,
        INotifyIdentity identity,
        IOptions<NotifySettings> settings,
        IMemoryCache cache,
        ILogger<NotifyTemplatePreviewService> logger,
        TimeSpan timeout)
    {
        _client = client;
        _identity = identity;
        _settings = settings.Value;
        _cache = cache;
        _logger = logger;
        _timeout = timeout;
    }

    // minorVersion is part of the interface but is not part of the cache key: a publish resets it
    // to zero, so a pre-edit and a post-edit preview of the same version can carry the identical
    // (versionId, minorVersion, sampleKey) triple while the words differ. The cache is keyed on the
    // words themselves instead, which sidesteps that case rather than special-casing it.
    public async Task<EmailTemplatePreview> PreviewAsync(
        Guid versionId, int minorVersion, string sampleKey, RenderedTemplate composed,
        CancellationToken cancellationToken = default)
    {
        // The fake never talks to Notify. Degrade immediately, make no call, cache nothing — there
        // is nothing worth coalescing or remembering about a call that never happens.
        if (_identity.IsFake)
        {
            return Degraded(composed, "fake");
        }

        if (string.IsNullOrWhiteSpace(_settings.GenericEmailTemplateId))
        {
            return Degraded(composed, "not configured");
        }

        var cacheKey = ContentCacheKey(versionId, sampleKey, composed);

        // Lazy<Task<T>> inside GetOrCreate: two concurrent requests for the same key share one
        // in-flight Notify call rather than racing to populate the cache independently. Only the
        // Notify outcome is cached, not composed — every caller builds its own EmailTemplatePreview
        // from its own (current) composed value, so a shared cache entry can never hand one caller
        // another caller's words.
        var lazy = _cache.GetOrCreate(cacheKey, entry =>
        {
            // The entry's own expiry is set once the call resolves (success vs degraded get
            // different lifetimes); a short placeholder keeps a failed attempt from being pinned
            // in the cache forever if nothing ever reassigns it.
            entry.AbsoluteExpirationRelativeToNow = SuccessExpiry;
            // CancellationToken.None: this fetch is shared by every caller waiting on this cache
            // key, so it must not be tied to whichever caller happened to start it — that caller
            // aborting must not fail the others. A caller stops waiting on it, without cancelling
            // it for anyone else, via WaitAsync below.
            return new Lazy<Task<PreviewOutcome>>(() => FetchAsync(composed, cacheKey));
        })!;

        var outcome = await lazy.Value.WaitAsync(cancellationToken);

        return outcome.Result is null
            ? Degraded(composed, outcome.DegradedReason!)
            : new EmailTemplatePreview
            {
                Composed = composed,
                NotifyHtml = outcome.Result.Html,
                NotifySubject = outcome.Result.Subject,
                LiveAvailable = true
            };
    }

    private static string ContentCacheKey(Guid versionId, string sampleKey, RenderedTemplate composed)
    {
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(composed.Subject + "\n" + composed.Body)));
        return $"email-template-preview:{versionId:N}:{sampleKey}:{hash}";
    }

    // What the shared, cached fetch produced: either Notify's own result, or the reason it wasn't
    // one. Deliberately thinner than EmailTemplatePreview, which also carries the caller's own
    // Composed — that must never come from the cache.
    private sealed record PreviewOutcome(NotifyPreviewResult? Result, string? DegradedReason);

    private async Task<PreviewOutcome> FetchAsync(RenderedTemplate composed, string cacheKey)
    {
        try
        {
            var personalisation = new Dictionary<string, object>
            {
                ["subject"] = composed.Subject,
                ["body"] = composed.Body
            };

            // GenerateTemplatePreviewAsync takes no cancellation token and the SDK's HttpClient
            // default timeout is 100 seconds, which would hang the admin page well past anything
            // an administrator would wait for.
            var call = _client.GeneratePreviewAsync(_settings.GenericEmailTemplateId, personalisation);
            var timeout = Task.Delay(_timeout);
            var winner = await Task.WhenAny(call, timeout);

            if (winner != call)
            {
                _logger.LogWarning("GOV.UK Notify template preview timed out after {Timeout}.", _timeout);
                Recache(cacheKey, DegradedExpiry);
                return new PreviewOutcome(null, "timeout");
            }

            var result = await call;
            Recache(cacheKey, SuccessExpiry);
            return new PreviewOutcome(result, null);
        }
        catch (Exception ex)
        {
            // Never logs personalisation content — only that the call failed.
            _logger.LogWarning(ex, "GOV.UK Notify template preview failed.");
            Recache(cacheKey, DegradedExpiry);
            return new PreviewOutcome(null, "error");
        }
    }

    // Re-sets the cache entry's expiry now the outcome (and therefore the right lifetime) is
    // known. GetOrCreate's entry.AbsoluteExpirationRelativeToNow is fixed at creation time, before
    // the call resolves, so the shorter degraded lifetime has to be applied here instead.
    private void Recache(string cacheKey, TimeSpan expiry)
    {
        if (_cache.TryGetValue(cacheKey, out Lazy<Task<PreviewOutcome>>? lazy) && lazy is not null)
        {
            _cache.Set(cacheKey, lazy, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiry });
        }
    }

    private static EmailTemplatePreview Degraded(RenderedTemplate composed, string reason) => new()
    {
        Composed = composed,
        LiveAvailable = false,
        UnavailableReason = reason
    };
}
