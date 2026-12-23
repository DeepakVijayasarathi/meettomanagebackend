using System.Reflection;
using iucs.meettomanage.api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;
using Xunit.Abstractions;

namespace iucs.meettomanage.tests;

/// <summary>
/// There is no global fallback authorization policy (Program.cs), so an action with no
/// [Authorize]/[HasPermission] on itself or its controller, and no explicit [AllowAnonymous],
/// is silently public. This test forces every endpoint to state its access rule.
/// </summary>
public class EndpointAuthorizationCoverageTests(ITestOutputHelper output)
{
    private static IEnumerable<(Type Controller, MethodInfo Action)> AllActions() =>
        typeof(AuthController).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(true).Any())
                .Select(m => (t, m)));

    private static bool Declares(MemberInfo member) =>
        member.GetCustomAttributes(true).Any(a => a is IAuthorizeData or IAllowAnonymous);

    /// <summary>
    /// Public marketing/store/status endpoints that are anonymous by omission (no attribute)
    /// today. Each is meant to be public and is rate limited; they are pinned here so a NEW
    /// endpoint that forgets its [Authorize]/[HasPermission] fails this test instead of
    /// shipping as an open API. Prefer adding an explicit [AllowAnonymous] and removing the row.
    /// </summary>
    private static readonly HashSet<string> KnownImplicitlyPublic =
    [
        "BlogController.GetBySlug", "BlogController.List", "BlogController.Sitemap",
        "DemoBookingsController.Join",
        "MarketingController.Chat", "MarketingController.RequestDemo", "MarketingController.Track", "MarketingController.Translate",
        "PublicStatusController.Get",
        "StoreController.BookDemo", "StoreController.CheckDiscount", "StoreController.CreateInquiry",
        "StoreController.DemoAvailability", "StoreController.Departments", "StoreController.Plans",
    ];

    [Fact]
    public void EveryControllerAction_DeclaresAnAccessRule()
    {
        var undeclared = AllActions()
            .Where(x => !Declares(x.Action) && !Declares(x.Controller))
            .Select(x => $"{x.Controller.Name}.{x.Action.Name}")
            .Where(x => !KnownImplicitlyPublic.Contains(x))
            .OrderBy(x => x)
            .ToList();
        foreach (var name in undeclared) output.WriteLine(name);
        Assert.Empty(undeclared);
    }

    /// <summary>The anonymous surface, pinned: adding a new public endpoint must be a deliberate edit here.</summary>
    [Fact]
    public void AnonymousAuthEndpoints_AreExactlyTheSignInAndResetFlows()
    {
        string[] expected =
        [
            "AuthController.CompleteTwoFactorLogin", "AuthController.ForgotPin", "AuthController.Login", "AuthController.ResetPin",
            "PasskeyController.Login", "PasskeyController.LoginOptions",
        ];
        var anonymous = AllActions()
            .Where(x => x.Controller == typeof(AuthController) || x.Controller == typeof(PasskeyController))
            .Where(x => x.Action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any())
            .Select(x => $"{x.Controller.Name}.{x.Action.Name}")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), anonymous);
    }

    [Fact]
    public void PasskeyHousekeeping_RequiresASignedInUser()
    {
        foreach (var name in new[] { "EnrolOptions", "Enrol", "Devices", "RemoveDevice" })
        {
            var method = typeof(PasskeyController).GetMethod(name)!;
            Assert.NotEmpty(method.GetCustomAttributes<AuthorizeAttribute>(true));
            Assert.Empty(method.GetCustomAttributes<AllowAnonymousAttribute>(true));
        }
    }
}
