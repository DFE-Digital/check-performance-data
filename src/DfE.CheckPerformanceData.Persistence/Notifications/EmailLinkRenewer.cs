using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Makes fresh links for a resend from the email log, by the rules of the first send. The log
/// masks each token, so the row does not say whose links to make. The renewer finds that from the
/// email's kind:
/// <list type="bullet">
/// <item>A page-change email names its send, and the send names the page. The follow of that page
/// names the subscriber.</item>
/// <item>A confirmation names no list or page, but its log row keeps the row id of the confirm token
/// that the first send carried. That token names the subscriber and the list or page.</item>
/// <item>A welcome email names no page. The follow that caused it started just before the email
/// was logged, and that follow names the subscriber and the page.</item>
/// </list>
/// When more than one follow can match a welcome or page-change email, the resend is refused: the
/// renewer does not guess. A confirmation whose token row is gone is refused too.
/// A confirmation gets a new confirm token for the same sign-up, as a repeated sign-up request
/// does. A masked unsubscribe link gets a new page token, and a masked preferences link gets a new
/// preferences token, as the outbox mints them. A masked link is filled only when it starts with the
/// current link base address (or at the root when none is set), otherwise the resend is refused.
/// A row with no masked link goes as it is.
/// </summary>
public sealed partial class EmailLinkRenewer(
    IPortalDbContext dbContext, ISubscriberTokenService tokens, IOptions<NotificationAbuseSettings> abuse,
    IOpenSignupSourceCheck sourceCheck, IOptions<NotifySettings> notify, TimeProvider? clock = null)
    : IEmailLinkRenewer
{
    // How long before its log row the first send can have started its follow. A send does that,
    // calls GOV.UK Notify, then writes the row. The allowance covers a slow call with a wide
    // margin. Anything older belongs to an earlier request.
    private static readonly TimeSpan MintToLogAllowance = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private const int MaxResendChain = 20;

    private const string SettingsPath = "/notifications";

    private const string ConfirmScope = nameof(SubscriberTokenScope.ConfirmAddress);

    private const string AlreadyConfirmedRefusal = "This address has already confirmed. There is nothing to resend.";

    private const string SignupGoneRefusal = "The sign-up no longer exists. The person can sign up again.";

    private const string PageNotOpenRefusal =
        "The page no longer takes sign-up without sign-in. The person can sign up again.";

    private const string ListNotOpenRefusal =
        "No published page takes sign-up to this list without sign-in now. The person can sign up again.";

    private const string OtherRefusal =
        "This email holds a personal link, and the email log does not keep live links. " +
        "Fresh links can be made only for a page change, confirmation or welcome email.";

    private const string TwoFollowsRefusal =
        "This address started to follow more than one page at about the same time, so the email log cannot " +
        "tell which page this email is about.";

    private const string NotFollowingRefusal = "This person no longer follows the page this email is about.";

    private const string SharedAddressRefusal =
        "More than one subscriber has this address, so the email log cannot tell whose links to make.";

    public async Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default) =>
        (await PlanAsync(entry, ct)).Refusal;

    public async Task<EmailLogEntryView?> RenewAsync(EmailLogEntryView entry, CancellationToken ct = default)
    {
        var plan = await PlanAsync(entry, ct);
        if (plan.Refusal is not null) return null;

        var texts = TextsOf(entry).ToList();

        // A masked link is filled only when it points at this service now. Checked before any token
        // is made, so a refusal leaves no live token behind.
        if (!texts.All(t => EmailLinkRedaction.MaskedLinksAreUnder(t, notify.Value.LinkBaseUrl))) return null;
        var replacements = new List<(string Prefix, string Token)>();
        var settingsLink = false;

        if (plan.Signup is { } signup && texts.Any(t => Holds(t, EmailLinkRedaction.ConfirmPrefix)))
        {
            if (await MintConfirmAsync(signup, ct) is not { } confirm) return null;
            replacements.Add((EmailLinkRedaction.ConfirmPrefix, confirm));
        }

        if (plan.Follower is { } follower)
        {
            if (texts.Any(t => Holds(t, EmailLinkRedaction.UnsubscribePrefix)))
            {
                replacements.Add((EmailLinkRedaction.UnsubscribePrefix, await tokens.MintAsync(
                    follower.SubscriberId, SubscriberTokenScope.UnsubscribePage,
                    pageNodeId: follower.PageNodeId, cancellationToken: ct)));
            }

            if (texts.Any(t => Holds(t, EmailLinkRedaction.PreferencesPrefix)))
            {
                // A signed-in subscriber manages emails on the settings page, and the preferences
                // token service rejects such a token. The email goes to the settings page instead.
                var signedIn = await dbContext.Subscribers.AsNoTracking()
                    .AnyAsync(s => s.Id == follower.SubscriberId && s.UserSub != null, ct);
                if (signedIn)
                {
                    settingsLink = true;
                }
                else
                {
                    replacements.Add((EmailLinkRedaction.PreferencesPrefix, await tokens.MintAsync(
                        follower.SubscriberId, SubscriberTokenScope.ManagePreferences, cancellationToken: ct)));
                }
            }
        }

        if (replacements.Count == 0 && !settingsLink) return entry;

        string? Fill(string? text)
        {
            if (text is null) return null;
            if (settingsLink)
            {
                text = text.Replace(
                    EmailLinkRedaction.PreferencesPrefix + EmailLinkRedaction.Marker, SettingsPath,
                    StringComparison.OrdinalIgnoreCase);
            }

            return replacements.Aggregate(text, (filled, r) => EmailLinkRedaction.Fill(filled, r.Prefix, r.Token));
        }

        return entry with
        {
            Subject = Fill(entry.Subject)!,
            Personalisation = entry.Personalisation.ToDictionary(kv => kv.Key, kv => Fill(kv.Value)),
            UnsubscribeUrl = Fill(entry.UnsubscribeUrl)
        };
    }

    private sealed record Follower(Guid SubscriberId, Guid PageNodeId);

    // The sign-up a confirmation email was sent for: the target of the confirm token that the first
    // send minted.
    // Address is the one the email went to, which the new link records.
    private sealed record Signup(
        Guid SourceTokenId, Guid SubscriberId, Guid? MailingListId, Guid? PageNodeId, Guid? SourcePageNodeId, string Address);

    private sealed record Plan(string? Refusal, Follower? Follower = null, Signup? Signup = null);

    private static readonly Plan Unchanged = new(null);

    private async Task<Plan> PlanAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        if (!TextsOf(entry).Any(EmailLinkRedaction.HoldsMaskedLink)) return Unchanged;

        var address = EmailAddressNormaliser.Normalise(entry.Recipient);
        return entry.ClientReference switch
        {
            EmailLogTemplateKeys.ListSignupConfirmationReference =>
                await PlanConfirmationAsync(entry, address, forList: true, ct),
            EmailLogTemplateKeys.PageFollowConfirmationReference =>
                await PlanConfirmationAsync(entry, address, forList: false, ct),
            EmailLogTemplateKeys.PageFollowWelcomeReference => await PlanWelcomeAsync(entry, address, ct),
            _ => await PlanPageChangeAsync(entry, address, ct)
        };
    }

    // A fresh confirm link only while the sign-up waits for its click, as the sign-up form decides.
    // The log row names the confirm token that the first send carried, so the sign-up is that
    // token's own. A row with no token, or whose token is gone, is refused: the renewer does not
    // look for a sign-up by address and time.
    private async Task<Plan> PlanConfirmationAsync(
        EmailLogEntryView entry, string address, bool forList, CancellationToken ct)
    {
        if (entry.ConfirmTokenId is not { } tokenId) return new Plan(SignupGoneRefusal);

        var source = await dbContext.SubscriberTokens.AsNoTracking()
            .Where(t => t.Id == tokenId && t.Scope == ConfirmScope
                && (forList ? t.MailingListId != null : t.PageNodeId != null))
            .Select(t => new
            {
                t.SubscriberId, t.MailingListId, t.PageNodeId, t.UsedAtUtc, t.RevokedAtUtc, t.PendingSourcePageNodeId,
                SubscriberAddress = t.Subscriber.EmailNormalised
            })
            .SingleOrDefaultAsync(ct);
        if (source is null) return new Plan(SignupGoneRefusal);

        // The sign-up must still belong to the address the email went to. A person who moved to
        // another address is not reached through the old mailbox.
        if (source.SubscriberAddress != address) return new Plan(SignupGoneRefusal);
        if (source.RevokedAtUtc is not null) return new Plan(SignupGoneRefusal);
        if (source.UsedAtUtc is not null) return new Plan(AlreadyConfirmedRefusal);

        // A closed list takes no new members, and a deleted page is hidden by its query filter.
        var targetExists = source.MailingListId is { } listId
            ? await dbContext.MailingLists.AnyAsync(l => l.Id == listId && l.IsActive, ct)
            : await dbContext.PageNodes.AnyAsync(p => p.Id == source.PageNodeId, ct);
        if (!targetExists) return new Plan(SignupGoneRefusal);

        // A page follow also needs the page to be open for sign-up without sign-in, as the confirm
        // page checks. A fresh link to a page that has turned sign-in on would only be refused.
        if (source.PageNodeId is { } followedPageId
            && await sourceCheck.GetOpenPageFollowAsync(followedPageId, ct) is null)
        {
            return new Plan(PageNotOpenRefusal);
        }

        // A list sign-up likewise needs the page it came from to open the list without sign-in.
        if (source.MailingListId is { } joinedListId)
        {
            var listKey = await dbContext.MailingLists.AsNoTracking()
                .Where(l => l.Id == joinedListId).Select(l => l.Key).SingleOrDefaultAsync(ct);
            if (listKey is null) return new Plan(SignupGoneRefusal);
            if (!await sourceCheck.AllowsOpenListSignupAsync(source.PendingSourcePageNodeId, listKey, ct))
                return new Plan(ListNotOpenRefusal);
        }

        // Another link can have confirmed the same sign-up. A sign-up request sends nothing then.
        var confirmed = await dbContext.Subscribers.AsNoTracking()
            .Where(s => s.Id == source.SubscriberId && s.ConfirmedAtUtc != null)
            .AnyAsync(s => source.MailingListId != null
                ? s.ListSubscriptions.Any(m => m.MailingListId == source.MailingListId)
                : s.PageSubscriptions.Any(m => m.PageNodeId == source.PageNodeId), ct);
        if (confirmed) return new Plan(AlreadyConfirmedRefusal);

        return new Plan(null, Signup: new Signup(
            tokenId,
            source.SubscriberId, source.MailingListId, source.PageNodeId, source.PendingSourcePageNodeId, address));
    }

    // A welcome email is sent when a follow starts, so that follow names the subscriber and the page.
    // A page-change email to an older follow starts no follow, so it cannot match.
    private async Task<Plan> PlanWelcomeAsync(EmailLogEntryView entry, string address, CancellationToken ct)
    {
        // A resend row is logged long after the follow started, so the window is anchored on the
        // first send.
        var loggedAt = await FirstSendTimeAsync(entry, ct);
        var earliest = loggedAt - MintToLogAllowance;
        var follows = dbContext.PageSubscriptions.AsNoTracking()
            .Where(StillSubscribed.PageFollowOn(address))
            .Where(s => s.CreatedAtUtc <= loggedAt && s.CreatedAtUtc >= earliest);

        // A row that was not sent through a published template keeps the page title and the page
        // address. The address survives a new title, and the title survives a new address.
        var pageTitle = entry.Personalisation.GetValueOrDefault("PageTitle");
        var pagePath = PagePathOf(entry.Personalisation.GetValueOrDefault("PageUrl"));
        if (pageTitle is not null || pagePath is not null)
        {
            follows = follows.Where(s => dbContext.PageNodes.Any(p => p.Id == s.PageNodeId
                && ((pageTitle != null && p.Title == pageTitle) || (pagePath != null && p.Path == pagePath))));
        }

        var started = await follows
            .Select(s => new { s.SubscriberId, s.PageNodeId })
            .Distinct()
            .Take(2)
            .ToListAsync(ct);

        return started.Count switch
        {
            0 => new Plan(NotFollowingRefusal),
            1 => new Plan(null, Follower: new Follower(started[0].SubscriberId, started[0].PageNodeId)),
            _ => new Plan(TwoFollowsRefusal)
        };
    }

    // The time of the first send of this email: a resend row names the row it resent, and that row
    // can be a resend too. A deleted original ends the chain, and the row's own time stands.
    private async Task<DateTime> FirstSendTimeAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        var at = entry.CreatedAtUtc;
        var next = entry.ResendOfId;
        for (var hops = 0; next is { } id && hops < MaxResendChain; hops++)
        {
            var original = await dbContext.EmailLogEntries.AsNoTracking()
                .Where(e => e.Id == id)
                .Select(e => new { e.CreatedAtUtc, e.ResendOfId })
                .FirstOrDefaultAsync(ct);
            if (original is null) break;
            at = original.CreatedAtUtc;
            next = original.ResendOfId;
        }

        return at;
    }

    private static string? PagePathOf(string? pageUrl) =>
        Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) && uri.AbsolutePath.Trim('/') is { Length: > 0 } path
            ? path
            : null;

    private async Task<Plan> PlanPageChangeAsync(EmailLogEntryView entry, string address, CancellationToken ct)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return new Plan(OtherRefusal);

        var pageId = await dbContext.NotificationSends.AsNoTracking()
            .Where(s => s.Id == sendId)
            .Select(s => s.PageNodeId)
            .FirstOrDefaultAsync(ct);
        if (pageId is not { } page) return new Plan(OtherRefusal);

        var subscribers = await dbContext.PageSubscriptions.AsNoTracking()
            .Where(s => s.PageNodeId == page)
            .Where(StillSubscribed.PageFollowOn(address))
            .Select(s => s.SubscriberId)
            .Distinct()
            .Take(2)
            .ToListAsync(ct);

        return subscribers.Count switch
        {
            0 => new Plan(NotFollowingRefusal),
            1 => new Plan(null, Follower: new Follower(subscribers[0], page)),
            _ => new Plan(SharedAddressRefusal)
        };
    }

    // As a repeated sign-up request: the new token takes over the names typed with the request, and
    // the earlier tokens for this sign-up keep none. They stay live. The names can be on a token that
    // an earlier resend minted, so every confirm token for the sign-up is read. One transaction, so
    // a failure between the two saves cannot leave the names on no token.
    // Returns null when the source token was revoked or used after the plan read it.
    private Task<string?> MintConfirmAsync(Signup signup, CancellationToken ct) =>
        dbContext.ExecuteInTransactionAsync<string?>(async () =>
        {
            dbContext.ChangeTracker.Clear();

            // The plan read the source token before this transaction. An unsubscribe can revoke it
            // in between, so it is locked and read again here: a revoked or used sign-up gets no
            // fresh link.
            var stillOpen = await dbContext.Database
                .SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM subscriber_tokens
                    WHERE id = {signup.SourceTokenId} AND revoked_at_utc IS NULL AND used_at_utc IS NULL
                    FOR UPDATE
                    """)
                .ToListAsync(ct);
            if (stillOpen.Count == 0) return null;

            var earlier = await dbContext.SubscriberTokens
                .Where(t => t.SubscriberId == signup.SubscriberId && t.Scope == ConfirmScope
                    && t.MailingListId == signup.MailingListId && t.PageNodeId == signup.PageNodeId
                    && (t.PendingFirstName != null || t.PendingLastName != null))
                .OrderByDescending(t => t.CreatedAtUtc)
                .ToListAsync(ct);

            var newest = earlier.FirstOrDefault();
            var names = newest is null
                ? SubscriberNames.None
                : new SubscriberNames(newest.PendingFirstName, newest.PendingLastName);
            foreach (var token in earlier)
            {
                token.PendingFirstName = null;
                token.PendingLastName = null;
            }

            return await ConfirmAddressToken.MintAsync(
                dbContext, tokens, _clock.GetUtcNow().UtcDateTime, abuse.Value.ConfirmationLifetime,
                signup.SubscriberId, signup.MailingListId, signup.PageNodeId, names, ct,
                signup.SourcePageNodeId, signup.Address);
        }, ct);

    // Only the links that the renewal added: a link the stored row already held is not this
    // attempt's to end. The stored row holds masked links only, so in practice every token counts.
    public async Task RevokeUnsentAsync(EmailLogEntryView entry, EmailLogEntryView renewed, CancellationToken ct = default)
    {
        var held = TextsOf(entry).SelectMany(EmailLinkRedaction.TokenLinksIn).Select(l => l.Token).ToHashSet();
        var fresh = TextsOf(renewed).SelectMany(EmailLinkRedaction.TokenLinksIn)
            .Where(l => !held.Contains(l.Token)).Distinct().ToList();
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var (prefix, token) in fresh)
        {
            if (string.Equals(prefix, EmailLinkRedaction.ConfirmPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await ConfirmAddressToken.RevokeUnsentAsync(dbContext, SubscriberTokenService.HashForLookup(token)!, now, ct);
            }
            else
            {
                await tokens.RevokeAsync(token, ct);
            }
        }
    }

    // Stamps the confirm token in a resent confirmation as the sender of a first confirmation
    // does (SignupConfirmationGate): emailed when it went, failed when it did not. A repeat sign-up
    // request then keeps a link that went, and sends a fresh one for a link that did not.
    public async Task RecordResendOutcomeAsync(
        EmailLogEntryView renewed, EmailLogOutcome outcome, CancellationToken ct = default)
    {
        // A resend that went carries a new preferences link, so the earlier links end as they do
        // after a first send. One that did not go ends none.
        if (outcome == EmailLogOutcome.Sent)
        {
            var preferences = TextsOf(renewed).SelectMany(EmailLinkRedaction.PreferencesTokensIn).Distinct().ToList();
            await tokens.RevokePreferencesLinksBeforeAsync(preferences, ct);
        }

        var hashes = TextsOf(renewed)
            .Where(t => t is not null)
            .SelectMany(t => ConfirmToken().Matches(t!).Select(m => m.Groups["token"].Value))
            .Select(SubscriberTokenService.HashForLookup)
            .OfType<string>()
            .Distinct()
            .ToList();
        if (hashes.Count == 0) return;

        var now = _clock.GetUtcNow().UtcDateTime;
        var query = dbContext.SubscriberTokens.Where(t => hashes.Contains(t.TokenHash) && t.Scope == ConfirmScope);
        if (outcome == EmailLogOutcome.Sent)
        {
            await query.ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailedAtUtc, now), ct);
        }
        else
        {
            await query.ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailFailedAtUtc, now), ct);
        }
    }

    [GeneratedRegex("/notifications/confirm/(?<token>[A-Za-z0-9_-]{32,})", RegexOptions.CultureInvariant)]
    private static partial Regex ConfirmToken();

    private static IEnumerable<string?> TextsOf(EmailLogEntryView entry) =>
        entry.Personalisation.Values.Append(entry.Subject).Append(entry.UnsubscribeUrl);

    private static bool Holds(string? text, string prefix) =>
        text is not null && text.Contains(prefix + EmailLinkRedaction.Marker, StringComparison.OrdinalIgnoreCase);
}
