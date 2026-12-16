using iucs.meettomanage.api.Services;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>Serves one academy's installed-app icon; public, because phones fetch it without signing in.</summary>
    [ApiController]
    [Route("api/settings/app-icon")]
    public class AppIconController(IFileStorage storage, ISettingsService settings) : ControllerBase
    {
        [HttpGet("{kind}")]
        [AllowAnonymous]
        public async Task<IActionResult> Get(string kind, CancellationToken cancellationToken)
        {
            if (!AppIcon.FileKeys.TryGetValue(kind, out var key)) return NotFound();
            var path = (await settings.GetAllAsync(cancellationToken)).FirstOrDefault(x => x.Key == key)?.Value;
            if (string.IsNullOrWhiteSpace(path)) return NotFound();
            var stream = await storage.OpenReadAsync(path, cancellationToken);
            if (stream is null) return NotFound();
            // The URL carries a content hash, so a new upload is a new address.
            Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(stream, "image/png");
        }
    }
}
