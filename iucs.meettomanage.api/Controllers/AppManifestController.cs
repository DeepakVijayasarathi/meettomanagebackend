using System.Text.RegularExpressions;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// The web app manifest of one academy, so a parent who installs from /t/{code}/... gets that academy's name, logo and
    /// colour. The web host serves it as /t/{code}/manifest.webmanifest by proxying here (its CSP only allows a manifest
    /// from its own origin), so every URL in it is either root-relative to the web host or absolute. Public branding only.
    /// </summary>
    [ApiController]
    [Route("api/settings/app-manifest")]
    public partial class AppManifestController(IFileStorage storage, ISettingsService settings) : ControllerBase
    {
        /// <summary>Android's largest required icon; a smaller or non-square logo keeps the platform icons.</summary>
        private const int MinIconSize = 512;

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Get(CancellationToken cancellationToken)
        {
            if (HttpContext.Items["TenantPathCode"] is not string code) return NotFound();

            var values = (await settings.GetPublicAsync(cancellationToken)).ToDictionary(x => x.Key, x => x.Value);
            // The installed app's own name and icon win over the portal's brand name and logo.
            var name = values.GetValueOrDefault(AppIcon.NameKey)?.Trim();
            if (string.IsNullOrEmpty(name)) name = values.GetValueOrDefault(BrandSettings.NameKey)?.Trim();
            if (string.IsNullOrEmpty(name)) name = BrandSettings.DefaultName;
            var color = values.GetValueOrDefault(BrandSettings.PrimaryColorKey)?.Trim();
            if (color is null || !HexColor().IsMatch(color)) color = "#F97316";

            var icons = AppIcon.ManifestIcons(values) ?? await LogoIconsAsync(values.GetValueOrDefault(BrandLogo.UrlKey), cancellationToken) ??
            [
                new { src = "/icon-192.png", sizes = "192x192", type = "image/png", purpose = "any" },
                new { src = "/icon-512.png", sizes = "512x512", type = "image/png", purpose = "any" },
                new { src = "/icon-maskable-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" },
            ];

            Response.Headers.CacheControl = "no-cache";
            return new JsonResult(new
            {
                id = $"/t/{code}/",
                name,
                short_name = name,
                start_url = $"/t/{code}/login?source=pwa",
                // Whole site, not /t/{code}/: signing out or an expired session lands on /login inside the app.
                scope = "/",
                display = "standalone",
                orientation = "any",
                lang = "en-IN",
                background_color = "#FFFFFF",
                theme_color = color,
                icons,
            })
            { ContentType = "application/manifest+json" };
        }

        /// <summary>The uploaded logo as the app icon, declared with its real size; null when it cannot serve as one.</summary>
        private async Task<object[]?> LogoIconsAsync(string? logoUrl, CancellationToken cancellationToken)
        {
            // A typed-in external logo URL has no known size; only the uploaded file can be checked.
            if (logoUrl is null || !logoUrl.Contains("/api/settings/brand-logo", StringComparison.Ordinal)) return null;
            var logo = await BrandLogo.OpenAsync(storage, settings, cancellationToken);
            if (logo is null) return null;
            await using var content = logo.Value.Content;
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            if (ImageSize(buffer.ToArray()) is not var (width, height) || width != height || width < MinIconSize) return null;
            return [new { src = logoUrl, sizes = $"{width}x{height}", type = logo.Value.ContentType, purpose = "any" }];
        }

        /// <summary>Pixel size from the header of a PNG, JPEG or WebP file; null when it cannot be read.</summary>
        public static (int Width, int Height)? ImageSize(ReadOnlySpan<byte> b)
        {
            if (b.Length >= 24 && b[0] == 0x89 && b[1] == 0x50)
                return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);

            if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
            {
                // Walk the segments to the start-of-frame marker (C0-CF, except the table markers C4, C8 and CC).
                for (var i = 2; i + 9 <= b.Length && b[i] == 0xFF;)
                {
                    var marker = b[i + 1];
                    if (marker == 0xFF) { i++; continue; }
                    if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                        return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                    i += 2 + ((b[i + 2] << 8) | b[i + 3]);
                }
                return null;
            }

            if (b.Length >= 30 && b[0] == 'R' && b[8] == 'W')
            {
                if (b[15] == 'X') // VP8X
                    return (1 + (b[24] | (b[25] << 8) | (b[26] << 16)), 1 + (b[27] | (b[28] << 8) | (b[29] << 16)));
                if (b[15] == 'L') // VP8L: two 14-bit values after the 0x2F signature
                    return (1 + (b[21] | ((b[22] & 0x3F) << 8)), 1 + ((b[22] >> 6) | (b[23] << 2) | ((b[24] & 0x0F) << 10)));
                if (b[15] == ' ') // VP8
                    return ((b[26] | (b[27] << 8)) & 0x3FFF, (b[28] | (b[29] << 8)) & 0x3FFF);
            }
            return null;
        }

        [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
        private static partial Regex HexColor();
    }
}
