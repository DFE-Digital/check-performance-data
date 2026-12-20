using System.Text.Json;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The anonymous join-a-list POST must answer the same way whether or not the address is already
/// known, or the form becomes a way of testing who is on a government mailing list. These tests run
/// the real controller over the real sign-up service and database, and compare what the visitor can
/// see: the status, the view, the data the view reads and the response headers.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class OpenSignupResponseParityTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _listId = Guid.NewGuid();
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<string> _addresses = [];
    private string _listKey = string.Empty;

    // Each test posts from its own documentation-range network, so the tests of this class do not
    // share one per-client sign-up limit. The limit does not change the response under test.
    private readonly System.Net.IPAddress _client = System.Net.IPAddress.Parse(
        $"2001:db8:{Random.Shared.Next(0x10000):x4}:{Random.Shared.Next(0x10000):x4}::1");

    public async Task InitializeAsync()
    {
        _listKey = $"parity-{_listId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = _listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => _addresses.Contains(s.EmailNormalised)).Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
    }

    private string NewAddress()
    {
        var address = $"parity-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        return address;
    }

    private async Task SeedAsync(Subscriber subscriber, bool onList = false)
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(subscriber);
        if (onList)
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriber.Id, MailingListId = _listId,
                CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
    }

    private sealed record Seen(int? Status, string? View, string Model, string? CacheControl);

    private async Task<Seen> PostAsync(string address, bool fromAPage = true)
    {
        await using var ctx = fixture.CreateContext();
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);
        var signup = new OpenSignupService(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), new ImmediateSignupConfirmationQueue(mailer),
            TestRateLimiter.For(ctx), new FakeSourceCheck(),
            Options.Create(new NotificationAbuseSettings()), NullLogger<OpenSignupService>.Instance, NoRules.Service());

        var reader = Substitute.For<ISubscriptionReader>();
        reader.GetListByKeyAsync(_listKey, Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = _listId, Key = _listKey, Name = "KS4 updates", IsActive = true
        });

        var controller = new NotificationListSignupController(
            Substitute.For<ISubscriptionService>(), signup, reader, Substitute.For<IPageNodeService>(),
            Substitute.For<ICurrentUserService>(), new FakeSourceCheck(), new ListJoinIntents(TimeProvider.System),
            NullLogger<NotificationListSignupController>.Instance);
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = _client;
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());

        var result = await controller.RequestJoinList(
            _listKey, address, cancellationToken: CancellationToken.None, from: fromAPage ? _pageId : null);

        // An accepted request redirects, so the page it lands on is the same for everyone only if
        // the address is the same for everyone.
        if (result is SeeOtherRedirectResult redirect)
        {
            return new Seen(303, redirect.Url, string.Empty, http.Response.Headers.CacheControl.ToString());
        }

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        // The typed address is echoed into the model for the error re-render; the accepted page
        // never prints it. Compare everything else.
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(model))!.AsObject();
        json.Remove(nameof(JoinListViewModel.Email));
        var comparable = json.ToJsonString();
        return new Seen(view.StatusCode, view.ViewName, comparable, http.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task KnownAndUnknownAddresses_GetTheSameResponse()
    {
        var unknown = NewAddress();

        var confirmedOnList = NewAddress();
        await SeedAsync(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = confirmedOnList,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        }, onList: true);

        var suppressed = NewAddress();
        await SeedAsync(new Subscriber
        {
            Id = Guid.NewGuid(), EmailNormalised = suppressed, Origin = "Anonymous",
            CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow,
            SuppressionReason = "permanent-failure"
        });

        var pending = NewAddress();
        await PostAsync(pending); // the first request leaves a confirmation pending

        var baseline = await PostAsync(unknown);
        Assert.Equal($"/notifications/lists/{_listKey}/check-your-email", baseline.View);
        Assert.Contains("no-store", baseline.CacheControl);

        Assert.Equal(baseline, await PostAsync(confirmedOnList));
        Assert.Equal(baseline, await PostAsync(suppressed));
        Assert.Equal(baseline, await PostAsync(pending));
    }

    [Fact]
    public async Task AnOpenSignUp_ForAnExistingSignedInRow_CreatesNoSecondRow_AndLooksLikeAnyOther()
    {
        var address = NewAddress();
        var signedInId = Guid.NewGuid();
        await SeedAsync(new Subscriber
        {
            Id = signedInId, UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = address,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });

        var unknownResponse = await PostAsync(NewAddress());
        var response = await PostAsync(address);

        Assert.Equal(unknownResponse, response);
        await using var verify = fixture.CreateContext();
        var rows = await verify.Subscribers.Where(s => s.EmailNormalised == address).ToListAsync();
        var only = Assert.Single(rows);
        Assert.Equal(signedInId, only.Id);
        // The confirmation link attaches to the signed-in row, not to a new anonymous one.
        Assert.True(await verify.SubscriberTokens.AnyAsync(t => t.SubscriberId == signedInId));
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == signedInId));
    }
}
