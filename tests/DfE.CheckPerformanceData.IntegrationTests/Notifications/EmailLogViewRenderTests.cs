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
/// Renders the email log views through the real Razor view engine, with no layout applied (the
/// same harness as <c>NotificationSendsViewRenderTests</c>). What is pinned here is the markup: a
/// status tag per row, a resend button only where a resend is possible, action text that names its
/// row for screen readers, and an email body that is shown as text and never as HTML.
/// </summary>
public sealed class EmailLogViewRenderTests
{
    private static EmailLogEntryView Entry(
        EmailLogOutcome outcome = EmailLogOutcome.NotSent, DateTime? resentAtUtc = null,
        string templateKey = "Generic", EmailLogSource source = EmailLogSource.Module,
        IReadOnlyDictionary<string, string?>? personalisation = null, Guid? resendOfId = null) => new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = new DateTime(2026, 7, 1, 12, 30, 0, DateTimeKind.Utc),
            Source = source,
            TemplateKey = templateKey,
            Recipient = "head@school.test",
            Subject = "Confirm your email address",
            TemplateId = "tmpl-1",
            Personalisation = personalisation ?? new Dictionary<string, string?>
            {
                ["subject"] = "Confirm your email address",
                ["body"] = "Hello <script>alert(1)</script> there"
            },
            Outcome = outcome,
            OutcomeDetail = outcome == EmailLogOutcome.Sent ? null : "Sending emails is switched off.",
            NotifyMessageId = outcome == EmailLogOutcome.Sent ? "notify-123" : null,
            ResentAtUtc = resentAtUtc,
            ResentBy = resentAtUtc is null ? null : "lead@education.gov.uk",
            ResendOfId = resendOfId
        };

    private static EmailLogIndexViewModel IndexOf(params EmailLogEntryView[] entries) => new()
    {
        Page = new EmailLogPage(entries, entries.Length),
        Status = "",
        CurrentPage = 1,
        TotalPages = entries.Length == 0 ? 0 : 1,
        CanManage = true
    };

    [Fact]
    public async Task Index_WithNoRows_SaysSo()
    {
        var html = await RenderAsync("Index", IndexOf());

        Assert.Contains("No emails have been logged", html);
    }

    [Fact]
    public async Task Index_ShowsATagPerOutcome_InUtc_WithTheReasonAsHint()
    {
        var html = await RenderAsync("Index", IndexOf(
            Entry(EmailLogOutcome.Sent), Entry(EmailLogOutcome.NotSent), Entry(EmailLogOutcome.Failed)));

        Assert.Contains("govuk-tag--green", html);
        Assert.Contains("govuk-tag--grey", html);
        Assert.Contains("govuk-tag--red", html);
        Assert.Contains("Sending emails is switched off.", html);
        // Admin pages show the stored UTC time.
        Assert.Contains("1 Jul 2026 12:30 UTC", html);
    }

    [Fact]
    public async Task Index_WithoutTheManageGrant_HidesResendAndDelete_ButStillListsTheRow()
    {
        var entry = Entry(EmailLogOutcome.Sent);
        var model = IndexOf(entry);
        var html = await RenderAsync("Index", new EmailLogIndexViewModel
        {
            Page = model.Page, Status = "", CurrentPage = 1, TotalPages = 1, CanManage = false
        });

        Assert.Contains($"/admin/notifications/email-log/{entry.Id}", html);
        Assert.DoesNotContain("/resend", html);
        Assert.DoesNotContain("/delete", html);
    }

    [Fact]
    public async Task Detail_WithoutTheManageGrant_HidesResendAndDelete()
    {
        var entry = Entry(EmailLogOutcome.Sent);

        var html = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = entry, CanManage = false });

        Assert.DoesNotContain("/resend", html);
        Assert.DoesNotContain("/delete", html);
        Assert.DoesNotContain("Resend this email", html);
    }

    [Fact]
    public async Task Index_OffersResend_ForEveryRow_IncludingSentAndAlreadyResent()
    {
        var notSent = Entry(EmailLogOutcome.NotSent);
        var sent = Entry(EmailLogOutcome.Sent);
        var alreadyResent = Entry(EmailLogOutcome.Failed, resentAtUtc: DateTime.UtcNow);

        var html = await RenderAsync("Index", IndexOf(notSent, sent, alreadyResent));

        Assert.Contains($"action=\"/admin/notifications/email-log/{notSent.Id}/resend\"", html);
        Assert.Contains($"action=\"/admin/notifications/email-log/{sent.Id}/resend\"", html);
        Assert.Contains($"action=\"/admin/notifications/email-log/{alreadyResent.Id}/resend\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains($"href=\"/admin/notifications/email-log/{sent.Id}/delete\"", html);
    }

    [Fact]
    public async Task Index_ShowsTheSearchBoxWithItsValue_AndCarriesItInRowForms()
    {
        var entry = Entry(EmailLogOutcome.Sent);
        var model = new EmailLogIndexViewModel
        {
            Page = new EmailLogPage([entry], 1), Status = "", Search = "head@school", CurrentPage = 1, TotalPages = 1, CanManage = true
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("Search by email address, subject or content", html);
        Assert.Contains("name=\"q\"", html);
        Assert.Contains("value=\"head@school\"", html);
        Assert.Contains("1 email matches your search.", html);
        Assert.Contains("name=\"q\" value=\"head@school\"", html);
        Assert.Contains($"href=\"/admin/notifications/email-log/{entry.Id}?q=head%40school\"", html);
    }

    [Fact]
    public async Task Index_SearchWithNoMatches_SaysSo()
    {
        var model = new EmailLogIndexViewModel
        {
            Page = new EmailLogPage([], 0), Status = "", Search = "zzz", CurrentPage = 1, TotalPages = 0
        };

        var html = await RenderAsync("Index", model);

        Assert.Contains("No emails match your search.", html);
    }

    [Fact]
    public async Task Index_TagsAResendAsOne()
    {
        var html = await RenderAsync("Index", IndexOf(Entry(EmailLogOutcome.Sent, resendOfId: Guid.NewGuid())));

        Assert.Contains(">Resend</strong>", html);
    }

    [Fact]
    public async Task Index_DoesNotTagAFirstSend()
    {
        var html = await RenderAsync("Index", IndexOf(Entry(EmailLogOutcome.Sent)));

        Assert.DoesNotContain(">Resend</strong>", html);
    }

    [Fact]
    public async Task Detail_OfAResend_LinksToTheOriginal()
    {
        var original = Entry(EmailLogOutcome.Sent);
        var resend = Entry(EmailLogOutcome.Sent, resendOfId: original.Id);

        var html = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = resend, Original = original });

        Assert.Contains("Resend of", html);
        Assert.Contains($"href=\"/admin/notifications/email-log/{original.Id}\"", html);
    }

    [Fact]
    public async Task Detail_OfAResendWhoseOriginalIsGone_SaysSo()
    {
        var resend = Entry(EmailLogOutcome.Sent, resendOfId: Guid.NewGuid());

        var html = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = resend, OriginalDeleted = true });

        Assert.Contains("The original entry has been deleted", html);
    }

    [Fact]
    public async Task Detail_OfASentRow_OffersResend()
    {
        var entry = Entry(EmailLogOutcome.Sent);

        var html = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = entry, CanManage = true });

        Assert.Contains($"action=\"/admin/notifications/email-log/{entry.Id}/resend\"", html);
    }

    [Fact]
    public async Task Index_ActionsNameTheirRowForScreenReaders()
    {
        var html = await RenderAsync("Index", IndexOf(Entry()));

        Assert.Contains(
            "<span class=\"govuk-visually-hidden\"> email to head@school.test on 1 Jul 2026 12:30 UTC</span>", html);
    }

    [Fact]
    public async Task Index_TableIsAKeyboardReachableScrollRegion()
    {
        var html = await RenderAsync("Index", IndexOf(Entry()));

        Assert.Contains(
            "class=\"moj-scrollable-pane moj-scrollable-pane--contained\" role=\"region\" tabindex=\"0\" " +
            "aria-label=\"Emails the service has tried to send\"",
            html);
    }

    [Fact]
    public async Task Detail_ShowsAGenericBodyAsText_NeverAsHtml()
    {
        var entry = Entry();
        var html = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = entry, CanManage = true });

        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("tmpl-1", html);
        Assert.Contains($"action=\"/admin/notifications/email-log/{entry.Id}/resend\"", html);
    }

    [Fact]
    public async Task Detail_ListsAJourneyEmailsPersonalisation_AndWhoResentIt()
    {
        var entry = Entry(
            EmailLogOutcome.NotSent, resentAtUtc: DateTime.UtcNow, templateKey: "SubmissionConfirmed",
            source: EmailLogSource.Journey,
            personalisation: new Dictionary<string, string?> { ["school_name"] = "Hilltop Academy", ["urn"] = "100001" });

        var html = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = entry, CanManage = true });

        Assert.Contains("school_name", html);
        Assert.Contains("Hilltop Academy", html);
        Assert.Contains("lead@education.gov.uk", html);
        Assert.Contains("Journey email", html);
        Assert.Contains("/resend\"", html);
    }

    private static readonly Guid SubscriberId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static EmailLogEntryView WithReference(EmailLogEntryView entry, string reference) =>
        entry with { ClientReference = reference };

    [Fact]
    public async Task Index_LinksTheRecipientToThePersonPage_ByIdAndNeverByAddress()
    {
        var model = IndexOf(Entry());
        var html = await RenderAsync("Index", new EmailLogIndexViewModel
        {
            Page = model.Page, Status = "", CurrentPage = 1, TotalPages = 1,
            CanOpenSubscribers = true,
            SubscriberIds = new Dictionary<string, Guid> { ["head@school.test"] = SubscriberId }
        });

        Assert.Contains($"href=\"/admin/notifications/subscribers/{SubscriberId}\"", html);
        Assert.DoesNotContain("href=\"/admin/notifications/subscribers/head", html);
    }

    [Fact]
    public async Task Index_DoesNotLinkTheRecipient_WhenTheViewerCannotOpenSubscribers_OrNoSubscriberExists()
    {
        var page = IndexOf(Entry()).Page;
        var noGrant = await RenderAsync("Index", new EmailLogIndexViewModel
        {
            Page = page, Status = "", CurrentPage = 1, TotalPages = 1, CanOpenSubscribers = false,
            SubscriberIds = new Dictionary<string, Guid> { ["head@school.test"] = SubscriberId }
        });
        var noSubscriber = await RenderAsync("Index", new EmailLogIndexViewModel
        {
            Page = page, Status = "", CurrentPage = 1, TotalPages = 1, CanOpenSubscribers = true
        });

        Assert.DoesNotContain("/admin/notifications/subscribers/", noGrant);
        Assert.DoesNotContain("/admin/notifications/subscribers/", noSubscriber);
    }

    [Fact]
    public async Task Index_LabelsEachRowByWhatItIs_AndLinksAPageChangeRowToItsSend()
    {
        var sendId = Guid.NewGuid();
        var page = new EmailLogPage(
        [
            WithReference(Entry(), "list-signup-confirmation"),
            WithReference(Entry(), "admin-test-email"),
            WithReference(Entry(), sendId.ToString())
        ], 3);

        var html = await RenderAsync("Index", new EmailLogIndexViewModel
        {
            Page = page, Status = "", CurrentPage = 1, TotalPages = 1, CanOpenSends = true
        });

        Assert.Contains("Mailing list confirmation", html);
        Assert.Contains("Test email", html);
        Assert.Contains("Page change", html);
        Assert.Contains($"href=\"/admin/notifications/sends/{sendId}\"", html);
    }

    [Fact]
    public async Task Index_DoesNotLinkTheSend_WhenTheViewerCannotOpenSends()
    {
        var sendId = Guid.NewGuid();
        var html = await RenderAsync("Index", new EmailLogIndexViewModel
        {
            Page = new EmailLogPage([WithReference(Entry(), sendId.ToString())], 1),
            Status = "", CurrentPage = 1, TotalPages = 1, CanOpenSends = false
        });

        Assert.DoesNotContain("/admin/notifications/sends/", html);
    }

    [Fact]
    public async Task Detail_LinksTheRecipientAndTheSend_AndShowsTheLabel()
    {
        var sendId = Guid.NewGuid();
        var html = await RenderAsync("Detail", new EmailLogDetailViewModel
        {
            Entry = WithReference(Entry(), sendId.ToString()),
            CanOpenSubscribers = true, SubscriberId = SubscriberId, CanOpenSends = true
        });

        Assert.Contains($"href=\"/admin/notifications/subscribers/{SubscriberId}\"", html);
        Assert.Contains($"href=\"/admin/notifications/sends/{sendId}\"", html);
        Assert.Contains("Page change", html);
    }

    [Fact]
    public async Task Detail_WithoutGrants_ShowsNoLinks()
    {
        var html = await RenderAsync("Detail", new EmailLogDetailViewModel
        {
            Entry = WithReference(Entry(), Guid.NewGuid().ToString()),
            CanOpenSubscribers = false, SubscriberId = SubscriberId, CanOpenSends = false
        });

        Assert.DoesNotContain("/admin/notifications/subscribers/", html);
        Assert.DoesNotContain("/admin/notifications/sends/", html);
    }

    [Fact]
    public async Task ConfirmDelete_PostsToTheDeleteActionWithAnAntiforgeryToken()
    {
        var entry = Entry();
        var html = await RenderAsync("ConfirmDelete", new EmailLogDetailViewModel { Entry = entry, Status = "failed" });

        Assert.Contains($"action=\"/admin/notifications/email-log/{entry.Id}/delete\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("name=\"status\" value=\"failed\"", html);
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
                        .AddApplicationPart(typeof(EmailLogController).Assembly);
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
        routeData.Values["controller"] = "EmailLog";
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

    [Fact]
    public async Task Index_SubjectLinksToTheEntry_AndKeepsTheViewLink()
    {
        var entry = Entry(EmailLogOutcome.Sent);

        var html = await RenderAsync("Index", IndexOf(entry));

        var href = $"/admin/notifications/email-log/{entry.Id}";
        Assert.Matches(
            $"<a class=\"govuk-link\" href=\"{href}[^\"]*\">Confirm your email address<span class=\"govuk-visually-hidden\"> email to head@school.test on 1 Jul 2026 12:30 UTC</span></a>",
            html);
        Assert.Contains(">View<span class=\"govuk-visually-hidden\">", html);
    }

    [Fact]
    public async Task Index_ShowsSentBy_MaskedForAnAddress_AndAutomaticWhenNull()
    {
        var byAdmin = Entry(EmailLogOutcome.Sent) with { SentBy = "jane.admin@education.gov.uk" };
        var byName = Entry(EmailLogOutcome.Sent) with { SentBy = "Jane Admin" };
        var automatic = Entry(EmailLogOutcome.Sent);

        var html = await RenderAsync("Index", IndexOf(byAdmin, byName, automatic));

        Assert.Contains(">Sent by</th>", html);
        Assert.Contains(System.Text.Encodings.Web.HtmlEncoder.Default.Encode("j•••@e•••.uk"), html);
        Assert.DoesNotContain("jane.admin@education.gov.uk", html);
        Assert.Contains("Jane Admin", html);
        Assert.Contains("Service (automatic)", html);
    }

    [Fact]
    public async Task Detail_ShowsSentBy_MaskedForAnAddress_AndAutomaticWhenNull()
    {
        var admin = await RenderAsync("Detail", new EmailLogDetailViewModel
        {
            Entry = Entry(EmailLogOutcome.Sent) with { SentBy = "jane.admin@education.gov.uk" }
        });
        var automatic = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = Entry(EmailLogOutcome.Sent) });

        Assert.Contains("Sent by", admin);
        Assert.Contains(System.Text.Encodings.Web.HtmlEncoder.Default.Encode("j•••@e•••.uk"), admin);
        Assert.DoesNotContain("jane.admin@education.gov.uk", admin);
        Assert.Contains("Service (automatic)", automatic);
    }

    [Fact]
    public async Task Index_ShowsADeliveryColumn_WithTheTextForEachState()
    {
        var html = await RenderAsync("Index", IndexOf(
            Entry(EmailLogOutcome.Sent) with { DeliveryStatus = "delivered" },
            Entry(EmailLogOutcome.Sent) with { DeliveryStatus = "permanent-failure" },
            Entry(EmailLogOutcome.Sent),
            Entry(EmailLogOutcome.NotSent)));

        Assert.Contains(">Delivery</th>", html);
        Assert.Contains("Delivered", html);
        Assert.Contains("Failed: address does not exist", html);
        Assert.Contains("Waiting", html);
    }

    [Fact]
    public async Task Detail_ShowsTheDeliveryRow()
    {
        var delivered = await RenderAsync("Detail", new EmailLogDetailViewModel
        {
            Entry = Entry(EmailLogOutcome.Sent) with { DeliveryStatus = "temporary-failure" }
        });
        var waiting = await RenderAsync("Detail", new EmailLogDetailViewModel { Entry = Entry(EmailLogOutcome.Sent) });

        Assert.Contains("Delivery", delivered);
        Assert.Contains("Failed: inbox not accepting", delivered);
        Assert.Contains("Waiting", waiting);
    }
}
