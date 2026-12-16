using System.Security.Cryptography;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Settings;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// The icon of one academy's installed app. The platform console accepts an image of any shape and draws the two
    /// 512px PNGs itself: a plain one, and a maskable one with a solid background and room for the phone to crop it.
    /// </summary>
    public static class AppIcon
    {
        public const int Size = 512;
        public const int MaxBytes = 1_500_000;
        public const string NameKey = "pwa.appName";
        public const string IconKey = "pwa.iconUrl";
        public const string MaskableKey = "pwa.maskableIconUrl";

        /// <summary>Kind (as used in the URL) to the private setting that points at the stored file.</summary>
        public static readonly IReadOnlyDictionary<string, string> FileKeys = new Dictionary<string, string>
        {
            ["any"] = "pwa.iconFile",
            ["maskable"] = "pwa.maskableIconFile",
        };

        public static object[]? ManifestIcons(IReadOnlyDictionary<string, string?> publicSettings)
        {
            var icon = publicSettings.GetValueOrDefault(IconKey);
            var maskable = publicSettings.GetValueOrDefault(MaskableKey);
            if (string.IsNullOrWhiteSpace(icon) || string.IsNullOrWhiteSpace(maskable)) return null;
            return
            [
                new { src = icon, sizes = $"{Size}x{Size}", type = "image/png", purpose = "any" },
                new { src = maskable, sizes = $"{Size}x{Size}", type = "image/png", purpose = "maskable" },
            ];
        }

        public static async Task<(string Icon, string Maskable)> SaveAsync(IFileStorage storage, ISettingsService settings,
            Stream icon, Stream maskable, string publicBaseUrl, CancellationToken ct)
        {
            // Both are checked before either is stored, so a bad pair changes nothing.
            var plain = await ReadPngAsync(icon, ct);
            var padded = await ReadPngAsync(maskable, ct);
            var updates = new List<UpdateSettingRequest>();
            var urls = new List<string>();
            foreach (var (kind, urlKey, bytes) in new[] { ("any", IconKey, plain), ("maskable", MaskableKey, padded) })
            {
                using var content = new MemoryStream(bytes);
                var stored = await storage.StoreAsync(content, $"app-icon-{kind}.png", ct);
                var version = Convert.ToHexString(SHA256.HashData(bytes))[..10].ToLowerInvariant();
                var url = $"{publicBaseUrl}/api/settings/app-icon/{kind}?v={version}";
                urls.Add(url);
                updates.Add(Setting(FileKeys[kind], stored.RelativePath, isPublic: false));
                updates.Add(Setting(urlKey, url, isPublic: true));
            }
            await settings.UpsertAsync(updates, ct);
            return (urls[0], urls[1]);
        }

        public static async Task ClearAsync(ISettingsService settings, CancellationToken ct) =>
            await settings.UpsertAsync(
            [
                Setting(FileKeys["any"], null, isPublic: false), Setting(IconKey, null, isPublic: true),
                Setting(FileKeys["maskable"], null, isPublic: false), Setting(MaskableKey, null, isPublic: true),
            ], ct);

        private static UpdateSettingRequest Setting(string key, string? value, bool isPublic) =>
            new() { Key = key, Value = value, Category = SettingCategory.Branding, IsPublic = isPublic };

        private static async Task<byte[]> ReadPngAsync(Stream content, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();
            if (bytes.Length > MaxBytes) throw new DomainValidationException("The app icon is too large.");
            if (BrandLogo.Detect(bytes, "icon.png") != "image/png" || AppManifestController.ImageSize(bytes) is not (Size, Size))
                throw new DomainValidationException($"The app icon must be a {Size}x{Size} PNG.");
            return bytes;
        }
    }
}
