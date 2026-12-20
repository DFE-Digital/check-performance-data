using DfE.CheckPerformanceData.Web.Startup;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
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
/// Renders the send history views through the real Razor view engine. Harness copied from
/// <c>MailingListAdminViewRenderTests</c>: a bare MVC host with no layout applied, because what is
/// worth pinning here is the markup itself — that no address ever appears in full, and that the
/// stop control and its no-JavaScript fallback are both present.
/// </summary>
public sealed class NotificationSendsViewRenderTests
{
    private static NotificationSendSummary Send(
        bool cancelled = false, int waiting = 3, int inFlight = 0, int sent = 5, string? ruleKey = "page-change") => new()
        {
            Id = Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "KS4 checking window: dates changed",
            Kind = "PageChanged", PageNodeId = Guid.NewGuid(), PageTitle = "KS4 guidance", PagePath = "ks4-guidance",
            RecipientCount = waiting + inFlight + sent,
            Counts = new NotificationSendCounts(waiting, inFlight, sent, 0, 0, 0, new DeliveryBreakdown(sent, 0, 0)),
            StoppedAtUtc = cancelled ? DateTime.UtcNow : null, StoppedBy = cancelled ? "admin@school.test" : null,
            RuleKey = ruleKey, RuleName = ruleKey is not null ? "Page change" : null
        };

    private static NotificationSendSummary DigestSend(int held = 0, int sent = 2) => new()
    {
        Id = Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "Your daily summary",
        Kind = "DailyDigest", RecipientCount = sent + held,
        Counts = new NotificationSendCounts(0, 0, sent, 0, 0, 0, new DeliveryBreakdown(sent, 0, 0), Held: held)
    };

    [Fact]
    public async Task Index_DigestRow_ShowsDailySummary_NoPageLink()
    {
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([DigestSend()], 1), CurrentPage = 1, TotalPages = 1,
            CanOpenPages = true, CanOpenTemplates = false
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("Daily summary", html);
        Assert.DoesNotContain("/admin/pages/", html);
        Assert.DoesNotContain("Page no longer exists", html);
    }

    [Fact]
    public async Task Index_ListWelcomeRow_NamesTheList()
    {
        var send = DigestSend() with { Kind = "ListWelcome", MailingListId = Guid.NewGuid(), MailingListName = "Autumn briefing" };
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([send], 1), CurrentPage = 1, TotalPages = 1,
            CanOpenPages = true, CanOpenTemplates = false
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("List welcome", html);
        Assert.Contains("Autumn briefing", html);
        Assert.DoesNotContain("Page no longer exists", html);
    }

    [Fact]
    public async Task Detail_HeldRows_ShowInASummary()
    {
        var send = DigestSend(held: 3, sent: 0) with
        {
            Kind = "PageChanged", PageNodeId = Guid.NewGuid(), PageTitle = "KS4 guidance", PagePath = "ks4"
        };
        var recipients = new NotificationRecipientPage(
            [new NotificationRecipientRow(
                Guid.NewGuid(), "j•••@s•••.test", "Skipped", NotificationRecipientStates.HeldForDigest, null, 0, null, null, null)],
            1);
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = recipients, Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 1, CanStop = false, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("In a summary email", html);
        Assert.Contains("3 emails", html);
    }

