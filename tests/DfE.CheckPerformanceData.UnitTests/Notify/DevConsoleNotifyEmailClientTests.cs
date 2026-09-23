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

    [Fact]
    public async Task SendEmailAsync_LogsPersonalisationValues_SoLinksCanBeFollowedLocally()
    {
        await _sut.SendEmailAsync(
            "alice@example.org",
            "template-id",
            new Dictionary<string, object> { ["confirm url"] = "https://example.org/confirm/abc123" });

        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("https://example.org/confirm/abc123")),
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
}
