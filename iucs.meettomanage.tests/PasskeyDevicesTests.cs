using System.Security.Claims;
using System.Text.Json;
using Fido2NetLib;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class PasskeyDevicesTests : IDisposable
{
    private const string Origin = "https://app.test";
    private readonly TestDatabase _db = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
    }

    private PasskeyController Controller(Guid? userId = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = Origin })
            .Build();
        var http = new DefaultHttpContext();
        http.Request.Headers.Origin = Origin;
        if (userId is { } id)
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString())], "test"));
        // The auth service and hasher are not reached by anything tested here.
        return new PasskeyController(_db.Context, _cache, null!, null!, configuration)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
    }

    private Task<User> UserAsync() => _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "pin-hash");

    private async Task<PasskeyCredential> CredentialAsync(Guid userId, string credentialId, string? name = "Chrome on Android")
    {
        var row = new PasskeyCredential
        {
            UserId = userId,
            CredentialId = credentialId,
            PublicKey = [1, 2, 3],
            PinStamp = "stale",
            DeviceName = name,
        };
        _db.Context.PasskeyCredentials.Add(row);
        await _db.Context.SaveChangesAsync();
        return row;
    }

    private async Task<IReadOnlyList<PasskeyController.DeviceResponse>> ListAsync(Guid userId)
    {
        var result = await Controller(userId).Devices(CancellationToken.None);
        return Assert.IsAssignableFrom<IReadOnlyList<PasskeyController.DeviceResponse>>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    [Fact]
    public async Task List_ShowsOnlyTheCallersDevices()
    {
        var mine = await UserAsync();
        var other = await UserAsync();
        await CredentialAsync(mine.Id, "mine", name: null);
        await CredentialAsync(other.Id, "theirs");

        var device = Assert.Single(await ListAsync(mine.Id));

        Assert.Equal("mine", device.CredentialId);
        Assert.Equal("Unknown device", device.DeviceName);
        Assert.Null(device.LastUsedAtUtc);
        Assert.False(device.Active);
    }

    [Fact]
    public async Task Remove_RefusesAnotherUsersDevice()
    {
        var mine = await UserAsync();
        var other = await UserAsync();
        var theirs = await CredentialAsync(other.Id, "theirs");

        var result = await Controller(mine.Id).RemoveDevice(theirs.Id, CancellationToken.None);

        Assert.IsType<NotFoundObjectResult>(result);
        Assert.Single(await ListAsync(other.Id));
    }

    [Fact]
    public async Task Remove_SoftDeletesAndTheKeyCanNoLongerSignIn()
    {
        var user = await UserAsync();
        var row = await CredentialAsync(user.Id, "gone");

        Assert.IsType<NoContentResult>(await Controller(user.Id).RemoveDevice(row.Id, CancellationToken.None));

        Assert.Empty(await ListAsync(user.Id));
        var stored = await _db.Context.PasskeyCredentials.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == row.Id);
        Assert.True(stored.IsDeleted);
        Assert.IsType<NotFoundObjectResult>(await Controller(user.Id).RemoveDevice(row.Id, CancellationToken.None));

        // The real sign-in path: the removed key is turned away before any signature is looked at.
        var options = Assert.IsType<ContentResult>(Controller().LoginOptions(new() { Email = user.Email }));
        using var json = JsonDocument.Parse(options.Content!);
        var login = await Controller().Login(new()
        {
            Email = user.Email,
            ChallengeId = json.RootElement.GetProperty("challengeId").GetString()!,
            Credential = new AuthenticatorAssertionRawResponse { Id = "gone" },
        }, CancellationToken.None);
        Assert.IsType<UnauthorizedObjectResult>(login.Result);
    }
}
