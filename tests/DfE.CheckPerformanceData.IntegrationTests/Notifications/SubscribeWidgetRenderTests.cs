using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Media.Serving;
using DfE.CheckPerformanceData.Application.Media.Widget;
using System.Security.Claims;
using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.PageTree;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using GovUk.Frontend.AspNetCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the subscribe widget through the real Razor view engine, because what this widget is for
/// is producing different markup for different visitors — and the thing most worth pinning is a
/// piece of markup that must NOT appear (see the personalisation-enhancement test).
/// </summary>
public sealed class SubscribeWidgetRenderTests
{
    private static readonly Guid PageId = new("11111111-2222-3333-4444-555555555555");
    private const string UserSub = "dsi-subject-1";

    private static WidgetNode Widget(params (string Key, string Value)[] props)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in props) obj[key] = value;
        return new WidgetNode { Type = "subscribe", Props = obj };
    }

    // ── Page mode ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SignedIn_AndNotFollowing_RendersAPostFormWithTheDefaultLabel()
    {
        var reader = Reader(following: false);

        var html = await RenderAsync(Widget(("mode", "page")), signedIn: true, reader);

        Assert.Contains("Get emails about this page", html);
        Assert.Contains("method=\"post\"", html);
        Assert.Contains("/notifications/page/follow", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains(PageId.ToString(), html);
    }

    [Fact]
    public async Task SignedIn_AndAlreadyFollowing_OffersToStop()
    {
        var reader = Reader(following: true);

        var html = await RenderAsync(Widget(("mode", "page")), signedIn: true, reader);

        Assert.Contains("Stop getting emails about this page", html);
        Assert.Contains("/notifications/page/unfollow", html);
        Assert.DoesNotContain("/notifications/page/follow\"", html);
    }

    [Fact]
    public async Task SignedOut_RendersALinkToSignIn_WithNoAntiforgeryToken()
    {
        // A form POST cannot survive an OIDC redirect, so a signed-out visitor is sent to an
        // interstitial that signs them in and brings them back rather than being given a control
        // that would lose their click.
        var html = await RenderAsync(Widget(("mode", "page")), signedIn: false, Reader(following: false));

        Assert.Contains("<a", html);
        Assert.Contains("/notifications/sign-in?page=", html);
        Assert.DoesNotContain("method=\"post\"", html);
        Assert.DoesNotContain("__RequestVerificationToken", html);
    }

    [Fact]
    public async Task AuthoredLabels_OverrideTheDefaults()
    {
        var reader = Reader(following: false);

        var html = await RenderAsync(
            Widget(("mode", "page"), ("text", "Tell me about KS4 changes")), signedIn: true, reader);

        Assert.Contains("Tell me about KS4 changes", html);
        Assert.DoesNotContain("Get emails about this page", html);
    }

    [Fact]
    public async Task NeverEmitsThePersonalisationEnhancementClassOrAnOpacityRule()
    {
        // The upstream GOV.UK component holds the button at opacity 0 behind
        // js-personalisation-enhancement until a script confirms the visitor's subscription state.
        // We resolve that on the server, so carrying either would ship a permanently invisible
        // control. This is a regression guard, not a style assertion.
        var html = await RenderAsync(Widget(("mode", "page")), signedIn: true, Reader(following: false));

        Assert.DoesNotContain("js-personalisation-enhancement", html);
        Assert.DoesNotContain("opacity", html);
    }

    [Fact]
    public async Task WithoutAPageId_RendersNothing()
    {
        // A folder page, or a preview harness: no page id on ViewData. Rendering a control that
        // cannot name what it subscribes to would be worse than rendering none.
        var html = await RenderAsync(
            Widget(("mode", "page")), signedIn: true, Reader(following: false), pageId: Guid.Empty);

        Assert.DoesNotContain("gem-c-single-page-notification-button", html);
    }

    [Fact]
    public async Task TheBellCanBeTurnedOff()
    {
        var withBell = await RenderAsync(Widget(("mode", "page")), true, Reader(following: false));
        var without = await RenderAsync(
            Widget(("mode", "page"), ("icon", "none")), true, Reader(following: false));

        Assert.Contains("gem-c-single-page-notification-button__icon", withBell);
        Assert.DoesNotContain("gem-c-single-page-notification-button__icon", without);
    }

    // ── List mode ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListMode_NamesTheListInTheDefaultLabel()
    {
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true
        });

        var html = await RenderAsync(Widget(("mode", "list"), ("listKey", "ks4-updates")), true, reader);

        Assert.Contains("Get emails about KS4 updates", html);
        Assert.Contains("/notifications/list/join", html);
    }

    [Theory]
    [InlineData(false, "/notifications/list/join")]
    [InlineData(true, "/notifications/list/leave")]
    public async Task ListMode_SignedIn_JoinAndLeave_ReturnToThePageTheyWereOn(bool onList, string action)
    {
        var reader = Reader(following: onList, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true
        });

        var html = await RenderAsync(Widget(("mode", "list"), ("listKey", "ks4-updates")), true, reader);

        Assert.Contains(action, html);
        Assert.Contains($"name=\"returnPath\" value=\"{HostPagePath}\"", html);
        // The join checks that this page offers the list, so the form carries the page.
        if (!onList) Assert.Contains($"name=\"from\" value=\"{PageId}\"", html);
    }

    [Fact]
    public async Task ListMode_SignedOut_StillOffersToJoin()
    {
        // The deliberate asymmetry: page watching needs a sign-in, a mailing list does not.
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true
        });

        var html = await RenderAsync(Widget(("mode", "list"), ("listKey", "ks4-updates")), false, reader);

        Assert.Contains("/notifications/lists/ks4-updates/join", html);
    }

    // An unticked page-mode widget sends a signed-out visitor to the follow form for this page,
    // which checks the published page again. A ticked or older widget keeps the sign-in route.
    [Fact]
    public async Task PageMode_SignedOut_OpenToEveryone_LinksToTheFollowForm()
    {
        var html = await RenderAsync(
            Widget(("mode", "page"), ("requireSignIn", "false")), signedIn: false, Reader(following: false));

        Assert.Contains($"href=\"/notifications/pages/{PageId}/follow\"", html);
        Assert.DoesNotContain("/notifications/sign-in?page=", html);
        Assert.DoesNotContain("method=\"post\"", html);
    }

    // The link says whether this widget asks for a name, so two widgets on one page can differ.
    [Fact]
    public async Task PageMode_SignedOut_OpenAndAsksForAName_LinksToTheFormWithNames()
    {
        var html = await RenderAsync(
            Widget(("mode", "page"), ("requireSignIn", "false"), ("askName", "true")), signedIn: false, Reader(following: false));

        Assert.Contains($"href=\"/notifications/pages/{PageId}/follow?name=true\"", html);
    }

    [Fact]
    public async Task PageMode_SignedIn_OpenToEveryone_StillPostsTheFollowForm()
    {
        var html = await RenderAsync(
            Widget(("mode", "page"), ("requireSignIn", "false")), signedIn: true, Reader(following: false));

        Assert.Contains("action=\"/notifications/page/follow\"", html);
        Assert.DoesNotContain("/notifications/pages/", html);
    }

    // The join page offers an address form only to a visitor who came from a published page with an
    // unticked widget for that list. The link carries that page, so the join page can check it.
    [Fact]
    public async Task ListMode_SignedOut_OpenToEveryone_LinksToTheJoinPageWithThisPage()
    {
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true
        });

        var html = await RenderAsync(
            Widget(("mode", "list"), ("listKey", "ks4-updates"), ("requireSignIn", "false")), false, reader);

        Assert.Contains($"/notifications/lists/ks4-updates/join?from={PageId}", html);
    }

    // A ticked widget passes its page on, for the check after sign-in, and asks for the sign-in
    // page. Without "signIn", a ticked and an unticked widget for the same list on one page would
    // both lead to the address form.
    [Theory]
    [InlineData("true")]
    [InlineData(null)]
    public async Task ListMode_SignedOut_SignInOnly_LinksToTheSignInJoinPageWithThisPage(string? requireSignIn)
    {
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true
        });
        var widget = requireSignIn is null
            ? Widget(("mode", "list"), ("listKey", "ks4-updates"))
            : Widget(("mode", "list"), ("listKey", "ks4-updates"), ("requireSignIn", requireSignIn));

        var html = await RenderAsync(widget, false, reader);

        Assert.Contains($"href=\"/notifications/lists/ks4-updates/join?from={PageId}&amp;signIn=true\"", html);
    }

    [Fact]
    public async Task SignedIn_ListThatCollectsNames_ShowsTheSignInNameHint()
    {
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Optional
        });

        var html = await RenderAsync(Widget(("mode", "list"), ("listKey", "ks4-updates")), true, reader);

        Assert.Contains("DfE Sign-in", html);
    }

    [Fact]
    public async Task SignedIn_RequiredNamesList_NotJoined_PostsTheJoinForm()
    {
        // A GET of the join page never joins, so this control posts. When the sign-in claims do
        // not give both names, the POST answers with the names form.
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });

        var html = await RenderAsync(Widget(("mode", "list"), ("listKey", "ks4-updates")), true, reader);

        Assert.Contains("action=\"/notifications/list/join\"", html);
        Assert.Contains($"name=\"from\" value=\"{PageId}\"", html);
        Assert.DoesNotContain("/notifications/lists/ks4-updates/join", html);
    }

    [Fact]
    public async Task ListMode_WithAnUnknownKey_RendersNothing()
    {
        // An editor mistyping a key must not 500 a public page.
        var html = await RenderAsync(
            Widget(("mode", "list"), ("listKey", "nope")), true, Reader(following: false, list: null));

        Assert.DoesNotContain("gem-c-single-page-notification-button", html);
    }

    [Fact]
    public async Task ListMode_WithAClosedList_RendersNothing()
    {
        var reader = Reader(following: false, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "retired", Name = "Retired list", IsActive = false
        });

        var html = await RenderAsync(Widget(("mode", "list"), ("listKey", "retired")), true, reader);

        Assert.DoesNotContain("gem-c-single-page-notification-button", html);
    }

    [Fact]
    public async Task AnUnrecognisedMode_FallsBackToPage_RatherThanThrowing()
    {
        // Props are free-form JSON an import can put anything in.
        var html = await RenderAsync(Widget(("mode", "wat")), true, Reader(following: false));

        Assert.Contains("Get emails about this page", html);
    }

    [Fact]
    public async Task BothModesOnOnePage_RenderIndependently()
    {
        var reader = Reader(following: true, list: new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4-updates", Name = "KS4 updates", IsActive = true
        });
        reader.IsOnListAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var html = await RenderAsync(
            [Widget(("mode", "page")), Widget(("mode", "list"), ("listKey", "ks4-updates"))],
            signedIn: true, reader, PageId);

        // Following the page but not on the list: each control reflects its own state.
        Assert.Contains("Stop getting emails about this page", html);
        Assert.Contains("Get emails about KS4 updates", html);
    }

    private const string HostPagePath = "/ks4/subscribe-host-page";

    // ── Harness ──────────────────────────────────────────────────────────────

    private static ISubscriptionReader Reader(bool following, MailingListDto? list = null)
    {
        var reader = Substitute.For<ISubscriptionReader>();
        reader.IsFollowingPageAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(following);
        reader.IsOnListAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(following);
        reader.GetListByKeyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(list);
        return reader;
    }

    private static Task<string> RenderAsync(
        WidgetNode widget, bool signedIn, ISubscriptionReader reader, Guid? pageId = null) =>
        RenderAsync([widget], signedIn, reader, pageId ?? PageId);

    private static async Task<string> RenderAsync(
        IReadOnlyList<ContentNode> content, bool signedIn, ISubscriptionReader reader, Guid pageId)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly);
                    services.AddScoped<IHtmlRenderingService, HtmlRenderingService>();
                    // The shared chrome renders a <form>, which pulls in the GOV.UK Frontend tag
                    // helpers; without them the view fails to activate rather than failing an
                    // assertion, which is a confusing way to learn the harness is incomplete.
                    services.AddGovUkFrontend(options => options.PrependErrorToTitle = false);
                    services.AddSingleton(reader);
                    // The page can hold an Image widget too; these tests render none.
                    services.AddSingleton(Substitute.For<IMediaVersionResolver>());
                    services.AddSingleton(Substitute.For<IMediaUrlBuilder>());
                    services.AddSingleton(Substitute.For<IAdminAccessPolicy>());
                });
                web.Configure(_ => { });
            })
            .StartAsync();

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var viewEngine = sp.GetRequiredService<ICompositeViewEngine>();
        var tempDataProvider = sp.GetRequiredService<ITempDataProvider>();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        httpContext.Request.Path = HostPagePath;
        if (signedIn)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, UserSub)], authenticationType: "TestAuth"));
        }

        var routeData = new RouteData();
        routeData.Values["controller"] = "Page";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, "Content", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate Content view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var viewData = new ViewDataDictionary<RenderedPageViewModel>(
            new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = new RenderedPageViewModel
            {
                NodeId = pageId,
                Title = "Subscribe widget host page",
                PageType = "content",
                Content = content,
                Nav = []
            }
        };
        var tempData = new TempDataDictionary(httpContext, tempDataProvider);

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            actionContext, view.View, viewData, tempData, writer, new HtmlHelperOptions());
        await view.View.RenderAsync(viewContext);

        return writer.ToString();
    }
}
