using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Notify;

/// <summary>
/// Sends the sign-up confirmation emails that <see cref="SignupConfirmationQueue"/> holds, one at a
/// time, off the request. Each email gets a new DI scope, because the mailer and its email log are
/// scoped. A failed send is logged and the loop goes on to the next email.
/// </summary>
public sealed class SignupConfirmationBackgroundService(
    SignupConfirmationQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<SignupConfirmationBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var email in queue.Reader.ReadAllAsync(stoppingToken))
            {
                await SendAsync(email, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown. Emails still queued are lost. Their links were never marked as emailed, so
            // a repeat sign-up after the grace sends a fresh link.
        }
    }

    private async Task SendAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var sender = scope.ServiceProvider.GetRequiredService<SignupConfirmationSender>();
            await sender.SendAsync(email, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The exception is not passed to the logger: its message can hold the address. The
            // type and a masked message are enough to start an investigation.
            logger.LogError(
                "Could not send a sign-up confirmation for {Target}: {ExceptionType}: {Error}",
                email.Target, ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        await base.StopAsync(cancellationToken);
    }
}
