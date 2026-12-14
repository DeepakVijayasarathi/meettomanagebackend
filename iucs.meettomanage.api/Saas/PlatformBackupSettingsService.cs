using System.Text.RegularExpressions;
using Cronos;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Saas;

/// <summary>What the console may read. Secrets have no value here, only "is set" flags.</summary>
public sealed record PlatformBackupConfigView(string Cron, bool Enabled, string TimeZone, int Keep, string PgDumpPath,
    string DriveFolderId, string DriveClientId, bool HasDriveClientSecret, bool HasDriveRefreshToken, bool DriveConfigured, DateTime? NextRunUtc);

/// <summary>What the console may send. Blank secrets keep the stored value.</summary>
public sealed record PlatformBackupConfigInput(string Cron, bool Enabled, string TimeZone, int Keep, string? PgDumpPath,
    string? DriveFolderId, string? DriveClientId, string? DriveClientSecret, string? DriveRefreshToken);

/// <summary>Server-side only, includes the decrypted secrets. Never serialise this to a response.</summary>
public sealed record PlatformBackupSettings(string Cron, bool Enabled, string TimeZone, int Keep, string PgDumpPath,
    string DriveFolderId, string DriveClientId, string DriveClientSecret, string DriveRefreshToken)
{
    public bool DriveConfigured => DriveFolderId.Length > 0 && DriveClientId.Length > 0 && DriveClientSecret.Length > 0 && DriveRefreshToken.Length > 0;
}

/// <summary>
/// Backup settings, kept in the master database (platform_setting). The Google client secret and refresh token
/// are AES-GCM encrypted by <see cref="IPinVault"/> before storage and decrypted only inside the server when a
/// backup runs; no endpoint returns them.
/// </summary>
public sealed class PlatformBackupSettingsService(IDbContextFactory<MasterDbContext> factory, IPinVault vault)
{
    private const string Root = "backup.";
    public const string DefaultCron = "30 2 * * *";

    public async Task<PlatformBackupSettings> GetAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.PlatformSettings.AsNoTracking().Where(x => x.Key.StartsWith(Root)).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        string Text(string k, string d = "") => rows.GetValueOrDefault(Root + k) is { Length: > 0 } v ? v : d;
        string Secret(string k) => rows.GetValueOrDefault(Root + k) is { Length: > 0 } v ? vault.TryReveal(v) ?? "" : "";
        return new PlatformBackupSettings(Text("cron", DefaultCron), Text("enabled") == "true", Text("timezone", "Asia/Kolkata"),
            int.TryParse(Text("keep"), out var keep) ? Math.Clamp(keep, 1, 30) : 3, Text("pgDumpPath"),
            Text("drive.folderId"), Text("drive.clientId"), Secret("drive.clientSecret"), Secret("drive.refreshToken"));
    }

    public async Task<PlatformBackupConfigView> GetViewAsync(CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        return new PlatformBackupConfigView(s.Cron, s.Enabled, s.TimeZone, s.Keep, s.PgDumpPath, s.DriveFolderId, s.DriveClientId,
            s.DriveClientSecret.Length > 0, s.DriveRefreshToken.Length > 0, s.DriveConfigured, NextRun(s.Cron, s.TimeZone));
    }

    public static DateTime? NextRun(string cron, string timeZone)
    {
        try { return CronExpression.Parse(cron, CronFormat.Standard).GetNextOccurrence(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZone)); }
        catch { return null; }
    }

    /// <summary>Returns an error message, or null when saved.</summary>
    public async Task<string?> SaveAsync(PlatformBackupConfigInput input, CancellationToken ct = default)
    {
        var cron = (input.Cron ?? "").Trim();
        if (cron.Length is 0 or > 100 || !CronExpression.TryParse(cron, CronFormat.Standard, out _)) return "Enter a valid 5-field cron expression, e.g. 30 2 * * *.";
        var tz = (input.TimeZone ?? "").Trim();
        try { TimeZoneInfo.FindSystemTimeZoneById(tz); } catch { return "Unknown time zone. Use an IANA name such as Asia/Kolkata or UTC."; }
        if (input.Keep is < 1 or > 30) return "Keep between 1 and 30 backups per database.";
        var pg = (input.PgDumpPath ?? "").Trim();
        if (pg.Length > 0 && ValidatePgDumpPath(pg) is { } pgProblem) return pgProblem;
        var folder = ExtractFolderId(input.DriveFolderId);
        if ((input.DriveFolderId ?? "").Trim().Length > 0 && folder is null) return "Enter the Drive folder link or its ID.";
        var clientId = (input.DriveClientId ?? "").Trim();
        if (clientId.Length > 250 || clientId.Any(char.IsWhiteSpace)) return "The Google client ID is not valid.";
        var secret = (input.DriveClientSecret ?? "").Trim();
        if (secret.Length > 0 && (secret.Length > 250 || secret.Any(char.IsWhiteSpace))) return "The Google client secret is not valid.";
        var token = (input.DriveRefreshToken ?? "").Trim();
        if (token.Length > 0 && (token.Length > 600 || token.Any(char.IsWhiteSpace))) return "The Google refresh token is not valid.";

        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.PlatformSettings.Where(x => x.Key.StartsWith(Root)).ToDictionaryAsync(x => x.Key, ct);
        Upsert("cron", cron); Upsert("enabled", input.Enabled ? "true" : "false"); Upsert("timezone", tz); Upsert("keep", input.Keep.ToString());
        Upsert("pgDumpPath", pg); Upsert("drive.folderId", folder ?? ""); Upsert("drive.clientId", clientId);
        if (secret.Length > 0) Upsert("drive.clientSecret", vault.Protect(secret));
        if (token.Length > 0) Upsert("drive.refreshToken", vault.Protect(token));
        await db.SaveChangesAsync(ct);
        return null;

        void Upsert(string key, string value)
        {
            if (!rows.TryGetValue(Root + key, out var row)) { row = new PlatformSetting { Key = Root + key }; db.PlatformSettings.Add(row); }
            row.Value = value; row.UpdatedAtUtc = DateTime.UtcNow;
        }
    }

    /// <summary>Accepts a bare folder ID or a drive.google.com folder link.</summary>
    public static string? ExtractFolderId(string? value)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0) return null;
        var link = Regex.Match(value, @"/folders/([A-Za-z0-9_-]{10,100})");
        if (link.Success) return link.Groups[1].Value;
        return Regex.IsMatch(value, @"^[A-Za-z0-9_-]{10,100}$") ? value : null;
    }

    /// <summary>The only thing this setting may point at is the pg_dump program itself.</summary>
    public static string? ValidatePgDumpPath(string path)
    {
        if (path.Length > 400 || path.Contains('\0') || !Path.IsPathRooted(path)) return "Enter the full path to pg_dump, or leave it blank to use the server's PATH.";
        var name = Path.GetFileName(path);
        if (!name.Equals("pg_dump", StringComparison.OrdinalIgnoreCase) && !name.Equals("pg_dump.exe", StringComparison.OrdinalIgnoreCase)) return "The path must point to the pg_dump program.";
        return File.Exists(path) ? null : "pg_dump was not found at that path on the server.";
    }
}
