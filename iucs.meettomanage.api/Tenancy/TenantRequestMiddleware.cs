using System.Text.Json;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;

namespace iucs.meettomanage.api.Tenancy;

/// <summary>Runs after authentication/rate limiting and before controller construction.</summary>
public sealed class TenantRequestMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, TenantResolver resolver, TenantContext tenant)
    {
        var path = http.Request.Path.Value ?? "";
        // A platform token carries no tenant, but a /t/{code} URL would otherwise bind one below and hand the
        // operator principal to a tenant controller. Operators reach tenant data only through /api/platform,
        // which binds the selected tenant explicitly and records an audit entry.
        if (IsPlatformPrincipal(http.User) && !IsTenantOptionalPath(path) && !HttpMethods.IsOptions(http.Request.Method))
            throw new ForbiddenException("Platform operator sessions can only use the platform console.");
        // These legacy APIs use server-wide SSH credentials and backup folders,
        // not the scoped business database. Never expose other clients' dumps,
        // logs, infrastructure controls or monitoring streams to a tenant Admin.
        if ((path.StartsWith("/api/monitoring", StringComparison.OrdinalIgnoreCase)
             && path is not ("/api/monitoring/live-users" or "/api/monitoring/today-sessions" or "/api/monitoring/broadcast-reload"))
            || path.StartsWith("/hubs/monitoring", StringComparison.OrdinalIgnoreCase))
            throw new ForbiddenException("Shared infrastructure monitoring is reserved for the service operator.");
        var anonymousLogin = path is "/api/auth/login" or "/api/auth/forgot-pin"
            or "/api/auth/passkey/options" or "/api/auth/passkey/login";
        if (anonymousLogin)
        {
            // Resolve before MVC constructs AuthService and its tenant UnitOfWork.
            http.Request.EnableBuffering();
            try
            {
                using var body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
                if (body.RootElement.ValueKind != JsonValueKind.Object)
                    throw new DomainValidationException("The login request is invalid.");
                var email = body.RootElement.EnumerateObject()
                    .FirstOrDefault(x => x.Name.Equals("email", StringComparison.OrdinalIgnoreCase)).Value;
                if (email.ValueKind != JsonValueKind.String)
                    throw new DomainValidationException("Enter an email or mobile number.");
                await resolver.ResolveLoginAsync(email.GetString()!, http.RequestAborted);
                if (http.Items["TenantPathCode"] is string loginCode && loginCode != tenant.TenantCode)
                    throw new UnauthorizedException("Invalid email/mobile number or PIN.");
            }
            catch (JsonException) { throw new DomainValidationException("The login request is invalid."); }
            finally { http.Request.Body.Position = 0; }
        }
        else if (path == "/api/tenant/resolve")
        {
            await next(http);
            return;
        }
        else if (http.Items["TenantPathCode"] is string code)
        {
            if (tenant.TenantId is null) await resolver.ResolveCodeAsync(code, http.RequestAborted);
            else if (tenant.TenantCode != code) throw new ForbiddenException("The URL does not belong to this tenant.");
        }

        // The platform marketing site deliberately lives at clean root URLs such as /blog,
        // not a client portal URL. Bind its public data (and Marketing-role admin calls before
        // controller construction) to the owner of the configured Marketing account.
        if (tenant.TenantId is null && IsMarketingSiteApi(path))
            await resolver.ResolveMarketingAsync(http.RequestAborted);

        if (tenant.TenantId is { } id)
        {
            using var ambient = TenantExecution.Enter(id, tenant.TenantCode!);
            await next(http);
        }
        else if (IsTenantOptionalPath(path))
            await next(http);
        else if (http.Request.Method == "OPTIONS") await next(http);
        else if (path == "/api/settings/public") await http.Response.WriteAsJsonAsync(Array.Empty<object>());
        else if (http.User.Identity?.IsAuthenticated == true)
            throw new ForbiddenException("A tenant-bound session is required.");
        else
            throw new DomainValidationException("Open this page using the tenant's /t/{tenantCode} URL.");
    }

    internal static bool IsPlatformPrincipal(System.Security.Claims.ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.IsInRole("PlatformAdmin")
        && user.FindFirst("purpose")?.Value == "platform-admin";

    private static bool IsMarketingSiteApi(string path) =>
        path.Equals("/api/settings/public", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/blog", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/api/blog/", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/marketing", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/api/marketing/", StringComparison.OrdinalIgnoreCase);

    // Keep platform probes and operator endpoints independent of tenant discovery. In
    // particular, every /health/* probe must work without a tenant URL or authenticated user.
    internal static bool IsTenantOptionalPath(string path) =>
        // Routing matches case-insensitively, so /API/Platform/... reaches the same platform controllers; classify it
        // the same way (segment-aware, so /api/platformx is not treated as a platform path).
        new PathString(path).StartsWithSegments("/api/platform", StringComparison.OrdinalIgnoreCase)
        || path == "/api/status"
        || path.Equals("/health", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/health/", StringComparison.OrdinalIgnoreCase)
        || path == "/api/tenant/resolve"
        || path.StartsWith("/openapi", StringComparison.Ordinal)
        || path.StartsWith("/scalar", StringComparison.Ordinal);
}
