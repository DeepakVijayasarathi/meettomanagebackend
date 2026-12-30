using System.ComponentModel;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Makes browser recordings open at once (see <see cref="RecordingFaststart"/>): new ones shortly
    /// after they are saved, however they were saved, and earlier ones a few at a time, newest first.
    /// A file already repaired is recognised from its first bytes, so nothing has to be recorded in
    /// the database. Turn off with Recordings:RepairEnabled = false.
    /// </summary>
    public class RecordingFaststartBackgroundService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);
        private const int RepairsPerCycle = 5;
        private const int ChecksPerCycle = 100;
        private const int Attempts = 3;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<RecordingFaststartBackgroundService> _logger;
        private readonly bool _enabled;

        /// <summary>Keys needing nothing more (fine, repaired, or given up), and failures so far.</summary>
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);

        public RecordingFaststartBackgroundService(
            IServiceScopeFactory scopeFactory, IConfiguration configuration, ILogger<RecordingFaststartBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Recordings:RepairEnabled", true);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled) return;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunCycleAsync(stoppingToken);
                }
                catch (Win32Exception ex)
                {
                    _logger.LogWarning(ex, "ffmpeg is not installed, so recordings are not being repackaged.");
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Recording repackaging failed; retrying next interval.");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }

        private async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
            var direct = scope.ServiceProvider.GetRequiredService<IDirectUploadStorage>();

            var now = DateTime.UtcNow;
            var recordings = await unitOfWork.Repository<SessionRecording>().Query()
                .Where(r => r.ExpiresAtUtc == null || r.ExpiresAtUtc > now)
                .Select(r => new { r.StorageUrl, r.CreatedAtUtc })
                .ToListAsync(cancellationToken);
            recordings.AddRange(await unitOfWork.Repository<PersonalRoomRecording>().Query()
                .Select(r => new { r.StorageUrl, r.CreatedAtUtc })
                .ToListAsync(cancellationToken));

            // Only our own stored files: recordings held elsewhere are saved as full web addresses.
            var keys = recordings.OrderByDescending(r => r.CreatedAtUtc).Select(r => r.StorageUrl)
                .Where(k => k.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && !k.Contains("://") && !_done.Contains(k))
                .Distinct(StringComparer.Ordinal).Take(ChecksPerCycle).ToList();

            var repaired = 0;
            foreach (var key in keys)
            {
                try
                {
                    if (await RecordingFaststart.RepairAsync(storage, direct, key, cancellationToken))
                    {
                        _logger.LogInformation("Repackaged recording {Key} so it opens at once.", key);
                        if (++repaired == RepairsPerCycle) { _done.Add(key); break; }
                    }

                    _done.Add(key);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not Win32Exception)
                {
                    _failures[key] = _failures.GetValueOrDefault(key) + 1;
                    if (_failures[key] >= Attempts) _done.Add(key);
                    _logger.LogWarning(ex, "Could not repackage recording {Key}; it stays as it was.", key);
                }
            }
        }
    }
}