    [Fact]
    public async Task Detail_DigestSend_HasNoPageRow()
    {
        var model = new NotificationSendDetailViewModel
        {
            Send = DigestSend(), Recipients = new NotificationRecipientPage([], 0), Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 0, CanStop = false, PageSize = 20,
            CanOpenPages = true, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("Daily summary", html);
        Assert.DoesNotContain("Page no longer exists", html);
    }

    [Fact]
    public async Task Index_WithNoSends_ExplainsWhereSendsComeFrom()
    {
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([], 0), CurrentPage = 1, TotalPages = 0,
            CanOpenPages = false, CanOpenTemplates = false
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("No emails have been sent yet.", html);
    }

    [Fact]
    public async Task Index_ShowsEachSendsProgressTag()
    {
        var send = Send();
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([send], 1), CurrentPage = 1, TotalPages = 1,
            CanOpenPages = false, CanOpenTemplates = false
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("Sending", html);
        Assert.Contains(send.Subject, html);
    }

    [Fact]
    public async Task Detail_NeverRendersAFullAddress()
    {
        var send = Send(waiting: 0, inFlight: 0, sent: 1);
        var recipients = new NotificationRecipientPage(
            [new NotificationRecipientRow(
                Guid.NewGuid(), "j•••@s•••.test", "Sent", null, DeliveryOutcome.Delivered, 1, null, DateTime.UtcNow, null)],
            1);
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = recipients, Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 1, CanStop = false, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        // Razor HTML-encodes the bullet as a numeric entity, so the mask is checked for its
        // encoded form; what actually matters — that the raw address never appears — is asserted
        // directly against it.
        Assert.DoesNotContain("jane", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("j&#x2022;&#x2022;&#x2022;@s&#x2022;&#x2022;&#x2022;.test", html);
    }

    [Fact]
    public async Task Detail_StopButton_OpensAConfirmModal_AndHasANoScriptFallback()
    {
        var send = Send();
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = new NotificationRecipientPage([], 0), Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 0, CanStop = true, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("data-confirm-trigger=\"confirm-stop-send\"", html);
        Assert.Contains($"action=\"/admin/notifications/sends/{send.Id}/stop\"", html);
        Assert.Contains("<noscript>", html);
        Assert.Contains($"href=\"/admin/notifications/sends/{send.Id}/stop\"", html);
        Assert.Contains("__RequestVerificationToken", html);
    }

    // Stopping also removes the held changes from the summary emails, so the pop-up says so.
    [Fact]
    public async Task Detail_StopConfirmation_CountsTheHeldChangesToo()
    {
        var send = new NotificationSendSummary
        {
            Id = Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "KS4 checking window: dates changed",
            Kind = "PageChanged", PageNodeId = Guid.NewGuid(), PageTitle = "KS4 guidance", PagePath = "ks4-guidance",
            RecipientCount = 4,
            Counts = new NotificationSendCounts(0, 0, 0, 0, 0, 0, new DeliveryBreakdown(0, 0, 0), Held: 4, HeldWaiting: 4)
        };
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = new NotificationRecipientPage([], 0), Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 0, CanStop = true, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("4 changes waiting for a summary email will be left out of it", html);
    }

    [Fact]
    public async Task Detail_SaysSentEmailsCannotBeRecalled()
    {
        var send = Send(waiting: 0, inFlight: 0, sent: 5);
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = new NotificationRecipientPage([], 0), Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 0, CanStop = false, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("cannot be recalled", html);
    }

    [Fact]
    public async Task Detail_StoppedSend_ShowsWhoStoppedItAndWhen_AndOffersNoStop()
    {
        var send = Send(cancelled: true);
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = new NotificationRecipientPage([], 0), Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 0, CanStop = false, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("admin@school.test", html);
        Assert.DoesNotContain("data-confirm-trigger=\"confirm-stop-send\"", html);
    }

    [Fact]
    public async Task Detail_PagerText_ReflectsPageSizeAndCurrentPage()
    {
        var send = Send(waiting: 0, inFlight: 0, sent: 45);
        var rows = Enumerable.Range(0, 5)
            .Select(i => new NotificationRecipientRow(
                Guid.NewGuid(), $"a{i}•••@s•••.test", "Sent", null, DeliveryOutcome.Delivered, 1, null, DateTime.UtcNow, null))
            .ToList();
        var model = new NotificationSendDetailViewModel
        {
            Send = send, Recipients = new NotificationRecipientPage(rows, 45), Filter = RecipientStateFilter.All,
            CurrentPage = 3, TotalPages = 3, CanStop = false, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("Showing 41&ndash;45 of 45", html);
    }

    [Fact]
    public async Task Detail_FailedRowWithANextAttempt_NeverShowsRetryingAfter_OnlyAPendingRowDoes()
    {
        var send = Send(waiting: 1, inFlight: 0, sent: 0);
        var failedWithNextAttempt = new NotificationRecipientRow(
            Guid.NewGuid(), "f•••@s•••.test", "Failed", null, DeliveryOutcome.PermanentFailure, 3, "Rejected",
            null, DateTime.UtcNow.AddMinutes(10));
        var pendingWithNextAttempt = new NotificationRecipientRow(
            Guid.NewGuid(), "p•••@s•••.test", "Pending", null, null, 1, null, null, DateTime.UtcNow.AddMinutes(10));
        var model = new NotificationSendDetailViewModel
        {
            Send = send,
            Recipients = new NotificationRecipientPage([failedWithNextAttempt, pendingWithNextAttempt], 2),
            Filter = RecipientStateFilter.All, CurrentPage = 1, TotalPages = 1, CanStop = true, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains("Retrying after", html);
        // A Failed row's cell renders "—" (the fallback), never "Retrying after" — only a Pending
        // row's NextAttemptAtUtc is a promise to try again; a Failed row's is stale scheduling
        // data left over from before it gave up.
        var retryingCount = System.Text.RegularExpressions.Regex.Matches(html, "Retrying after").Count;
        Assert.Equal(1, retryingCount);
    }

    private static NotificationSendsIndexViewModel FilterModel(
        Guid? selected, int total = 1, int currentPage = 1, int totalPages = 1, params NotificationSendPageOption[] options) => new()
        {
            Page = new NotificationSendPage(total == 0 ? [] : [Send()], total),
            CurrentPage = currentPage, TotalPages = totalPages,
            CanOpenPages = false, CanOpenTemplates = false,
            PageFilterId = selected, PageOptions = options
        };

    [Fact]
    public async Task Index_PageFilter_OffersAllPagesAndEachPage_WithDeletedOnesLabelled()
    {
        var live = Guid.NewGuid();
        var gone = Guid.NewGuid();
        var model = FilterModel(null, 1, 1, 1,
            new NotificationSendPageOption(live, "KS4 guidance", false),
            new NotificationSendPageOption(gone, "Old page", true));

        var html = await RenderAsync("Index", model);

        Assert.Contains("<form", html);
        Assert.Contains("method=\"get\"", html);
        Assert.Contains("name=\"pageId\"", html);
        Assert.Contains(">All pages</option>", html);
        Assert.Contains($"value=\"{live}\"", html);
        Assert.Contains("KS4 guidance</option>", html);
        Assert.Contains("Old page (deleted)</option>", html);
        Assert.Contains(">Filter", html);
        Assert.DoesNotContain("for this page", html);
    }

    [Fact]
    public async Task Index_PageFilter_MarksTheChosenPageSelected_AndShowsTheCount()
    {
        var live = Guid.NewGuid();
        var model = FilterModel(live, 3, 1, 1, new NotificationSendPageOption(live, "KS4 guidance", false));

        var html = await RenderAsync("Index", model);

        Assert.Matches("value=\"" + live + "\"\\s+selected", html);
        Assert.Contains("3 sends for this page", html);
    }

    [Fact]
    public async Task Index_PageFilter_OneSend_UsesTheSingularCount()
    {
        var live = Guid.NewGuid();
        var model = FilterModel(live, 1, 1, 1, new NotificationSendPageOption(live, "KS4 guidance", false));

        var html = await RenderAsync("Index", model);

        Assert.Contains("1 send for this page", html);
    }

    [Fact]
    public async Task Index_PageFilter_KeepsThePageIdInThePagerLinks()
    {
        var live = Guid.NewGuid();
        var model = FilterModel(live, 60, 1, 3, new NotificationSendPageOption(live, "KS4 guidance", false));

        var html = await RenderAsync("Index", model);

        Assert.Contains($"/admin/notifications/sends?pageId={live}&amp;page=2", html);
    }

    [Fact]
    public async Task Index_PageFilter_KeepsThePageIdInTheLinkToEachSend()
    {
        var live = Guid.NewGuid();
        var model = FilterModel(live, 1, 1, 1, new NotificationSendPageOption(live, "KS4 guidance", false));

        var html = await RenderAsync("Index", model);

        Assert.Matches($"href=\"/admin/notifications/sends/[0-9a-f-]{{36}}\\?pageId={live}\"", html);
    }

    [Fact]
    public async Task Index_NoPageFilter_LinksToEachSendWithoutAPageId()
    {
        var model = FilterModel(null, 1, 1, 1);

        var html = await RenderAsync("Index", model);

        Assert.Matches("href=\"/admin/notifications/sends/[0-9a-f-]{36}\"", html);
    }

    [Fact]
    public async Task Index_PageFilter_WithNoSends_ShowsAFilterEmptyState_AndStillShowsTheFilter()
    {
        var live = Guid.NewGuid();
        var model = FilterModel(live, 0, 1, 0, new NotificationSendPageOption(live, "KS4 guidance", false));

        var html = await RenderAsync("Index", model);

        Assert.Contains("No emails have been sent about this page.", html);
        Assert.DoesNotContain("No emails have been sent yet.", html);
        Assert.Contains("name=\"pageId\"", html);
    }

    [Fact]
    public async Task Index_UnfilteredLinksOmitThePageId()
    {
        var model = FilterModel(null, 60, 1, 3);

        var html = await RenderAsync("Index", model);

        Assert.Contains("/admin/notifications/sends?page=2", html);
        Assert.DoesNotContain("pageId=", html);
    }

    [Fact]
    public void Detail_HistoryUrl_KeepsThePageFilter_WhenThereIsOne()
    {
        var live = Guid.NewGuid();
        var model = DetailModel(live);

        Assert.Equal($"/admin/notifications/sends?pageId={live}", model.HistoryUrl);
        Assert.Equal("/admin/notifications/sends", DetailModel(null).HistoryUrl);
    }

    private static NotificationSendDetailViewModel DetailModel(Guid? pageFilter) => new()
    {
        Send = Send(), Recipients = new NotificationRecipientPage([], 0), Filter = RecipientStateFilter.All,
        CurrentPage = 1, TotalPages = 1, CanStop = false, PageSize = 20,
        CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false,
        PageFilterId = pageFilter
    };

    [Fact]
    public async Task Index_PageChangeKind_RendersAsPageChanged()
    {
        var send = Send();
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([send], 1), CurrentPage = 1, TotalPages = 1,
            CanOpenPages = false, CanOpenTemplates = false
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("Page changed", html);
    }

    [Fact]
    public async Task Detail_RecipientsPane_IsAKeyboardReachableScrollRegion()
    {
        var send = Send(waiting: 0, inFlight: 0, sent: 1);
        var model = new NotificationSendDetailViewModel
        {
            Send = send,
            Recipients = new NotificationRecipientPage(
                [new NotificationRecipientRow(
                    Guid.NewGuid(), "j•••@s•••.test", "Sent", null, DeliveryOutcome.Delivered, 1, null, DateTime.UtcNow, null)],
                1),
            Filter = RecipientStateFilter.All, CurrentPage = 1, TotalPages = 1, CanStop = false, PageSize = 20,
            CanOpenPages = false, CanOpenTemplates = false, CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RenderAsync("Detail", model);

        Assert.Contains(
            "class=\"moj-scrollable-pane moj-scrollable-pane--contained\" role=\"region\" tabindex=\"0\" " +
            "aria-label=\"Recipients of this send\"",
            html);
    }

    [Fact]
    public async Task Index_SendsTable_IsAKeyboardReachableScrollRegion()
    {
        var send = Send();
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([send], 1), CurrentPage = 1, TotalPages = 1,
            CanOpenPages = false, CanOpenTemplates = false
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains(
            "class=\"moj-scrollable-pane moj-scrollable-pane--contained\" role=\"region\" tabindex=\"0\" " +
            "aria-label=\"Emails sent to subscribers\"",
            html);
    }

    [Fact]
    public async Task ConfirmStop_RepeatsTheFiguresAndPostsWithAnAntiforgeryToken()
    {
        var send = Send();
        var model = new NotificationSendStopViewModel { Send = send };

        var html = await RenderAsync("ConfirmStop", model);

        Assert.Contains(send.Counts.Waiting.ToString(), html);
        Assert.Contains($"action=\"/admin/notifications/sends/{send.Id}/stop\"", html);
        Assert.Contains("__RequestVerificationToken", html);
    }

    [Fact]
    public async Task ConfirmStop_ASendOfHeldChanges_ShowsWhatWaitsForASummary()
    {
        var send = Send(waiting: 0, sent: 0) with
        {
            Counts = new NotificationSendCounts(0, 0, 0, 0, 0, 0, new DeliveryBreakdown(0, 0, 0), Held: 7, HeldWaiting: 7)
        };
        var model = new NotificationSendStopViewModel { Send = send };

        var html = await RenderAsync("ConfirmStop", model);

        Assert.Matches(@"Waiting for a summary email</dt>\s*<dd class=""govuk-summary-list__value"">7</dd>", html);
    }

    [Fact]
    public async Task ConfirmStop_ASendWithNoHeldChanges_HasNoSummaryRow()
    {
        var html = await RenderAsync("ConfirmStop", new NotificationSendStopViewModel { Send = Send() });

        Assert.DoesNotContain("Waiting for a summary email", html);
    }

    private static async Task<string> RenderAsync(string viewName, object model)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(NotificationSendsController).Assembly);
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
        routeData.Values["controller"] = "NotificationSends";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, viewName, isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate {viewName} view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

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
