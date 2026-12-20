using DfE.CheckPerformanceData.Web.Startup;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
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

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the mailing-list admin views through the real Razor view engine. Harness copied from
/// <c>SubscribeWidgetRenderTests</c>: a bare MVC host with no layout applied
/// (<c>isMainPage: false</c>), because what is worth pinning here is the markup itself — the
/// full-address decision, the export link's query string, the error-summary wiring — not the
/// admin chrome around it.
/// </summary>
public sealed class MailingListAdminViewRenderTests
{
    private static readonly Guid ListId = Guid.NewGuid();

    private static MailingListSummary Summary(
        string key = "ks4", string name = "KS4 updates", bool isActive = true,
        int total = 0, int active = 0, int unconfirmed = 0, int last7 = 0, int last30 = 0,
        string? description = null) => new()
        {
            Id = ListId, Key = key, Name = name, Description = description, IsActive = isActive,
            ActiveMembers = active, UnconfirmedMembers = unconfirmed, TotalMembers = total,
            JoinedLast7Days = last7, JoinedLast30Days = last30, CreatedAtUtc = DateTime.UtcNow
        };

    private static AdminListPage<MailingListSummary> Page(params MailingListSummary[] rows) =>
        new(rows, rows.Length, 1, 20);

    [Fact]
    public async Task Index_WithMoreThanOnePage_ShowsAPagerThatKeepsTheSearchAndClosedFilter()
    {
        var model = new MailingListIndexViewModel
        {
            Lists = new AdminListPage<MailingListSummary>([Summary()], Total: 45, Page: 2, PageSize: 20),
            SuppressedCount = 0, AllListsCount = 45, Query = "ks", ShowClosed = true
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("govuk-pagination", html);
        Assert.Contains("href=\"/admin/notifications/lists?q=ks&amp;closed=true&amp;page=3\" rel=\"next\"", html);
        Assert.Contains("href=\"/admin/notifications/lists?q=ks&amp;closed=true&amp;page=1\" rel=\"prev\"", html);
    }

    [Fact]
    public async Task Index_WithOnePage_ShowsNoPager()
    {
        var html = await RenderAsync("Index", new MailingListIndexViewModel { Lists = Page(Summary()), SuppressedCount = 0 });

        Assert.DoesNotContain("govuk-pagination", html);
    }

    [Fact]
    public async Task Index_ShowsTheTotalAsTheHeadline_AndAnOpenOrClosedTag()
    {
        var model = new MailingListIndexViewModel
        {
            Lists = Page(Summary(total: 12, isActive: true), Summary(key: "closed", name: "Closed list", isActive: false)),
            SuppressedCount = 0
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("12", html);
        Assert.Contains("govuk-tag--green\">Open", html);
        Assert.Contains("govuk-tag--grey\">Closed", html);
    }

    [Fact]
    public async Task Index_WithNoLists_OffersToCreateOne()
    {
        var html = await RenderAsync("Index", new MailingListIndexViewModel { Lists = Page(), SuppressedCount = 0 });

        Assert.Contains("There are no mailing lists yet.", html);
        Assert.Contains("/admin/notifications/lists/new", html);
    }

    [Fact]
    public async Task Index_HasASearchFormThatSubmitsByGet_WithTheCurrentValuesKept()
    {
        var model = new MailingListIndexViewModel
        {
            Lists = Page(Summary()), SuppressedCount = 0, AllListsCount = 1, Query = "ks", ShowClosed = true
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("method=\"get\"", html);
        Assert.Matches("<label[^>]*for=\"q\"[^>]*>\\s*Search by name", html);
        Assert.Matches("<input[^>]*name=\"q\"[^>]*value=\"ks\"|<input[^>]*value=\"ks\"[^>]*name=\"q\"", html);
        Assert.Matches("<input[^>]*name=\"closed\"[^>]*checked|<input[^>]*checked[^>]*name=\"closed\"", html);
        Assert.Matches("<label[^>]*for=\"closed\"[^>]*>\\s*Show closed lists", html);
        Assert.Contains("href=\"/admin/notifications/lists\">Clear", html);
    }

    [Fact]
    public async Task Index_WhenNothingMatches_SaysSo_ButStillOffersToCreate()
    {
        var model = new MailingListIndexViewModel
        {
            Lists = Page(), SuppressedCount = 0, AllListsCount = 3, Query = "zzz"
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("No mailing lists match your search.", html);
        Assert.DoesNotContain("There are no mailing lists yet.", html);
        Assert.Contains("/admin/notifications/lists/new", html);
    }

    [Fact]
    public async Task Detail_HasSeparateChangeLinksForNameAndDescription()
    {
        var html = await RenderAsync("Detail", DetailModel());

        Assert.Matches("href=\"/admin/notifications/lists/ks4/edit\">Change<span class=\"govuk-visually-hidden\"> name</span>", html);
        Assert.Matches("href=\"/admin/notifications/lists/ks4/edit\">Change<span class=\"govuk-visually-hidden\"> description</span>", html);
    }

    [Fact]
    public async Task Detail_HasAWarningDeleteLinkToTheConfirmationPage()
    {
        var html = await RenderAsync("Detail", DetailModel());

        Assert.Matches(
            "<a class=\"govuk-button govuk-button--warning\"[^>]*href=\"/admin/notifications/lists/ks4/delete\"[^>]*>Delete list</a>",
            html);
    }

    // Each form that changes a list posts the version the page loaded at, so a change made by
    // somebody else in between is refused instead of overwritten.
    [Fact]
    public async Task Close_PostsTheListVersion()
    {
        var html = await RenderAsync("Close", new MailingListCloseViewModel
        {
            Key = "ks4", Name = "KS4 updates", TotalMembers = 3, Version = 17
        });

        Assert.Contains("<input type=\"hidden\" name=\"version\" value=\"17\" />", html);
    }

    [Fact]
    public async Task Delete_PostsTheListVersion()
    {
        var html = await RenderAsync("Delete", new MailingListDeleteViewModel
        {
            Key = "ks4", Name = "KS4 updates", TotalMembers = 3, Version = 17
        });

        Assert.Contains("<input type=\"hidden\" name=\"version\" value=\"17\" />", html);
    }

    [Fact]
    public async Task Detail_OfAClosedList_ReopenPostsTheListVersion()
    {
        var model = DetailModel() with { Summary = Summary(isActive: false) with { Version = 17 } };

        var html = await RenderAsync("Detail", model);

        var form = html.IndexOf("/admin/notifications/lists/ks4/reopen", StringComparison.Ordinal);
        Assert.True(form >= 0, "The reopen form was not rendered.");
        Assert.Contains("name=\"version\" value=\"17\"", html[form..]);
    }

    [Fact]
    public async Task Edit_PostsTheListVersion()
    {
        var html = await RenderAsync("Edit", new MailingListFormViewModel
        {
            IsNew = false, Key = "ks4", Name = "KS4 updates", Version = 17
        });

        Assert.Contains("<input type=\"hidden\" name=\"Version\" value=\"17\" />", html);
    }

    [Fact]
    public async Task Delete_ExplainsWhatDeletingDoes_AndPostsToTheDeletePath()
    {
        var model = new MailingListDeleteViewModel { Key = "ks4", Name = "KS4 updates", TotalMembers = 40 };

        var html = await RenderAsync("Delete", model);

        Assert.Contains("<h1 class=\"govuk-heading-l\">Delete 'KS4 updates'?</h1>", html);
        Assert.Contains("40", html);
        Assert.Contains("stay on record", html);
        Assert.Contains("cannot be reused", html);
        Assert.Contains("cannot be undone", html);
        Assert.Contains("action=\"/admin/notifications/lists/ks4/delete\"", html);
        Assert.Contains("govuk-button--warning", html);
        Assert.Contains("href=\"/admin/notifications/lists/ks4\">Cancel</a>", html);
        // The form says what count the admin saw, so a delete after people joined is refused.
        Assert.Contains("name=\"seenMembers\" value=\"40\"", html);
        Assert.DoesNotContain("changed while", html);
    }

    [Fact]
    public async Task Delete_WhenTheCountChanged_SaysSoBeforeTheButton()
    {
        var model = new MailingListDeleteViewModel
        {
            Key = "ks4", Name = "KS4 updates", TotalMembers = 42, CountChanged = true
        };

        var html = await RenderAsync("Delete", model);

        var notice = html.IndexOf("The number of people on this list changed while", StringComparison.Ordinal);
        Assert.True(notice > 0 && notice < html.IndexOf("Delete list</button>", StringComparison.Ordinal));
        Assert.Contains("name=\"seenMembers\" value=\"42\"", html);
    }

    [Fact]
    public async Task Index_ShowsTheSuppressedAddressesLinkWithItsCount()
    {
        var model = new MailingListIndexViewModel { Lists = Page(), SuppressedCount = 4 };

        var html = await RenderAsync("Index", model);

        Assert.Contains("Suppressed addresses (4)", html);
        Assert.Contains("href=\"/admin/notifications/suppressions\"", html);
    }

    [Fact]
    public async Task Detail_ShowsFullEmailAddresses()
    {
        var member = new MailingListMember
        {
            Email = "head.teacher@school.test", JoinedAtUtc = DateTime.UtcNow,
            Confirmed = true, Suppressed = false
        };
        var model = DetailModel(members: [member], total: 1, canExport: true);

        var html = await RenderAsync("Detail", model);

        Assert.Contains("head.teacher@school.test", html);
        Assert.DoesNotContain("h•••@s•••", html);
    }

    [Fact]
    public async Task Detail_WithoutExport_HasNoExportLink()
    {
        var model = DetailModel(canExport: false, total: 1, members:
        [
            new MailingListMember { Email = "a@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false }
        ]);

        var html = await RenderAsync("Detail", model);

        Assert.DoesNotContain("Export", html);
    }

    [Fact]
    public async Task Detail_WithExport_LinksToTheExportWithTheSameQuery()
    {
        var query = new MailingListFilterQuery { La = "933" };
        var model = DetailModel(
            canExport: true, total: 1, query: query, exportUrl: "/admin/notifications/lists/ks4/export.csv" + query.ToQueryString(),
            members: [new MailingListMember { Email = "a@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false }]);

        var html = await RenderAsync("Detail", model);

        Assert.Contains("/admin/notifications/lists/ks4/export.csv?la=933", html);
    }

    [Fact]
    public async Task Detail_WithErrors_RendersAGdsErrorSummaryLinkedToTheField()
    {
        var model = DetailModel(errors: [new FilterError("la", "Local authority must be a 3-digit number, for example 933")]);

        var html = await RenderAsync("Detail", model);

        Assert.Contains("govuk-error-summary", html);
        Assert.Contains("href=\"#la\"", html);
        // GDS puts the error summary before the heading, so a screen-reader user meets it first
        // rather than after reading the whole filter form.
        Assert.True(html.IndexOf("govuk-error-summary", StringComparison.Ordinal) <
                    html.IndexOf("<h1", StringComparison.Ordinal));
        Assert.Contains("govuk-form-group govuk-form-group--error", html);
    }

    [Fact]
    public async Task Detail_WithASearchError_MarksTheSearchFieldInError()
    {
        var model = DetailModel(errors: [new FilterError("q", "Search must be 200 characters or fewer")]);

        var html = await RenderAsync("Detail", model);

        Assert.Contains("id=\"q-error\"", html);
        Assert.Contains("aria-describedby=\"q-error\"", html);
        Assert.Contains("govuk-form-group govuk-form-group--error", html);
        Assert.Contains("govuk-input--error", html);
    }

    [Fact]
    public async Task Detail_WithErrors_StillOffersTheFilterOptions()
    {
        var model = DetailModel(errors: [new FilterError("la", "Local authority must be a 3-digit number, for example 933")]);
        model = model with
        {
            FilterOptions = new MailingListFilterOptions { OrganisationTypeIds = ["11"], LocalAuthorities = ["933"] }
        };

        var html = await RenderAsync("Detail", model);

        // An admin correcting a typo should not also lose the options for every other select while
        // they do it.
        Assert.Contains("<option value=\"11\"", html);
        Assert.Contains("<option value=\"933\"", html);
    }

    [Fact]
    public async Task Detail_PagerLinksKeepTheFilters()
    {
        var query = new MailingListFilterQuery { La = "933" };
        var members = Enumerable.Range(0, 2)
            .Select(i => new MailingListMember { Email = $"m{i}@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false })
            .ToList();
        var model = DetailModel(query: query, members: members, total: 5, pageSize: 2, page: 1, canExport: true);

        var html = await RenderAsync("Detail", model);

        Assert.Contains("la=933", html);
        Assert.Contains("page=2", html);
    }

    [Fact]
    public async Task Edit_InEditMode_ShowsTheKeyAsReadOnlyText_NotAnInput()
    {
        var model = new MailingListFormViewModel { IsNew = false, Key = "ks4", Name = "KS4 updates" };

        var html = await RenderAsync("Edit", model);

        Assert.Contains("<code>ks4</code>", html);
        Assert.Contains("<input type=\"hidden\" name=\"Key\" value=\"ks4\" />", html);
        // The hidden input carries no id: a hidden element can never receive focus, so an error
        // summary link must never target it — see the key-tamper-error render test below.
        Assert.DoesNotContain("<input type=\"hidden\" id=\"Key\"", html);
        // The visible Key text-input is create-mode only.
        Assert.DoesNotContain("govuk-input govuk-input--width-20", html);
    }

    [Fact]
    public async Task Edit_WithAKeyTamperError_LinksTheSummaryToAFocusableElement()
    {
        var model = new MailingListFormViewModel { IsNew = false, Key = "ks4", Name = "KS4 updates" };

        var html = await RenderAsync("Edit", model, modelErrors: new Dictionary<string, string>
        {
            ["Key"] = MailingListAdminController.KeyImmutableMessage
        });

        Assert.Contains("href=\"#Key\"", html);
        // A hidden input can never receive focus, so the summary link must target something else —
        // the key's own summary-list value — and that element must carry the id instead.
        Assert.DoesNotContain("<input type=\"hidden\" id=\"Key\"", html);
        Assert.Contains("id=\"Key\" tabindex=\"-1\"", html);
    }

    [Fact]
    public async Task Edit_RendersTheNameCollectionRadios_WithTheCurrentOneChecked()
    {
        var model = new MailingListFormViewModel
        {
            IsNew = false, Key = "ks4", Name = "KS4 updates", NameCollection = NameCollection.Optional
        };

        var html = await RenderAsync("Edit", model);
        var normalised = System.Text.RegularExpressions.Regex.Replace(html, @"\s+", " ");

        Assert.Contains("Ask for names when people sign up", html);
        Assert.Contains(
            "id=\"NameCollection-optional\" name=\"NameCollection\" type=\"radio\" value=\"Optional\" checked=\"checked\"",
            normalised);
        Assert.DoesNotContain("id=\"NameCollection\" name=\"NameCollection\" type=\"radio\" value=\"None\" checked=\"checked\"", normalised);
    }

    [Fact]
    public async Task Index_ShowsWhetherEachListAsksForNames()
    {
        var model = new MailingListIndexViewModel
        {
            Lists = Page(
                Summary(key: "asks", name: "Asks list") with { NameCollection = NameCollection.Required },
                Summary(key: "none", name: "None list") with { NameCollection = NameCollection.None }),
            SuppressedCount = 0
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("Asks for names", html);
        Assert.Contains("Required", html);
    }

    [Fact]
    public async Task Close_ExplainsWhatClosingDoes()
    {
        var model = new MailingListCloseViewModel { Key = "ks4", Name = "KS4 updates", TotalMembers = 40 };

        var html = await RenderAsync("Close", model);

        Assert.Contains("Nobody new can join", html);
        Assert.Contains("40", html);
        Assert.Contains("reopen the list", html, StringComparison.OrdinalIgnoreCase);
        // The subscribe widget renders nothing at all for a closed list (see _Subscribe.cshtml) —
        // it never shows a "this list is closed" message on the button itself — so the admin copy
        // must not claim it does.
        Assert.DoesNotContain("will say it is closed", html);
        Assert.Contains("will no longer appear on pages", html);
    }

    // ── Harness ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Detail_LinksEachMemberToThePersonPage_OnlyWhenTheViewerMayOpenSubscribers(bool allowed)
    {
        var memberId = Guid.NewGuid();
        var html = await RenderAsync("Detail", DetailModel(
            members: [new MailingListMember { SubscriberId = memberId, Email = "member@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false }],
            total: 1, canOpenSubscribers: allowed));

        Assert.Equal(allowed, html.Contains($"href=\"/admin/notifications/subscribers/{memberId}\""));
        Assert.Contains("member@school.test", html);
    }

    private static MailingListDetailViewModel DetailModel(
        IReadOnlyList<MailingListMember>? members = null, int total = 0, int page = 1, int pageSize = 20,
        bool canExport = false, bool canOpenSubscribers = false, string exportUrl = "/admin/notifications/lists/ks4/export.csv",
        MailingListFilterQuery? query = null, IReadOnlyList<FilterError>? errors = null) => new()
        {
            Summary = Summary(),
            Query = query ?? new MailingListFilterQuery(),
            Errors = errors ?? [],
            Members = members ?? [],
            Total = total,
            Page = page,
            PageSize = pageSize,
            CanExport = canExport,
            CanOpenSubscribers = canOpenSubscribers,
            ExportUrl = exportUrl,
            FilterOptions = new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] }
        };

    private static async Task<string> RenderAsync(
        string viewName, object model, IDictionary<string, string>? modelErrors = null)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(MailingListAdminController).Assembly);
                    // The shared chrome and the plain-HTML GDS error summary both pull in
                    // GOV.UK Frontend's tag helpers; without them the view fails to activate
                    // rather than failing an assertion.
                    services.AddCpdGovUkFrontend();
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
        routeData.Values["controller"] = "MailingListAdmin";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, viewName, isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate {viewName} view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var modelState = new ModelStateDictionary();
        foreach (var (key, message) in modelErrors ?? new Dictionary<string, string>())
        {
            modelState.AddModelError(key, message);
        }

        var viewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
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
