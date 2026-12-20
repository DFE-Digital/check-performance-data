using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Notify;

/// <summary>
/// Sends the page-follow welcomes that <see cref="PageFollowWelcomeQueue"/> holds, one at a time,
/// off the follow request. Each welcome gets a new DI scope, because the welcome service and its
/// DbContext are scoped. The service itself decides at send time whether to send (still following, suppression,
/// sending switch, paused outbox, 24 hour wait). A failed send is logged and the loop goes on.
/// </summary>
public sealed class PageFollowWelcomeBackgroundService(
    PageFollowWelcomeQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<PageFollowWelcomeBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var welcome in queue.Reader.ReadAllAsync(stoppingToken))
            {
                await SendAsync(welcome, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown. Welcomes still queued are dropped: the welcome is optional, and the
            // follow itself is already saved.
        }
    }

    private async Task SendAsync(PageFollowWelcome welcome, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<IPageFollowWelcomeService>();
            await service.SendAsync(welcome.UserSub, welcome.PageNodeId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Ids only. The exception message is not logged: it can hold the address.
            logger.LogError(
                "Could not send a page-follow welcome for page {PageNodeId}: {ExceptionType}",
                welcome.PageNodeId, ex.GetType().Name);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        await base.StopAsync(cancellationToken);
    }
}
