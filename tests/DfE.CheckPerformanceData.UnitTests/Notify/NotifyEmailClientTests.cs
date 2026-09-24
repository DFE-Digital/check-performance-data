using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using NSubstitute;
using Notify.Interfaces;
using Notify.Models.Responses;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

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
    public async Task Preview_AThinResponse_MapsToNulls()
    {
        _sdk.GenerateTemplatePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new TemplatePreviewResponse());

        var result = await Sut().GeneratePreviewAsync("template-abc", []);

        Assert.Null(result.Subject);
        Assert.Null(result.Body);
        Assert.Null(result.Html);
    }
}
