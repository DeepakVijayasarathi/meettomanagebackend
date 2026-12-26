using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.api.Marketing;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

public sealed record FinanceProjectRequest(
    [Required, MaxLength(200)] string Name,
    [Range(0, 9999999999)] decimal AgreedAmount,
    [Range(0, 100)] decimal TaxPercent,
    [MaxLength(200)] string? VendorName,
    [Range(0, 100)] decimal VendorPercent,
    [MaxLength(200)] string? OwnerName,
    [Range(0, 100)] decimal OwnerPercent,
    bool TermsConfirmed,
    [MaxLength(2000)] string? Notes,
    bool IsArchived);

public sealed record FinanceEntryRequest(
    Guid? ProjectId,
    [Required, EnumDataType(typeof(FinanceEntryKind))] FinanceEntryKind? Kind,
    [Required, EnumDataType(typeof(FinanceEntryStatus))] FinanceEntryStatus? Status,
    [Required, MaxLength(200)] string Title,
    [Range(0.01, 9999999999)] decimal Amount,
    DateOnly? Date,
    [MaxLength(1000)] string? Notes,
    // Only when adding: the same entry again every month, this many times in all.
    [Range(1, 24)] int RepeatMonths = 1);

public sealed record FinanceEntryDto(Guid Id, Guid? ProjectId, FinanceEntryKind Kind, FinanceEntryStatus Status, string Title, decimal Amount, DateOnly? Date, string? Notes);
public sealed record FinanceProjectDto(Guid Id, string Name, decimal AgreedAmount, decimal TaxPercent, string? VendorName, decimal VendorPercent,
    string? OwnerName, decimal OwnerPercent, bool TermsConfirmed, string? Notes, bool IsArchived, FinanceFigures Figures, IReadOnlyList<FinanceEntryDto> Entries);
/// <summary>Money actually received and paid. Profit is after GST, expenses and vendor commission.</summary>
public sealed record FinanceTotals(decimal ProjectIncome, decimal SubscriptionIncome, decimal OtherIncome, decimal TotalIncome,
    decimal Tax, decimal Expenses, decimal VendorCommission, decimal Profit, decimal Outstanding);
public sealed record FinanceOverview(FinanceTotals Totals, IReadOnlyList<FinanceProjectDto> Projects, IReadOnlyList<FinanceEntryDto> CompanyEntries);

