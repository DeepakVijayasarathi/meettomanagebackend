using System.Net;
using System.Net.Sockets;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Saas;

/// <summary>What the console may see: the address and whether a key exists. The key itself has no getter anywhere.</summary>
public sealed record PlatformBackupConfigView(string BaseUrl, bool HasApiKey, bool Configured);

/// <summary>
/// Connection settings for the db-backup-tool service, kept in the master database (platform_settings).
/// The API key is AES-GCM encrypted by <see cref="IPinVault"/> before it is stored and is only ever decrypted
/// server-side, at the moment a request is forwarded; no endpoint returns it. Values set here win over
/// BackupService:* configuration, which remains the fallback.
/// </summary>
public sealed class PlatformBackupSettingsService(IDbContextFactory<MasterDbContext> factory, IPinVault vault, IConfiguration configuration)
{
    private const string UrlKey = "backup.baseUrl";
    private const string SecretKey = "backup.apiKey.secret";

    public async Task<PlatformBackupConfigView> GetViewAsync(CancellationToken ct = default)
    {
        var (url, key) = await ResolveAsync(ct);
        return new PlatformBackupConfigView(url ?? "", key is not null, url is not null && key is not null);
    }

    /// <summary>Server-side only. Never pass the result to a response.</summary>
    public async Task<(string? BaseUrl, string? ApiKey)> ResolveAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.PlatformSettings.AsNoTracking().Where(x => x.Key == UrlKey || x.Key == SecretKey)
            .ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        var url = rows.GetValueOrDefault(UrlKey);
        var secret = rows.GetValueOrDefault(SecretKey);
        var key = string.IsNullOrWhiteSpace(secret) ? null : vault.TryReveal(secret);
        url = string.IsNullOrWhiteSpace(url) ? configuration["BackupService:BaseUrl"] : url;
        key ??= configuration["BackupService:ApiKey"];
        return (string.IsNullOrWhiteSpace(url) ? null : url.TrimEnd('/'), string.IsNullOrWhiteSpace(key) ? null : key);
    }

    /// <summary>Returns an error message, or null when saved. A blank <paramref name="apiKey"/> keeps the stored key.</summary>
    public async Task<string?> SaveAsync(string baseUrl, string? apiKey, CancellationToken ct = default)
    {
        if (ValidateBaseUrl(baseUrl) is { } problem) return problem;
        if (!string.IsNullOrEmpty(apiKey) && (apiKey.Length is < 16 or > 256 || apiKey.Any(char.IsWhiteSpace) || apiKey.Any(char.IsControl)))
            return "The API key must be 16-256 characters with no spaces.";

        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.PlatformSettings.Where(x => x.Key == UrlKey || x.Key == SecretKey).ToDictionaryAsync(x => x.Key, ct);
        Upsert(UrlKey, baseUrl.Trim().TrimEnd('/'));
        if (!string.IsNullOrEmpty(apiKey)) Upsert(SecretKey, vault.Protect(apiKey));
        await db.SaveChangesAsync(ct);
        return null;

        void Upsert(string key, string value)
        {
            if (!rows.TryGetValue(key, out var row)) { row = new PlatformSetting { Key = key }; db.PlatformSettings.Add(row); }
            row.Value = value; row.UpdatedAtUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// The key is sent to this address, so it must be a plain http(s) origin: no credentials, query or fragment,
    /// no cloud-metadata/link-local targets, and no clear-text http to a public host.
    /// </summary>
    public static string? ValidateBaseUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 300 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            return "Enter a valid http or https address, e.g. http://localhost:4400.";
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.AbsolutePath.Trim('/').Length > 0)
            return "Enter only the address (scheme, host and port), with no path, credentials or query.";
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
        {
            if (ip.IsIPv6LinkLocal || (ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [169, 254, ..]) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
                return "That address is not allowed.";
        }
        if (uri.Scheme == "http" && !IsPrivateHost(uri))
            return "Use https for a backup service on another network; plain http is only allowed for localhost and private addresses.";
        return null;
    }

    private static bool IsPrivateHost(Uri uri)
    {
        if (uri.IsLoopback) return true;
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
        {
            if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6SiteLocal || ip.GetAddressBytes()[0] is 0xfc or 0xfd;
            return ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..];
        }
        return !uri.Host.Contains('.'); // a single-label name such as a Docker/Compose service ("db-backup")
    }
}
