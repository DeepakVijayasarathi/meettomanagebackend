using System.Buffers.Text;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Fido2NetLib;
using Fido2NetLib.Objects;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Auth;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Fingerprint / face sign-in (WebAuthn passkeys). Challenges are one-time and held in memory, which suits the
/// single API instance this runs as.
/// </summary>
[ApiController, Route("api/auth/passkey"), EnableRateLimiting("login")]
public sealed class PasskeyController(
    MeetToManageDbContext db, IMemoryCache cache, IAuthService auth, IPasswordHasher hasher, IConfiguration configuration) : ControllerBase
{
    private static readonly TimeSpan ChallengeLife = TimeSpan.FromMinutes(5);

    public sealed class EnrolOptionsRequest { [Required, StringLength(16)] public string Pin { get; set; } = null!; }
    public sealed class EnrolRequest
    {
        [Required] public string ChallengeId { get; set; } = null!;
        [Required] public AuthenticatorAttestationRawResponse Credential { get; set; } = null!;
    }
    public sealed class LoginOptionsRequest { [Required, StringLength(256)] public string Email { get; set; } = null!; }
    public sealed class PasskeyLoginRequest
    {
        [Required, StringLength(256)] public string Email { get; set; } = null!;
        [Required] public string ChallengeId { get; set; } = null!;
        [Required] public AuthenticatorAssertionRawResponse Credential { get; set; } = null!;
    }

    /// <summary>One enrolled device. <c>Active</c> is false once a PIN change has retired the key.</summary>
    public sealed record DeviceResponse(
        Guid Id, string CredentialId, string DeviceName, DateTime AddedAtUtc, DateTime? LastUsedAtUtc, bool Active);

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string DeviceName(string userAgent)
    {
        bool Has(string token) => userAgent.Contains(token, StringComparison.OrdinalIgnoreCase);
        // Order matters: Edge, Opera and Samsung also say "Chrome", nearly everything says "Safari",
        // Android says "Linux" and iPhone says "Mac OS X".
        var browser = Has("Edg") ? "Edge"
            : Has("OPR/") ? "Opera"
            : Has("SamsungBrowser") ? "Samsung Internet"
            : Has("Firefox") || Has("FxiOS") ? "Firefox"
            : Has("Chrome") || Has("CriOS") ? "Chrome"
            : Has("Safari") ? "Safari"
            : null;
        var system = Has("iPhone") ? "iPhone"
            : Has("iPad") ? "iPad"
            : Has("Android") ? "Android"
            : Has("Windows") ? "Windows"
            : Has("Macintosh") ? "Mac"
            : Has("CrOS") ? "Chromebook"
            : Has("Linux") ? "Linux"
            : null;
        if (browser is null) return system ?? "Unknown device";
        return system is null ? browser : $"{browser} on {system}";
    }

    private static string Stamp(string pinHash) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pinHash)));

    /// <summary>The page's own origin, accepted only when it is one of the origins this API already trusts.</summary>
    private Fido2 Fido()
    {
        var origin = Request.Headers.Origin.ToString().TrimEnd('/');
        var allowed = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || !(allowed.Contains("*") || allowed.Any(a => string.Equals(a.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase))))
            throw new DomainValidationException("Fingerprint sign-in is not available on this address.");
        return new Fido2(new Fido2Configuration
        {
            ServerDomain = uri.Host,
            ServerName = "Meet to Manage",
            Origins = new HashSet<string> { origin },
        });
    }

    private string Remember(object value)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        cache.Set("passkey:" + id, value, ChallengeLife);
        return id;
    }

    private T Take<T>(string id) where T : class
    {
        var key = "passkey:" + id;
        var value = cache.Get<T>(key);
        cache.Remove(key);
        return value ?? throw new DomainValidationException("That request expired. Please try again.");
    }

    private static async Task<T> Verify<T>(Func<Task<T>> check)
    {
        try { return await check(); }
        catch (Fido2VerificationException) { throw new DomainValidationException("The device check failed. Sign in with your PIN."); }
    }

    private sealed record Enrolment(Guid UserId, CredentialCreateOptions Options);
    private sealed record Assertion(AssertionOptions Options);

    [HttpPost("register/options"), Authorize]
    public async Task<IActionResult> EnrolOptions(EnrolOptionsRequest request, CancellationToken ct)
    {
        var userId = UserId;
        var user = await db.Users.FirstAsync(x => x.Id == userId, ct);
        if (user.LockoutEndUtc is { } end && end > DateTime.UtcNow) return BadRequest(new { error = "Too many attempts. Try again later." });
        // Re-entering the PIN stops someone with an unattended session from adding their own fingerprint.
        if (!hasher.Verify(request.Pin, user.PinHash))
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= 5) user.LockoutEndUtc = DateTime.UtcNow.AddMinutes(15);
            await db.SaveChangesAsync(ct);
            return BadRequest(new { error = "That PIN is not correct." });
        }

        var existing = await db.PasskeyCredentials.Where(x => x.UserId == userId).Select(x => x.CredentialId).ToListAsync(ct);
        var options = Fido().RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = userId.ToByteArray(), Name = user.Email, DisplayName = $"{user.FirstName} {user.LastName}".Trim() },
            ExcludeCredentials = existing.Select(x => new PublicKeyCredentialDescriptor(Base64Url.DecodeFromChars(x))).ToList(),
            AuthenticatorSelection = new AuthenticatorSelection
            {
                AuthenticatorAttachment = AuthenticatorAttachment.Platform,
                ResidentKey = ResidentKeyRequirement.Required,
                UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
        });
        return Content($"{{\"challengeId\":\"{Remember(new Enrolment(userId, options))}\",\"options\":{options.ToJson()}}}", "application/json");
    }

    [HttpPost("register"), Authorize]
    public async Task<IActionResult> Enrol(EnrolRequest request, CancellationToken ct)
    {
        var enrolment = Take<Enrolment>(request.ChallengeId);
        var userId = UserId;
        if (enrolment.UserId != userId) return BadRequest(new { error = "That request expired. Please try again." });
        var made = await Verify(() => Fido().MakeNewCredentialAsync(new MakeNewCredentialParams
        {
            AttestationResponse = request.Credential,
            OriginalOptions = enrolment.Options,
            IsCredentialIdUniqueToUserCallback = async (args, token) =>
            {
                var id = Base64Url.EncodeToString(args.CredentialId);
                return !await db.PasskeyCredentials.AnyAsync(x => x.CredentialId == id, token);
            },
        }, ct));
        var pinHash = await db.Users.Where(x => x.Id == userId).Select(x => x.PinHash).FirstAsync(ct);
        db.PasskeyCredentials.Add(new PasskeyCredential
        {
            UserId = userId,
            CredentialId = Base64Url.EncodeToString(made.Id),
            PublicKey = made.PublicKey,
            SignCount = made.SignCount,
            PinStamp = Stamp(pinHash),
            DeviceName = DeviceName(Request.Headers.UserAgent.ToString()),
        });
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // Signed-in housekeeping, so outside the tight sign-in limit: opening the account dialog must not use it up.
    [HttpGet("devices"), Authorize, DisableRateLimiting]
    public async Task<ActionResult<IReadOnlyList<DeviceResponse>>> Devices(CancellationToken ct)
    {
        var userId = UserId;
        var pinHash = await db.Users.Where(x => x.Id == userId).Select(x => x.PinHash).FirstAsync(ct);
        var stamp = Stamp(pinHash);
        var rows = await db.PasskeyCredentials.Where(x => x.UserId == userId).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
        return Ok(rows.Select(x => new DeviceResponse(
            x.Id, x.CredentialId, x.DeviceName ?? "Unknown device",
            DateTime.SpecifyKind(x.CreatedAtUtc, DateTimeKind.Utc),
            x.LastUsedAtUtc is { } used ? DateTime.SpecifyKind(used, DateTimeKind.Utc) : null,
            x.PinStamp == stamp)).ToList());
    }

    [HttpDelete("devices/{id:guid}"), Authorize, DisableRateLimiting]
    public async Task<IActionResult> RemoveDevice(Guid id, CancellationToken ct)
    {
        var userId = UserId;
        // Scoped to the caller: someone else's id looks exactly like one that doesn't exist.
        var row = await db.PasskeyCredentials.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (row is null) return NotFound(new { error = "That device is no longer registered." });
        // A soft delete: the global query filter then hides the key from sign-in.
        db.PasskeyCredentials.Remove(row);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // The email only picks the academy. No account is looked up here, so this reveals nothing about who exists.
    [HttpPost("options"), AllowAnonymous]
    public IActionResult LoginOptions(LoginOptionsRequest request)
    {
        var options = Fido().GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [],
            UserVerification = UserVerificationRequirement.Required,
        });
        return Content($"{{\"challengeId\":\"{Remember(new Assertion(options))}\",\"options\":{options.ToJson()}}}", "application/json");
    }

    [HttpPost("login"), AllowAnonymous]
    public async Task<ActionResult<LoginResponse>> Login(PasskeyLoginRequest request, CancellationToken ct)
    {
        var assertion = Take<Assertion>(request.ChallengeId);
        var credentialId = request.Credential.Id;
        var row = await db.PasskeyCredentials.Include(x => x.User).FirstOrDefaultAsync(x => x.CredentialId == credentialId, ct);
        if (row is null || row.PinStamp != Stamp(row.User.PinHash))
            return Unauthorized(new { error = "Fingerprint sign-in is no longer set up. Sign in with your PIN." });
        var result = await Verify(() => Fido().MakeAssertionAsync(new MakeAssertionParams
        {
            AssertionResponse = request.Credential,
            OriginalOptions = assertion.Options,
            StoredPublicKey = row.PublicKey,
            StoredSignatureCounter = (uint)row.SignCount,
            IsUserHandleOwnerOfCredentialIdCallback = (args, _) =>
                Task.FromResult(args.UserHandle.AsSpan().SequenceEqual(row.UserId.ToByteArray())),
        }, ct));
        row.SignCount = result.SignCount;
        row.LastUsedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(await auth.LoginVerifiedUserAsync(row.UserId, ct));
    }
}
