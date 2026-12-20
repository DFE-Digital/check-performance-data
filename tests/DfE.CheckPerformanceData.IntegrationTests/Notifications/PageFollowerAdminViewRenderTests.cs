using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>Renders the Pages screens and the shared follower list through the real view engine.</summary>
public sealed class PageFollowerAdminViewRenderTests
{
    private static readonly Guid PageId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid FollowerId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private const string Email = "ann.example@school.test";

    private static PageFollowersPartialModel Followers(int total = 1, int page = 1, int pageSize = 20, string? filter = null) =>
        new()
        {
            PageId = PageId,
            Rows = total == 0 ? [] : [new PageFollowerRow(FollowerId, Email, "Ann Example", new DateTime(2026, 11, 2, 9, 30, 0, DateTimeKind.Utc))],
            Total = total, Page = page, PageSize = pageSize, Filter = filter,
            BaseUrl = $"/admin/notifications/pages/{PageId}", Fragment = "#subscribers",
            ReturnUrl = $"/admin/notifications/pages/{PageId}"
        };

    private static Task<string> RenderPartialAsync(PageFollowersPartialModel model) =>
        RazorPartialRenderer.RenderAsync("/Views/Shared/Notifications/_PageFollowers.cshtml", model);

    [Fact]
    public async Task Partial_ListNameForm_PostsTheListVersion()
    {
        var html = await RenderPartialAsync(Followers() with { CanRenameList = true, ListVersion = 31 });

        Assert.Contains("<input type=\"hidden\" name=\"listVersion\" value=\"31\" />", html);
    }

    [Fact]
    public async Task Partial_ShowsTheFollower_WithALabelledCheckbox_AndAPostFormToTheUnsubscribeRoute()
    {
        var html = await RenderPartialAsync(Followers());

        Assert.Contains(Email, html);
        Assert.Contains("Ann Example", html);
        Assert.Contains("2 November 2026 09:30", html);
        Assert.Matches(new Regex($"<input[^>]*name=\"subscriberIds\"[^>]*value=\"{FollowerId}\""), html);
        Assert.Contains("<label class=\"govuk-label govuk-checkboxes__label\" for=\"follower-0\"", html);
        Assert.Contains($"action=\"/admin/notifications/pages/{PageId}/unsubscribe\"", html);
        Assert.Contains("method=\"post\"", html);
        Assert.Contains("Unsubscribe selected", html);
        Assert.Contains($"name=\"returnUrl\" value=\"/admin/notifications/pages/{PageId}\"", html);
    }

    [Fact]
    public async Task Partial_MarksAFollowerWhoIsNotSignedIn()
    {
        var model = Followers() with
        {
            Rows = [new PageFollowerRow(FollowerId, Email, null, DateTime.UtcNow, SignedIn: false)]
        };

        var html = await RenderPartialAsync(model);

        Assert.Contains("Not signed in, confirmed by email", html);
        Assert.DoesNotContain("Not signed in, confirmed by email", await RenderPartialAsync(Followers()));
    }

    [Fact]
    public async Task Partial_LinksTheAddressToThePersonPageById_OnlyWhenAllowed()
    {
        var allowed = await RenderPartialAsync(Followers() with { CanOpenSubscribers = true });
        var denied = await RenderPartialAsync(Followers());

        Assert.Contains($"href=\"/admin/notifications/subscribers/{FollowerId}\">{Email}</a>", allowed);
        Assert.DoesNotContain("/admin/notifications/subscribers/", denied);
        Assert.Contains(Email, denied);
    }

    [Fact]
    public async Task Partial_NeverNestsForms()
    {
        var html = await RenderPartialAsync(Followers(total: 60, pageSize: 20));

        var depth = 0;
        foreach (Match tag in Regex.Matches(html, "</?form\\b"))
        {
            depth += tag.Value == "<form" ? 1 : -1;
            Assert.InRange(depth, 0, 1);
        }
        Assert.Equal(0, depth);
    }

    [Fact]
    public async Task Partial_FilterFormIsAGet_AndPagingLinksKeepTheFilterAndFragment()
    {
        var html = await RenderPartialAsync(Followers(total: 60, page: 2, pageSize: 20, filter: "ann"));

        Assert.Contains($"method=\"get\" action=\"/admin/notifications/pages/{PageId}#subscribers\"", html);
        Assert.Contains($"href=\"/admin/notifications/pages/{PageId}?q=ann&amp;page=3#subscribers\"", html);
        Assert.Contains($"href=\"/admin/notifications/pages/{PageId}?q=ann#subscribers\"", html);
    }

    [Fact]
    public async Task Partial_WithNoFollowers_SaysSo_AndOffersNoUnsubscribeButton()
    {
        var html = await RenderPartialAsync(Followers(total: 0));

        Assert.Contains("Nobody follows this page.", html);
        Assert.DoesNotContain("Unsubscribe selected", html);
    }

