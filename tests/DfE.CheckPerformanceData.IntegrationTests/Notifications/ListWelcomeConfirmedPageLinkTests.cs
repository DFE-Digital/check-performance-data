using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Confirming an open sign-up queues the list welcome and shows a preferences link on the
/// confirmed page. The welcome goes out seconds later with a link of its own. When GOV.UK Notify
/// accepts the welcome, the link on the confirmed page must still work. This holds only while the
/// confirm queues the welcome before it mints the link for the page.
/// </summary>
public sealed partial class ListWelcomeTests
{
    [Fact]
    public async Task AnonymousConfirm_TheConfirmedPageLinkStillWorksAfterTheWelcomeIsAccepted()
    {
        await TurnRuleOnAsync();
        var token = await PendingConfirmLinkAsync(NewAddress());

        ConfirmSignupOutcome outcome;
        await using (var confirm = fixture.CreateContext())
        {
            outcome = await OpenSignup(confirm).ConfirmAsync(token, null, null);
        }
        Assert.NotNull(outcome.ManageToken);
        var send = Assert.Single(await SendsAsync());

        // What the outbox does for the welcome: mint the link of the email, and once Notify
        // accepts the email, end the earlier preferences links.
        await using (var drain = fixture.CreateContext())
        {
            var subscriberId = await drain.NotificationSendRecipients
                .Where(r => r.NotificationSendId == send.Id).Select(r => r.SubscriberId!.Value).SingleAsync();
            var tokens = new SubscriberTokenService(drain, new Fixtures.StubSettingService());
            var sent = await tokens.MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
            await tokens.RevokeEarlierPreferencesLinksAsync([sent], send.Id);
        }

        await using var verify = fixture.CreateContext();
        Assert.NotNull(await new TokenPreferencesService(verify).GetAsync(outcome.ManageToken!));
    }
}
