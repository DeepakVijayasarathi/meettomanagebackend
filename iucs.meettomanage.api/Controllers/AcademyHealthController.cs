using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// The academy's own health page: classes, teachers, students, connection quality, recordings. Built only from the
    /// signed-in academy's data, so unlike /api/monitoring it is safe for a tenant admin (no shared servers,
    /// logs, backups or other academies are reachable from it).
    /// </summary>
    [ApiController]
    [Route("api/academy-health")]
    public sealed class AcademyHealthController(IAcademyHealthService health) : ControllerBase
    {
        [HttpGet]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<AcademyHealthDto>> Get([FromQuery] string? range, CancellationToken ct)
        {
            if (!AcademyHealthAnalytics.TryParseRange(range, out var spec))
                return BadRequest(new { message = "Range must be 24h, 7d or 30d." });
            return Ok(await health.GetAsync(spec.Key, ct));
        }

        [HttpGet("sessions/{id:guid}/timeline")]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<SessionTimelineDto>> Timeline(Guid id, CancellationToken ct)
            => await health.GetTimelineAsync(id, ct) is { } t ? Ok(t) : NotFound(new { message = "Class not found." });

        [HttpGet("diagnostics")]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<AcademyDiagnosticsDto>> Diagnostics([FromQuery] string? range, [FromServices] IAcademyDiagnosticsService diagnostics, CancellationToken ct)
        {
            if (!AcademyHealthAnalytics.TryParseRange(range, out var spec))
                return BadRequest(new { message = "Range must be 24h, 7d or 30d." });
            return Ok(await diagnostics.GetAsync(spec.Key, ct));
        }
    }
}
