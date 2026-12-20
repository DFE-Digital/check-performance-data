using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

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

    private static readonly object CreateGate = new();

    private readonly INotifyRuntime _runtime;
    private readonly IMemoryCache _cache;
    private readonly ILogger<NotifyTemplatePreviewService> _logger;
    private readonly TimeSpan _timeout;

    public NotifyTemplatePreviewService(
        INotifyRuntime runtime,
        IMemoryCache cache,
        ILogger<NotifyTemplatePreviewService> logger)
        : this(runtime, cache, logger, DefaultTimeout)
    {
    }

    // Internal so tests can shrink the timeout instead of waiting out the real one.
    internal NotifyTemplatePreviewService(
        INotifyRuntime runtime,
        IMemoryCache cache,
        ILogger<NotifyTemplatePreviewService> logger,
        TimeSpan timeout)
    {
        _runtime = runtime;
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
        var channel = await _runtime.GetChannelAsync(NotifyChannelPurpose.Preview, cancellationToken);

        // No real client to preview through, or no template id to preview against. Degrade
        // immediately, make no call, cache nothing — there is nothing worth coalescing or
        // remembering about a call that never happens.
        if (channel.IsMocked || string.IsNullOrWhiteSpace(channel.TemplateId))
        {
            return Degraded(composed, channel.MockReason?.ToString() ?? "not configured");
        }

        var cacheKey = ContentCacheKey(versionId, sampleKey, composed, channel.TemplateId!);

        // Lazy<Task<T>> inside GetOrCreate: two concurrent requests for the same key share one
        // in-flight Notify call rather than racing to populate the cache independently. Only the
        // Notify outcome is cached, not composed — every caller builds its own EmailTemplatePreview
        // from its own (current) composed value, so a shared cache entry can never hand one caller
        // another caller's words.
        // IMemoryCache.GetOrCreate is not atomic: two callers that both miss would each create a
        // Lazy and make their own Notify call. The check and the insert of the Lazy (no I/O inside
        // it) run under one lock instead. The service is scoped, so the lock is static; the cache is
        // the shared, singleton place the in-flight fetch lives.
        Lazy<Task<PreviewOutcome>>? lazy;
        lock (CreateGate)
        {
            if (!_cache.TryGetValue(cacheKey, out lazy) || lazy is null)
            {
                // CancellationToken.None: this fetch is shared by every caller waiting on this cache
                // key, so it must not be tied to whichever caller happened to start it — that caller
                // aborting must not fail the others. A caller stops waiting on it, without cancelling
                // it for anyone else, via WaitAsync below.
                Lazy<Task<PreviewOutcome>>? own = null;
                own = new Lazy<Task<PreviewOutcome>>(() => FetchAsync(channel, composed, cacheKey, own!));
                lazy = own;
                // The entry's own expiry is set once the call resolves (success vs degraded get
                // different lifetimes); this one keeps a failed attempt from being pinned in the
                // cache forever if nothing ever reassigns it.
                _cache.Set(cacheKey, lazy, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = SuccessExpiry });
            }
        }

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

    // The template id is part of the key: Notify renders the words inside that template, so a
    // preview made against one template must not be served for another.
    private static string ContentCacheKey(Guid versionId, string sampleKey, RenderedTemplate composed, string templateId)
    {
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(composed.Subject + "\n" + composed.Body)));
        return $"email-template-preview:{templateId}:{versionId:N}:{sampleKey}:{hash}";
    }

    // What the shared, cached fetch produced: either Notify's own result, or the reason it wasn't
    // one. Deliberately thinner than EmailTemplatePreview, which also carries the caller's own
    // Composed — that must never come from the cache.
    private sealed record PreviewOutcome(NotifyPreviewResult? Result, string? DegradedReason);

    private async Task<PreviewOutcome> FetchAsync(
        NotifyChannel channel, RenderedTemplate composed, string cacheKey, Lazy<Task<PreviewOutcome>> own)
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
            var call = channel.Client.GeneratePreviewAsync(channel.TemplateId!, personalisation);
            using var stopTimer = new CancellationTokenSource();
            var timeout = Task.Delay(_timeout, stopTimer.Token);
            var winner = await Task.WhenAny(call, timeout);

            if (winner != call)
            {
                _logger.LogWarning("GOV.UK Notify template preview timed out after {Timeout}.", _timeout);
                // Nobody awaits the abandoned call now. Read its fault when it arrives, so a late
                // failure is not reported as an unobserved task exception.
                _ = call.ContinueWith(
                    static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                Recache(cacheKey, own, DegradedExpiry);
                return new PreviewOutcome(null, "timeout");
            }

            // The call won, so the timer is no longer needed.
            await stopTimer.CancelAsync();
            var result = await call;
            Recache(cacheKey, own, SuccessExpiry);
            return new PreviewOutcome(result, null);
        }
        catch (Exception ex)
        {
            // Never logs personalisation content — only that the call failed.
            _logger.LogWarning(
                "GOV.UK Notify template preview failed. {ExceptionType}: {Error}",
                ex.GetType().Name, SendErrorText.Redact(ex.Message));
            Recache(cacheKey, own, DegradedExpiry);
            return new PreviewOutcome(null, "error");
        }
    }

    // Re-sets the cache entry's expiry now the outcome (and therefore the right lifetime) is
    // known. GetOrCreate's entry.AbsoluteExpirationRelativeToNow is fixed at creation time, before
    // the call resolves, so the shorter degraded lifetime has to be applied here instead.
    // Only this fetch's own entry is re-timed: if it has expired and another fetch has cached a
    // newer one under the same key, that one keeps its own lifetime.
    private void Recache(string cacheKey, Lazy<Task<PreviewOutcome>> own, TimeSpan expiry)
    {
        lock (CreateGate)
        {
            if (_cache.TryGetValue(cacheKey, out Lazy<Task<PreviewOutcome>>? cached) && ReferenceEquals(cached, own))
            {
                _cache.Set(cacheKey, own, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiry });
            }
        }
    }

    private static EmailTemplatePreview Degraded(RenderedTemplate composed, string reason) => new()
    {
        Composed = composed,
        LiveAvailable = false,
        UnavailableReason = reason
    };
}
