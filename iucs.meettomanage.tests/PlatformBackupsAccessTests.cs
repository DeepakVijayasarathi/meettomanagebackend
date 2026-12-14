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
