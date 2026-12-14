using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.api.Saas;
using iucs.meettomanage.application.Common.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Platform console "Database backups": settings, run now, progress, history and the files on Google Drive.
/// Platform-admin only. Secrets (Google client secret / refresh token) are accepted here and stored encrypted, but no
/// response ever contains them. Changes and runs are written to the platform audit log by <see cref="PlatformAuditFilter"/>.
/// </summary>
[ApiController, Route("api/platform/backups"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformBackupsController(PlatformBackupSettingsService settings, PlatformBackupService backups, PlatformBackupDrive drive,
    ILogger<PlatformBackupsController> logger) : ControllerBase
{
    /// <summary>Write-only secrets: a blank value keeps what is stored.</summary>
    public sealed class BackupConfigRequest
    {
        /// <summary>"time" (cron) or "interval" (every IntervalMinutes).</summary>
        [Required, MaxLength(10)] public string Mode { get; set; } = "time";
        public int IntervalMinutes { get; set; } = 60;
        [MaxLength(100)] public string Cron { get; set; } = "";
        public bool Enabled { get; set; }
        [Required, MaxLength(60)] public string TimeZone { get; set; } = "";
        [Range(1, 30)] public int Keep { get; set; } = 3;
        [MaxLength(400)] public string? PgDumpPath { get; set; }
        [MaxLength(300)] public string? DriveFolderId { get; set; }
        [MaxLength(250)] public string? DriveClientId { get; set; }
        [MaxLength(250)] public string? DriveClientSecret { get; set; }
        [MaxLength(600)] public string? DriveRefreshToken { get; set; }
    }

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await settings.GetViewAsync(ct));
    }

    [HttpPut("config")]
    public async Task<IActionResult> SaveConfig(BackupConfigRequest r, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var problem = await settings.SaveAsync(new PlatformBackupConfigInput(r.Mode, r.IntervalMinutes, r.Cron, r.Enabled, r.TimeZone, r.Keep, r.PgDumpPath,
            r.DriveFolderId, r.DriveClientId, r.DriveClientSecret, r.DriveRefreshToken), ct);
        if (problem is not null) throw new DomainValidationException(problem);
        return Ok(await settings.GetViewAsync(ct));
    }

    /// <summary>Checks the saved Google credentials and folder.</summary>
    [HttpPost("test-drive")]
    public async Task<IActionResult> TestDrive(CancellationToken ct)
    {
        var s = await settings.GetAsync(ct);
        if (!s.DriveConfigured) throw new DomainValidationException("Save the Drive folder, client ID, client secret and refresh token first.");
        try { return Ok(new { ok = true, folder = await drive.CheckAsync(s, ct) }); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw DriveProblem(ex); }
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await backups.GetStatusAsync(ct));
    }

    [HttpGet("files")]
    public async Task<IActionResult> Files(CancellationToken ct)
    {
        var s = await settings.GetAsync(ct);
        if (!s.DriveConfigured) return Ok(Array.Empty<object>());
        try { return Ok((await drive.ListAsync(s, null, ct)).Select(f => new { f.Id, f.Name, f.Size, CreatedTime = f.CreatedTime, f.Db })); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw DriveProblem(ex); }
    }

    [HttpGet("runs/{id:guid}/log")]
    public async Task<IActionResult> RunLog(Guid id, CancellationToken ct)
        => await backups.GetLogAsync(id, ct) is { } log ? Ok(log) : throw new NotFoundException("Backup run", id);

    [HttpPost("run")]
    public async Task<IActionResult> Run(CancellationToken ct)
    {
        await backups.StartAsync("manual", ct);
        return Accepted(new { started = true });
    }

    /// <summary>Google's message is useful to the operator and never contains the credentials sent to it.</summary>
    private AppException DriveProblem(Exception ex)
    {
        logger.LogWarning(ex, "Google Drive request failed.");
        var message = ex is Google.GoogleApiException g ? g.Error?.Message ?? g.Message : ex is Google.Apis.Auth.OAuth2.Responses.TokenResponseException t ? t.Error?.ErrorDescription ?? t.Error?.Error ?? "Google rejected the credentials." : ex.Message;
        return new DomainValidationException("Google Drive: " + (message.Length > 300 ? message[..300] : message));
    }
}
