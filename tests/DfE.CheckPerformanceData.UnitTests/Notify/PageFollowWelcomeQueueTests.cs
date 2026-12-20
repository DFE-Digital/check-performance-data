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
/// A page follow queues its welcome email and returns. These tests pin the queue and the
/// background service that sends each welcome in its own scope.
/// </summary>
public sealed class PageFollowWelcomeQueueTests
{
    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Condition was not met within the timeout.");
    }

    private static (PageFollowWelcomeBackgroundService Service, PageFollowWelcomeQueue Queue, Func<int> Scopes) Build(
        IPageFollowWelcomeService welcomeService, ILogger<PageFollowWelcomeBackgroundService>? logger = null)
    {
        var scopes = 0;
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref scopes);
            return welcomeService;
        });
        var provider = services.BuildServiceProvider();
        var queue = new PageFollowWelcomeQueue();
        var service = new PageFollowWelcomeBackgroundService(
            queue, provider.GetRequiredService<IServiceScopeFactory>(),
            logger ?? NullLogger<PageFollowWelcomeBackgroundService>.Instance);
        return (service, queue, () => Volatile.Read(ref scopes));
    }

    [Fact]
    public void Queue_WhenFull_RefusesAtOnce()
    {
        var queue = new PageFollowWelcomeQueue(capacity: 1);

        Assert.True(queue.TryEnqueue(new PageFollowWelcome("u1", Guid.NewGuid())));
        Assert.False(queue.TryEnqueue(new PageFollowWelcome("u2", Guid.NewGuid())));
    }

    [Fact]
    public void Queue_AfterComplete_RefusesNewWelcomes()
    {
        var queue = new PageFollowWelcomeQueue();
        queue.Complete();

        Assert.False(queue.TryEnqueue(new PageFollowWelcome("u1", Guid.NewGuid())));
    }

    [Fact]
    public async Task Service_SendsEachQueuedWelcome_InItsOwnScope()
    {
        var sent = new ConcurrentBag<(string Sub, Guid Page)>();
        var welcomeService = Substitute.For<IPageFollowWelcomeService>();
        welcomeService.SendAsync(default!, default, default).ReturnsForAnyArgs(ci =>
        {
            sent.Add((ci.ArgAt<string>(0), ci.ArgAt<Guid>(1)));
            return Task.CompletedTask;
        });
        var (service, queue, scopes) = Build(welcomeService);
        await service.StartAsync(CancellationToken.None);
        var page1 = Guid.NewGuid();
        var page2 = Guid.NewGuid();

        queue.TryEnqueue(new PageFollowWelcome("u1", page1));
        queue.TryEnqueue(new PageFollowWelcome("u2", page2));

        await WaitFor(() => sent.Count == 2);
        Assert.Contains(("u1", page1), sent);
        Assert.Contains(("u2", page2), sent);
        Assert.Equal(2, scopes());
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Service_WhenASendThrows_LogsIdsOnly_AndSendsTheNext()
    {
        var sent = new ConcurrentBag<string>();
        var welcomeService = Substitute.For<IPageFollowWelcomeService>();
        welcomeService.SendAsync(default!, default, default).ReturnsForAnyArgs(ci =>
        {
            var sub = ci.ArgAt<string>(0);
            if (sub == "u1") throw new InvalidOperationException("boom head@school.test");
            sent.Add(sub);
            return Task.CompletedTask;
        });
        var logger = new RecordingLogger<PageFollowWelcomeBackgroundService>();
        var (service, queue, _) = Build(welcomeService, logger);
        await service.StartAsync(CancellationToken.None);
        var failingPage = Guid.NewGuid();

        queue.TryEnqueue(new PageFollowWelcome("u1", failingPage));
        queue.TryEnqueue(new PageFollowWelcome("u2", Guid.NewGuid()));

        await WaitFor(() => sent.Contains("u2"));
        await service.StopAsync(CancellationToken.None);
        var entry = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains(failingPage.ToString(), entry.Message);
        Assert.Contains("InvalidOperationException", entry.Message);
        Assert.DoesNotContain("head@school.test", entry.Message);
    }

    [Fact]
    public async Task Service_Stop_CancelsASendInProgress_WithoutLoggingAnError()
    {
        var started = new TaskCompletionSource();
        var welcomeService = Substitute.For<IPageFollowWelcomeService>();
        welcomeService.SendAsync(default!, default, default).ReturnsForAnyArgs(async ci =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ci.ArgAt<CancellationToken>(2));
        });
        var logger = new RecordingLogger<PageFollowWelcomeBackgroundService>();
        var (service, queue, _) = Build(welcomeService, logger);
        await service.StartAsync(CancellationToken.None);
        queue.TryEnqueue(new PageFollowWelcome("u1", Guid.NewGuid()));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Error);
    }
}
