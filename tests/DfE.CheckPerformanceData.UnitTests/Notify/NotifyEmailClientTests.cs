using System.Net;
using System.Net.Http;
using System.Text;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using NSubstitute;
using Notify.Client;
using Notify.Interfaces;
using Notify.Models;
using Notify.Models.Responses;
using NotifyLink = Notify.Models.Responses.Link;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// A bare IHttpClient, so NotifyEmailClient can wrap the SDK's real NotificationClient rather than a
// test double of IAsyncNotificationClient. That is the only way to exercise the raw-JSON preview
// path (NotifyEmailClient.cs), which production always takes and which GenerateTemplatePreviewAsync
// never runs through — it goes via NotificationClient's own BaseClient.POST.
file sealed class StubHttpClient : IHttpClient
{
    public HttpRequestMessage? Request;
    public string? RequestBody;
    public string ResponseBody = "{}";

    public Uri? BaseAddress { get; set; }
    public void SetClientBaseAddress() { }
    public void AddContentHeader(string header) { }
    public void AddUserAgent(string userAgent) { }
    public void Dispose() { }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        Request = request;
        RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync();
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json")
        };
    }
}

// NotifyEmailClient is the single chokepoint between this service and the GOV.UK Notify SDK.
// Everything the SDK offers beyond (address, template, personalisation) was unreachable before, so
// these tests pin the forwarding of each argument and the mapping of the response — the two things
// the notifications work depends on and neither of which any existing test covered.
public class NotifyEmailClientTests
{
    private readonly IAsyncNotificationClient _sdk = Substitute.For<IAsyncNotificationClient>();

    private NotifyEmailClient Sut() => new(_sdk);

    private static EmailNotificationResponse Response(
        string id = "11111111-1111-1111-1111-111111111111",
        string? body = "Rendered body",
        string? subject = "Rendered subject") =>
        new()
        {
            id = id,
            reference = "ref-1",
            content = new EmailResponseContent { body = body!, subject = subject!, fromEmail = "no-reply@education.gov.uk" }
        };

    [Fact]
    public async Task Send_ForwardsEveryArgumentToTheSdk()
    {
        _sdk.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, dynamic>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<List<string>>())
            .Returns(Response());

        var personalisation = new Dictionary<string, object> { ["subject"] = "Hello" };

        await Sut().SendEmailAsync(
            "head@school.test",
            "template-abc",
            personalisation,
            clientReference: "send-42",
            emailReplyToId: "reply-to-7",
            oneClickUnsubscribeUrl: "https://example.test/u/tok",
            sanitiseContentFor: ["subject"]);