    [Fact]
    public async Task Partial_WithAFilterAndNoMatches_SaysNoFollowersMatch()
    {
        var html = await RenderPartialAsync(Followers(total: 0, filter: "zzz"));

        Assert.Contains("No followers match your filter.", html);
    }

    [Fact]
    public async Task Index_ListsPagesWithCounts_LinkedByIdAndTagsDeletedPages()
    {
        var html = await RazorPartialRenderer.RenderAsync("/Views/PageFollowerAdmin/Index.cshtml",
            new PageFollowerListViewModel
            {
                Rows = [new PageFollowerPageRow(PageId, "Attainment 8", "/attainment-8", 12, false),
                        new PageFollowerPageRow(Guid.NewGuid(), "Old page", null, 3, true)],
                Total = 2
            });

        Assert.Contains($"href=\"/admin/notifications/pages/{PageId}\"", html);
        Assert.Contains("Attainment 8", html);
        Assert.Contains(">12<", html);
        Assert.Contains("Deleted", html);
        Assert.Contains("Filter by page name", html);
        Assert.DoesNotContain('@', string.Join("", Regex.Matches(html, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value)));
    }

    [Fact]
    public async Task Detail_ShowsTheTitleAsTheH1_AndAnEditLinkUnlessDeleted()
    {
        var live = await RazorPartialRenderer.RenderAsync("/Views/PageFollowerAdmin/Detail.cshtml",
            new PageFollowerDetailViewModel
            {
                Page = new PageFollowerPageInfo(PageId, "Attainment 8", "/attainment-8", false, 1),
                Followers = Followers()
            });
        var deleted = await RazorPartialRenderer.RenderAsync("/Views/PageFollowerAdmin/Detail.cshtml",
            new PageFollowerDetailViewModel
            {
                Page = new PageFollowerPageInfo(PageId, "Old page", null, true, 1),
                Followers = Followers()
            });

        Assert.Contains("<h1 class=\"govuk-heading-l\">Attainment 8</h1>", live);
        Assert.Contains($"href=\"/admin/pages/{PageId}/edit\"", live);
        Assert.DoesNotContain("/edit\"", deleted);
        Assert.Contains("Deleted", deleted);
    }

    // ── The page editor's Subscribers tab panel ─────────────────────────────

    private static string EditUrl => $"/admin/pages/{PageId}/edit";

    private static PageFollowersTabModel Tab(bool canSee, int count = 1) => new()
    {
        PageId = PageId, Count = count, CanSeeFollowers = canSee,
        Followers = canSee
            ? Followers(total: 60, page: 2, pageSize: 20, filter: "ann") with
            {
                BaseUrl = EditUrl, Fragment = "#subscribers", FilterParam = "fq", PageParam = "fpage",
                ReturnUrl = $"{EditUrl}?fq=ann&fpage=2#subscribers"
            }
            : null
    };

    private static Task<string> RenderTabAsync(PageFollowersTabModel model) =>
        RazorPartialRenderer.RenderAsync("/Views/ContentPage/_SubscribersTab.cshtml", model);

    [Fact]
    public async Task Tab_WithPermission_ShowsTheList_AndUsesTheEditorsOwnQueryNames()
    {
        var html = await RenderTabAsync(Tab(canSee: true));

        Assert.Contains("id=\"subscribers\"", html);
        Assert.Contains(Email, html);
        Assert.Matches(new Regex("<input[^>]*id=\"page-followers-filter\"[^>]*name=\"fq\""), html);
        Assert.Contains($"method=\"get\" action=\"{EditUrl}#subscribers\"", html);
        Assert.Contains($"href=\"{EditUrl}?fq=ann&amp;fpage=3#subscribers\"", html);
        Assert.Contains($"href=\"{EditUrl}?fq=ann#subscribers\"", html);
        Assert.Contains($"name=\"returnUrl\" value=\"{EditUrl}?fq=ann&amp;fpage=2#subscribers\"", html);
        Assert.Contains($"action=\"/admin/notifications/pages/{PageId}/unsubscribe\"", html);
        Assert.DoesNotContain("You need the Subscribers permission", html);
    }

    [Fact]
    public async Task Tab_WithoutPermission_SaysSo_AndShowsNoPersonalData()
    {
        var html = await RenderTabAsync(Tab(canSee: false));

        Assert.Contains("id=\"subscribers\"", html);
        Assert.Contains("You need the Subscribers permission to see who follows this page.", html);
        Assert.DoesNotContain(Email, html);
        Assert.DoesNotContain("Unsubscribe selected", html);
        Assert.DoesNotContain("<form", html);
    }

