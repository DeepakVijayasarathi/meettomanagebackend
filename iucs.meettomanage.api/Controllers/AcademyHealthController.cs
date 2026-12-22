using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// The academy's own health page: today's classes, connection quality, recordings. Built only from the
    /// signed-in academy's data, so unlike /api/monitoring it is safe for a tenant admin (no shared servers,
    /// logs, backups or other academies are reachable from it).
    /// </summary>
    [ApiController]
    [Route("api/academy-health")]
    public sealed class AcademyHealthController(IAcademyHealthService health) : ControllerBase
    {
        [HttpGet]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<AcademyHealthDto>> Get(CancellationToken ct) => Ok(await health.GetAsync(ct));
    }
}
