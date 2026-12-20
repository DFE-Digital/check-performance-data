using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Drains the notification outbox: claims a batch of pending recipients, renders each one's email
/// from the template version recorded on the send, and hands it to GOV.UK Notify.
///
/// Runs in the worker rather than the web app deliberately. A fan-out that lives in a request-
/// serving process competes with requests for threads and dies with the pod; here it is a
/// background loop whose only job is to drain a table, and a restart resumes from the rows rather
/// than losing them.
///
/// Both production replicas run this loop. That is safe because the claim is a single
/// FOR UPDATE SKIP LOCKED statement — see NotificationOutbox — so each worker takes a disjoint
/// batch and neither waits on the other. The rate handed to GOV.UK Notify is capped across both
/// workers together, not per worker: ClaimAsync's own budget counts every claim from either
/// replica in the trailing sixty seconds, so the batch size here only bounds how much one pass can
/// take, not how fast the service sends overall.
///
/// Mirrors the retention jobs' two-overload shape (an IServiceProvider entry point forwarding to a
/// directly-injected overload) so the drain can be tested without spinning a DI container.
/// </summary>
public sealed class NotificationOutboxJob(
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationOutboxJob> logger,
    TimeSpan? interval = null) : BackgroundService
{
    // Idle cadence. A send enqueued just after a tick waits at most this long, which is well inside
    // what anybody expects of "you will get an email when this page changes".
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(30);

    // When a batch comes back full there is more waiting, so the next pass follows immediately
    // rather than sleeping through a backlog.
    private static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(1);

    // Shorter than the idle cadence but not as eager as a full batch: the budget frees up as the
    // sixty-second window slides, so there is no point waiting the full idle interval, but nor is
    // there a backlog to drain as fast as possible.
    private static readonly TimeSpan ThrottledInterval = TimeSpan.FromSeconds(5);

    private const int BatchSize = 50;

    // A batch starts no new row after this long: half the ten-minute claim on its rows. The rows
    // it did not reach go back with no attempt spent, long before another worker could take them
    // as abandoned. Each row's claim is also renewed just before its send, so this limit keeps the
    // rows tidy; the renewal is what stops a second send.
    internal static readonly TimeSpan BatchTimeLimit = TimeSpan.FromMinutes(5);

    // Service-wide failures in a row that pause the outbox: a 5xx, a 429, a timeout or a network
    // error from GOV.UK Notify, on a send or a lookup. One such answer can be about one message;
    // three in a row, for different people a second or so apart, is Notify itself. Three is also
    // all an outage costs: three calls for each worker in each pause, and no attempt spent.
    internal const int UnavailableInARowToPause = 3;

    // What one row's processing says about GOV.UK Notify.
    private enum RowResult
    {
        // Nothing learned about Notify: skipped, parked, or retried for its own reasons.
        Done,

        // Notify took the email, or already had it.
        Delivered,

        // Notify was unavailable. Counts towards a pause.
        NotifyUnavailable,

        // Notify refused the API key. Pauses at once.
        KeyRejected
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var claim = new OutboxClaim([], false);

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                claim = await RunOnceCoreAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never let a bad pass kill the loop: the rows are still in the table and the next
                // tick will try again. A crash here would stop every notification in the service
                // until somebody noticed the pod had gone quiet.
                logger.LogError(
                    "Notification outbox drain failed; will retry on the next tick. {ExceptionType}: {Error}",
                    ex.GetType().Name, SendErrorText.Redact(ex.Message));
            }

            try
            {
                await Task.Delay(NextInterval(claim, interval), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>
    /// The next pass follows immediately when the batch came back full (there is more waiting), a
    /// little sooner than idle when the rate limit is what held the batch back (the budget frees up
    /// as the window slides), and otherwise waits the ordinary idle cadence. An explicit override —
    /// used only by tests, to drive the loop without a real clock — always wins.
    /// </summary>
    internal static TimeSpan NextInterval(OutboxClaim claim, TimeSpan? intervalOverride)
    {
        if (intervalOverride is not null) return intervalOverride.Value;
        if (claim.BudgetExhausted) return ThrottledInterval;
        if (claim.Recipients.Count >= BatchSize) return BusyInterval;
        return IdleInterval;
    }

    /// <summary>One pass. Returns how many recipients were processed.</summary>
    public static async Task<int> RunOnceAsync(
        IServiceProvider services, CancellationToken cancellationToken) =>
        (await RunOnceCoreAsync(services, cancellationToken)).Recipients.Count;

    private static async Task<OutboxClaim> RunOnceCoreAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var outbox = services.GetRequiredService<INotificationOutbox>();
        var templates = services.GetRequiredService<IEmailTemplateService>();
        var tokens = services.GetRequiredService<ISubscriberTokenService>();
        var mailer = services.GetRequiredService<INotificationMailer>();
        var composers = services.GetServices<INotificationEmailComposer>()
            .ToDictionary(c => c.Kind, StringComparer.Ordinal);
        var settings = services.GetRequiredService<ISettingService>();
        var notifyRuntime = services.GetRequiredService<INotifyRuntime>();
        var notifyLookup = services.GetRequiredService<INotifyAcceptedLookup>();
        var emailLog = services.GetRequiredService<IEmailLog>();
        var logger = services.GetRequiredService<ILogger<NotificationOutboxJob>>();
        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;

        // A stopped send must not be left with rows that still say "waiting", however they got
        // there — a dead worker's abandoned row, or a re-queue that landed on a send stopped in the
        // same moment. Settling happens whether or not the outbox is held or paused, so a stop
        // still takes effect on held rows.
        await outbox.SettleAsync(cancellationToken);

        // Held: sending is off, or on with no usable key on a host that does not simulate. Rows
        // stay Pending — nothing is claimed, so the enqueue-time audience, dedupe and ceiling are
        // preserved intact for whenever sending resumes.
        var notifyState = await notifyRuntime.GetStateAsync(cancellationToken);
        if (notifyState.Outbox == OutboxBehaviour.Hold)
        {
            return new OutboxClaim([], false);
        }

        // Paused: Notify was unavailable or refused the key a short time ago. Rows stay Pending
        // and spend nothing; the first pass after the pause ends is the probe.
        if (await outbox.IsPausedAsync(cancellationToken))
        {
            return new OutboxClaim([], false);
        }

        // Read fresh every pass, so raising or lowering the rate from the settings page takes
        // effect on the next tick rather than needing a restart. Floored at one: a limit of zero
        // would stop the outbox rather than merely slow it, and an admin setting is otherwise
        // trusted verbatim.
        var sendsPerMinute = Math.Max(1, await settings.GetIntAsync(SettingKeys.NotificationsSendsPerMinute));

        var claim = await outbox.ClaimAsync(BatchSize, sendsPerMinute, cancellationToken);
        if (claim.Recipients.Count == 0) return claim;
        var stopStartingAt = clock.GetUtcNow().Add(BatchTimeLimit);

        // Rows not started when the pass stops early, for a pause, a shutdown, sending turned off
        // or the batch time limit, are released at once with no attempt spent. A row already started is not released: if the worker is
        // stopped part-way through it, Notify may have it, so it waits for its lease and the claim
        // after it asks Notify first.
        var started = 0;
        var unavailableInARow = 0;
        try
        {
            foreach (var recipient in claim.Recipients)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (clock.GetUtcNow() >= stopStartingAt) break;

                // The settings, pause and stop reads (the stop read is in ProcessOneAsync) run for every
                // email on purpose: a key change, a pause or a stop takes effect on the next email. The
                // cost is small at the configured send rate, but it grows with that rate.

                // The runtime state is worked out again for each row, from one fresh read of the
                // settings. Turning sending off, or removing the key, holds the rest of the batch,
                // and a key replaced during the pass is the one this row is sent with.
                var current = await notifyRuntime.RefreshAsync(cancellationToken);
                if (current.Outbox == OutboxBehaviour.Hold)
                {
                    logger.LogInformation(
                        "Sending was turned off, or the GOV.UK Notify key removed, during a notification outbox pass; the rest of the batch goes back unsent");
                    break;
                }

                // Read again for each row too: the other worker may have paused the outbox, after
                // Notify refused the key or was unavailable, while this batch was being sent.
                if (await outbox.IsPausedAsync(cancellationToken))
                {
                    logger.LogInformation(
                        "The notification outbox was paused during a pass; the rest of the batch goes back unsent");
                    break;
                }

                started++;

                var result = await ProcessOneAsync(
                    recipient, outbox, templates, tokens, mailer, composers, notifyLookup, emailLog,
                    logger, cancellationToken);

                if (result == RowResult.KeyRejected)
                {
                    logger.LogError(
                        "GOV.UK Notify refused the API key. The notification outbox is held and tries again " +
                        "later; no email is failed. Check the key on the GOV.UK Notify settings page.");
                    await outbox.PauseAsync(OutboxPauseReason.KeyRejected, CancellationToken.None);
                    break;
                }

                unavailableInARow = result switch
                {
                    RowResult.NotifyUnavailable => unavailableInARow + 1,
                    RowResult.Delivered => 0,
                    _ => unavailableInARow
                };

                if (unavailableInARow >= UnavailableInARowToPause)
                {
                    logger.LogWarning(
                        "GOV.UK Notify was unavailable {Count} times in a row. The notification outbox is paused " +
                        "and tries again later; no email is failed.",
                        unavailableInARow);
                    await outbox.PauseAsync(OutboxPauseReason.NotifyUnavailable, CancellationToken.None);
                    break;
                }
            }
        }
        finally
        {
            if (started < claim.Recipients.Count)
            {
                await ReleaseAsync(claim.Recipients.Skip(started).ToList(), outbox, logger);
            }
        }

        return claim;
    }

    // Not cancellable: it runs when the worker is told to stop. A failure is logged, not thrown, so
    // it cannot hide the error that stopped the pass. The rows are then taken back when their
    // lease expires, as before.
    private static async Task ReleaseAsync(
        IReadOnlyList<ClaimedRecipient> recipients, INotificationOutbox outbox, ILogger logger)
    {
        try
        {
            await outbox.ReleaseAsync(recipients, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Could not release {Count} notification rows; they are taken back when their lease expires. {ExceptionType}: {Error}",
                recipients.Count, ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }
    }

    private static async Task<RowResult> ProcessOneAsync(
        ClaimedRecipient recipient,
        INotificationOutbox outbox,
        IEmailTemplateService templates,
        ISubscriberTokenService tokens,
        INotificationMailer mailer,
        IReadOnlyDictionary<string, INotificationEmailComposer> composers,
        INotifyAcceptedLookup notifyLookup,
        IEmailLog emailLog,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // Notify may already have the email after an attempt that got no clear answer, or when a
        // worker stopped while it held the row. A reclaimed row, or one at the attempt ceiling, has
        // no stored reference, so it uses the one that every attempt of the send uses.
        var reference = recipient.UnconfirmedClientReference
            ?? (recipient.Reclaimed || recipient.AtCeiling ? recipient.SendId.ToString() : null);

        // A send can be stopped while this batch is being worked through. Checking each row
        // keeps what goes out after a stop down to the one email already handed to Notify for
        // the row this worker had already reached, rather than the rest of the batch. A row that
        // may have gone is not recorded as not sent until Notify is asked, below.
        var stopped = await outbox.IsSendCancelledAsync(recipient.SendId, cancellationToken);
        if (stopped && reference is null)
        {
            await outbox.MarkSkippedAsync(recipient, "SendCancelled", cancellationToken);
            return RowResult.Done;
        }

        try
        {
            // The last check: the row reached the attempt ceiling, or an earlier attempt may have
            // gone and the time budget ran out. Notify is asked, and the row is never sent again.
            var lastCheck = recipient.AtCeiling || (reference is not null && recipient.TimeBudgetSpent);

            if (reference is not null)
            {
                var lookup = await AlreadyAcceptedAsync(
                    recipient, reference, outbox, notifyLookup, tokens, emailLog, logger, cancellationToken);
                switch (lookup)
                {
                    case LookupResult.Found:
                        return RowResult.Delivered;
                    case LookupResult.Unavailable:
                        return RowResult.NotifyUnavailable;
                    case LookupResult.CannotRun:
                        return RowResult.Done;
                    case LookupResult.KeyRejected:
                        return RowResult.KeyRejected;
                }

                // Notify does not have it, and the send was stopped, so it is not sent now.
                if (stopped)
                {
                    await outbox.MarkSkippedAsync(recipient, "SendCancelled", cancellationToken);
                    return RowResult.Done;
                }

                // The time budget alone ran out, which includes time with sending switched off. Notify
                // still holds what it was sent in the last seven days, so its "not found" is true:
                // the row is sent as a fresh attempt. At the attempt ceiling, or once the first
                // failure is older than Notify keeps an email, the answer proves nothing, so the row
                // is failed and never sent again.
                if (lastCheck && !recipient.AtCeiling && !recipient.PastNotifyRetention)
                {
                    recipient = recipient with { FirstFailedAtUtc = null, TimeBudgetSpent = false };
                }
                else if (lastCheck)
                {
                    await outbox.MarkFailedAsync(recipient,
                        recipient.AtCeiling
                            ? "The worker stopped while sending this email too many times."
                            : "GOV.UK Notify gave no clear answer for too long. It does not have the email, so it was not sent.",
                        retryable: false, reference, cancellationToken);
                    return RowResult.Done;
                }
            }

            return await SendOneAsync(
                recipient, outbox, templates, tokens, mailer, composers, logger, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The worker is told to finish, which is not a failure. The row stays Sending, and
            // the claim takes it back when its lease expires.
            throw;
        }
        catch (Exception ex)
        {
            // A row that throws unexpectedly is backed off rather than left Sending forever,
            // so one poisonous recipient cannot stall the send it belongs to. It spends the
            // attempt, so a row that always throws reaches the ceiling.
            // The exception is not logged whole: its message can hold the address.
            logger.LogError(
                "Unexpected failure sending a notification; it will be retried. {ExceptionType}: {Error}",
                ex.GetType().Name, SendErrorText.Redact(ex.Message));
            // Anything that threw may have come after the email reached Notify, so the reference is
            // stored: a row whose write failed mid-way would otherwise be sent again unasked.
            await outbox.MarkFailedAsync(
                recipient, ex.Message, retryable: true,
                recipient.UnconfirmedClientReference ?? recipient.SendId.ToString(), cancellationToken);
            return RowResult.Done;
        }
    }

    private enum LookupResult
    {
        Found,
        NotFound,

        // Notify could not answer. Counts towards a pause.
        Unavailable,

        // The lookup could not run at all: there is no key to read Notify with. Not an outage.
        CannotRun,

        // Notify refused the API key. Holds the outbox.
        KeyRejected
    }

    // Asks Notify for the email that an earlier attempt may have sent. Anything but NotFound
    // settles the row without a send: Notify has the email, or Notify could not answer and the row
    // waits, with no attempt spent. Done before anything is minted or rendered, so a found email
    // leaves no new links behind, and the links in the email that Notify holds stay live.
    private static async Task<LookupResult> AlreadyAcceptedAsync(
        ClaimedRecipient recipient,
        string reference,
        INotificationOutbox outbox,
        INotifyAcceptedLookup lookup,
        ISubscriberTokenService tokens,
        IEmailLog emailLog,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        NotifyAcceptedMessage? accepted;
        try
        {
            accepted = await lookup.FindAcceptedAsync(reference, recipient.Email, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NotifyKeyRejectedException)
        {
            // Not an outage and not this row's fault. The row goes back unchanged, keeping the
            // reference it is asked with, and the drain holds the outbox.
            await ReleaseAsync([recipient with { UnconfirmedClientReference = reference }], outbox, logger);
            return LookupResult.KeyRejected;
        }
        catch (Exception ex)
        {
            // Sending now could email the person twice, so the row waits and asks again. The row
            // keeps the reference, so a reclaimed row also asks again on its next attempt.
            // The exception is not logged whole: its message can hold the address.
            logger.LogWarning(
                "Could not ask GOV.UK Notify whether recipient {RecipientId} already has the email; it will be asked again. {ExceptionType}: {Error}",
                recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
            await outbox.MarkUnavailableAsync(recipient,
                $"Could not check with GOV.UK Notify for an earlier attempt: {ex.Message}",
                reference, cancellationToken);
            return ex is NotifyStatusUnavailableException ? LookupResult.CannotRun : LookupResult.Unavailable;
        }

        if (accepted is null) return LookupResult.NotFound;

        // The status stays for the delivery status reconciler, which also suppresses a bad address.
        // The email Notify holds can carry a new preferences link, so the earlier links end as they
        // do when the answer arrives. A lost claim means another worker holds the row.
        if (await RecordSentAsync(
                recipient, outbox, new NotifySendOutcome { Succeeded = true, MessageId = accepted.Id }, logger))
        {
            await RevokeEarlierPreferencesLinksAsync(recipient, tokens, accepted.Body, logger);
        }

        try
        {
            if (!await emailLog.MarkFoundSentAsync(reference, recipient.Email, accepted.Id, CancellationToken.None))
            {
                logger.LogWarning(
                    "Recipient {RecipientId} was found at GOV.UK Notify, but the email log has no failed row to update",
                    recipient.RecipientId);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Could not record in the email log that recipient {RecipientId} was found at GOV.UK Notify. {ExceptionType}: {Error}",
                recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }

        logger.LogInformation(
            "GOV.UK Notify already had the email for recipient {RecipientId} (message {NotifyMessageId}); it was not sent again",
            recipient.RecipientId, accepted.Id);
        return LookupResult.Found;
    }

    // The links minted for one attempt. A link lives for Notifications:LinkLifetimeMonths, and a
    // retry mints new ones, so links that no email carries would stay usable for that long. They
    // are revoked when the email certainly did not go out: a skip before Notify is called, or a 4xx
    // rejection. After a 5xx, a timeout or a network error Notify may have sent it, so a dead link
    // in a delivered email is the worse outcome and the links stay live.
    private sealed class MintedLinks
    {
        public List<string> Tokens { get; } = [];
        public bool MayHaveGone { get; set; }
    }

    private static async Task<RowResult> SendOneAsync(
        ClaimedRecipient recipient,
        INotificationOutbox outbox,
        IEmailTemplateService templates,
        ISubscriberTokenService tokens,
        INotificationMailer mailer,
        IReadOnlyDictionary<string, INotificationEmailComposer> composers,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var minted = new MintedLinks();
        try
        {
            return await SendOneCoreAsync(
                recipient, outbox, templates, tokens, mailer, composers, logger, minted, cancellationToken);
        }
        finally
        {
            if (!minted.MayHaveGone)
            {
                foreach (var token in minted.Tokens)
                {
                    try
                    {
                        await tokens.RevokeAsync(token, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(
                            "Could not revoke an unused unsubscribe token for recipient {RecipientId}. {ExceptionType}: {Error}",
                            recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
                    }
                }
            }
        }
    }

    private static async Task<RowResult> SendOneCoreAsync(
        ClaimedRecipient recipient,
        INotificationOutbox outbox,
        IEmailTemplateService templates,
        ISubscriberTokenService tokens,
        INotificationMailer mailer,
        IReadOnlyDictionary<string, INotificationEmailComposer> composers,
        ILogger logger,
        MintedLinks minted,
        CancellationToken cancellationToken)
    {
        // A bounce, an unsubscribe or an erasure can land after the rows were written, and after
        // the batch was claimed: a batch can take minutes. So the row is read again here, before
        // anything is rendered, a token minted, or Notify called. The composer then sees whether
        // the person still follows.
        var rechecked = await outbox.RecheckAsync(recipient, cancellationToken);
        if (rechecked is null)
        {
            logger.LogWarning(
                "Notification recipient {RecipientId} is no longer held by this worker, or its subscriber was erased; " +
                "this worker did not send it", recipient.RecipientId);
            return RowResult.Done;
        }
        recipient = rechecked;

        if (recipient.Suppressed)
        {
            await outbox.MarkSkippedAsync(recipient, "Suppressed", cancellationToken);
            return RowResult.Done;
        }

        // A summary was gathered for the address its subscriber had then. After a move to another
        // address, the old mailbox may not be theirs, so the summary goes nowhere. Its changes stay
        // with the skipped row and are not gathered again. This check comes after any lookup at
        // Notify, so a summary that already went is recorded as Sent.
        if (recipient.AddressChanged)
        {
            await outbox.MarkSkippedAsync(recipient, NotificationRecipientStates.AddressChanged, cancellationToken);
            return RowResult.Done;
        }

        // A kind with no composer cannot be built by any worker, so retrying would fail the same
        // way. The row is parked instead of left to crash-loop the drain.
        if (!composers.TryGetValue(recipient.Kind, out var composer))
        {
            await outbox.MarkFailedAsync(recipient, "Unknown send kind", retryable: false,
                cancellationToken: cancellationToken);
            return RowResult.Done;
        }

        // The links are minted through the context, which records them. The finally block in
        // SendOneAsync revokes them when the email does not go out.
        var context = new EmailComposeContext(tokens, ct => outbox.RenewClaimAsync(recipient, ct));
        ComposedEmail composed;
        try
        {
            composed = await composer.ComposeAsync(recipient, context, cancellationToken);
        }
        finally
        {
            minted.Tokens.AddRange(context.MintedTokens);
        }

        if (composed.IsTakenBack)
        {
            logger.LogWarning(
                "Notification recipient {RecipientId} was taken back by another worker before it was sent; " +
                "this worker did not send it", recipient.RecipientId);
            return RowResult.Done;
        }

        if (composed.SkipReason is not null)
        {
            await outbox.MarkSkippedAsync(recipient, composed.SkipReason, cancellationToken);
            return RowResult.Done;
        }

        if (composed.Refusal is not null)
        {
            await outbox.MarkFailedAsync(recipient, composed.Refusal, retryable: false,
                cancellationToken: cancellationToken);
            return RowResult.Done;
        }

        var unsubscribeUrl = composed.UnsubscribeUrl;

        // Rendered from the version recorded on the send, not the currently published one, so a
        // reword part-way through a fan-out cannot give half the audience different words.
        var rendered = await templates.RenderVersionByIdAsync(
            composed.TemplateVersionId!.Value, composed.Values!, cancellationToken);

        if (rendered is null)
        {
            await outbox.MarkSkippedAsync(recipient, "TemplateMissing", cancellationToken);
            return RowResult.Done;
        }

        if (!rendered.IsSendable)
        {
            // A misconfigured LinkBaseUrl, not a transient failure — retrying would fail identically.
            await outbox.MarkFailedAsync(recipient,
                $"Link rejected: {string.Join(", ", rendered.RejectedLinks)} does not point at this service",
                retryable: false, cancellationToken: cancellationToken);
            return RowResult.Done;
        }

        minted.MayHaveGone = true;

        // The send id, on every email and every attempt of the send. Reconciling delivery statuses
        // then costs one Notify call per 250 recipients rather than one per recipient. A send has
        // one row per address, so the send id and the address find this row's email at Notify.
        var clientReference = recipient.SendId.ToString();

        // The email log names whoever started the send, not the worker that drains it.
        NotifySendOutcome outcome;
        using (EmailLogSentByScope.Begin(recipient.SentBy))
        {
            try
            {
                outcome = await mailer.SendRenderedAsync(
                    recipient.Email,
                    rendered.Subject,
                    rendered.Body,
                    unsubscribeUrl: unsubscribeUrl,
                    clientReference: clientReference,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // The mailer reports failures rather than throwing them. Anything it does throw
                // came after Notify may have been called, so it is treated as unclear.
                logger.LogError(
                    "Unexpected failure sending notification recipient {RecipientId}. {ExceptionType}: {Error}",
                    recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
                outcome = new NotifySendOutcome { Succeeded = false, Error = ex.Message, Retryable = true };
            }
        }

        // A 4xx means Notify refused the email, so nothing reached an inbox.
        if (outcome is { Succeeded: false, NotSent: true }) minted.MayHaveGone = false;

        if (outcome.Succeeded)
        {
            // A lost claim means another worker holds the row, so this worker ends no link.
            if (await RecordSentAsync(recipient, outbox, outcome, logger))
            {
                await RevokeEarlierPreferencesLinksAsync(recipient, tokens, minted, rendered.Body, logger);
            }

            return RowResult.Delivered;
        }

        // The key is refused, so no email can go out. The row is given back unchanged, and the
        // drain holds the outbox.
        if (outcome.KeyRejected)
        {
            await ReleaseAsync([recipient], outbox, logger);
            return RowResult.KeyRejected;
        }

        if (outcome.Retryable)
        {
            // A 5xx, a 429, a timeout or a network error: Notify is unavailable. No attempt is
            // spent. After anything but a 4xx Notify may have the email, so the reference is
            // stored and the next attempt asks Notify first.
            await outbox.MarkUnavailableAsync(
                recipient, outcome.Error ?? "Unknown error", minted.MayHaveGone ? clientReference : null,
                cancellationToken);
            return RowResult.NotifyUnavailable;
        }

        // A 4xx other than 429: this email fails the same way every time, so the row is parked.
        await outbox.MarkFailedAsync(
            recipient, outcome.Error ?? "Unknown error", retryable: false, cancellationToken: cancellationToken);
        return RowResult.Done;
    }

    // Notify has accepted the email. When it carries a new preferences link, the earlier links end
    // now. A template need not use {{ManageUrl}}, and no footer adds it, so a link that the body
    // does not carry ends nothing: the person keeps the link they already have.
    // The email has gone, so a failure here is logged and changes nothing else.
    private static Task RevokeEarlierPreferencesLinksAsync(
        ClaimedRecipient recipient, ISubscriberTokenService tokens, MintedLinks minted, string body, ILogger logger) =>
        RevokeEarlierPreferencesLinksAsync(
            recipient, tokens,
            minted.Tokens.Where(token =>
                body.Contains(EmailLinkRedaction.PreferencesPath(token), StringComparison.Ordinal)).ToList(),
            logger);

    // The email Notify already holds: its links were minted by an earlier attempt, so they are read
    // from the text Notify gives back. The text is never logged.
    private static Task RevokeEarlierPreferencesLinksAsync(
        ClaimedRecipient recipient, ISubscriberTokenService tokens, string? notifyBody, ILogger logger) =>
        RevokeEarlierPreferencesLinksAsync(
            recipient, tokens, EmailLinkRedaction.PreferencesTokensIn(notifyBody), logger);

    private static async Task RevokeEarlierPreferencesLinksAsync(
        ClaimedRecipient recipient, ISubscriberTokenService tokens, IReadOnlyCollection<string> sent, ILogger logger)
    {
        if (sent.Count == 0) return;

        try
        {
            await tokens.RevokeEarlierPreferencesLinksAsync(sent, recipient.SendId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The exception is not logged whole: its message can hold the address.
            logger.LogWarning(
                "Could not end the earlier preferences links for recipient {RecipientId}. {ExceptionType}: {Error}",
                recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }
    }

    // Notify has accepted the email, so the row must never go back to Pending: the next attempt
    // would email the person again. A failure to record it is tried once more, and then the row is
    // left Sending. When the lease expires, the claim takes it back and Notify is asked for the
    // email before any new send. Not cancellable, because the email has already gone.
    private static async Task<bool> RecordSentAsync(
        ClaimedRecipient recipient, INotificationOutbox outbox, NotifySendOutcome outcome, ILogger logger)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var recorded = await outbox.MarkSentAsync(
                    recipient, outcome.MessageId ?? string.Empty, outcome.Mocked, CancellationToken.None);

                if (!recorded)
                {
                    logger.LogWarning(
                        "Notification recipient {RecipientId} was sent, but its claim had expired, so another " +
                        "worker holds the row", recipient.RecipientId);
                }

                return recorded;
            }
            catch (Exception ex) when (attempt == 1)
            {
                logger.LogWarning(
                    "Could not record notification recipient {RecipientId} as sent; trying once more. {ExceptionType}: {Error}",
                    recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "Notification recipient {RecipientId} was sent but could not be recorded. It stays Sending " +
                    "until its lease expires, and then GOV.UK Notify is asked for the email. {ExceptionType}: {Error}",
                    recipient.RecipientId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
            }
        }

        // The email went and this worker still holds the row, so its earlier links end.
        return true;
    }
}
