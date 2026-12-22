using iucs.meettomanage.application.Services;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Every five minutes, tells an academy's admins about a teacher no-show, repeated connection drops,
    /// a class with no recording or a run of late starts. Registered as a tenant worker, so each academy
    /// gets its own instance and database scope. An academy that has not switched alerts on is untouched.
    /// </summary>
    public class AcademyHealthAlertBackgroundService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<AcademyHealthAlertBackgroundService> _logger;

        public AcademyHealthAlertBackgroundService(IServiceScopeFactory scopeFactory, ILogger<AcademyHealthAlertBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // A short pause first keeps start-up (and short-lived test hosts) free of background work.
            await Task.Delay(StartupDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var alerts = scope.ServiceProvider.GetRequiredService<IAcademyHealthAlertService>();
                    var raised = await alerts.EvaluateAsync(DateTime.UtcNow, stoppingToken);
                    if (raised > 0) _logger.LogInformation("Academy health alerts raised: {Count}", raised);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Academy health alert cycle failed; retrying next interval.");
                }
                await Task.Delay(Interval, stoppingToken);
            }
        }
    }
}
