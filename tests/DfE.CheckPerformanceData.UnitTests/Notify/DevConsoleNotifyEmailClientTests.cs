using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class DevConsoleNotifyEmailClientTests
{
    private readonly ILogger<DevConsoleNotifyEmailClient> _logger = Substitute.For<ILogger<DevConsoleNotifyEmailClient>>();
    private readonly DevConsoleNotifyEmailClient _sut;

    public DevConsoleNotifyEmailClientTests()
    {
        _sut = new DevConsoleNotifyEmailClient(_logger);
    }

    [Fact]
    public async Task SendEmailAsync_ReturnsAFreshId_AndEchoesTheReference()
    {
        var result = await _sut.SendEmailAsync(
            "alice@example.org", "template-id", clientReference: "ref-1");

        Assert.False(string.IsNullOrWhiteSpace(result.Id));
        Assert.Equal("ref-1", result.Reference);
    }

    [Fact]
    public async Task SendEmailAsync_TwoSends_ReturnDistinctIds()
    {
        var first = await _sut.SendEmailAsync("alice@example.org", "template-id");
        var second = await _sut.SendEmailAsync("alice@example.org", "template-id");

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task SendEmailAsync_ReturnsSubjectAndBodyFromPersonalisation()
    {
        var result = await _sut.SendEmailAsync(
            "alice@example.org",
            "template-id",
            new Dictionary<string, object> { ["subject"] = "Hello", ["body"] = "World" });

        Assert.Equal("Hello", result.RenderedSubject);
        Assert.Equal("World", result.RenderedBody);
    }

    [Fact]
    public async Task SendEmailAsync_NoPersonalisation_ReturnsNullSubjectAndBody()
    {
        var result = await _sut.SendEmailAsync("alice@example.org", "template-id");

        Assert.Null(result.RenderedSubject);
        Assert.Null(result.RenderedBody);
    }

    [Fact]
    public async Task SendEmailAsync_BlankTemplateId_DoesNotThrow()
    {
        var result = await _sut.SendEmailAsync("alice@example.org", string.Empty);

        Assert.False(string.IsNullOrWhiteSpace(result.Id));
    }

    [Fact]
    public async Task SendEmailAsync_LogsTheRecipientDomainButNotTheLocalPart()
    {
        await _sut.SendEmailAsync("alice@example.org", "template-id");

        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("@example.org") && !o.ToString()!.Contains("alice")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    // Personalisation carries confirmation tokens and one-click-unsubscribe links in full —
    // exactly what an operator following a link locally needs, and exactly what a deployed
    // environment running the fake must not write at its default Information level. Debug
    // keeps the link-following workflow available locally (docker-compose raises this
    // category to Debug) while a deployed environment's default Information level shows only
    // the summary line below.
    [Fact]
    public async Task SendEmailAsync_LogsPersonalisationValues_AtDebugLevel_SoLinksCanBeFollowedLocally()
    {
        await _sut.SendEmailAsync(
            "alice@example.org",
            "template-id",
            new Dictionary<string, object> { ["confirm url"] = "https://example.org/confirm/abc123" });

        _logger.Received(1).Log(
            LogLevel.Debug,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("https://example.org/confirm/abc123")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    // The bulk confirmation lists pupil names, and the address is personal data too. The Debug
    // line keeps the links a developer follows, but never those two values.
    [Fact]
    public async Task SendEmailAsync_DebugPersonalisation_WithholdsPupilNamesAndTheAddress()
    {
        await _sut.SendEmailAsync(
            "alice@example.org",
            "template-id",
            new Dictionary<string, object>
            {
                ["email address"] = "alice@example.org",
                ["references"] = "REF1 – Jamie Pupilname – Add",
                ["confirm url"] = "https://example.org/confirm/abc123"
            });

        _logger.DidNotReceive().Log(
            Arg.Any<LogLevel>(),
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("Jamie Pupilname") || o.ToString()!.Contains("alice@")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
        _logger.Received(1).Log(
            LogLevel.Debug,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("https://example.org/confirm/abc123")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    // A confirm, preferences or unsubscribe link carries a token that acts for the subscriber. The
    // fake is also the channel on any host with no usable key, so Debug must not print the token.
    [Fact]
    public async Task SendEmailAsync_DebugPersonalisation_MasksTheTokenInALink()
    {
        var token = new string('A', 43);
        await _sut.SendEmailAsync(
            "alice@example.org",
            "template-id",
            new Dictionary<string, object>
            {
                ["confirm url"] = $"https://example.org/notifications/confirm/{token}",
                ["body"] = $"Stop: https://example.org/notifications/unsubscribe/{token}"
            });

        _logger.DidNotReceive().Log(
            Arg.Any<LogLevel>(),
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains(token)),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
        _logger.Received(1).Log(
            LogLevel.Debug,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("/notifications/confirm/[redacted]")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task SendEmailAsync_InformationLevelSummary_NeverContainsAPersonalisationValue()
    {
        await _sut.SendEmailAsync(
            "alice@example.org",
            "template-id",
            new Dictionary<string, object> { ["confirm url"] = "https://example.org/confirm/abc123" });

        _logger.DidNotReceive().Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("https://example.org/confirm/abc123")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    // A malformed recipient (no "@" at all) must not be logged as "***@example.org" — that
    // reads exactly like a normal example.org send and hides the very thing worth noticing.
    [Fact]
    public async Task SendEmailAsync_AddressWithoutAt_LogsNoDomain()
    {
        await _sut.SendEmailAsync("not-an-email-address", "template-id");

        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("(no domain)") && !o.ToString()!.Contains("example.org")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task SendEmailAsync_LogsWithTheFakePrefix()
    {
        await _sut.SendEmailAsync("alice@example.org", "template-id");

        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("[Notify:Fake]")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task GeneratePreviewAsync_EchoesSubjectAndBody_WithNoHtml()
    {
        var result = await _sut.GeneratePreviewAsync(
            "template-id",
            new Dictionary<string, object> { ["subject"] = "Hello", ["body"] = "World" });

        Assert.Equal("Hello", result.Subject);
        Assert.Equal("World", result.Body);
        Assert.Null(result.Html);
    }

    // The development capture lets a test read the real links this fake was given. It gets the
    // personalisation and the one-click header link, which is not in the personalisation.
    [Fact]
    public async Task SendEmailAsync_WithACapture_RecordsTheEmailAndItsHeaderLink()
    {
        var capture = Substitute.For<IDevNotifyCapture>();
        var sut = new DevConsoleNotifyEmailClient(_logger, capture);
        var personalisation = new Dictionary<string, object> { ["body"] = "Link https://host/x" };

        await sut.SendEmailAsync("e2e@example.test", "template-id", personalisation,
            clientReference: "ref-1", oneClickUnsubscribeUrl: "https://host/unsubscribe/abc");

        await capture.Received(1).RecordAsync(
            "e2e@example.test", "template-id", personalisation, "ref-1", "https://host/unsubscribe/abc",
            Arg.Any<CancellationToken>());
    }

    // A capture fault must never turn into a failed send: the capture is a test aid only.
    [Fact]
    public async Task SendEmailAsync_WhenTheCaptureFails_StillSucceeds_AndLogsAWarning()
    {
        var capture = Substitute.For<IDevNotifyCapture>();
        capture.RecordAsync(default!, default!, default, default, default, default)
            .ReturnsForAnyArgs(Task.FromException(new InvalidOperationException("cache down")));
        var sut = new DevConsoleNotifyEmailClient(_logger, capture);

        var result = await sut.SendEmailAsync("e2e@example.test", "template-id", clientReference: "ref-1");

        Assert.Equal("ref-1", result.Reference);
        Assert.True(result.IsMocked);
        _logger.Received(1).Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => !o.ToString()!.Contains("e2e@")),
            Arg.Any<InvalidOperationException>(),
            Arg.Any<Func<object, Exception?, string>>());
    }
}
