using System.Reflection;
using iucs.meettomanage.api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace iucs.meettomanage.tests;

public class PlatformBackupsAccessTests
{
    /// <summary>Backups expose every tenant's data location and trigger dumps: platform admin only, never anonymous.</summary>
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
    [Theory]
    [InlineData("http://localhost:4400")]
    [InlineData("http://db-backup:4400")]
    [InlineData("http://10.0.0.5:4400")]
    [InlineData("http://192.168.1.20:4400")]
    [InlineData("https://backup.example.com")]
    public void ValidAddresses_AreAccepted(string url) => Assert.Null(iucs.meettomanage.api.Saas.PlatformBackupSettingsService.ValidateBaseUrl(url));

    [Theory]
    [InlineData("")]
    [InlineData("ftp://host")]
    [InlineData("not a url")]
    [InlineData("http://169.254.169.254")]           // cloud metadata
    [InlineData("http://0.0.0.0:4400")]
    [InlineData("http://user:pass@localhost:4400")]  // embedded credentials
    [InlineData("http://localhost:4400/path")]
    [InlineData("http://localhost:4400?x=1")]
    [InlineData("http://backup.example.com")]        // clear-text to a public host
    public void UnsafeAddresses_AreRejected(string url) => Assert.NotNull(iucs.meettomanage.api.Saas.PlatformBackupSettingsService.ValidateBaseUrl(url));

    /// <summary>The key is write-only: nothing the console can read may carry it.</summary>
    [Fact]
    public void ConfigView_HasNoApiKeyValue()
    {
        var props = typeof(iucs.meettomanage.api.Saas.PlatformBackupConfigView).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(props, n => n.Equals("ApiKey", StringComparison.OrdinalIgnoreCase) || n.Contains("Secret", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("HasApiKey", props);
    }
}
