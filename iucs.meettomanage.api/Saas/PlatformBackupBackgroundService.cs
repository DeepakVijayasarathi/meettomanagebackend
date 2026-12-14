using Cronos;

namespace iucs.meettomanage.api.Saas;

/// <summary>
/// Fires the scheduled database backup. It wakes every 30 seconds and starts a run when the saved cron expression
/// had an occurrence since the previous check. Every API instance runs it; <see cref="PlatformBackupService.StartAsync"/>
/// takes an advisory lock so only one actually starts. A run missed while the API was down is not replayed.
/// </summary>
public sealed class PlatformBackupBackgroundService(PlatformBackupSettingsService settingsStore, PlatformBackupService backups,
    ILogger<PlatformBackupBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);   // let start-up migrations finish
        var last = DateTime.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            try
            {
                var s = await settingsStore.GetAsync(stoppingToken);
                if (s.Enabled && s.DriveConfigured
                    && CronExpression.Parse(s.Cron, CronFormat.Standard).GetNextOccurrence(last, TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone), inclusive: false) is { } due && due <= now)
                {
                    logger.LogInformation("Scheduled database backup is due ({Due:u}).", due);
                    await backups.StartAsync("scheduled", stoppingToken);
                }
            }
            catch (iucs.meettomanage.application.Common.Exceptions.ConflictException) { /* another instance or a manual run has it */ }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Scheduled backup check failed."); }
            last = now;
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }
}
