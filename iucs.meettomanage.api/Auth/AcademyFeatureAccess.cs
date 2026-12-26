using System.Security.Claims;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;

namespace iucs.meettomanage.api.Auth;

/// <summary>
/// Exempts recovery/configuration endpoints from menu-backed feature enforcement.
/// Normal permission and tenant authorization still apply.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IgnoreAcademyFeatureAttribute : Attribute;

/// <summary>Maps a role-authorized API to one or more portal-relative menu paths.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class AcademyFeaturePathAttribute(params string[] paths) : Attribute
{
    public IReadOnlyList<string> Paths { get; } = paths;
}

/// <summary>
/// Enforces academy-wide feature switches against APIs that use HasPermission.
/// It runs inside the tenant scope, after normal ASP.NET authorization, so its
/// menu query is guaranteed to use the current academy's database.
/// </summary>
public sealed class AcademyFeatureAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http)
    {
        var endpoint = http.GetEndpoint();
        // No endpoint means an unknown address: let it fall through to the usual 404.
        if (endpoint is null
            || http.User.Identity?.IsAuthenticated != true
            || endpoint.Metadata.GetMetadata<IgnoreAcademyFeatureAttribute>() is not null)
        {
            await next(http);
            return;
        }

        var modules = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(data => data.Policy)
            .Where(policy => policy?.StartsWith(HasPermissionAttribute.PolicyPrefix, StringComparison.Ordinal) == true)
            .Select(policy => policy![HasPermissionAttribute.PolicyPrefix.Length..].Split(':', 2)[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var pathPolicies = endpoint.Metadata.GetOrderedMetadata<AcademyFeaturePathAttribute>();

        if (modules.Length == 0 && pathPolicies.Count == 0)
        {
            await next(http);
            return;
        }

        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            || !Enum.TryParse<UserRole>(http.User.FindFirstValue(ClaimTypes.Role), out var role))
        {
            throw new ForbiddenException("A valid academy user is required.");
        }

        // Resolved only here: the menu service opens the academy's database, which health
        // probes, the platform console and other tenant-less requests don't have. As an
        // InvokeAsync parameter it would be built for every request and fail those with a 500.
        var menus = http.RequestServices.GetRequiredService<IMenuService>();

        foreach (var module in modules)
        {
            if (!await menus.IsModuleEnabledForUserAsync(userId, role, module, http.RequestAborted))
            {
                throw new ForbiddenException($"The {module} feature is disabled for this academy portal.");
            }
        }

        foreach (var policy in pathPolicies)
        {
            if (policy.Paths.Count > 0
                && !await menus.ArePathsEnabledForUserAsync(userId, role, policy.Paths, http.RequestAborted))
            {
                throw new ForbiddenException("This feature is disabled for your academy portal.");
            }
        }

        await next(http);
    }
}
