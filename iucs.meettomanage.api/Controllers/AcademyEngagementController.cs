using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>Student engagement (attendance, at-risk students) for the signed-in academy only. First names only.</summary>
    [ApiController]
    [Route("api/academy-health/engagement")]
    public sealed class AcademyEngagementController(IAcademyEngagementService engagement) : ControllerBase
    {
        [HttpGet]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<AcademyEngagementDto>> Get([FromQuery] string? range, CancellationToken ct)
        {
            if (!AcademyEngagementRules.TryParseRange(range, out var key, out _))
                return BadRequest(new { message = "Range must be 7d, 30d or 90d." });
            return Ok(await engagement.GetAsync(key, ct));
        }
    }
}
