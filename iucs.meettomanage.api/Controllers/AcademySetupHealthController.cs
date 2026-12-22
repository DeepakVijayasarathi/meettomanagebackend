using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>Setup &amp; data health: gaps in the signed-in academy's own setup that would otherwise surface as a failed class.</summary>
    [ApiController]
    [Route("api/academy-health/setup")]
    public sealed class AcademySetupHealthController(IAcademySetupHealthService setup) : ControllerBase
    {
        [HttpGet]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<AcademySetupHealthDto>> Get(CancellationToken ct) => Ok(await setup.GetAsync(ct));
    }
}
