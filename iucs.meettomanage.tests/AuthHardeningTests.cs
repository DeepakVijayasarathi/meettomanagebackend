using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Auth;
using iucs.meettomanage.application.Dto.Users;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>QA run 2026-12-12, agent-01 (auth & access): regression tests for the fixes in QA_RUN_2026-12-12/agent-01-auth.md.</summary>
public sealed class AuthHardeningTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly BcryptPasswordHasher _hasher = new();
    private readonly AuthService _auth;
    private readonly AuditLogService _audit;

    public AuthHardeningTests()
    {
        _audit = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
        var templates = new EmailTemplateService(_db.UnitOfWork, _audit, new MemoryCache(new MemoryCacheOptions()));
        var notifications = new NotificationService(_db.UnitOfWork, new FakeEmailSender(), templates, new FakePushSender(), NullLogger<NotificationService>.Instance);
        var vault = new AesGcmPinVault(Microsoft.Extensions.Options.Options.Create(new PinVaultOptions { Key = "test-key-test-key-test-key-test-key" }));
        _auth = new AuthService(_db.UnitOfWork, _hasher, new FakeTokenService(), _audit, notifications, new ConfigurationBuilder().Build(), vault);
    }

    public void Dispose() => _db.Dispose();

    private static string NewEmail(string prefix) => $"qa-test-{prefix}-{Guid.NewGuid():N}@example.com";

    // AUTH-04 -------------------------------------------------------------------------------

    [Fact]
    public async Task ChangePin_WrongCurrentPin_CountsTowardTheLockout()
    {
        var user = await _db.SeedUserAsync(NewEmail("cp"), _hasher.Hash("4821"), UserRole.Teacher);

        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                _auth.ChangePinAsync(user.Id, new ChangePinRequest { CurrentPin = "0000", NewPin = "9182" }));

        // Locked now: even the right current PIN is refused, here and at sign-in.
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            _auth.ChangePinAsync(user.Id, new ChangePinRequest { CurrentPin = "4821", NewPin = "9182" }));
        var login = await Assert.ThrowsAsync<UnauthorizedException>(() =>
            _auth.LoginAsync(new LoginRequest { Email = user.Email, Pin = "4821" }));
        Assert.Contains("Too many", login.Message);
    }

    // AUTH-05 -------------------------------------------------------------------------------

    [Fact]
    public async Task ResetPin_EndsTheLockout_AndSpendsEveryOtherOutstandingLink()
    {
        var user = await _db.SeedUserAsync(NewEmail("rp"), _hasher.Hash("4821"), UserRole.Parent);
        user.FailedLoginAttempts = 5;
        user.LockoutEndUtc = DateTime.UtcNow.AddMinutes(15);
        var older = new PinResetToken { UserId = user.Id, Token = SecureTokenGenerator.Generate(), ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30) };
        var newer = new PinResetToken { UserId = user.Id, Token = SecureTokenGenerator.Generate(), ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30) };
        _db.Context.AddRange(older, newer);
        await _db.Context.SaveChangesAsync();

        await _auth.ResetPinAsync(new ResetPinRequest { Token = newer.Token, NewPin = "7351" });

        var session = await _auth.LoginAsync(new LoginRequest { Email = user.Email, Pin = "7351" });
        Assert.Equal(user.Id, session.User.Id);
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            _auth.ResetPinAsync(new ResetPinRequest { Token = older.Token, NewPin = "1593" }));
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            _auth.ResetPinAsync(new ResetPinRequest { Token = newer.Token, NewPin = "1593" }));
    }

    [Fact]
    public async Task ResetPin_ExpiredOrUnknownToken_IsRefused()
    {
        var user = await _db.SeedUserAsync(NewEmail("rpx"), _hasher.Hash("4821"), UserRole.Parent);
        var expired = new PinResetToken { UserId = user.Id, Token = SecureTokenGenerator.Generate(), ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1) };
        _db.Context.Add(expired);
        await _db.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<DomainValidationException>(() => _auth.ResetPinAsync(new ResetPinRequest { Token = expired.Token, NewPin = "7351" }));
        await Assert.ThrowsAsync<DomainValidationException>(() => _auth.ResetPinAsync(new ResetPinRequest { Token = "not-a-token", NewPin = "7351" }));
        Assert.Equal(user.Id, (await _auth.LoginAsync(new LoginRequest { Email = user.Email, Pin = "4821" })).User.Id);
    }

    // AUTH-06 -------------------------------------------------------------------------------

    [Fact]
    public async Task DisableTwoFactor_WrongCodes_LockTheAccount()
    {
        var admin = await _db.SeedUserAsync(NewEmail("2fa"), _hasher.Hash("4821"), UserRole.Admin);
        var setup = await _auth.BeginTwoFactorSetupAsync(admin.Id);
        await _auth.EnableTwoFactorAsync(admin.Id, Totp.Code(Totp.FromBase32(setup.Secret), DateTime.UtcNow));

        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<DomainValidationException>(() => _auth.DisableTwoFactorAsync(admin.Id, "000000"));

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            _auth.DisableTwoFactorAsync(admin.Id, Totp.Code(Totp.FromBase32(setup.Secret), DateTime.UtcNow.AddSeconds(30))));
        Assert.True((await _auth.GetTwoFactorStatusAsync(admin.Id)).Enabled);
    }

    // AUTH-01 / AUTH-02 ---------------------------------------------------------------------

    private async Task<User> SubAdminAsync(params (string Module, bool View, bool Edit)[] grants)
    {
        var user = await _db.SeedUserAsync(NewEmail("sa"), _hasher.Hash("4821"), UserRole.SubAdmin);
        foreach (var g in grants)
            _db.Context.Add(new SubAdminPermission { UserId = user.Id, Module = g.Module, CanView = g.View, CanEdit = g.Edit });
        await _db.Context.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task CredentialGuard_SubAdminCannotTakeOverTheAdmin()
    {
        var admin = await _db.SeedUserAsync(NewEmail("adm"), _hasher.Hash("4821"), UserRole.Admin);
        var rm = await SubAdminAsync(("UserManagement", true, true));

        await Assert.ThrowsAsync<ForbiddenException>(() => CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, admin.Id));
    }

    [Fact]
    public async Task CredentialGuard_SubAdminCannotTakeOverAMorePowerfulSubAdmin_ButCanAnEqualOne()
    {
        var rm = await SubAdminAsync(("UserManagement", true, true));
        var finance = await SubAdminAsync(("UserManagement", true, false), ("BillingFinance", true, true));
        var peer = await SubAdminAsync(("UserManagement", true, false));

        await Assert.ThrowsAsync<ForbiddenException>(() => CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, finance.Id));
        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, peer.Id);
    }

    [Fact]
    public async Task CredentialGuard_AdminsAndFamilyOrTeacherTargets_AreUnaffected()
    {
        var admin = await _db.SeedUserAsync(NewEmail("adm"), _hasher.Hash("4821"), UserRole.Admin);
        var otherAdmin = await _db.SeedUserAsync(NewEmail("adm2"), _hasher.Hash("4821"), UserRole.Admin);
        var finance = await SubAdminAsync(("BillingFinance", true, true));
        var rm = await SubAdminAsync(("UserManagement", true, true));
        var parent = await _db.SeedUserAsync(NewEmail("par"), _hasher.Hash("4821"), UserRole.Parent);
        var teacher = await _db.SeedUserAsync(NewEmail("tch"), _hasher.Hash("4821"), UserRole.Teacher);

        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, admin.Id, otherAdmin.Id);
        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, admin.Id, finance.Id);
        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, parent.Id);
        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, teacher.Id);
        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, rm.Id);
        await CredentialActionGuard.EnsureCanManageAsync(_db.UnitOfWork, rm.Id, Guid.NewGuid());
    }

    // AUTH-03 -------------------------------------------------------------------------------

    private RolesController RolesAs(string role, params string[] permissions)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new(ClaimTypes.Role, role) };
        claims.AddRange(permissions.Select(p => new Claim(JwtTokenService.PermissionClaimType, p)));
        return new RolesController(new RoleService(_db.UnitOfWork, _audit))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
            },
        };
    }

    private static SaveRoleRequest Role(params PermissionDto[] permissions) =>
        new() { Name = $"qa-test-{Guid.NewGuid():N}"[..20], DisplayName = "QA-TEST role", Permissions = permissions.ToList() };

    [Fact]
    public async Task Roles_SubAdminCannotSaveARoleWithPermissionsTheyDontHold()
    {
        var controller = RolesAs(nameof(UserRole.SubAdmin), "Settings:View", "Settings:Edit");
        var escalate = Role(new PermissionDto { Module = "BillingFinance", CanView = true, CanApprove = true });

        await Assert.ThrowsAsync<ForbiddenException>(() => controller.Create(escalate, default));
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.Update(Guid.NewGuid(), escalate, default));
    }

    [Fact]
    public async Task Roles_SubAdminWithinTheirOwnGrants_PassesTheCeiling()
    {
        var controller = RolesAs(nameof(UserRole.SubAdmin), "Settings:View", "Settings:Edit");
        var within = Role(new PermissionDto { Module = "Settings", CanView = true });

        // Anything after the ceiling (e.g. module validation, the unknown id) is the service's business.
        var ex = await Record.ExceptionAsync(() => controller.Update(Guid.NewGuid(), within, default));
        Assert.IsNotType<ForbiddenException>(ex);
    }

    // AUTH-07 -------------------------------------------------------------------------------

    [Theory]
    [InlineData("/hubs/classroom", true)]
    [InlineData("/hubs/classroom/negotiate", true)]
    [InlineData("/api/auth/me", false)]
    [InlineData("/api/users/teachers", false)]
    [InlineData("/api/auth/passkey/register/options", false)]
    [InlineData("/hubsx", false)]
    public void HubOnlyTokens_AreAcceptedOnlyOnTheHubs(string path, bool allowed) =>
        Assert.Equal(allowed, HubOnlyTokenPath.IsAllowed(new PathString(path)));
}
