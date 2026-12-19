using DfE.CheckPerformanceData.Web.Startup;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Media.Serving;
using DfE.CheckPerformanceData.Application.Media.Widget;
using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Guidance;
using GovUk.Frontend.AspNetCore;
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
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the page-editor's widget-edit partial through the real Razor view engine. It also
/// renders <c>ContentPages/_Widget</c> for the live preview, which for a subscribe widget pulls in
/// <c>ISubscriptionReader</c> too — the same substitute answers both call sites.
/// </summary>
public sealed class EditWidgetListPickerRenderTests
{
    private static WidgetNode SubscribeWidget(string mode = "list", string? listKey = null)
    {
        var props = new JsonObject { ["mode"] = mode };
        if (listKey is not null) props["listKey"] = listKey;
        return new WidgetNode { Type = "subscribe", Props = props };
    }

    [Fact]
    public async Task ListMode_OffersASelectOfOpenLists_NotATextBox()
    {
        var reader = Reader([Dto("ks4-updates", "KS4 updates"), Dto("sixth-form", "Sixth form")]);

        var html = await RenderAsync(SubscribeWidget(), reader);

        Assert.Contains("<select class=\"govuk-select\" id=\"sub-list-0\" name=\"props[listKey]\"", html);
        Assert.DoesNotContain("<input class=\"govuk-input\" id=\"sub-list-0\" name=\"props[listKey]\"", html);
        Assert.Contains("value=\"ks4-updates\">KS4 updates</option>", html);
        Assert.Contains("value=\"sixth-form\">Sixth form</option>", html);
    }

    [Fact]
    public async Task TheWidgetsCurrentList_IsSelected()
    {
        var reader = Reader([Dto("ks4-updates", "KS4 updates"), Dto("sixth-form", "Sixth form")]);

        var html = await RenderAsync(SubscribeWidget(listKey: "sixth-form"), reader);

        Assert.Contains("value=\"sixth-form\" selected=\"selected\">Sixth form</option>", html);
        Assert.DoesNotContain("value=\"ks4-updates\" selected=\"selected\"", html);
    }

    [Theory]
    [InlineData(true, "closed")]
    [InlineData(false, "no longer exists")]
    public async Task AClosedOrMissingCurrentKey_IsKeptAsASelectedOption_WithAnExplanation(bool listStillExists, string expectedWord)
    {
        var reader = Reader([]);
        reader.GetListByKeyAsync("retired", Arg.Any<CancellationToken>())
            .Returns(listStillExists ? Dto("retired", "Retired list") : null);

        var html = await RenderAsync(SubscribeWidget(listKey: "retired"), reader);

        Assert.Contains($"retired ({expectedWord})", html);
        Assert.Contains("value=\"retired\" selected=\"selected\"", html);
    }

    [Fact]
    public async Task NoListsYet_ExplainsWhereToCreateOne()
    {
        var reader = Reader([]);

        var html = await RenderAsync(SubscribeWidget(), reader);

        Assert.Contains("No mailing lists exist yet.", html);
        Assert.Contains("Notifications, Mailing lists", html);
    }

    [Fact]
    public async Task FirstOption_IsAnEmptyChoosePrompt()
    {
        var reader = Reader([Dto("ks4-updates", "KS4 updates")]);

        var html = await RenderAsync(SubscribeWidget(), reader);

        Assert.Contains("<option value=\"\">Choose a mailing list</option>", html);
    }

    // ── Harness ──────────────────────────────────────────────────────────────

    private static MailingListDto Dto(string key, string name) =>
        new() { Id = Guid.NewGuid(), Key = key, Name = name, IsActive = true };

    private static ISubscriptionReader Reader(IReadOnlyList<MailingListDto> openLists)
    {
        var reader = Substitute.For<ISubscriptionReader>();
        reader.GetListsForEditorAsync(Arg.Any<CancellationToken>()).Returns(openLists);
        reader.GetListByKeyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((MailingListDto?)null);
        return reader;
    }

    private static async Task<string> RenderAsync(WidgetNode widget, ISubscriptionReader reader)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly);
                    services.AddCpdGovUkFrontend();
                    services.AddSingleton(reader);
                    // The edit form also offers the media library picker, which these tests do not exercise.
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
        var routeData = new RouteData();
        routeData.Values["controller"] = "Page";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, "ContentPages/_EditWidget", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate ContentPages/_EditWidget. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var model = new EditWidgetModel("/admin/pages/x", "0", widget);
        var viewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model
        };
        var tempData = new TempDataDictionary(httpContext, tempDataProvider);

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            actionContext, view.View, viewData, tempData, writer, new HtmlHelperOptions());
        await view.View.RenderAsync(viewContext);

        return writer.ToString();
    }
}
