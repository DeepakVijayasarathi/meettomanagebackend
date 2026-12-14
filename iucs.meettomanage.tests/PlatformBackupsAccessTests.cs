using System.Reflection;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace iucs.meettomanage.tests;

public class PlatformBackupsAccessTests
{
    /// <summary>Backups can start dumps and hold Drive credentials: platform admin only, never anonymous.</summary>
    [Fact]
    public void BackupEndpoints_RequireThePlatformAdminPolicy()
    {
        var type = typeof(PlatformBackupsController);
        Assert.Contains("PlatformAdmin", type.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy));
        var actions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();
        Assert.NotEmpty(actions);
        Assert.All(actions, a => Assert.Empty(a.GetCustomAttributes<AllowAnonymousAttribute>()));
    }
}

public class PlatformBackupConfigSecurityTests
{
    /// <summary>Secrets are write-only: no type the console can read may carry their value.</summary>
    [Fact]
    public void ConfigView_CarriesOnlyIsSetFlagsForSecrets()
    {
        var props = typeof(PlatformBackupConfigView).GetProperties();
        Assert.Contains(props, p => p.Name == nameof(PlatformBackupConfigView.HasDriveClientSecret) && p.PropertyType == typeof(bool));
        Assert.Contains(props, p => p.Name == nameof(PlatformBackupConfigView.HasDriveRefreshToken) && p.PropertyType == typeof(bool));
        Assert.DoesNotContain(props, p => p.PropertyType == typeof(string) && (p.Name.Contains("Secret") || p.Name.Contains("Token") || p.Name.Contains("Password")));
    }

    [Fact]
    public void NoControllerActionReturnsTheServerSideSettingsType()
    {
        // PlatformBackupSettings holds decrypted secrets and must stay server-side.
        var actions = typeof(PlatformBackupsController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.DoesNotContain(actions, m => m.ReturnType.GenericTypeArguments.Contains(typeof(PlatformBackupSettings)));
    }

    [Theory]
    [InlineData("30 2 * * *", true)]
    [InlineData("*/15 * * * *", true)]
    [InlineData("38 19 * * *", true)]
    [InlineData("bad", false)]
    [InlineData("", false)]
    [InlineData("* * * *", false)]
    public void Cron_IsValidated(string cron, bool valid) =>
        Assert.Equal(valid, Cronos.CronExpression.TryParse(cron, Cronos.CronFormat.Standard, out _));

    [Theory]
    [InlineData("1AbCdEfGhIjKlMnOpQrStUv_-123", "1AbCdEfGhIjKlMnOpQrStUv_-123")]
    [InlineData("https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOpQrStUv_-123?usp=sharing", "1AbCdEfGhIjKlMnOpQrStUv_-123")]
    [InlineData("https://drive.google.com/drive/u/0/folders/1AbCdEfGhIjKlMnOpQrStUv_-123", "1AbCdEfGhIjKlMnOpQrStUv_-123")]
    [InlineData("short", null)]
    [InlineData("a b c d e f g h i j k l", null)]
    [InlineData("'; drop--", null)]
    [InlineData("", null)]
    public void DriveFolder_AcceptsALinkOrAnId(string input, string? expected) =>
        Assert.Equal(expected, PlatformBackupSettingsService.ExtractFolderId(input));

    [Theory]
    [InlineData("pg_dump")]                       // not rooted
    [InlineData("C:\\Windows\\System32\\cmd.exe")]  // not pg_dump
    [InlineData("/bin/sh")]
    [InlineData("/usr/bin/pg_dump_evil")]
    public void PgDumpPath_MayOnlyPointAtPgDump(string path) => Assert.NotNull(PlatformBackupSettingsService.ValidatePgDumpPath(path));
}

public class PlatformBackupScheduleTests
{
    private static PlatformBackupSettings Settings(string mode, int minutes = 30, bool enabled = true, DateTime? anchor = null) =>
        new(mode, minutes, "30 2 * * *", enabled, "UTC", 3, "", "folder", "id", "secret", "token", anchor);

    private static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Interval_RunsEveryNMinutesAfterTheLastRunStarted()
    {
        var next = PlatformBackupSchedule.NextRunUtc(Settings("interval", 30, anchor: Now.AddHours(-5)), lastRunStartedUtc: Now.AddMinutes(-10), Now);
        Assert.Equal(Now.AddMinutes(20), next);   // 10 minutes ago + 30
    }

    [Fact]
    public void Interval_WithNoRunYet_CountsFromWhenTheScheduleWasSaved()
    {
        Assert.Equal(Now.AddMinutes(-20).AddMinutes(30), PlatformBackupSchedule.NextRunUtc(Settings("interval", 30, anchor: Now.AddMinutes(-20)), null, Now));
    }

    [Fact]
    public void Interval_SavedAfterTheLastRun_RestartsTheClock()
    {
        // An old run must not make a freshly saved "every 30 minutes" fire immediately.
        var next = PlatformBackupSchedule.NextRunUtc(Settings("interval", 30, anchor: Now.AddMinutes(-1)), Now.AddDays(-2), Now);
        Assert.Equal(Now.AddMinutes(29), next);
    }

    [Fact]
    public void Interval_IsDueOnceTheDurationHasPassed()
    {
        var next = PlatformBackupSchedule.NextRunUtc(Settings("interval", 30, anchor: Now.AddHours(-1)), Now.AddMinutes(-31), Now);
        Assert.True(next <= Now);
    }

    [Fact]
    public void TimeBased_UsesTheCronExpression() =>
        Assert.Equal(new DateTime(2026, 12, 15, 2, 30, 0, DateTimeKind.Utc), PlatformBackupSchedule.NextRunUtc(Settings("time"), null, Now));

    [Fact]
    public void Disabled_HasNoNextRun() => Assert.Null(PlatformBackupSchedule.NextRunUtc(Settings("interval", enabled: false), null, Now));

    [Theory]
    [InlineData(4)]
    [InlineData(10081)]
    [InlineData(0)]
    [InlineData(-5)]
    public void IntervalOutsideTheAllowedRange_IsOutOfBounds(int minutes) =>
        Assert.False(minutes is >= PlatformBackupSchedule.MinIntervalMinutes and <= PlatformBackupSchedule.MaxIntervalMinutes);
}
