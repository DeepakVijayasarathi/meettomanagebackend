using System.Text.RegularExpressions;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace iucs.meettomanage.api.Tenancy;

public sealed class TenantResolver(MasterDbContext master, TenantContext current, IConfiguration configuration)
{
    public static string NormalizeIdentifier(string identifier)
    {
        var value = identifier.Trim();
        if (value.Contains('@')) return "email:" + value.ToLowerInvariant();
        var phone = ParentLogin.NormalizePhone(value)
            ?? throw new UnauthorizedException("Invalid email/mobile number or PIN.");
        return "phone:" + phone;
    }

    public async Task ResolveLoginAsync(string identifier, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeIdentifier(identifier);
        var tenant = await master.LoginIdentifiers.AsNoTracking()
            .Where(x => x.Identifier == normalized).Select(x => x.Account.Tenant)
            .SingleOrDefaultAsync(cancellationToken);
        BindActive(tenant);
    }

    /// <summary>
    /// Public pages on the platform hostname have no /t/{code} segment. Their content belongs
    /// to the same tenant as the configured Marketing account, so resolve that owner through
    /// the server-side login directory instead of exposing or hard-coding its tenant code.
    /// </summary>
    public async Task ResolveMarketingAsync(CancellationToken cancellationToken = default)
    {
        var email = configuration["Seed:MarketingEmail"]?.Trim();
        if (string.IsNullOrWhiteSpace(email))
            throw new InvalidOperationException("Seed:MarketingEmail is required for the public marketing site.");
        await ResolveLoginAsync(email, cancellationToken);
    }

    /// <summary>
    /// The platform owner's tenant: the one that holds the configured Marketing account. A Marketing role in any
    /// other tenant (for example one carried over in an imported legacy database) is not the platform owner and must
    /// never see other tenants' data from the master database.
    /// </summary>
    public static async Task<Guid?> PlatformOwnerTenantIdAsync(MasterDbContext master, IConfiguration configuration, CancellationToken ct = default)
    {
        var email = configuration["Seed:MarketingEmail"]?.Trim();
        if (string.IsNullOrWhiteSpace(email)) return null;
        var key = NormalizeIdentifier(email);
        return await master.LoginIdentifiers.AsNoTracking().Where(x => x.Identifier == key)
            .Select(x => (Guid?)x.TenantId).SingleOrDefaultAsync(ct);
    }

    public async Task ResolveTokenAsync(Guid tenantId, string tenantCode, CancellationToken cancellationToken = default)
    {
        var tenant = await master.Tenants.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == tenantId && x.Code == tenantCode, cancellationToken);
        BindActive(tenant);
    }

    public async Task ResolveCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        var tenant = await master.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Code == code, cancellationToken);
        BindActive(tenant);
    }

    internal async Task BindKnownTokenAsync(Guid id, string code)
    {
        var tenant = await master.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Code == code);
        if (tenant is null || tenant.Status is not (TenantStatus.Active or TenantStatus.Suspended))
            throw new UnauthorizedException("The tenant is unavailable.");
        // Used to construct SignalR invocation scopes, including disconnect cleanup.
        // TenantHubFilter separately demands Active before invoking any client method.
        BindForProvisioning(tenant);
    }

    public void BindForProvisioning(Tenant tenant)
    {
        current.Bind(tenant.Id, tenant.Code, BuildConnectionString(
            configuration.GetConnectionString("TenantServer")!, tenant.DatabaseName), tenant.AiEnabled ?? true, tenant.GiveTurnEnabled);
    }

    private void BindActive(Tenant? tenant)
    {
        if (tenant is null || tenant.Status != TenantStatus.Active)
            throw new UnauthorizedException("The account or tenant is unavailable.");
        current.Bind(tenant.Id, tenant.Code, BuildConnectionString(
            configuration.GetConnectionString("TenantServer")
                ?? throw new InvalidOperationException("ConnectionStrings:TenantServer is required."),
            tenant.DatabaseName), tenant.AiEnabled ?? true, tenant.GiveTurnEnabled);
    }

    private static readonly HashSet<string> ReservedDatabaseNames = new(StringComparer.Ordinal)
        { "postgres", "template0", "template1" };

    /// <summary>A plain lowercase PostgreSQL identifier that is safe to quote and is not a system database.</summary>
    public static bool IsValidDatabaseName(string? name) =>
        name is not null && Regex.IsMatch(name, @"^[a-z_][a-z0-9_]{0,62}$", RegexOptions.CultureInvariant)
        && !ReservedDatabaseNames.Contains(name);

    public static string BuildConnectionString(string serverConnectionString, string databaseName)
    {
        // Never accept a connection string or database name from a header, query parameter
        // or JWT. Names come from the registry: generated by the server, or (platform
        // operator only) an existing database name validated by IsValidDatabaseName.
        if (!IsValidDatabaseName(databaseName))
            throw new InvalidOperationException("The tenant registry contains an invalid database name.");
        return new NpgsqlConnectionStringBuilder(serverConnectionString)
        {
            Database = databaseName,
            IncludeErrorDetail = false,
            PersistSecurityInfo = false,
        }.ConnectionString;
    }
}
