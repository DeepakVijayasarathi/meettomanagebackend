using System.Reflection;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Marketing;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Entities.Tenancy;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>The business owner's books: how project income divides up, and that nobody else can read it.</summary>
public sealed class FinanceModuleTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<MasterDbContext> _options;

    public FinanceModuleTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options;
        using var db = new MasterDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    // ------------------------------------------------------------------ access

    [Fact]
    public void EveryEndpoint_RequiresTheMarketingRole()
    {
        var type = typeof(FinanceController);
        Assert.Contains(nameof(UserRole.Marketing), type.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Roles));
        Assert.Contains(typeof(IAsyncActionFilter), type.GetInterfaces());
        var actions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();
        Assert.Equal(8, actions.Count);
        Assert.All(actions, a => Assert.Empty(a.GetCustomAttributes<AllowAnonymousAttribute>()));
    }

    [Theory]
    [InlineData(CrmRole.Manager, true, true)]
    [InlineData(CrmRole.Sales, true, false)]
    [InlineData(CrmRole.Viewer, true, false)]
    [InlineData(CrmRole.Manager, false, false)]   // a manager, but in another tenant
    public async Task OnlyTheOwnersCrmManager_GetsPastTheGate(CrmRole role, bool ownerTenant, bool allowed)
    {
        using var tenant = new TestDatabase();
        var user = new User { Id = Guid.NewGuid(), Email = "a@crm.test", FirstName = "A", LastName = "B", PinHash = "x", Role = UserRole.Marketing };
        tenant.Context.Users.Add(user);
        tenant.Context.CrmTeamMembers.Add(new CrmTeamMember { Id = Guid.NewGuid(), UserId = user.Id, Role = role });
        await tenant.Context.SaveChangesAsync();
        await using var master = new MasterDbContext(_options);
        var owner = new Tenant { Id = Guid.NewGuid(), Code = "owner", Name = "Owner", DatabaseName = "owner", Status = TenantStatus.Active };
        var account = new TenantLoginAccount { UserId = Guid.NewGuid(), TenantId = owner.Id, PinHash = "x" };
        master.AddRange(owner, account, new TenantLoginIdentifier { Identifier = TenantResolver.NormalizeIdentifier("marketing@owner.test"), UserId = account.UserId, TenantId = owner.Id });
        await master.SaveChangesAsync();
        var bound = new TenantContext();
        bound.Bind(ownerTenant ? owner.Id : Guid.NewGuid(), "owner", "unused");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Seed:MarketingEmail"] = "Marketing@Owner.test" }).Build();
        var controller = new FinanceController(master, new CrmAccess(tenant.Context, new FakeCurrentUser { UserId = user.Id }), bound, configuration);

        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var reached = false;
        var call = controller.OnActionExecutionAsync(new ActionExecutingContext(action, [], new Dictionary<string, object?>(), controller),
            () => { reached = true; return Task.FromResult(new ActionExecutedContext(action, [], controller)); });
        if (allowed) await call;
        else await Assert.ThrowsAsync<ForbiddenException>(() => call);
        Assert.Equal(allowed, reached);
    }

    // ------------------------------------------------------------------ arithmetic

    [Fact]
    public void Split_TakesOutGstAndExpenses_BeforeSharingProfit()
    {
        var s = FinanceCalculator.Split(118_000m, 40_000m, 18m, 30m, 60m);
        Assert.Equal(18_000m, s.Tax);
        Assert.Equal(60_000m, s.Profit);
        Assert.Equal(18_000m, s.VendorShare);
        Assert.Equal(36_000m, s.OwnerShare);
        Assert.Equal(6_000m, s.Unassigned);
        Assert.Equal(42_000m, s.ProfitAfterVendor);
    }

    [Theory]
    [InlineData(100.01, 30, 70)]
    [InlineData(0.05, 50, 50)]
    [InlineData(99999.99, 33.33, 66.67)]
    public void Split_LeavesNoStrayPaisa_WhenTheSharesCoverEverything(double income, double vendor, double owner)
    {
        var s = FinanceCalculator.Split((decimal)income, 0m, 0m, (decimal)vendor, (decimal)owner);
        Assert.Equal(0m, s.Unassigned);
        Assert.Equal(s.Profit, s.VendorShare + s.OwnerShare);
    }

    [Fact]
    public void Split_ALoss_OwesNobodyAShare()
    {
        var s = FinanceCalculator.Split(1_000m, 5_000m, 0m, 30m, 60m);
        Assert.Equal(-4_000m, s.Profit);
        Assert.Equal((0m, 0m, 0m), (s.VendorShare, s.OwnerShare, s.Unassigned));
        Assert.Equal(-4_000m, s.ProfitAfterVendor);
    }

    [Fact]
    public void Figures_CountOnlyPaidMoneySoFar_AndEverythingForTheFullProject()
    {
        var project = new FinanceProject { AgreedAmount = 1_000m, VendorPercent = 30m, OwnerPercent = 70m };
        var f = FinanceCalculator.Figures(project, [
            Entry(FinanceEntryKind.Income, 400m), Entry(FinanceEntryKind.Income, 600m, FinanceEntryStatus.Pending),
            Entry(FinanceEntryKind.Expense, 100m), Entry(FinanceEntryKind.Expense, 200m, FinanceEntryStatus.Pending),
            Entry(FinanceEntryKind.VendorPayment, 50m), Entry(FinanceEntryKind.OwnerPayment, 300m),
        ]);
        Assert.Equal((400m, 600m), (f.Received, f.Outstanding));
        Assert.Equal((300m, 90m, 210m), (f.SoFar.Profit, f.SoFar.VendorShare, f.SoFar.OwnerShare));
        Assert.Equal((700m, 210m, 490m), (f.FullProject.Profit, f.FullProject.VendorShare, f.FullProject.OwnerShare));
        Assert.Equal(40m, f.VendorDue);
        Assert.Equal(-90m, f.OwnerDue);   // taken 300 against a share of 210: an advance
    }

    [Fact]
    public void Figures_ExtraWorkBeyondTheAgreedPrice_IsNeverShownAsNegativeOutstanding()
    {
        var f = FinanceCalculator.Figures(new FinanceProject { AgreedAmount = 100m }, [Entry(FinanceEntryKind.Income, 150m)]);
        Assert.Equal(0m, f.Outstanding);
        Assert.Equal(150m, f.FullProject.Income);
    }

    // ------------------------------------------------------------------ forecast

    private static readonly DateOnly Today = new(2026, 12, 26);
    private static readonly Dictionary<string, decimal> NoLeads = [];

    private static FinanceEntry Due(FinanceProject? project, FinanceEntryKind kind, decimal amount, DateOnly? date, FinanceEntryStatus status = FinanceEntryStatus.Pending) =>
        new() { ProjectId = project?.Id, Kind = kind, Amount = amount, Date = date, Status = status, Title = "x" };

    [Fact]
    public void Forecast_PlacesPaymentsByMonth_AndTheYearRollsOver()
    {
        var p = new FinanceProject { Name = "P", TaxPercent = 18m, VendorPercent = 30m, OwnerPercent = 60m };
        var f = FinanceForecaster.Build(Today, 3, [p], [Due(p, FinanceEntryKind.Income, 118m, new(2027, 1, 10)), Due(p, FinanceEntryKind.Expense, 40m, new(2027, 1, 31)),
            Due(null, FinanceEntryKind.Expense, 5m, new(2027, 2, 1)), Due(p, FinanceEntryKind.Income, 118m, new(2027, 3, 1))], 10m, NoLeads);
        Assert.Equal(["2026-12", "2027-01", "2027-02"], f.Months.Select(x => x.Month));
        var jan = f.Months[1];
        Assert.Equal((128m, 18m, 40m, 18m, 52m), (jan.Income, jan.Tax, jan.Expenses, jan.VendorCommission, jan.Profit));
        Assert.Equal((10m, 62m, 67m), (f.Months[0].RunningProfit, jan.RunningProfit, f.Months[2].RunningProfit));
        Assert.Null(f.Items.Single(x => x.Date == new DateOnly(2027, 3, 1)).Month);   // after the forecast ends
    }

    [Fact]
    public void Forecast_CommissionFollowsTheWholeProject_NotOneGoodMonth()
    {
        // 100 spent already; the first 80 only covers the loss, so commission starts with the second payment.
        var p = new FinanceProject { Name = "P", VendorPercent = 50m, OwnerPercent = 50m };
        var f = FinanceForecaster.Build(Today, 2, [p], [Due(p, FinanceEntryKind.Expense, 100m, null, FinanceEntryStatus.Paid),
            Due(p, FinanceEntryKind.Income, 80m, Today), Due(p, FinanceEntryKind.Income, 80m, new(2027, 1, 1))], 0m, NoLeads);
        Assert.Equal([0m, 30m], f.Months.Select(x => x.VendorCommission));
    }

    [Fact]
    public void Forecast_AllMonthsTogether_MatchTheFullProjectFigures()
    {
        var p = new FinanceProject { Name = "P", AgreedAmount = 180_000m, TaxPercent = 18m, VendorPercent = 30m, OwnerPercent = 60m };
        decimal[] amounts = [7_999m, 7_999m, 7_999m, 156_003m];
        var entries = amounts.Select((a, i) => Due(p, FinanceEntryKind.Income, a, Today.AddMonths(i))).ToList();
        var f = FinanceForecaster.Build(Today, 6, [p], entries, 0m, NoLeads);
        var full = FinanceCalculator.Figures(p, entries).FullProject;
        Assert.Equal((full.Tax, full.VendorShare, full.ProfitAfterVendor), (f.Months.Sum(x => x.Tax), f.Months.Sum(x => x.VendorCommission), f.Months[^1].RunningProfit));
        Assert.Empty(f.Gaps);
    }

    [Fact]
    public void Forecast_KeepsUndatedMoneyOut_CountsOverdueNow_AndIgnoresArchivedProjects()
    {
        var p = new FinanceProject { Name = "P", AgreedAmount = 500m };
        var old = new FinanceProject { Name = "Old", AgreedAmount = 900m, IsArchived = true };
        var f = FinanceForecaster.Build(Today, 2, [p, old], [Due(p, FinanceEntryKind.Income, 100m, null), Due(p, FinanceEntryKind.Income, 50m, new(2026, 10, 1)),
            Due(old, FinanceEntryKind.Income, 900m, Today)], 0m, NoLeads);
        Assert.Equal(50m, f.Months.Sum(x => x.Income));
        Assert.True(f.Items.Single(x => x.Amount == 50m).Overdue);
        Assert.Null(f.Items.Single(x => x.Amount == 100m).Month);
        Assert.Equal(350m, Assert.Single(f.Gaps).Amount);
    }

    [Fact]
    public void Forecast_Leads_KeepPayingAfterTheyClose_ButNeverCountAsProfit()
    {
        var f = FinanceForecaster.Build(Today, 3, [], [], 0m, new Dictionary<string, decimal> { ["2026-12"] = 100m, ["2027-02"] = 50m });
        Assert.Equal([100m, 100m, 150m], f.Months.Select(x => x.LikelyFromLeads));
        Assert.All(f.Months, x => Assert.Equal(0m, x.Profit));
    }

    [Fact]
    public async Task RepeatingEntry_CreatesOnePerMonth_LaterOnesPending()
    {
        await With(c => c.CreateEntry(new(null, FinanceEntryKind.Expense, FinanceEntryStatus.Paid, "Software", 10m, new(2026, 11, 30), null, 4), default));
        var rows = (await OverviewAsync()).CompanyEntries;
        Assert.Equal([new(2026, 11, 30), new(2026, 12, 30), new(2027, 1, 30), new DateOnly(2027, 2, 28)], rows.Select(x => x.Date!.Value));
        Assert.Equal([FinanceEntryStatus.Paid, FinanceEntryStatus.Pending, FinanceEntryStatus.Pending, FinanceEntryStatus.Pending], rows.Select(x => x.Status));
        await Assert.ThrowsAsync<DomainValidationException>(() => With(c => c.CreateEntry(new(null, FinanceEntryKind.Expense, FinanceEntryStatus.Paid, "x", 1m, null, null, 2), default)));
    }

    // ------------------------------------------------------------------ endpoints

    [Fact]
    public async Task Overview_AddsProjectsAndCompanyEntries_AndKeepsSharesOutOfExpenses()
    {
        var id = await CreateProjectAsync(Project());
        await AddAsync(id, FinanceEntryKind.Income, 118_000m);
        await AddAsync(id, FinanceEntryKind.Expense, 40_000m);
        await AddAsync(id, FinanceEntryKind.VendorPayment, 5_000m);
        await AddAsync(null, FinanceEntryKind.Income, 2_000m);
        await AddAsync(null, FinanceEntryKind.Expense, 500m);
        await AddAsync(null, FinanceEntryKind.Expense, 9_999m, FinanceEntryStatus.Pending);

        var o = await OverviewAsync();
        Assert.Equal(120_000m, o.Totals.TotalIncome);
        Assert.Equal(40_500m, o.Totals.Expenses);
        Assert.Equal(18_000m, o.Totals.VendorCommission);
        Assert.Equal(43_500m, o.Totals.Profit);   // 120000 - 18000 GST - 40500 - 18000 commission
        Assert.Equal(3, Assert.Single(o.Projects).Entries.Count);
        Assert.Equal(3, o.CompanyEntries.Count);
        Assert.Equal(13_000m, o.Projects[0].Figures.VendorDue);
    }

    [Fact]
    public async Task Project_SharesAboveOneHundredPercent_AreRejected() =>
        await Assert.ThrowsAsync<DomainValidationException>(() => CreateProjectAsync(Project() with { VendorPercent = 50, OwnerPercent = 51 }));

    [Fact]
    public async Task Project_WithEntries_CannotBeDeleted_ButAnEmptyOneCan()
    {
        var id = await CreateProjectAsync(Project());
        var entry = await AddAsync(id, FinanceEntryKind.Expense, 10m);
        await Assert.ThrowsAsync<ConflictException>(() => With(c => c.DeleteProject(id, default)));
        await With(c => c.DeleteEntry(entry, default));
        await With(c => c.DeleteProject(id, default));
        Assert.Empty((await OverviewAsync()).Projects);
    }

    [Fact]
    public async Task Entry_CanBeEdited_AndASharePaymentNeedsAProject()
    {
        var id = await CreateProjectAsync(Project());
        var entry = await AddAsync(id, FinanceEntryKind.Income, 10m, FinanceEntryStatus.Pending);
        await With(c => c.UpdateEntry(entry, new(id, FinanceEntryKind.Income, FinanceEntryStatus.Paid, " Advance ", 25m, new DateOnly(2026, 12, 26), " "), default));
        var saved = Assert.Single((await OverviewAsync()).Projects[0].Entries);
        Assert.Equal(("Advance", 25m, FinanceEntryStatus.Paid, new DateOnly(2026, 12, 26), null), (saved.Title, saved.Amount, saved.Status, saved.Date!.Value, saved.Notes));

        await Assert.ThrowsAsync<DomainValidationException>(() => AddAsync(null, FinanceEntryKind.VendorPayment, 10m));
        await Assert.ThrowsAsync<NotFoundException>(() => AddAsync(Guid.NewGuid(), FinanceEntryKind.Income, 10m));
        await Assert.ThrowsAsync<NotFoundException>(() => With(c => c.DeleteEntry(Guid.NewGuid(), default)));
    }

    private static FinanceProjectRequest Project() => new("School site", 118_000m, 18m, "Vendor", 30m, "Owner", 60m, true, null, false);

    private static FinanceEntry Entry(FinanceEntryKind kind, decimal amount, FinanceEntryStatus status = FinanceEntryStatus.Paid) =>
        new() { Kind = kind, Status = status, Amount = amount };

    private async Task<Guid> CreateProjectAsync(FinanceProjectRequest request) => IdOf(await With(c => c.CreateProject(request, default)));

    private async Task<Guid> AddAsync(Guid? project, FinanceEntryKind kind, decimal amount, FinanceEntryStatus status = FinanceEntryStatus.Paid) =>
        IdOf(await With(c => c.CreateEntry(new(project, kind, status, kind.ToString(), amount, null, null), default)));

    private async Task<FinanceOverview> OverviewAsync()
    {
        await using var db = new MasterDbContext(_options);
        return (await new FinanceController(db, null!, null!, null!).Get(default)).Value!;
    }

    /// <summary>A fresh context per call, as each request has in production.</summary>
    private async Task<IActionResult> With(Func<FinanceController, Task<IActionResult>> call)
    {
        await using var db = new MasterDbContext(_options);
        return await call(new FinanceController(db, null!, null!, null!));
    }

    private static Guid IdOf(IActionResult result)
    {
        var value = Assert.IsType<ObjectResult>(result).Value!;
        return (Guid)value.GetType().GetProperty("Id")!.GetValue(value)!;
    }
}