/// <summary>
/// Sales portal -> Finance: the business owner's books (client projects, expenses, vendor commission and profit
/// shares). It holds what team members and vendors are paid, so every action is for CRM managers only, reads included.
/// </summary>
[ApiController, Route("api/marketing/finance"), Authorize(Roles = nameof(UserRole.Marketing))]
public sealed class FinanceController(MasterDbContext master, CrmAccess access, TenantContext tenant, IConfiguration configuration) : ControllerBase, IAsyncActionFilter
{
    /// <summary>One gate for the whole controller, so an endpoint added later cannot forget the check.</summary>
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var ct = context.HttpContext.RequestAborted;
        // The books are in the shared master database; a Marketing login in any other tenant is not the business owner.
        if (tenant.TenantId is not { } self || await TenantResolver.PlatformOwnerTenantIdAsync(master, configuration, ct) != self)
            throw new ForbiddenException("Finance belongs to the platform owner.");
        await access.RequireManagerAsync(ct);
        await next();
    }

    [HttpGet]
    public async Task<ActionResult<FinanceOverview>> Get(CancellationToken ct)
    {
        var projects = await master.FinanceProjects.AsNoTracking().OrderBy(x => x.IsArchived).ThenBy(x => x.CreatedAtUtc).ToListAsync(ct);
        var entries = await master.FinanceEntries.AsNoTracking().OrderBy(x => x.CreatedAtUtc).ToListAsync(ct);
        var byProject = entries.ToLookup(x => x.ProjectId);
        var paidInvoices = master.PlatformInvoices.AsNoTracking().Where(x => x.Status == PlatformInvoiceStatus.Paid);
        var subscriptions = await paidInvoices.SumAsync(x => (decimal?)x.Total, ct) ?? 0m;
        var subscriptionTax = await paidInvoices.SumAsync(x => (decimal?)x.TaxAmount, ct) ?? 0m;

        var rows = projects.Select(p =>
        {
            var own = byProject[p.Id].ToList();
            return new FinanceProjectDto(p.Id, p.Name, p.AgreedAmount, p.TaxPercent, p.VendorName, p.VendorPercent, p.OwnerName, p.OwnerPercent,
                p.TermsConfirmed, p.Notes, p.IsArchived, FinanceCalculator.Figures(p, own), own.Select(ToDto).ToList());
        }).ToList();

        var company = byProject[null].ToList();
        decimal CompanyPaid(FinanceEntryKind kind) => company.Where(x => x.Kind == kind && x.Status == FinanceEntryStatus.Paid).Sum(x => x.Amount);
        var projectIncome = rows.Sum(x => x.Figures.Received);
        var otherIncome = CompanyPaid(FinanceEntryKind.Income);
        var income = projectIncome + subscriptions + otherIncome;
        var tax = rows.Sum(x => x.Figures.SoFar.Tax) + subscriptionTax;
        var expenses = rows.Sum(x => x.Figures.ExpensesPaid) + CompanyPaid(FinanceEntryKind.Expense);
        var commission = rows.Sum(x => x.Figures.SoFar.VendorShare);
        return new FinanceOverview(
            new FinanceTotals(projectIncome, subscriptions, otherIncome, income, tax, expenses, commission, income - tax - expenses - commission,
                rows.Where(x => !x.IsArchived).Sum(x => x.Figures.Outstanding)),
            rows, company.Select(ToDto).ToList());
    }

    /// <summary>Expected money in and out for the coming months.</summary>
    [HttpGet("forecast")]
    public async Task<ActionResult<FinanceForecast>> Forecast([FromServices] CrmService crm, [FromQuery, Range(1, 24)] int months = 6, CancellationToken ct = default)
    {
        var projects = await master.FinanceProjects.AsNoTracking().OrderBy(x => x.CreatedAtUtc).ToListAsync(ct);
        var entries = await master.FinanceEntries.AsNoTracking().ToListAsync(ct);
        var subscriptions = (await crm.CustomersAsync(null, null, ct))
            .Where(x => x.Health is not (CustomerHealth.Trial or CustomerHealth.Churned)).Sum(x => x.MonthlyValue);
        var leads = (await crm.ReportAsync(30, ct)).ByMonth.ToDictionary(x => x.Month, x => x.Weighted);
        // The business runs on Indian time; UTC would still be in the previous month until 05:30 on the 1st.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
        return FinanceForecaster.Build(today, months, projects, entries, subscriptions, leads);
    }

    [HttpPost("projects")]
    public async Task<IActionResult> CreateProject(FinanceProjectRequest request, CancellationToken ct)
    {
        var project = new FinanceProject();
        Apply(project, request);
        master.FinanceProjects.Add(project);
        await master.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, new { project.Id });
    }

    [HttpPut("projects/{id:guid}")]
    public async Task<IActionResult> UpdateProject(Guid id, FinanceProjectRequest request, CancellationToken ct)
    {
        Apply(await FindProjectAsync(id, ct), request);
        await master.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Only an empty project can be deleted, so one click never wipes payment records; archive the others.</summary>
    [HttpDelete("projects/{id:guid}")]
    public async Task<IActionResult> DeleteProject(Guid id, CancellationToken ct)
    {
        var project = await FindProjectAsync(id, ct);
        if (await master.FinanceEntries.AnyAsync(x => x.ProjectId == id, ct))
            throw new ConflictException("This project has payments or expenses. Archive it instead, or delete its entries first.");
        master.FinanceProjects.Remove(project);
        await master.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("entries")]
    public async Task<IActionResult> CreateEntry(FinanceEntryRequest request, CancellationToken ct)
    {
        if (request is { RepeatMonths: > 1, Date: null }) throw new DomainValidationException("Set the first date of a repeating entry.");
        var entry = new FinanceEntry();
        await ApplyAsync(entry, request, ct);
        master.FinanceEntries.Add(entry);
        for (var i = 1; i < request.RepeatMonths; i++)
        {
            // Later months have not happened yet, so they are pending whatever the first one is.
            var next = new FinanceEntry { CreatedAtUtc = entry.CreatedAtUtc.AddMilliseconds(i) };
            await ApplyAsync(next, request with { Date = request.Date!.Value.AddMonths(i), Status = FinanceEntryStatus.Pending }, ct);
            master.FinanceEntries.Add(next);
        }
        await master.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, new { entry.Id });
    }

    [HttpPut("entries/{id:guid}")]
    public async Task<IActionResult> UpdateEntry(Guid id, FinanceEntryRequest request, CancellationToken ct)
    {
        await ApplyAsync(await FindEntryAsync(id, ct), request, ct);
        await master.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("entries/{id:guid}")]
    public async Task<IActionResult> DeleteEntry(Guid id, CancellationToken ct)
    {
        master.FinanceEntries.Remove(await FindEntryAsync(id, ct));
        await master.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task<FinanceProject> FindProjectAsync(Guid id, CancellationToken ct) =>
        await master.FinanceProjects.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Project", id);

    private async Task<FinanceEntry> FindEntryAsync(Guid id, CancellationToken ct) =>
        await master.FinanceEntries.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Entry", id);

    private static void Apply(FinanceProject project, FinanceProjectRequest request)
    {
        if (request.VendorPercent + request.OwnerPercent > 100)
            throw new DomainValidationException("The vendor and owner shares cannot add up to more than 100%.");
        project.Name = Required(request.Name, "project name");
        project.AgreedAmount = request.AgreedAmount;
        project.TaxPercent = request.TaxPercent;
        project.VendorName = Clean(request.VendorName);
        project.VendorPercent = request.VendorPercent;
        project.OwnerName = Clean(request.OwnerName);
        project.OwnerPercent = request.OwnerPercent;
        project.TermsConfirmed = request.TermsConfirmed;
        project.Notes = Clean(request.Notes);
        project.IsArchived = request.IsArchived;
        project.UpdatedAtUtc = DateTime.UtcNow;
    }

    private async Task ApplyAsync(FinanceEntry entry, FinanceEntryRequest request, CancellationToken ct)
    {
        if (request.ProjectId is { } projectId) await FindProjectAsync(projectId, ct);
        else if (request.Kind is FinanceEntryKind.VendorPayment or FinanceEntryKind.OwnerPayment)
            throw new DomainValidationException("Choose the project this share of profit belongs to.");
        entry.ProjectId = request.ProjectId;
        entry.Kind = request.Kind!.Value;
        entry.Status = request.Status!.Value;
        entry.Title = Required(request.Title, "description");
        entry.Amount = request.Amount;
        entry.Date = request.Date;
        entry.Notes = Clean(request.Notes);
        entry.UpdatedAtUtc = DateTime.UtcNow;
    }

    private static string Required(string value, string label) =>
        Clean(value) ?? throw new DomainValidationException($"Enter a {label}.");

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static FinanceEntryDto ToDto(FinanceEntry x) => new(x.Id, x.ProjectId, x.Kind, x.Status, x.Title, x.Amount, x.Date, x.Notes);
}
