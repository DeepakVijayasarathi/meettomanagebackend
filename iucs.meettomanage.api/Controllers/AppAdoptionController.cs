using iucs.meettomanage.api.Services;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Tenancy;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

/// <summary>The academy Admin's view. The database is the one bound to the caller's token, never one named in the request.</summary>
[ApiController, Route("api/app/adoption"), Authorize(Roles = nameof(UserRole.Admin))]
public sealed class AppAdoptionController(MeetToManageDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AppAdoption>> Get(CancellationToken ct) =>
        await AppAdoptionStats.ComputeAsync(db, DateTime.UtcNow, ct);
}

/// <summary>The platform operator's view: the same counts for every academy.</summary>
[ApiController, Route("api/platform/app-adoption"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformAppAdoptionController(MasterDbContext master, TenantScopeFactory scopes, ILogger<PlatformAppAdoptionController> logger) : ControllerBase
{
    /// <summary><see cref="Adoption"/> is null when that academy's database could not be read.</summary>
    public sealed record AcademyAdoption(Guid TenantId, string Code, string Name, AppAdoption? Adoption);

    [HttpGet]
    public async Task<IReadOnlyList<AcademyAdoption>> Get(CancellationToken ct)
    {
        var tenants = await master.Tenants.AsNoTracking()
            .Where(x => x.Status == TenantStatus.Active || x.Status == TenantStatus.Suspended)
            .OrderBy(x => x.Name).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var result = new List<AcademyAdoption>(tenants.Count);
        foreach (var tenant in tenants)
        {
            AppAdoption? adoption = null;
            try
            {
                using var scope = scopes.CreateScope(tenant);
                using var ambient = TenantExecution.Enter(tenant.Id, tenant.Code);
                adoption = await AppAdoptionStats.ComputeAsync(scope.ServiceProvider.GetRequiredService<MeetToManageDbContext>(), now, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "App adoption could not be read for academy {TenantCode}.", tenant.Code);
            }
            result.Add(new AcademyAdoption(tenant.Id, tenant.Code, tenant.Name, adoption));
        }
        return result;
    }
}