        await _sdk.Received(1).SendEmailAsync(
            "head@school.test",
            "template-abc",
            Arg.Is<Dictionary<string, dynamic>>(p => p.Count == 1 && p.ContainsKey("subject")),
            "send-42",
            "reply-to-7",
            "https://example.test/u/tok",
            Arg.Is<List<string>>(s => s.Count == 1 && s[0] == "subject"));
    }

    [Fact]
    public async Task Send_WithoutTheOptionalArguments_ForwardsNulls()
    {
        // The six existing transactional emails call the three-argument form. Their payload must be
        // unchanged by this widening, which means every new parameter has to arrive at the SDK null.
        _sdk.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, dynamic>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<List<string>>())
            .Returns(Response());

        await Sut().SendEmailAsync("head@school.test", "template-abc");

        await _sdk.Received(1).SendEmailAsync(
            "head@school.test", "template-abc", null, null, null, null, null);
    }

    [Fact]
    public async Task Send_MapsTheResponseIdentityAndRenderedContent()
    {
        _sdk.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, dynamic>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<List<string>>())
            .Returns(Response(id: "22222222-2222-2222-2222-222222222222"));

        var result = await Sut().SendEmailAsync("head@school.test", "template-abc");

        Assert.Equal("22222222-2222-2222-2222-222222222222", result.Id);
        Assert.Equal("ref-1", result.Reference);
        Assert.Equal("Rendered body", result.RenderedBody);
        Assert.Equal("Rendered subject", result.RenderedSubject);
    }

    [Fact]
    public async Task Send_MapsSanitisedContentWhenNotifyChangedSomething()
    {
        var response = Response();
        response.sanitisedContent = new Dictionary<string, Dictionary<string, string>>
        {
            ["subject"] = new() { ["before"] = "[click](http://evil.test)", ["after"] = "click" }
        };
        _sdk.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, dynamic>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<List<string>>())
            .Returns(response);

        var result = await Sut().SendEmailAsync("head@school.test", "template-abc");

        Assert.NotNull(result.SanitisedContent);
        Assert.Equal("click", result.SanitisedContent["subject"]["after"]);
    }

    [Fact]
    public async Task Send_WhenNotifyReturnsNoContentBlock_MapsNullsRatherThanThrowing()
    {
        // The SDK's content field is a plain field with no null guard, and its own Equals override
        // dereferences it. A response without one must not take the send down after the email has
        // already gone out.
        _sdk.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, dynamic>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<List<string>>())
            .Returns(new EmailNotificationResponse { id = "33333333-3333-3333-3333-333333333333" });

        var result = await Sut().SendEmailAsync("head@school.test", "template-abc");

        Assert.Equal("33333333-3333-3333-3333-333333333333", result.Id);
        Assert.Null(result.RenderedBody);
        Assert.Null(result.RenderedSubject);
        Assert.Null(result.SanitisedContent);
    }

    // ── GeneratePreviewAsync ───────────────────────────────────────────────

    [Fact]
    public async Task Preview_ForwardsTemplateAndPersonalisation()
    {
        _sdk.GenerateTemplatePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new TemplatePreviewResponse { subject = "s", body = "b" });

        var personalisation = new Dictionary<string, object> { ["subject"] = "Hello" };
        await Sut().GeneratePreviewAsync("template-abc", personalisation);

        await _sdk.Received(1).GenerateTemplatePreviewAsync("template-abc", personalisation);
    }

    [Fact]
    public async Task Preview_WithoutTheConcreteSdkClient_FallsBackToTheSdkModel_AndHtmlIsNull()
    {
        // _sdk here is a test double, not the SDK's concrete NotificationClient, so
        // GeneratePreviewAsync cannot reach the raw response and falls back to the SDK's own
        // model — which carries no rendered-HTML field on this SDK version.
        _sdk.GenerateTemplatePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new TemplatePreviewResponse { subject = "Rendered subject", body = "Rendered body" });

        var result = await Sut().GeneratePreviewAsync("template-abc", []);

        Assert.Equal("Rendered subject", result.Subject);
        Assert.Equal("Rendered body", result.Body);
        Assert.Null(result.Html);
    }

    [Fact]
    public async Task Preview_WithTheRealSdkClient_PostsToTheTemplatePreviewEndpoint_AndParsesHtml()
    {
        // Production always wraps the SDK's concrete NotificationClient, never a bare
        // IAsyncNotificationClient double, so this is the branch that actually runs against GOV.UK
        // Notify — and the only one of these tests with no live key to check it against.
        var http = new StubHttpClient
        {
            ResponseBody = "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"body\":\"Rendered body\"," +
                           "\"subject\":\"Rendered subject\",\"html\":\"<p>x</p>\"}"
        };
        var apiKey = $"test-{Guid.NewGuid():D}-{Guid.NewGuid():D}";
        var sut = new NotifyEmailClient(new NotificationClient(http, apiKey));

        var result = await sut.GeneratePreviewAsync(
            "template-abc", new Dictionary<string, object> { ["subject"] = "Hello" });

        Assert.Equal(HttpMethod.Post, http.Request!.Method);
        Assert.EndsWith("v2/template/template-abc/preview", http.Request.RequestUri!.ToString());
        Assert.Equal(
            "{\"personalisation\":{\"subject\":\"Hello\"}}",
            http.RequestBody);
        Assert.Equal("Rendered subject", result.Subject);
        Assert.Equal("Rendered body", result.Body);
        Assert.Equal("<p>x</p>", result.Html);
    }

    [Fact]
    public async Task Send_WithTheRealSdkClient_PutsOneClickUnsubscribeUrlOnTheWire()
    {
        // The argument-forwarding tests above stop at the SDK double. This one lets the SDK build
        // the request and reads the JSON it would POST to GOV.UK Notify.
        var http = new StubHttpClient { ResponseBody = "{\"id\":\"11111111-1111-1111-1111-111111111111\"}" };
        var sut = new NotifyEmailClient(new NotificationClient(http, $"test-{Guid.NewGuid():D}-{Guid.NewGuid():D}"));

        await sut.SendEmailAsync(
            "head@school.test", "template-abc",
            oneClickUnsubscribeUrl: "https://cpd.test/unsubscribe/abc");

        Assert.Equal(HttpMethod.Post, http.Request!.Method);
        Assert.EndsWith("v2/notifications/email", http.Request.RequestUri!.ToString());
        using var body = System.Text.Json.JsonDocument.Parse(http.RequestBody!);
        Assert.Equal(
            "https://cpd.test/unsubscribe/abc",
            body.RootElement.GetProperty("one_click_unsubscribe_url").GetString());
    }

    [Fact]
    public async Task Send_WithTheRealSdkClient_AndNoUnsubscribeUrl_OmitsTheField()
    {
        var http = new StubHttpClient { ResponseBody = "{\"id\":\"11111111-1111-1111-1111-111111111111\"}" };
        var sut = new NotifyEmailClient(new NotificationClient(http, $"test-{Guid.NewGuid():D}-{Guid.NewGuid():D}"));

        await sut.SendEmailAsync("head@school.test", "template-abc");

        Assert.DoesNotContain("one_click_unsubscribe_url", http.RequestBody);
    }

    [Fact]
    public async Task Preview_AThinResponse_MapsToNulls()
    {
        _sdk.GenerateTemplatePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new TemplatePreviewResponse());

        var result = await Sut().GeneratePreviewAsync("template-abc", []);

        Assert.Null(result.Subject);
        Assert.Null(result.Body);
        Assert.Null(result.Html);
    }

    // ── GetEmailStatusesByReferenceAsync ────────────────────────────────────

    private static Notification Notify(string id, string status, string? completedAt = null) => new()
    {
        id = id, status = status, completedAt = completedAt, reference = "ref-1"
    };

    [Fact]
    public async Task GetStatuses_ForwardsReferenceEmailTypeAndOlderThan()
    {
        _sdk.GetNotificationsAsync("email", "", "ref-1", "id-9", false)
            .Returns(new NotificationList { notifications = [] });

        await Sut().GetEmailStatusesByReferenceAsync("ref-1", "id-9");

        await _sdk.Received(1).GetNotificationsAsync("email", "", "ref-1", "id-9", false);
    }

    [Fact]
    public async Task GetStatuses_WithNoOlderThanId_ForwardsAnEmptyString()
    {
        _sdk.GetNotificationsAsync("email", "", "ref-1", "", false)
            .Returns(new NotificationList { notifications = [] });

        await Sut().GetEmailStatusesByReferenceAsync("ref-1", null);

        await _sdk.Received(1).GetNotificationsAsync("email", "", "ref-1", "", false);
    }

    [Fact]
    public async Task GetStatuses_MapsIdStatusAndCompletedAt()
    {
        _sdk.GetNotificationsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(new NotificationList
            {
                notifications =
                [
                    Notify("msg-1", "delivered", "2026-09-20T10:15:30.000Z"),
                    Notify("msg-2", "permanent-failure", "not-a-date")
                ]
            });

        var page = await Sut().GetEmailStatusesByReferenceAsync("ref-1", null);

        Assert.Equal(2, page.Messages.Count);
        var delivered = page.Messages.Single(m => m.Id == "msg-1");
        Assert.Equal("delivered", delivered.Status);
        Assert.Equal(
            new DateTime(2026, 9, 20, 10, 15, 30, DateTimeKind.Utc), delivered.CompletedAtUtc);

        var unparseable = page.Messages.Single(m => m.Id == "msg-2");
        Assert.Null(unparseable.CompletedAtUtc);
    }

    [Fact]
    public async Task GetStatuses_MapsTheAddressNotifySentTo()
    {
        var sent = Notify("msg-1", "delivered");
        sent.emailAddress = "head@school.test";
        _sdk.GetNotificationsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(new NotificationList { notifications = [sent] });

        var page = await Sut().GetEmailStatusesByReferenceAsync("ref-1", null);

        Assert.Equal("head@school.test", page.Messages.Single().EmailAddress);
    }

    // ── GetEmailStatusByIdAsync ─────────────────────────────────────────────

    [Fact]
    public async Task GetStatusById_MapsTheNotification()
    {
        _sdk.GetNotificationByIdAsync("msg-1")
            .Returns(Notify("msg-1", "permanent-failure", "2026-09-20T10:15:30.000Z"));

        var status = await Sut().GetEmailStatusByIdAsync("msg-1");

        Assert.NotNull(status);
        Assert.Equal("msg-1", status.Id);
        Assert.Equal("permanent-failure", status.Status);
        Assert.Equal(new DateTime(2026, 9, 20, 10, 15, 30, DateTimeKind.Utc), status.CompletedAtUtc);
    }

    [Fact]
    public async Task GetStatusById_WhenNotifyHasNoRecord_ReturnsNull()
    {
        _sdk.GetNotificationByIdAsync("gone").Returns<Notification>(_ => throw
            new global::Notify.Exceptions.NotifyClientException("Status code 404. NoResultFound: No result found"));

        Assert.Null(await Sut().GetEmailStatusByIdAsync("gone"));
    }

    [Fact]
    public async Task GetStatusById_AServerErrorThatMentions404_Propagates()
    {
        _sdk.GetNotificationByIdAsync("msg-1").Returns<Notification>(_ => throw
            new global::Notify.Exceptions.NotifyClientException("Status code 500. Exception: upstream 404 page"));

        await Assert.ThrowsAsync<global::Notify.Exceptions.NotifyClientException>(
            () => Sut().GetEmailStatusByIdAsync("msg-1"));
    }

    [Fact]
    public async Task GetStatusById_AnyOtherFailure_Propagates()
    {
        _sdk.GetNotificationByIdAsync("msg-1").Returns<Notification>(_ => throw
            new global::Notify.Exceptions.NotifyClientException("Status code 500. Exception: boom"));

        await Assert.ThrowsAsync<global::Notify.Exceptions.NotifyClientException>(
            () => Sut().GetEmailStatusByIdAsync("msg-1"));
    }

    [Theory]
    [InlineData(250, "next-link", true)]
    [InlineData(250, null, false)]
    // A page shorter than 250 with a next link still means more is available: Notify's own
    // pagination is driven by that link, not by this client assuming every page is full-sized.
    [InlineData(100, "next-link", true)]
    [InlineData(100, null, false)]
    [InlineData(0, "next-link", false)]
    public async Task GetStatuses_HasMore_WhenANextLinkIsPresentAndThePageIsNotEmpty(
        int count, string? next, bool expectedHasMore)
    {
        _sdk.GetNotificationsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(new NotificationList
            {
                notifications = Enumerable.Range(0, count)
                    .Select(i => Notify($"msg-{i}", "delivered")).ToList(),
                links = next is null ? null : new NotifyLink { next = next }
            });

        var page = await Sut().GetEmailStatusesByReferenceAsync("ref-1", null);

        Assert.Equal(expectedHasMore, page.HasMore);
    }

    [Fact]
    public async Task GetStatuses_WithNullNotifications_ReturnsAnEmptyFinalPage()
    {
        _sdk.GetNotificationsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(new NotificationList { notifications = null });

        var page = await Sut().GetEmailStatusesByReferenceAsync("ref-1", null);

        Assert.Empty(page.Messages);
        Assert.False(page.HasMore);
    }

    // ── VerifyKeyAsync ──────────────────────────────────────────────────────

    private static TemplateResponse Template(string type = "email", string subject = "((subject))", string body = "((body))") =>
        new() { id = "template-abc", type = type, subject = subject, body = body, name = "Generic" };

    [Fact]
    public async Task Verify_WithATemplateId_FetchesTheTemplate_AndReportsWorks()
    {
        _sdk.GetTemplateByIdAsync("template-abc").Returns(Template());

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.Works, outcome);
    }

    [Fact]
    public async Task Verify_WrongTemplateType_ReportsTemplateWrongShape()
    {
        _sdk.GetTemplateByIdAsync("template-abc").Returns(Template(type: "sms"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.TemplateWrongShape, outcome);
    }

    [Fact]
    public async Task Verify_MissingSubjectPlaceholder_ReportsTemplateWrongShape()
    {
        _sdk.GetTemplateByIdAsync("template-abc").Returns(Template(subject: "A fixed subject"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.TemplateWrongShape, outcome);
    }

    [Fact]
    public async Task Verify_MissingBodyPlaceholder_ReportsTemplateWrongShape()
    {
        _sdk.GetTemplateByIdAsync("template-abc").Returns(Template(body: "A fixed body"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.TemplateWrongShape, outcome);
    }

    [Fact]
    public async Task Verify_NoTemplateId_ListsNotifications_AndReportsWorksNoTemplate()
    {
        _sdk.GetNotificationsAsync("email", "", "cpd-verify-key", "", false)
            .Returns(new NotificationList { notifications = [] });

        var outcome = await Sut().VerifyKeyAsync(null);

        Assert.Equal(NotifyVerifyOutcome.WorksNoTemplate, outcome);
        await _sdk.Received(1).GetNotificationsAsync("email", "", "cpd-verify-key", "", false);
    }

    [Fact]
    public async Task Verify_BlankTemplateId_IsTreatedAsNoTemplateId()
    {
        _sdk.GetNotificationsAsync("email", "", "cpd-verify-key", "", false)
            .Returns(new NotificationList { notifications = [] });

        var outcome = await Sut().VerifyKeyAsync("   ");

        Assert.Equal(NotifyVerifyOutcome.WorksNoTemplate, outcome);
    }

    [Fact]
    public async Task Verify_AuthExceptionOnTemplateLookup_ReportsKeyRejected()
    {
        _sdk.GetTemplateByIdAsync("template-abc")
            .Returns<Task<TemplateResponse>>(_ => throw new global::Notify.Exceptions.NotifyAuthException("Invalid token"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.KeyRejected, outcome);
    }

    [Fact]
    public async Task Verify_AuthExceptionOnNotificationsList_ReportsKeyRejected()
    {
        _sdk.GetNotificationsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns<Task<NotificationList>>(_ => throw new global::Notify.Exceptions.NotifyAuthException("Invalid token"));

        var outcome = await Sut().VerifyKeyAsync(null);

        Assert.Equal(NotifyVerifyOutcome.KeyRejected, outcome);
    }

    // The real SDK signs a request (checking the service id and secret are GUIDs) before it ever
    // reaches the network, and it does that synchronously inside what looks like an async method
    // — so the failure comes back wrapped in an AggregateException rather than as a bare
    // NotifyAuthException (proven against the real SDK by NotifyApiKeyFormatSdkContractTests).
    // A key whose parts aren't GUIDs is meant to be unreachable via the admin form once it's
    // validated, but this still has to classify correctly for a row written any other way.
    [Fact]
    public async Task Verify_AggregateExceptionWrappingAuthExceptionOnTemplateLookup_ReportsKeyRejected()
    {
        _sdk.GetTemplateByIdAsync("template-abc")
            .Returns<Task<TemplateResponse>>(_ => throw new AggregateException(
                new global::Notify.Exceptions.NotifyAuthException("Invalid secret or serviceId")));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.KeyRejected, outcome);
    }

    [Fact]
    public async Task Verify_AggregateExceptionWrappingAuthExceptionOnNotificationsList_ReportsKeyRejected()
    {
        _sdk.GetNotificationsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns<Task<NotificationList>>(_ => throw new AggregateException(
                new global::Notify.Exceptions.NotifyAuthException("Invalid secret or serviceId")));

        var outcome = await Sut().VerifyKeyAsync(null);

        Assert.Equal(NotifyVerifyOutcome.KeyRejected, outcome);
    }

    [Fact]
    public async Task Verify_ClientException404_ReportsTemplateNotFound()
    {
        _sdk.GetTemplateByIdAsync("template-abc")
            .Returns<Task<TemplateResponse>>(_ => throw new global::Notify.Exceptions.NotifyClientException(
                "Status code 404: [{\"error\":\"NoResultFound\",\"message\":\"No result found\"}]"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.TemplateNotFound, outcome);
    }

    [Fact]
    public async Task Verify_ClientException403_ReportsKeyRejected()
    {
        _sdk.GetTemplateByIdAsync("template-abc")
            .Returns<Task<TemplateResponse>>(_ => throw new global::Notify.Exceptions.NotifyClientException(
                "Status code 403: [{\"error\":\"AuthError\",\"message\":\"Invalid token\"}]"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.KeyRejected, outcome);
    }

    [Fact]
    public async Task Verify_UnrecognisedClientException_ReportsUnreachable()
    {
        _sdk.GetTemplateByIdAsync("template-abc")
            .Returns<Task<TemplateResponse>>(_ => throw new global::Notify.Exceptions.NotifyClientException("Status code 500: boom"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.Unreachable, outcome);
    }

    [Fact]
    public async Task Verify_NetworkFailure_ReportsUnreachable()
    {
        _sdk.GetTemplateByIdAsync("template-abc")
            .Returns<Task<TemplateResponse>>(_ => throw new System.Net.Http.HttpRequestException("timed out"));

        var outcome = await Sut().VerifyKeyAsync("template-abc");

        Assert.Equal(NotifyVerifyOutcome.Unreachable, outcome);
    }
}
