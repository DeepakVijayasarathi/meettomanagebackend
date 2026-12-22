using System.Security.Claims;
using iucs.meettomanage.application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>Client-side connection diagnostics from the live-class page. Fire-and-forget on the client; never blocks a class.</summary>
    [ApiController, Route("api/class-telemetry"), Authorize]
    public sealed class ClassTelemetryController(IClassTelemetryService telemetry) : ControllerBase
    {
        [HttpPost, EnableRateLimiting("class-telemetry"), RequestSizeLimit(2048)]
        public async Task<IActionResult> Post([FromBody] ClassTelemetryRequest request, CancellationToken ct)
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Unauthorized();
            var result = await telemetry.RecordAsync(userId, request, ct);
            return result is { } r ? StatusCode(r.Status, new { message = r.Message }) : NoContent();
        }
    }
}
