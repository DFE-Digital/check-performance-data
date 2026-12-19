using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// A deleted page keeps its title next to the "Deleted" tag on the send-history index, rather than
// dropping it, and the recipients filter on the drill-in is a single form group, not one nested
// inside another.
public sealed class NotificationSendHistoryRenderTests
{
    private const string IndexPath = "/Views/NotificationSends/Index.cshtml";
    private const string DetailPath = "/Views/NotificationSends/Detail.cshtml";

    private static NotificationSendSummary Summary(
        bool pageDeleted = false, string? pageTitle = null, Guid? pageNodeId = null) => new()
    {
        Id = Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "Test subject", Kind = "PageChanged",
        PageNodeId = pageNodeId, PageTitle = pageTitle, PageDeleted = pageDeleted, RecipientCount = 1,
        Counts = new NotificationSendCounts(0, 0, 1, 0, 0, 0, new DeliveryBreakdown(1, 0, 0))
    };

    [Fact]
    public async Task Index_ForADeletedPage_KeepsTheTitleAlongsideTheDeletedTag()
    {
        var summary = Summary(pageDeleted: true, pageTitle: "A page that was later deleted");
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([summary], 1),
            CurrentPage = 1, TotalPages = 1, CanOpenPages = false, CanOpenTemplates = false
        };

        var html = await RazorPartialRenderer.RenderAsync(IndexPath, model);

        Assert.Contains("A page that was later deleted", html);
        Assert.Contains("Deleted</strong>", html);
    }

    [Fact]
    public async Task Index_MapsThePageChangedKindToItsGdsLabel()
    {
        var model = new NotificationSendsIndexViewModel
        {
            Page = new NotificationSendPage([Summary()], 1),
            CurrentPage = 1, TotalPages = 1, CanOpenPages = false, CanOpenTemplates = false
        };

        var html = await RazorPartialRenderer.RenderAsync(IndexPath, model);

        Assert.Contains("Page changed", html);
        Assert.DoesNotContain(">PageChanged<", html);
    }

    [Fact]
    public async Task Detail_TheRecipientsFilterForm_IsNotANestedFormGroup()
    {
        var model = new NotificationSendDetailViewModel
        {
            Send = Summary(),
            Recipients = new NotificationRecipientPage([], 0),
            Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 1, PageSize = 50,
            CanStop = false, CanOpenPages = false, CanOpenTemplates = false,
            CanOpenRules = false, CanOpenSuppressions = false
        };

        var html = await RazorPartialRenderer.RenderAsync(DetailPath, model);

        var formStart = html.IndexOf("<form method=\"get\"", StringComparison.Ordinal);
        var formEnd = html.IndexOf("</form>", formStart, StringComparison.Ordinal);
        Assert.True(formStart >= 0 && formEnd > formStart, "Expected to find the recipients filter form.");
        var formBody = html[formStart..formEnd];

        var formGroupCount = System.Text.RegularExpressions.Regex.Matches(formBody, "govuk-form-group").Count;
        Assert.Equal(1, formGroupCount);
    }

    [Fact]
    public async Task Index_LinksEachSendToItsEmailLogEntries_ByTheSendId_WhenAllowed()
    {
        var summary = Summary();
        NotificationSendsIndexViewModel Model(bool allowed) => new()
        {
            Page = new NotificationSendPage([summary], 1),
            CurrentPage = 1, TotalPages = 1, CanOpenPages = false, CanOpenTemplates = false,
            CanOpenEmailLog = allowed
        };

        var allowedHtml = await RazorPartialRenderer.RenderAsync(IndexPath, Model(true));
        var deniedHtml = await RazorPartialRenderer.RenderAsync(IndexPath, Model(false));

        Assert.Contains($"href=\"/admin/notifications/email-log?q={summary.Id}\"", allowedHtml);
        Assert.Contains("for the send \"Test subject\"</span>", allowedHtml);
        Assert.DoesNotContain("/admin/notifications/email-log", deniedHtml);
    }

    [Fact]
    public async Task Detail_LinksToTheEmailLogEntriesOfTheSend_WhenAllowed()
    {
        var send = Summary();
        NotificationSendDetailViewModel Model(bool allowed) => new()
        {
            Send = send,
            Recipients = new NotificationRecipientPage([], 0),
            Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 1, PageSize = 50,
            CanStop = false, CanOpenPages = false, CanOpenTemplates = false,
            CanOpenRules = false, CanOpenSuppressions = false, CanOpenEmailLog = allowed
        };

        var allowedHtml = await RazorPartialRenderer.RenderAsync(DetailPath, Model(true));
        var deniedHtml = await RazorPartialRenderer.RenderAsync(DetailPath, Model(false));

        Assert.Contains($"href=\"/admin/notifications/email-log?q={send.Id}\"", allowedHtml);
        Assert.DoesNotContain("/admin/notifications/email-log", deniedHtml);
    }

    // After the retention purge the counts read zero. The drill-in says the details went, on which
    // date, instead of showing zero delivered.
    [Fact]
    public async Task Detail_ForAPurgedSend_SaysTheRecipientDetailsWereDeleted_InsteadOfTheCounts()
    {
        NotificationSendDetailViewModel Model(DateTime? purgedAtUtc) => new()
        {
            Send = Summary() with { RecipientsPurgedAtUtc = purgedAtUtc },
            Recipients = new NotificationRecipientPage([], 0),
            Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 1, PageSize = 50,
            CanStop = false, CanOpenPages = false, CanOpenTemplates = false,
            CanOpenRules = false, CanOpenSuppressions = false, CanOpenEmailLog = false
        };

        var purgedHtml = await RazorPartialRenderer.RenderAsync(
            DetailPath, Model(new DateTime(2027, 3, 4, 2, 0, 0, DateTimeKind.Utc)));
        var keptHtml = await RazorPartialRenderer.RenderAsync(DetailPath, Model(null));

        Assert.Contains("Recipient details deleted on 4 Mar 2027 (UTC)", purgedHtml);
        Assert.DoesNotContain("1 delivered", purgedHtml);
        Assert.DoesNotContain("Recipient details deleted", keptHtml);
        Assert.Contains("1 delivered", keptHtml);
    }

    // An email whose sent mark could not be saved stays "being sent" until its lease ends. Then the
    // service asks GOV.UK Notify about it before it sends again. The page says why it can wait.
    [Fact]
    public async Task Detail_WhileEmailsAreBeingSent_SaysOneCanShowAsSendingForAFewMinutes()
    {
        const string hint = "An email can show as being sent for a few minutes while the service checks with GOV.UK Notify.";
        NotificationSendDetailViewModel Model(int inFlight) => new()
        {
            Send = Summary() with
            {
                Counts = new NotificationSendCounts(0, inFlight, 1, 0, 0, 0, new DeliveryBreakdown(1, 0, 0))
            },
            Recipients = new NotificationRecipientPage([], 0),
            Filter = RecipientStateFilter.All,
            CurrentPage = 1, TotalPages = 1, PageSize = 50,
            CanStop = false, CanOpenPages = false, CanOpenTemplates = false,
            CanOpenRules = false, CanOpenSuppressions = false, CanOpenEmailLog = false
        };

        var sendingHtml = await RazorPartialRenderer.RenderAsync(DetailPath, Model(inFlight: 1));
        var finishedHtml = await RazorPartialRenderer.RenderAsync(DetailPath, Model(inFlight: 0));

        Assert.Contains(hint, sendingHtml);
        Assert.DoesNotContain(hint, finishedHtml);
    }
}
