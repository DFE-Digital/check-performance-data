using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class NotifyTemplatePreviewServiceTests
{
    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();

    private NotifyTemplatePreviewService Sut(
        bool mocked = false, NotifyMockReason? mockReason = NotifyMockReason.NoKey,
        string? templateId = null, TimeSpan? timeout = null)
    {
        var channel = new NotifyChannel(
            _client, null, mocked, mocked ? mockReason : null,
            mocked ? null : (templateId ?? ValidTemplateId), null);
        _runtime.GetChannelAsync(NotifyChannelPurpose.Preview, Arg.Any<CancellationToken>()).Returns(channel);

        return new NotifyTemplatePreviewService(
            _runtime,
            _cache,
            NullLogger<NotifyTemplatePreviewService>.Instance,
            timeout ?? TimeSpan.FromSeconds(5));
    }

    private static RenderedTemplate Composed(string subject = "Subject", string body = "Body") =>
        new() { Subject = subject, Body = body };

    private void ClientReturns(NotifyPreviewResult result) =>
        _client.GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>()).Returns(result);

    [Fact]
    public async Task TwoPreviewsOfTheSameVersionAndSample_MakeOneNotifyCall()
    {
        ClientReturns(new NotifyPreviewResult { Subject = "s", Body = "b" });
        var sut = Sut();
        var id = Guid.NewGuid();

        await sut.PreviewAsync(id, 0, "sample", Composed());
        await sut.PreviewAsync(id, 0, "sample", Composed());

        await _client.Received(1).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task TwoConcurrentPreviews_MakeOneNotifyCall()
    {
        var tcs = new TaskCompletionSource<NotifyPreviewResult>();
        _client.GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(_ => tcs.Task);
        var sut = Sut();
        var id = Guid.NewGuid();

        var first = sut.PreviewAsync(id, 0, "sample", Composed());
        var second = sut.PreviewAsync(id, 0, "sample", Composed());
        tcs.SetResult(new NotifyPreviewResult { Subject = "s", Body = "b" });
        await Task.WhenAll(first, second);

        await _client.Received(1).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    // Notify renders the words inside a template, so a preview made against one template must not
    // be served after the configured template id changes.
    [Fact]
    public async Task AChangedTemplateId_IsPreviewedAfresh()
    {
        ClientReturns(new NotifyPreviewResult { Subject = "s", Body = "b" });
        var id = Guid.NewGuid();

        await Sut(templateId: Guid.NewGuid().ToString()).PreviewAsync(id, 0, "sample", Composed());
        await Sut(templateId: Guid.NewGuid().ToString()).PreviewAsync(id, 0, "sample", Composed());

        await _client.Received(2).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task ManyPreviewsStartedTogether_MakeOneNotifyCall()
    {
        var tcs = new TaskCompletionSource<NotifyPreviewResult>();
        _client.GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(_ => tcs.Task);
        var sut = Sut();
        var id = Guid.NewGuid();
        using var start = new ManualResetEventSlim();

        var previews = Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
        {
            start.Wait();
            return sut.PreviewAsync(id, 0, "sample", Composed());
        })).ToArray();
        start.Set();
        await Task.Delay(100);
        tcs.SetResult(new NotifyPreviewResult { Subject = "s", Body = "b" });
        await Task.WhenAll(previews);

        await _client.Received(1).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task ASavedDraftWithDifferentWords_IsPreviewedAfresh()
    {
        ClientReturns(new NotifyPreviewResult { Subject = "s", Body = "b" });
        var sut = Sut();
        var id = Guid.NewGuid();

        await sut.PreviewAsync(id, 1, "sample", Composed(body: "Body v1"));
        await sut.PreviewAsync(id, 2, "sample", Composed(body: "Body v2"));

        await _client.Received(2).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task PublishingResetsTheMinorVersion_ButTheNewWordsAreStillPreviewedAfresh()
    {
        // Publishing resets MinorVersion back to 0, so a preview straight after publishing carries
        // the exact same (versionId, minorVersion, sampleKey) as a preview taken before the edit —
        // only the words differ. The cache must not serve the pre-edit words for that.
        var responses = new Queue<NotifyPreviewResult>(new[]
        {
            new NotifyPreviewResult { Subject = "s1", Body = "First words" },
            new NotifyPreviewResult { Subject = "s2", Body = "Second words" }
        });
        _client.GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(_ => responses.Dequeue());
        var sut = Sut();
        var id = Guid.NewGuid();

        var first = await sut.PreviewAsync(id, 0, "sample", Composed(body: "First words"));
        var second = await sut.PreviewAsync(id, 0, "sample", Composed(body: "Second words"));

        Assert.Equal("First words", first.Composed.Body);
        Assert.Equal("Second words", second.Composed.Body);
        await _client.Received(2).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task DifferentSamples_ArePreviewedSeparately()
    {
        ClientReturns(new NotifyPreviewResult { Subject = "s", Body = "b" });
        var sut = Sut();
        var id = Guid.NewGuid();

        await sut.PreviewAsync(id, 0, "sample-a", Composed());
        await sut.PreviewAsync(id, 0, "sample-b", Composed());

        await _client.Received(2).GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task WhenNotifyThrows_ThePreviewDegradesWithTheComposedText()
    {
        _client.GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns<NotifyPreviewResult>(_ => throw new InvalidOperationException("boom"));
        var sut = Sut();

        var preview = await sut.PreviewAsync(Guid.NewGuid(), 0, "sample", Composed());

        Assert.False(preview.LiveAvailable);
        Assert.Equal("Subject", preview.Composed.Subject);
        Assert.Equal("Body", preview.Composed.Body);
    }

    [Fact]
    public async Task WhenNotifyHangs_ThePreviewDegradesWithinTheTimeout()
    {
        _client.GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(_ => new TaskCompletionSource<NotifyPreviewResult>().Task);
        var sut = Sut(timeout: TimeSpan.FromMilliseconds(50));

        var preview = await sut.PreviewAsync(Guid.NewGuid(), 0, "sample", Composed());

        Assert.False(preview.LiveAvailable);
    }

    [Fact]
    public async Task WithNoGenericTemplateConfigured_NotifyIsNotCalled()
    {
        var sut = Sut(templateId: "");

        var preview = await sut.PreviewAsync(Guid.NewGuid(), 0, "sample", Composed());

        Assert.False(preview.LiveAvailable);
        await _client.DidNotReceive().GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task OnAMockedChannel_NotifyIsNotCalled_AndThePreviewDegrades()
    {
        var sut = Sut(mocked: true, mockReason: NotifyMockReason.NoKey);

        var preview = await sut.PreviewAsync(Guid.NewGuid(), 0, "sample", Composed());

        Assert.False(preview.LiveAvailable);
        Assert.Equal(NotifyMockReason.NoKey.ToString(), preview.UnavailableReason);
        await _client.DidNotReceive().GeneratePreviewAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task ThePersonalisationSent_IsExactlySubjectAndBody()
    {
        ClientReturns(new NotifyPreviewResult { Subject = "s", Body = "b" });
        var sut = Sut();

        await sut.PreviewAsync(Guid.NewGuid(), 0, "sample", Composed("Subject text", "Body text"));

        await _client.Received(1).GeneratePreviewAsync(
            Arg.Any<string>(),
            Arg.Is<Dictionary<string, object>>(p =>
                p.Count == 2 && (string)p["subject"] == "Subject text" && (string)p["body"] == "Body text"));
    }
}