    [Fact]
    public async Task Partial_ByDefault_UsesQAndPageAsItsQueryNames()
    {
        var html = await RenderPartialAsync(Followers(total: 60, page: 2, pageSize: 20, filter: "ann"));

        Assert.Matches(new Regex("<input[^>]*id=\"page-followers-filter\"[^>]*name=\"q\""), html);
        Assert.Contains("?q=ann&amp;page=3", html);
    }

    [Fact]
    public async Task Partial_ShowsTheDefaultListName_AndAFormToChangeIt_EvenWithNoFollowers()
    {
        var html = await RenderPartialAsync(Followers(total: 0) with
        {
            ListName = new PageListName("Changes to Attainment 8", false), CanRenameList = true
        });

        Assert.Contains("<strong>List name:</strong> Changes to Attainment 8", html);
        Assert.Contains("(default)", html);
        Assert.Contains($"action=\"/admin/notifications/pages/{PageId}/list-name\"", html);
        Assert.Contains("<label class=\"govuk-label\" for=\"page-list-name\">Change list name</label>", html);
        Assert.Matches(new Regex("<input[^>]*id=\"page-list-name\"[^>]*name=\"listName\"[^>]*value=\"\""), html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
    }

    [Fact]
    public async Task Partial_PutsACustomNameInTheField_AndNeverNestsTheListNameForm()
    {
        var html = await RenderPartialAsync(Followers(total: 60) with
        {
            ListName = new PageListName("KS4 followers", true), CanRenameList = true
        });

        Assert.DoesNotContain("(default)", html);
        Assert.Matches(new Regex("<input[^>]*id=\"page-list-name\"[^>]*value=\"KS4 followers\""), html);
        var depth = 0;
        foreach (Match tag in Regex.Matches(html, "</?form\\b"))
        {
            depth += tag.Value == "<form" ? 1 : -1;
            Assert.InRange(depth, 0, 1);
        }
        Assert.Equal(0, depth);
    }

    [Fact]
    public async Task Partial_ForADeletedPage_ShowsTheNameWithoutAForm()
    {
        var html = await RenderPartialAsync(Followers() with
        {
            ListName = new PageListName("Changes to Old page", false), CanRenameList = false
        });

        Assert.Contains("List name:", html);
        Assert.DoesNotContain("/list-name", html);
    }

    private static readonly Guid SendId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static NotificationSendSummary Send() => new()
    {
        Id = SendId, QueuedAtUtc = new DateTime(2026, 11, 3, 14, 5, 0, DateTimeKind.Utc),
        Subject = "Attainment 8 has changed", Kind = "PageChanged", SentBy = "an***@example.test",
        PageNodeId = PageId, PageTitle = "Attainment 8", RecipientCount = 12,
        Counts = new NotificationSendCounts(0, 0, 12, 0, 0, 0, new DeliveryBreakdown(10, 1, 1))
    };

    private static Task<string> RenderDetailAsync(
        bool canSeeSends, IReadOnlyList<NotificationSendSummary>? sends = null, int total = 0) =>
        RazorPartialRenderer.RenderAsync("/Views/PageFollowerAdmin/Detail.cshtml",
            new PageFollowerDetailViewModel
            {
                Page = new PageFollowerPageInfo(PageId, "Attainment 8", "/attainment-8", false, 1),
                Followers = Followers(), CanSeeSends = canSeeSends, RecentSends = sends ?? [], TotalSends = total
            });

    [Fact]
    public async Task Detail_ListsTheRecentSends_WithTheSameCellsAsTheSendHistory()
    {
        var html = await RenderDetailAsync(true, [Send()], 1);

        Assert.Contains("Emails sent about this page", html);
        Assert.Contains($"<a class=\"govuk-link\" href=\"/admin/notifications/sends/{SendId}\">Attainment 8 has changed", html);
        Assert.Contains("3 Nov 2026, 14:05", html);
        Assert.Contains("an***@example.test", html);
        Assert.Contains("10 delivered &#xB7; 1 failed &#xB7; 1 unknown", html);
        Assert.Contains("Page changed", html);
        Assert.Contains("Times are UTC.", html);
        Assert.Contains($"href=\"/admin/notifications/sends?pageId={PageId}\"", html);
        Assert.Contains("See all emails sent about this page", html);
    }

    [Fact]
    public async Task Detail_WithNoSends_ShowsTheEmptyMessage_AndNoTable()
    {
        var html = await RenderDetailAsync(true);

        Assert.Contains("No emails have been sent about this page.", html);
        Assert.DoesNotContain("Emails sent about this page</caption>", html);
    }

    [Fact]
    public async Task Detail_WithoutTheSendsGrant_HidesTheWholeSection()
    {
        var html = await RenderDetailAsync(false, [Send()], 1);

        Assert.DoesNotContain("Emails sent about this page", html);
        Assert.DoesNotContain("/admin/notifications/sends", html);
    }
}
