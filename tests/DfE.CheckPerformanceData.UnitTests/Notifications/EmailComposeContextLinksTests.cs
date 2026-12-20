using DfE.CheckPerformanceData.Application.Notifications;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class EmailComposeContextLinksTests
{
    private readonly ISubscriberTokenService _tokens = Substitute.For<ISubscriberTokenService>();
    private readonly Guid _subscriberId = Guid.NewGuid();

    private EmailComposeContext Context() => new(_tokens, _ => Task.FromResult(true));

    private ClaimedRecipient Recipient(bool signedIn) => new()
    {
        RecipientId = Guid.NewGuid(), SendId = Guid.NewGuid(), SubscriberId = _subscriberId,
        Email = "head@school.example", Kind = NotificationSendKinds.PageChanged, Attempts = 0, SignedIn = signedIn
    };

    [Fact]
    public async Task ASignedInPerson_GetsOneUnsubscribeLink_AndTheSettingsPage()
    {
        _tokens.MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribePage, Arg.Any<Guid?>(), Arg.Any<Guid?>(), "head@school.example", Arg.Any<PendingConfirmDetails?>(), Arg.Any<CancellationToken>())
            .Returns("unsub");
        var context = Context();

        var links = await context.MintLinksAsync(Recipient(signedIn: true), SubscriberTokenScope.UnsubscribePage);

        Assert.Equal(EmailLinkRedaction.UnsubscribePath("unsub"), links.UnsubscribePath);
        Assert.Null(links.PreferencesPath);
        Assert.Equal(EmailComposeContext.SignedInManagePath, links.ManagePath);
        Assert.Equal(["unsub"], context.MintedTokens);
    }

    [Fact]
    public async Task APersonWhoIsNotSignedIn_GetsAPreferencesLink_MintedAfterTheUnsubscribeLink()
    {
        _tokens.MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAllPages, Arg.Any<Guid?>(), Arg.Any<Guid?>(), "head@school.example", Arg.Any<PendingConfirmDetails?>(), Arg.Any<CancellationToken>())
            .Returns("unsub");
        _tokens.MintAsync(_subscriberId, SubscriberTokenScope.ManagePreferences, null, null, "head@school.example", Arg.Any<PendingConfirmDetails?>(), Arg.Any<CancellationToken>())
            .Returns("manage");
        var context = Context();

        var links = await context.MintLinksAsync(Recipient(signedIn: false), SubscriberTokenScope.UnsubscribeAllPages);

        Assert.Equal(EmailLinkRedaction.UnsubscribePath("unsub"), links.UnsubscribePath);
        Assert.Equal(EmailLinkRedaction.PreferencesPath("manage"), links.PreferencesPath);
        Assert.Equal(links.PreferencesPath, links.ManagePath);
        Assert.Equal(["unsub", "manage"], context.MintedTokens);
    }

    [Fact]
    public async Task TheUnsubscribeLink_CarriesThePageOrTheList()
    {
        var pageId = Guid.NewGuid();
        var listId = Guid.NewGuid();
        _tokens.MintAsync(default, default).ReturnsForAnyArgs("t");

        await Context().MintLinksAsync(Recipient(signedIn: true), SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);
        await Context().MintLinksAsync(Recipient(signedIn: true), SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        await _tokens.Received(1).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribePage, pageId, null, "head@school.example", Arg.Any<PendingConfirmDetails?>(), Arg.Any<CancellationToken>());
        await _tokens.Received(1).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeList, null, listId, "head@school.example", Arg.Any<PendingConfirmDetails?>(), Arg.Any<CancellationToken>());
    }
}
