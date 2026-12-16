using System.Collections.Concurrent;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Web.Notify;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

/// <summary>
/// The open sign-up form queues its confirmation email and returns. These tests pin the queue, the
/// sender that turns a queued email into a mailer call, and the background service between them.
/// </summary>
public sealed class SignupConfirmationQueueTests
{
    private const string Address = "visitor@example.test";

    private static SignupConfirmationEmail Email(
        SignupConfirmationKind kind = SignupConfirmationKind.List, string title = "KS4 updates") => new()
    {
        Kind = kind,
        Email = Address,
        Title = title,
        ConfirmUrl = "/notifications/confirm/abc",
        TokenHash = "hash-abc",
        Target = "list ks4-updates"
    };

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Condition was not met within the timeout.");
    }

    // ── Sender ──────────────────────────────────────────────────────────────

    private static ISignupConfirmationGate AllowAll()
    {
        var gate = Substitute.For<ISignupConfirmationGate>();
        gate.IsStillWantedAsync(default!, default).ReturnsForAnyArgs(true);
        return gate;
    }

    [Theory]
    [InlineData(SignupConfirmationKind.List)]
    [InlineData(SignupConfirmationKind.Page)]
    public async Task Sender_WhenTheGateRefuses_SendsNothing_AndLogsWithoutTheAddress(SignupConfirmationKind kind)
    {
        var mailer = Substitute.For<INotificationMailer>();
        var gate = Substitute.For<ISignupConfirmationGate>();
        gate.IsStillWantedAsync(default!, default).ReturnsForAnyArgs(false);
        var logger = new RecordingLogger<SignupConfirmationSender>();
        var sut = new SignupConfirmationSender(mailer, gate, logger);

        await sut.SendAsync(Email(kind), CancellationToken.None);

        await mailer.DidNotReceiveWithAnyArgs().SendListConfirmationAsync(default!, default!, default!);
        await mailer.DidNotReceiveWithAnyArgs().SendPageFollowConfirmationAsync(default!, default!, default!);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("list ks4-updates", entry.Message);
        Assert.DoesNotContain(Address, entry.Message);
    }

    [Fact]
    public async Task Sender_AsksTheGateAboutTheQueuedEmail()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.Sent);
        var gate = AllowAll();
        var sut = new SignupConfirmationSender(mailer, gate, NullLogger<SignupConfirmationSender>.Instance);
        var email = Email();

        await sut.SendAsync(email, CancellationToken.None);

        await gate.Received(1).IsStillWantedAsync(email, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Sender_ListEmail_SendsAListConfirmationWithNoNames()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.Sent);
        var sut = new SignupConfirmationSender(mailer, AllowAll(), NullLogger<SignupConfirmationSender>.Instance);

        await sut.SendAsync(Email(), CancellationToken.None);

        await mailer.Received(1).SendListConfirmationAsync(
            Address, "KS4 updates", "/notifications/confirm/abc", SubscriberNames.None, Arg.Any<CancellationToken>());
        await mailer.DidNotReceiveWithAnyArgs().SendPageFollowConfirmationAsync(default!, default!, default!);
    }

    [Fact]
    public async Task Sender_PageEmail_SendsAPageFollowConfirmation()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendPageFollowConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.Sent);
        var sut = new SignupConfirmationSender(mailer, AllowAll(), NullLogger<SignupConfirmationSender>.Instance);

        await sut.SendAsync(Email(SignupConfirmationKind.Page, "KS4 guidance"), CancellationToken.None);

        await mailer.Received(1).SendPageFollowConfirmationAsync(
            Address, "KS4 guidance", "/notifications/confirm/abc", Arg.Any<CancellationToken>());
        await mailer.DidNotReceiveWithAnyArgs().SendListConfirmationAsync(default!, default!, default!);
    }

    [Fact]
    public async Task Sender_WhenTheMailerReportsFailure_LogsAWarningWithoutTheAddress()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.NotSent);
        var logger = new RecordingLogger<SignupConfirmationSender>();
        var sut = new SignupConfirmationSender(mailer, AllowAll(), logger);

        await sut.SendAsync(Email(), CancellationToken.None);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("list ks4-updates", entry.Message);
        Assert.DoesNotContain(Address, entry.Message);
    }

    // The gate records what happened to the email. A sent link is kept for a repeat request. A
    // link with no email behind it is revoked, so a repeat request sends a fresh one.
    [Fact]
    public async Task Sender_WhenTheEmailGoes_RecordsItSent()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.Sent);
        var gate = AllowAll();
        var email = Email();

        await new SignupConfirmationSender(mailer, gate, NullLogger<SignupConfirmationSender>.Instance)
            .SendAsync(email, CancellationToken.None);

        await gate.Received(1).RecordSentAsync(email, Arg.Any<CancellationToken>());
        await gate.DidNotReceiveWithAnyArgs().RecordNotSentAsync(default!, default);
    }

    [Fact]
    public async Task Sender_WhenTheMailerReportsFailure_RecordsItNotSent()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.NotSent);
        var gate = AllowAll();
        var email = Email();

        await new SignupConfirmationSender(mailer, gate, NullLogger<SignupConfirmationSender>.Instance)
            .SendAsync(email, CancellationToken.None);

        await gate.Received(1).RecordNotSentAsync(email, Arg.Any<CancellationToken>());
        await gate.DidNotReceiveWithAnyArgs().RecordSentAsync(default!, default);
    }

    // A mocked email went only to the log. Nobody got it, so the link does not count as emailed,
    // and a repeat request sends a real one once sending is live. Not a warning: nothing failed.
    [Fact]
    public async Task Sender_WhenTheEmailIsMocked_RecordsItNotSent_AndLogsNoWarning()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(DirectSendResult.Mocked);
        var gate = AllowAll();
        var logger = new RecordingLogger<SignupConfirmationSender>();
        var email = Email();

        await new SignupConfirmationSender(mailer, gate, logger).SendAsync(email, CancellationToken.None);

        await gate.Received(1).RecordNotSentAsync(email, Arg.Any<CancellationToken>());
        await gate.DidNotReceiveWithAnyArgs().RecordSentAsync(default!, default);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
        Assert.All(logger.Entries, e => Assert.DoesNotContain(Address, e.Message));
    }

    [Theory]
    [InlineData(DirectSendResult.NotSent)]
    [InlineData(DirectSendResult.MayHaveGone)]
    public async Task Sender_WhenTheEmailDidNotSurelyGo_RecordsItNotSent(DirectSendResult result)
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendPageFollowConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(result);
        var gate = AllowAll();
        var email = Email(SignupConfirmationKind.Page, "KS4 guidance");

        await new SignupConfirmationSender(mailer, gate, NullLogger<SignupConfirmationSender>.Instance)
            .SendAsync(email, CancellationToken.None);

        await gate.Received(1).RecordNotSentAsync(email, Arg.Any<CancellationToken>());
        await gate.DidNotReceiveWithAnyArgs().RecordSentAsync(default!, default);
    }

    [Fact]
    public async Task Sender_WhenTheMailerThrows_RecordsItNotSent_AndRethrows()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!)
            .ReturnsForAnyArgs<Task<DirectSendResult>>(_ => throw new HttpRequestException("Status code 500"));
        var gate = AllowAll();
        var email = Email();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new SignupConfirmationSender(mailer, gate, NullLogger<SignupConfirmationSender>.Instance)
                .SendAsync(email, CancellationToken.None));

        await gate.Received(1).RecordNotSentAsync(email, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Sender_WhenTheGateRefuses_RecordsNothing()
    {
        var gate = Substitute.For<ISignupConfirmationGate>();
        gate.IsStillWantedAsync(default!, default).ReturnsForAnyArgs(false);

        await new SignupConfirmationSender(Substitute.For<INotificationMailer>(), gate, NullLogger<SignupConfirmationSender>.Instance)
            .SendAsync(Email(), CancellationToken.None);

        await gate.DidNotReceiveWithAnyArgs().RecordSentAsync(default!, default);
        await gate.DidNotReceiveWithAnyArgs().RecordNotSentAsync(default!, default);
    }

    [Fact]
    public void Email_ToString_DoesNotShowTheAddress()
    {
        Assert.DoesNotContain(Address, Email().ToString());
    }

    // ── Queue ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Queue_TryEnqueue_MakesTheEmailReadable()
    {
        var queue = new SignupConfirmationQueue();
        var email = Email();

        Assert.True(queue.TryEnqueue(email));

        Assert.Same(email, await queue.Reader.ReadAsync());
    }

    [Fact]
    public void Queue_WhenFull_RefusesAtOnceInsteadOfWaiting()
    {
        var queue = new SignupConfirmationQueue(capacity: 1);

        Assert.True(queue.TryEnqueue(Email()));
        Assert.False(queue.TryEnqueue(Email()));
    }

    [Fact]
    public void Queue_AfterComplete_Refuses()
    {
        var queue = new SignupConfirmationQueue();
        queue.Complete();

        Assert.False(queue.TryEnqueue(Email()));
    }

    // ── Background service ──────────────────────────────────────────────────

    private static (SignupConfirmationBackgroundService Service, SignupConfirmationQueue Queue, Func<int> Scopes) Build(
        INotificationMailer mailer, ILogger<SignupConfirmationBackgroundService>? logger = null)
    {
        var scopes = 0;
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref scopes);
            return new SignupConfirmationSender(mailer, AllowAll(), NullLogger<SignupConfirmationSender>.Instance);
        });
        var provider = services.BuildServiceProvider();
        var queue = new SignupConfirmationQueue();
        var service = new SignupConfirmationBackgroundService(
            queue, provider.GetRequiredService<IServiceScopeFactory>(),
            logger ?? NullLogger<SignupConfirmationBackgroundService>.Instance);
        return (service, queue, () => Volatile.Read(ref scopes));
    }

    [Fact]
    public async Task Service_SendsEachQueuedEmail_InItsOwnScope()
    {
        var sent = new ConcurrentBag<string>();
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(ci =>
        {
            sent.Add(ci.ArgAt<string>(1));
            return DirectSendResult.Sent;
        });
        var (service, queue, scopes) = Build(mailer);
        await service.StartAsync(CancellationToken.None);

        queue.TryEnqueue(Email(title: "First"));
        queue.TryEnqueue(Email(title: "Second"));

        await WaitFor(() => sent.Count == 2);
        Assert.Equal(2, scopes());
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Service_AThrowingSend_IsLoggedWithoutTheAddress_AndTheNextEmailIsSent()
    {
        var sent = new ConcurrentBag<string>();
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(ci =>
        {
            var title = ci.ArgAt<string>(1);
            if (title == "First") throw new InvalidOperationException($"Notify refused {Address}");
            sent.Add(title);
            return DirectSendResult.Sent;
        });
        var logger = new RecordingLogger<SignupConfirmationBackgroundService>();
        var (service, queue, _) = Build(mailer, logger);
        await service.StartAsync(CancellationToken.None);

        queue.TryEnqueue(Email(title: "First"));
        queue.TryEnqueue(Email(title: "Second"));

        await WaitFor(() => sent.Contains("Second"));
        await service.StopAsync(CancellationToken.None);
        var entry = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("list ks4-updates", entry.Message);
        Assert.Contains("InvalidOperationException", entry.Message);
        Assert.DoesNotContain(Address, entry.Message);
    }

    [Fact]
    public async Task Service_Stop_CancelsASendInProgress()
    {
        var started = new TaskCompletionSource();
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(async ci =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ci.ArgAt<CancellationToken>(4));
            return DirectSendResult.Sent;
        });
        var (service, queue, _) = Build(mailer);
        await service.StartAsync(CancellationToken.None);
        queue.TryEnqueue(Email());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stop = service.StopAsync(CancellationToken.None);

        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.False(queue.TryEnqueue(Email()));
    }

    [Fact]
    public async Task Service_StopDuringASend_LogsNoError()
    {
        var started = new TaskCompletionSource();
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!).ReturnsForAnyArgs(async ci =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ci.ArgAt<CancellationToken>(4));
            return DirectSendResult.Sent;
        });
        var logger = new RecordingLogger<SignupConfirmationBackgroundService>();
        var (service, queue, _) = Build(mailer, logger);
        await service.StartAsync(CancellationToken.None);
        queue.TryEnqueue(Email());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Error);
    }
}
