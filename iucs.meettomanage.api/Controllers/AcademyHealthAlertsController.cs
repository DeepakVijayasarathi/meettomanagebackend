using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>Opt-in alerts for the academy's own health page: settings and the last alerts sent.</summary>
    [ApiController]
    [Route("api/academy-health/alerts")]
    public sealed class AcademyHealthAlertsController(IAcademyHealthAlertService alerts) : ControllerBase
    {
        [HttpGet]
        [HasPermission(PermissionModule.SystemMonitoring, PermissionAction.View)]
        public async Task<ActionResult<AcademyHealthAlertsDto>> Get(CancellationToken ct) => Ok(await alerts.GetAsync(ct));

        [HttpPut]
        [HasPermission(PermissionModule.Settings, PermissionAction.Edit)]
        public async Task<ActionResult<AcademyHealthAlertsDto>> Put([FromBody] AcademyHealthAlertSettingsDto settings, CancellationToken ct) =>
            Ok(await alerts.UpdateAsync(settings, ct));
    }
}
