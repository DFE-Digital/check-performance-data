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

    public Task<EmailTemplatePreview> PreviewAsync(
        Guid versionId, int minorVersion, string sampleKey, RenderedTemplate composed,
        CancellationToken cancellationToken = default)
    {
        // The fake never talks to Notify. Degrade immediately, make no call, cache nothing — there
        // is nothing worth coalescing or remembering about a call that never happens.
        if (_identity.IsFake)
        {
            return Task.FromResult(Degraded(composed, "fake"));
        }

        if (string.IsNullOrWhiteSpace(_settings.GenericEmailTemplateId))
        {
            return Task.FromResult(Degraded(composed, "not configured"));
        }

        var cacheKey = $"email-template-preview:{versionId:N}:{minorVersion}:{sampleKey}";

        // Lazy<Task<T>> inside GetOrCreate: two concurrent requests for the same key share one
        // in-flight Notify call rather than racing to populate the cache independently.
        var lazy = _cache.GetOrCreate(cacheKey, entry =>
        {
            // The entry's own expiry is set once the call resolves (success vs degraded get
            // different lifetimes); a short placeholder keeps a failed attempt from being pinned
            // in the cache forever if nothing ever reassigns it.
            entry.AbsoluteExpirationRelativeToNow = SuccessExpiry;
            return new Lazy<Task<EmailTemplatePreview>>(
                () => FetchAsync(composed, cacheKey, cancellationToken));
        })!;

        return lazy.Value;
    }

    private async Task<EmailTemplatePreview> FetchAsync(
        RenderedTemplate composed, string cacheKey, CancellationToken cancellationToken)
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
            var timeout = Task.Delay(_timeout, cancellationToken);
            var winner = await Task.WhenAny(call, timeout);

            if (winner != call)
            {
                _logger.LogWarning("GOV.UK Notify template preview timed out after {Timeout}.", _timeout);
                Recache(cacheKey, DegradedExpiry);
                return Degraded(composed, "timeout");
            }

            var result = await call;
            Recache(cacheKey, SuccessExpiry);
            return new EmailTemplatePreview
            {
                Composed = composed,
                NotifyHtml = result.Html,
                NotifySubject = result.Subject,
                LiveAvailable = true
            };
        }
        catch (Exception ex)
        {
            // Never logs personalisation content — only that the call failed.
            _logger.LogWarning(ex, "GOV.UK Notify template preview failed.");
            Recache(cacheKey, DegradedExpiry);
            return Degraded(composed, "error");
        }
    }

    // Re-sets the cache entry's expiry now the outcome (and therefore the right lifetime) is
    // known. GetOrCreate's entry.AbsoluteExpirationRelativeToNow is fixed at creation time, before
    // the call resolves, so the shorter degraded lifetime has to be applied here instead.
    private void Recache(string cacheKey, TimeSpan expiry)
    {
        if (_cache.TryGetValue(cacheKey, out Lazy<Task<EmailTemplatePreview>>? lazy) && lazy is not null)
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
