using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Makes fresh links for a resend from the email log. Only a page-change email gets them: its send
/// names the page, and the follow of that page names the subscriber. Each masked unsubscribe link
/// gets a new page token, and each masked preferences link gets a new preferences token, as the
/// outbox mints them for a first send. Every other row with a masked link is refused, because the
/// log cannot say whose token to make. A row with no masked link goes as it is.
/// </summary>
public sealed class EmailLinkRenewer(IPortalDbContext dbContext, ISubscriberTokenService tokens) : IEmailLinkRenewer
{
    private const string ConfirmRefusal =
        "This email holds a confirmation link, and the email log does not keep live links. " +
        "The person can sign up again to get a new link.";

    private const string OtherRefusal =
        "This email holds a personal link, and the email log does not keep live links. " +
        "Fresh links can be made only for an email about a page change.";

    private const string NotFollowingRefusal = "This person no longer follows the page this email is about.";

    private const string SharedAddressRefusal =
        "More than one subscriber has this address, so the email log cannot tell whose links to make.";

    public async Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default) =>
        (await PlanAsync(entry, ct)).Refusal;

    public async Task<EmailLogEntryView?> RenewAsync(EmailLogEntryView entry, CancellationToken ct = default)
    {
        var plan = await PlanAsync(entry, ct);
        if (plan.Refusal is not null) return null;
        if (plan.Follower is not { } follower) return entry;

        var texts = TextsOf(entry).ToList();
        var replacements = new List<(string Prefix, string Token)>();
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

    private sealed record Plan(string? Refusal, Follower? Follower);

    private async Task<Plan> PlanAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        var texts = TextsOf(entry).ToList();
        if (!texts.Any(EmailLinkRedaction.HoldsMaskedLink)) return new Plan(null, null);

        // A fresh confirm token has to come from a new sign-up: the sign-up sets its lifetime and
        // keeps the names the person typed.
        if (texts.Any(t => Holds(t, EmailLinkRedaction.ConfirmPrefix))) return new Plan(ConfirmRefusal, null);

        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return new Plan(OtherRefusal, null);

        var pageId = await dbContext.NotificationSends.AsNoTracking()
            .Where(s => s.Id == sendId)
            .Select(s => s.PageNodeId)
            .FirstOrDefaultAsync(ct);
        if (pageId is not { } page) return new Plan(OtherRefusal, null);

        var address = entry.Recipient.Trim().ToLowerInvariant();
        var subscribers = await dbContext.PageSubscriptions.AsNoTracking()
            .Where(s => s.PageNodeId == page && s.Subscriber.EmailNormalised == address)
            .Select(s => s.SubscriberId)
            .Distinct()
            .Take(2)
            .ToListAsync(ct);

        return subscribers.Count switch
        {
            0 => new Plan(NotFollowingRefusal, null),
            1 => new Plan(null, new Follower(subscribers[0], page)),
            _ => new Plan(SharedAddressRefusal, null)
        };
    }

    private static IEnumerable<string?> TextsOf(EmailLogEntryView entry) =>
        entry.Personalisation.Values.Append(entry.Subject).Append(entry.UnsubscribeUrl);

    private static bool Holds(string? text, string prefix) =>
        text is not null && text.Contains(prefix + EmailLinkRedaction.Marker, StringComparison.OrdinalIgnoreCase);
}
