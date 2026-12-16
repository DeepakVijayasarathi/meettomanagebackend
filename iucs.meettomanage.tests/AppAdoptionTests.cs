using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class AppAdoptionTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static MobileAppInstallation Install(Guid userId, string platform, double daysAgo, bool notifications = false) => new()
    {
        InstallationId = Guid.NewGuid().ToString("N"), UserId = userId, Role = "Parent", Platform = platform,
        AppVersion = "1.0.0", NotificationsEnabled = notifications, LastSeenAtUtc = Now.AddDays(-daysAgo),
    };

    [Fact]
    public async Task SplitsWebAndNativeAndCountsEachPersonOnce()
    {
        using var database = new TestDatabase();
        var first = await database.SeedUserAsync("first@example.com", "hash");
        var second = await database.SeedUserAsync("second@example.com", "hash", UserRole.Teacher);
        database.Context.MobileAppInstallations.AddRange(
            Install(first.Id, "web", 0.5, notifications: true),
            Install(first.Id, "web", 3),
            Install(first.Id, "android", 0.5, notifications: true),
            Install(second.Id, "web", 20),
            Install(second.Id, "ios", 60, notifications: true),
            Install(second.Id, "web", 120, notifications: true));
        database.Context.WebPushSubscriptions.AddRange(
            new WebPushSubscription { UserId = first.Id, Endpoint = "a", EndpointHash = "a", P256dh = "k", Auth = "k" },
            new WebPushSubscription { UserId = first.Id, Endpoint = "b", EndpointHash = "b", P256dh = "k", Auth = "k" });
        await database.Context.SaveChangesAsync();

        var result = await AppAdoptionStats.ComputeAsync(database.Context, Now);

        Assert.Equal(new AppAdoptionChannel(3, 3, 1, 1, 1, 2), result.Web);
        Assert.Equal(new AppAdoptionChannel(2, 1, 1, 1, 1, 1), result.Native);
        Assert.Equal(2, result.ActiveUsers30d);
        Assert.Equal(1, result.WebPushUsers);
        Assert.Equal(2, result.EligibleUsers);
    }

    [Fact]
    public async Task OneAcademysDatabaseNeverShowsInAnothersCounts()
    {
        using var mine = new TestDatabase();
        using var other = new TestDatabase();
        var user = await other.SeedUserAsync("other@example.com", "hash");
        other.Context.MobileAppInstallations.Add(Install(user.Id, "web", 0.1, notifications: true));
        await other.Context.SaveChangesAsync();

        var result = await AppAdoptionStats.ComputeAsync(mine.Context, Now);

        Assert.Equal(new AppAdoptionChannel(0, 0, 0, 0, 0, 0), result.Web);
        Assert.Equal(0, result.ActiveUsers30d);
        Assert.Equal(0, result.EligibleUsers);
    }

    [Fact]
    public void EndpointsAreLimitedToTheAcademyAdminAndThePlatformOperator()
    {
        var academy = typeof(AppAdoptionController).GetCustomAttributes(true).OfType<AuthorizeAttribute>().Single();
        var platform = typeof(PlatformAppAdoptionController).GetCustomAttributes(true).OfType<AuthorizeAttribute>().Single();

        Assert.Equal(nameof(UserRole.Admin), academy.Roles);
        Assert.Equal("PlatformAdmin", platform.Policy);
    }
}
