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
