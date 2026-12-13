using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Platform console "Database backups" page. The backups themselves are made by the separate
/// db-backup-tool service (related-tools/db-backup-tool), which dumps every tenant database and
/// uploads it to Google Drive. This controller is the only door to it: the service is never exposed to
/// browsers, and only a platform-admin token gets through. State-changing calls are written to the
/// platform audit log by <see cref="Saas.PlatformAuditFilter"/>.
/// Config: BackupService:BaseUrl (e.g. http://db-backup:4400) and BackupService:ApiKey.
/// </summary>
[ApiController, Route("api/platform/backups"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformBackupsController(IConfiguration configuration, IHttpClientFactory http,
    ILogger<PlatformBackupsController> logger) : ControllerBase
{
    public sealed class BackupSettingsRequest
    {
        [MaxLength(100)] public string? Cron { get; set; }
        public bool? Enabled { get; set; }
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
        var baseUrl = configuration["BackupService:BaseUrl"]?.TrimEnd('/');
        var apiKey = configuration["BackupService:ApiKey"];
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
            return Problem(detail: "The backup service is not configured (BackupService:BaseUrl / ApiKey).", statusCode: StatusCodes.Status503ServiceUnavailable);
        try
        {
            using var request = new HttpRequestMessage(method, baseUrl + path);
            request.Headers.Add("X-Api-Key", apiKey);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await http.CreateClient().SendAsync(request, ct);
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
