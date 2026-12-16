using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Deletes sign-ups that nobody confirmed, once they are older than the number of days an admin
/// set on the Email settings page. Does nothing while the admin has the deletion turned off. The
/// purge is safe to run on every worker at once: each run deletes the same rows or none. Same
/// loop and two-overload shape as <see cref="EmailLogRetentionJob"/>.
/// </summary>
public sealed class UnconfirmedSignupPurgeJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UnconfirmedSignupPurgeJob> _logger;
    private readonly TimeSpan _interval;

    public UnconfirmedSignupPurgeJob(
        IServiceScopeFactory scopeFactory,
        ILogger<UnconfirmedSignupPurgeJob> logger,
        TimeSpan? interval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromHours(24);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unconfirmed sign-up purge tick failed.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        RunOnceAsync(
            services.GetRequiredService<ISettingService>(),
            services.GetRequiredService<IUnconfirmedSignupPurgeService>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            (services.GetService<IOptions<NotificationAbuseSettings>>()?.Value ?? new NotificationAbuseSettings())
                .ConfirmationLifetime,
            cancellationToken);

    public async Task RunOnceAsync(
        ISettingService settings,
        IUnconfirmedSignupPurgeService purge,
        TimeProvider clock,
        TimeSpan confirmationLifetime,
        CancellationToken cancellationToken)
    {
        if (!await settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled))
        {
            return;
        }

        // A value saved before the minimum was raised is treated as the minimum, so the cutoff is
        // never later than the configured life of a confirm link.
        var days = UnconfirmedSignupPurgeRules.ClampDays(
            await settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays), confirmationLifetime);
        if (days > UnconfirmedSignupPurgeRules.MaxDays)
        {
            _logger.LogWarning(
                "Unconfirmed sign-up deletion is set to wait {Days} days; skipping the purge. Choose a number from {Min} to {Max}.",
                days, UnconfirmedSignupPurgeRules.MinDays(confirmationLifetime), UnconfirmedSignupPurgeRules.MaxDays);
            return;
        }

        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-days);
        var result = await purge.PurgeAsync(cutoff, cancellationToken);
        if (result.Total > 0)
        {
            _logger.LogInformation(
                "Deleted {Subscribers} unconfirmed sign-ups, {PendingRequests} unused confirmation requests and {EmailLogRows} logged emails older than {Days} days.",
                result.Subscribers, result.PendingRequests, result.EmailLogRows, days);
        }
    }
}
