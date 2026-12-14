using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using System.Text.Json;
using iucs.meettomanage.api.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Platform console "Database backups" page. The backups themselves are made by the separate
/// db-backup-tool service (related-tools/db-backup-tool), which dumps every tenant database and
/// uploads it to Google Drive. This controller is the only door to it: the service is never exposed to
/// browsers, and only a platform-admin token gets through. State-changing calls are written to the
/// platform audit log by <see cref="Saas.PlatformAuditFilter"/>.
/// Connection (address + API key) is set from the page and stored by <see cref="Saas.PlatformBackupSettingsService"/>;
/// BackupService:BaseUrl / ApiKey configuration is only a fallback.
/// </summary>
[ApiController, Route("api/platform/backups"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformBackupsController(PlatformBackupSettingsService settings, IHttpClientFactory http,
    ILogger<PlatformBackupsController> logger) : ControllerBase
{
    public sealed class BackupSettingsRequest
    {
        [MaxLength(100)] public string? Cron { get; set; }
        public bool? Enabled { get; set; }
    }

    /// <summary>Write-only secret: the request may carry the key, no response ever does.</summary>
    public sealed class BackupConfigRequest
    {
        [Required, MaxLength(300)] public string BaseUrl { get; set; } = "";
        /// <summary>Blank keeps the stored key.</summary>
        [MaxLength(256)] public string? ApiKey { get; set; }
    }

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await settings.GetViewAsync(ct));
    }

    [HttpPut("config")]
    public async Task<IActionResult> SaveConfig(BackupConfigRequest request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (await settings.SaveAsync(request.BaseUrl, request.ApiKey, ct) is { } problem)
            return Problem(detail: problem, statusCode: StatusCodes.Status400BadRequest);
        return Ok(await settings.GetViewAsync(ct));
    }

    [HttpGet("status")]
    public Task<IActionResult> Status(CancellationToken ct) => Forward(HttpMethod.Get, "/api/status", null, ct);

    [HttpGet("files")]
    public Task<IActionResult> Files(CancellationToken ct) => Forward(HttpMethod.Get, "/api/drive", null, ct);

    [HttpGet("runs/{id:guid}/log")]
    public Task<IActionResult> RunLog(Guid id, CancellationToken ct) => Forward(HttpMethod.Get, $"/api/runs/{id}/log", null, ct);

    [HttpPost("run")]
    public Task<IActionResult> Run(CancellationToken ct) => Forward(HttpMethod.Post, "/api/run", "{}", ct);

    [HttpPut("settings")]
    public Task<IActionResult> SaveSettings(BackupSettingsRequest request, CancellationToken ct)
        => Forward(HttpMethod.Put, "/api/settings", JsonSerializer.Serialize(new
        {
            cron = request.Cron?.Trim(),
            enabled = request.Enabled,
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }), ct);

    private async Task<IActionResult> Forward(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        var (baseUrl, apiKey) = await settings.ResolveAsync(ct);
        if (baseUrl is null || apiKey is null)
            return Problem(detail: "The backup service is not configured. Enter its address and API key under Connection.", statusCode: StatusCodes.Status503ServiceUnavailable);
        try
        {
            using var request = new HttpRequestMessage(method, baseUrl + path);
            request.Headers.Add("X-Api-Key", apiKey);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await http.CreateClient("DbBackup").SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return Content(body, "application/json");

            // The console treats a 401 as "platform session expired", so an upstream auth failure must not surface as one.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                logger.LogError("Backup service rejected the configured API key.");
                return Problem(detail: "The backup service rejected the platform's credentials.", statusCode: StatusCodes.Status502BadGateway);
            }
            string? message = null;
            try { message = JsonDocument.Parse(body).RootElement.GetProperty("error").GetString(); } catch { }
            return Problem(detail: message ?? "The backup service could not complete the request.", statusCode: (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Backup service is unreachable.");
            return Problem(detail: "The backup service is unreachable.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
