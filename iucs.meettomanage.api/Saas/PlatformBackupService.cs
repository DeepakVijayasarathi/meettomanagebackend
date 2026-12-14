using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace iucs.meettomanage.api.Saas;

public sealed class BackupItem
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Db { get; set; } = "";
    public string Status { get; set; } = "pending";   // pending | dumping | uploading | success | failed
    public long? Size { get; set; }
    public string? Error { get; set; }
    public long? DurationMs { get; set; }
}
public sealed record BackupLogLine(DateTime T, string Level, string Msg);
public sealed record BackupRunView(Guid Id, string Trigger, string Status, DateTime StartedAt, DateTime? FinishedAt, int Total, int Done, int Ok, int Failed, string? Error, List<BackupItem> Items);
public sealed record BackupStatusView(bool Running, BackupRunView? Current, List<BackupRunView> Runs);

/// <summary>
/// Backs up every tenant database (plus the master registry) with pg_dump, uploads each dump to Google Drive and
/// keeps only the newest N per database. Progress is persisted in platform_backup_run so every API instance and the
/// console show the same live state. Starting a run takes a PostgreSQL advisory lock, so a manual click and the
/// scheduler (or two API replicas) can never run it twice at once.
/// </summary>
public sealed class PlatformBackupService(IDbContextFactory<MasterDbContext> factory, PlatformBackupSettingsService settingsStore,
    PlatformBackupDrive drive, IConfiguration configuration, IHostApplicationLifetime lifetime, ILogger<PlatformBackupService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex SafeDb = new(@"^[A-Za-z0-9_][A-Za-z0-9_-]{0,62}$", RegexOptions.Compiled);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);
    private const int KeepRuns = 50;

    public async Task<Guid> StartAsync(string trigger, CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        if (!settings.DriveConfigured) throw new DomainValidationException("Google Drive is not configured. Save the Drive details first.");
        var id = Guid.Empty;
        await SaasWorkerLock.RunExclusiveAsync(factory, "platform-backup-start", async token =>
        {
            await using var db = await factory.CreateDbContextAsync(token);
            var cutoff = DateTime.UtcNow - StaleAfter;
            if (await db.PlatformBackupRuns.AnyAsync(r => r.Status == "running" && r.UpdatedAtUtc > cutoff, token)) return;
            await CloseStaleAsync(db, token);
            var run = new PlatformBackupRun { Trigger = trigger };
            db.PlatformBackupRuns.Add(run);
            await db.SaveChangesAsync(token);
            id = run.Id;
        }, ct);
        if (id == Guid.Empty) throw new ConflictException("A backup is already running.");
        _ = Task.Run(() => ExecuteAsync(id, settings, lifetime.ApplicationStopping));
        return id;
    }

    public async Task<BackupStatusView> GetStatusAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await CloseStaleAsync(db, ct);
        var rows = await db.PlatformBackupRuns.AsNoTracking().OrderByDescending(r => r.StartedAtUtc).Take(30).ToListAsync(ct);
        var views = rows.Select(ToView).ToList();
        return new BackupStatusView(views.Any(v => v.Status == "running"), views.FirstOrDefault(v => v.Status == "running"), views);
    }

    public async Task<List<BackupLogLine>?> GetLogAsync(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var json = await db.PlatformBackupRuns.AsNoTracking().Where(r => r.Id == id).Select(r => r.LogJson).FirstOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<List<BackupLogLine>>(json, Json) ?? [];
    }

    private static async Task CloseStaleAsync(MasterDbContext db, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow - StaleAfter;
        foreach (var run in await db.PlatformBackupRuns.Where(r => r.Status == "running" && r.UpdatedAtUtc < cutoff).ToListAsync(ct))
        { run.Status = "failed"; run.Error = "Interrupted (the service stopped or restarted)."; run.FinishedAtUtc = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
    }

    private static BackupRunView ToView(PlatformBackupRun r) => new(r.Id, r.Trigger, r.Status, r.StartedAtUtc, r.FinishedAtUtc, r.Total, r.Done, r.Ok, r.Failed, r.Error,
        JsonSerializer.Deserialize<List<BackupItem>>(r.ItemsJson, Json) ?? []);

    private async Task ExecuteAsync(Guid runId, PlatformBackupSettings settings, CancellationToken stopping)
    {
        var items = new List<BackupItem>(); var log = new List<BackupLogLine>();
        PlatformBackupRun run;
        await using (var db = await factory.CreateDbContextAsync(CancellationToken.None)) run = await db.PlatformBackupRuns.AsNoTracking().SingleAsync(r => r.Id == runId, CancellationToken.None);
        var flushLock = new SemaphoreSlim(1, 1);
        async Task Flush(bool final = false)
        {
            await flushLock.WaitAsync();
            try
            {
                run.ItemsJson = JsonSerializer.Serialize(items, Json); run.LogJson = JsonSerializer.Serialize(log.TakeLast(1500), Json); run.UpdatedAtUtc = DateTime.UtcNow;
                await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
                db.PlatformBackupRuns.Update(run);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex) { logger.LogWarning(ex, "Could not save backup progress."); }
            finally { flushLock.Release(); }
        }
        void Log(string level, string msg) { log.Add(new BackupLogLine(DateTime.UtcNow, level, msg)); logger.Log(level == "error" ? LogLevel.Warning : LogLevel.Information, "Backup: {Message}", msg); }

        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var heartbeat = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try { while (await timer.WaitForNextTickAsync(heartbeatCts.Token)) await Flush(); } catch (OperationCanceledException) { }
        });
        var tempDir = Path.Combine(Path.GetTempPath(), "mtm-backups");
        try
        {
            Directory.CreateDirectory(tempDir);
            Log("info", "Checking Google Drive folder access...");
            Log("info", $"Drive folder: {await drive.CheckAsync(settings, stopping)}");
            await Flush();

            Log("info", "Reading the tenant list from the master database...");
            await using var master = await factory.CreateDbContextAsync(stopping);
            var tenants = await master.Tenants.AsNoTracking().Where(t => t.Status == domain.Entities.Tenancy.TenantStatus.Active || t.Status == domain.Entities.Tenancy.TenantStatus.Suspended)
                .OrderBy(t => t.Code).Select(t => new BackupItem { Code = t.Code, Name = t.Name, Db = t.DatabaseName }).ToListAsync(stopping);
            var masterName = new NpgsqlConnectionStringBuilder(master.Database.GetConnectionString()).Database ?? "";
            if (masterName.Length > 0) tenants.Insert(0, new BackupItem { Code = "_master", Name = "Master registry", Db = masterName });
            var existing = (await master.Database.SqlQuery<string>($"SELECT datname AS \"Value\" FROM pg_database").ToListAsync(stopping)).ToHashSet();
            var server = new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("TenantServer") ?? configuration.GetConnectionString("MasterDb"));

            items.AddRange(tenants); run.Total = items.Count;
            Log("info", $"{items.Count} database(s) to back up (keeping the latest {settings.Keep} per database)");
            await Flush();

            foreach (var item in items)
            {
                var started = Stopwatch.StartNew(); string? file = null;
                try
                {
                    if (!SafeDb.IsMatch(item.Db)) throw new InvalidOperationException("unsafe database name");
                    if (!existing.Contains(item.Db)) throw new InvalidOperationException("database does not exist on the server");
                    item.Status = "dumping"; Log("info", $"[{item.Code}] dumping {item.Db}"); await Flush();
                    var name = $"{item.Code}__{item.Db}__{DateTime.UtcNow:yyyy-MM-dd_HH-mm-ss}.dump";
                    file = Path.Combine(tempDir, $"{Guid.NewGuid():N}.dump");
                    await DumpAsync(settings.PgDumpPath, server, item.Db, file, stopping);
                    var size = new FileInfo(file).Length;
                    if (size < 100) throw new InvalidOperationException("the dump file is empty");
                    item.Size = size; item.Status = "uploading";
                    Log("info", $"[{item.Code}] uploading {name} ({size / 1048576.0:F2} MB) to Drive"); await Flush();
                    var newId = await drive.UploadAsync(settings, file, name, item.Db, stopping);
                    // Prune only after the new backup is safely on Drive.
                    var older = (await drive.ListAsync(settings, item.Db, stopping)).Where(f => f.Id != newId).OrderByDescending(f => f.CreatedTime).Skip(settings.Keep - 1).ToList();
                    foreach (var old in older) { await drive.DeleteAsync(settings, old.Id, stopping); Log("info", $"  retention: deleted old Drive backup {old.Name}"); }
                    item.Status = "success"; run.Ok++;
                    Log("info", $"[{item.Code}] done in {started.Elapsed.TotalSeconds:F1}s");
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    item.Status = "failed"; item.Error = Trim(ex.Message); run.Failed++;
                    Log("error", $"[{item.Code}] FAILED: {item.Error}");
                }
                finally { if (file is not null) try { File.Delete(file); } catch { } }
                item.DurationMs = started.ElapsedMilliseconds; run.Done++; await Flush();
            }
            run.Status = run.Failed == 0 ? "success" : run.Ok == 0 ? "failed" : "partial";
        }
        catch (Exception ex)
        {
            run.Status = "failed"; run.Error = Trim(ex.Message);
            Log("error", $"Run aborted: {run.Error}");
        }
        finally
        {
            heartbeatCts.Cancel(); await heartbeat;
            run.FinishedAtUtc = DateTime.UtcNow;
            Log(run.Status == "success" ? "info" : "error", $"Run finished: {run.Status} ({run.Ok} ok, {run.Failed} failed)");
            await Flush(true);
            try
            {
                await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
                var cutoff = await db.PlatformBackupRuns.OrderByDescending(r => r.StartedAtUtc).Skip(KeepRuns).Select(r => (DateTime?)r.StartedAtUtc).FirstOrDefaultAsync();
                if (cutoff is not null) await db.PlatformBackupRuns.Where(r => r.StartedAtUtc <= cutoff).ExecuteDeleteAsync();
            }
            catch (Exception ex) { logger.LogWarning(ex, "Could not prune old backup runs."); }
        }
    }

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    private static async Task DumpAsync(string pgDump, NpgsqlConnectionStringBuilder server, string db, string file, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(string.IsNullOrWhiteSpace(pgDump) ? "pg_dump" : pgDump)
        { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        // Arguments are passed as a list (no shell), and the password goes through the environment, never the command line.
        foreach (var arg in new[] { "-h", server.Host ?? "localhost", "-p", server.Port.ToString(), "-U", server.Username ?? "postgres", "-Fc", "-f", file, "-d", db }) psi.ArgumentList.Add(arg);
        psi.Environment["PGPASSWORD"] = server.Password ?? "";
        Process process;
        try { process = Process.Start(psi)!; }
        catch (Win32Exception) { throw new InvalidOperationException("pg_dump was not found on the server. Install the PostgreSQL client tools or set the pg_dump path in the backup settings."); }
        using (process)
        {
            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
            _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromHours(2));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch { } throw new InvalidOperationException("pg_dump was cancelled or timed out."); }
            if (process.ExitCode != 0) throw new InvalidOperationException("pg_dump failed: " + Trim((await stderr).Trim()));
        }
    }
}
