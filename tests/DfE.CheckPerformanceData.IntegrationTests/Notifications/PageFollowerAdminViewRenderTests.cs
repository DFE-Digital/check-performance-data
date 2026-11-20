using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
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
}
