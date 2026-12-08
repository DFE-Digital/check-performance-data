using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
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
/// <item>A confirmation or a welcome email names no list or page. The first send minted a token
/// just before the email was logged, and that token names the subscriber and the list or page.</item>
/// </list>
/// A confirmation gets a new confirm token for the same sign-up, as a repeated sign-up request
/// does. A masked unsubscribe link gets a new page token, and a masked preferences link gets a new
/// preferences token, as the outbox mints them. A row with no masked link goes as it is.
/// </summary>
public sealed class EmailLinkRenewer(
    IPortalDbContext dbContext, ISubscriberTokenService tokens, IOptions<NotificationAbuseSettings> abuse)
    : IEmailLinkRenewer
{
    // How long before its log row the first send can have minted its token. A send mints the token,
    // calls GOV.UK Notify, then writes the row. The allowance covers a slow call with a wide margin.
    // An older token belongs to an earlier request.
    private static readonly TimeSpan MintToLogAllowance = TimeSpan.FromHours(1);

    private const string ConfirmScope = nameof(SubscriberTokenScope.ConfirmAddress);
    private const string UnsubscribePageScope = nameof(SubscriberTokenScope.UnsubscribePage);

    private const string AlreadyConfirmedRefusal = "This address has already confirmed. There is nothing to resend.";

    private const string SignupGoneRefusal = "The sign-up no longer exists. The person can sign up again.";

    private const string OtherRefusal =
        "This email holds a personal link, and the email log does not keep live links. " +
        "Fresh links can be made only for a page change, confirmation or welcome email.";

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
        var replacements = new List<(string Prefix, string Token)>();

        if (plan.Signup is { } signup && texts.Any(t => Holds(t, EmailLinkRedaction.ConfirmPrefix)))
        {
            replacements.Add((EmailLinkRedaction.ConfirmPrefix, await MintConfirmAsync(signup, ct)));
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
                replacements.Add((EmailLinkRedaction.PreferencesPrefix, await tokens.MintAsync(
                    follower.SubscriberId, SubscriberTokenScope.ManagePreferences, cancellationToken: ct)));
            }
        }

        if (replacements.Count == 0) return entry;

        string? Fill(string? text) =>
            text is null
                ? null
                : replacements.Aggregate(text, (filled, r) => EmailLinkRedaction.Fill(filled, r.Prefix, r.Token));

        return entry with
        {
            Subject = Fill(entry.Subject)!,
            Personalisation = entry.Personalisation.ToDictionary(kv => kv.Key, kv => Fill(kv.Value)),
            UnsubscribeUrl = Fill(entry.UnsubscribeUrl)
        };
    }

    private sealed record Follower(Guid SubscriberId, Guid PageNodeId);

    // The sign-up a confirmation email was sent for: the confirm token that the first send minted.
    private sealed record Signup(Guid SourceTokenId, Guid SubscriberId, Guid? MailingListId, Guid? PageNodeId);

    private sealed record Plan(string? Refusal, Follower? Follower = null, Signup? Signup = null);

    private static readonly Plan Unchanged = new(null);

    private async Task<Plan> PlanAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        if (!TextsOf(entry).Any(EmailLinkRedaction.HoldsMaskedLink)) return Unchanged;

        var address = entry.Recipient.Trim().ToLowerInvariant();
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
    private async Task<Plan> PlanConfirmationAsync(
        EmailLogEntryView entry, string address, bool forList, CancellationToken ct)
    {
        var source = await SourceTokens(entry, address, ConfirmScope)
            .Where(t => forList ? t.MailingListId != null : t.PageNodeId != null)
            .Select(t => new { t.Id, t.SubscriberId, t.MailingListId, t.PageNodeId, t.UsedAtUtc, t.RevokedAtUtc })
            .FirstOrDefaultAsync(ct);
        if (source is null || source.RevokedAtUtc is not null) return new Plan(SignupGoneRefusal);
        if (source.UsedAtUtc is not null) return new Plan(AlreadyConfirmedRefusal);

        // A closed list takes no new members, and a deleted page is hidden by its query filter.
        var targetExists = source.MailingListId is { } listId
            ? await dbContext.MailingLists.AnyAsync(l => l.Id == listId && l.IsActive, ct)
            : await dbContext.PageNodes.AnyAsync(p => p.Id == source.PageNodeId, ct);
        if (!targetExists) return new Plan(SignupGoneRefusal);

        // Another link can have confirmed the same sign-up. A sign-up request sends nothing then.
        var confirmed = await dbContext.Subscribers.AsNoTracking()
            .Where(s => s.Id == source.SubscriberId && s.ConfirmedAtUtc != null)
            .AnyAsync(s => source.MailingListId != null
                ? s.ListSubscriptions.Any(m => m.MailingListId == source.MailingListId)
                : s.PageSubscriptions.Any(m => m.PageNodeId == source.PageNodeId), ct);
        if (confirmed) return new Plan(AlreadyConfirmedRefusal);

        return new Plan(null, Signup: new Signup(source.Id, source.SubscriberId, source.MailingListId, source.PageNodeId));
    }

    // A welcome email carries the page token that its send minted, so that token names the page.
    private async Task<Plan> PlanWelcomeAsync(EmailLogEntryView entry, string address, CancellationToken ct)
    {
        var source = await SourceTokens(entry, address, UnsubscribePageScope)
            .Where(t => t.PageNodeId != null)
            .Select(t => new { t.SubscriberId, t.PageNodeId })
            .FirstOrDefaultAsync(ct);
        if (source is null) return new Plan(NotFollowingRefusal);

        var follows = await dbContext.PageSubscriptions.AsNoTracking()
            .AnyAsync(s => s.SubscriberId == source.SubscriberId && s.PageNodeId == source.PageNodeId, ct);
        return follows
            ? new Plan(null, Follower: new Follower(source.SubscriberId, source.PageNodeId!.Value))
            : new Plan(NotFollowingRefusal);
    }

    private async Task<Plan> PlanPageChangeAsync(EmailLogEntryView entry, string address, CancellationToken ct)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return new Plan(OtherRefusal);

        var pageId = await dbContext.NotificationSends.AsNoTracking()
            .Where(s => s.Id == sendId)
            .Select(s => s.PageNodeId)
            .FirstOrDefaultAsync(ct);
        if (pageId is not { } page) return new Plan(OtherRefusal);

        var subscribers = await dbContext.PageSubscriptions.AsNoTracking()
            .Where(s => s.PageNodeId == page && s.Subscriber.EmailNormalised == address)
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

    // The tokens of this address and scope that the first send can have minted, newest first.
    private IQueryable<SubscriberToken> SourceTokens(EmailLogEntryView entry, string address, string scope)
    {
        var loggedAt = entry.CreatedAtUtc;
        var earliest = loggedAt - MintToLogAllowance;
        return dbContext.SubscriberTokens.AsNoTracking()
            .Where(t => t.Scope == scope
                && t.Subscriber.EmailNormalised == address
                && t.CreatedAtUtc <= loggedAt
                && t.CreatedAtUtc >= earliest)
            .OrderByDescending(t => t.CreatedAtUtc);
    }

    // As a repeated sign-up request: the new token takes over the names typed with the request,
    // and the earlier token keeps none. The earlier token stays live.
    private async Task<string> MintConfirmAsync(Signup signup, CancellationToken ct)
    {
        var source = await dbContext.SubscriberTokens.SingleAsync(t => t.Id == signup.SourceTokenId, ct);
        var names = new SubscriberNames(source.PendingFirstName, source.PendingLastName);
        source.PendingFirstName = null;
        source.PendingLastName = null;

        return await ConfirmAddressToken.MintAsync(
            dbContext, tokens, abuse.Value.ConfirmationLifetime, signup.SubscriberId,
            signup.MailingListId, signup.PageNodeId, names, ct);
    }

    private static IEnumerable<string?> TextsOf(EmailLogEntryView entry) =>
        entry.Personalisation.Values.Append(entry.Subject).Append(entry.UnsubscribeUrl);

    private static bool Holds(string? text, string prefix) =>
        text is not null && text.Contains(prefix + EmailLinkRedaction.Marker, StringComparison.OrdinalIgnoreCase);
}
