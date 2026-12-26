using System.Text.RegularExpressions;
using iucs.meettomanage.api.Saas;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Data.Configurations;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Entities.Tenancy;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class StatusPageIncidentHistoryTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private sealed class Factory(DbContextOptions<MasterDbContext> options) : IDbContextFactory<MasterDbContext>
    {
        public MasterDbContext CreateDbContext() => new(options);
        public Task<MasterDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    public StatusPageIncidentHistoryTests() { _connection.Open(); using var db = Db(); db.Database.EnsureCreated(); }
    private MasterDbContext Db() => new(new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task ClearingAnIncidentPublishesItToHistory()
    {
        var factory = new Factory(new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new StatusPageSettingsService(factory, cache);
        var incident = StatusPageSettingsService.Defaults();
        incident.ManualStatus = "Degraded"; incident.IncidentTitle = "Delayed recordings";
        incident.IncidentMessage = "Uploads are processing slowly."; incident.IncidentStartedAtUtc = DateTime.UtcNow.AddMinutes(-20);
        Assert.Null(await service.SaveAsync(incident));
        Assert.Empty(await service.GetHistoryAsync());

        Assert.Null(await service.SaveAsync(StatusPageSettingsService.Defaults()));
        var history = await service.GetHistoryAsync();
        var saved = Assert.Single(history);
        Assert.Equal("Delayed recordings", saved.Title);
        Assert.Equal("Degraded", saved.Status);
        Assert.True(saved.ResolvedAtUtc >= saved.StartedAtUtc);
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class SaasNamingTests
{
    [Fact]
    public void UsageLimitCatalogIncludesSessionsRecordingsAndStorage()
    {
        var keys = EntitlementKeys.Catalog.Select(x => x.Key).ToHashSet();
        Assert.Contains(EntitlementKeys.MaxSessionsPerMonth, keys);
        Assert.Contains(EntitlementKeys.MaxSessionMinutesPerMonth, keys);
        Assert.Contains(EntitlementKeys.MaxRecordingsPerMonth, keys);
        Assert.Contains(EntitlementKeys.RecordingRetentionDays, keys);
        Assert.Contains(EntitlementKeys.MaxStorageMb, keys);
        Assert.Equal(keys.Count, EntitlementKeys.Catalog.Count);
    }

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("TenantId", "tenant_id")]
    [InlineData("CurrentPeriodEndUtc", "current_period_end_utc")]
    [InlineData("PlanPriceId", "plan_price_id")]
    [InlineData("Gstin", "gstin")]
    public void PropertyNamesBecomeSnakeCase(string name, string expected) =>
        Assert.Equal(expected, SaasModelConfiguration.ToSnakeCase(name));

    [Fact]
    public void EverySaasTableColumnKeyAndIndexIsSnakeCase()
    {
        using var db = new MasterDbContext(new DbContextOptionsBuilder<MasterDbContext>().UseNpgsql("Host=localhost;Database=none").Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var snake = new Regex("^[a-z][a-z0-9_]*$");
        var checkedTables = new List<string>();
        foreach (var entity in model.GetEntityTypes().Where(x => x.ClrType.Namespace == typeof(Plan).Namespace))
        {
            var table = entity.GetTableName()!;
            checkedTables.Add(table);
            Assert.Matches(snake, table);
            var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
            foreach (var property in entity.GetProperties())
                Assert.Matches(snake, property.GetColumnName(store)!);
            foreach (var key in entity.GetKeys()) Assert.Matches(snake, key.GetName()!);
            foreach (var index in entity.GetIndexes()) Assert.Matches(snake, index.GetDatabaseName()!);
            foreach (var fk in entity.GetForeignKeys()) Assert.Matches(snake, fk.GetConstraintName()!);
        }
        Assert.Contains("tenant_subscription", checkedTables);
        Assert.Contains("plan_price", checkedTables);
        Assert.Contains("platform_setting", checkedTables);
        Assert.Contains("ai_token_usage", checkedTables);
        Assert.Contains("platform_backup_run", checkedTables);
        Assert.Contains("it_ticket", checkedTables);
        Assert.Contains("finance_project", checkedTables);
        Assert.Contains("finance_entry", checkedTables);
        Assert.Equal(22, checkedTables.Count);
    }

    [Fact]
    public void TenantSubscriptionUsesTheRequestedColumnNames()
    {
        using var db = new MasterDbContext(new DbContextOptionsBuilder<MasterDbContext>().UseNpgsql("Host=localhost;Database=none").Options);
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(TenantSubscription))!;
        var store = StoreObjectIdentifier.Table("tenant_subscription");
        Assert.Equal("tenant_id", entity.FindProperty(nameof(TenantSubscription.TenantId))!.GetColumnName(store));
        Assert.Equal("plan_price_id", entity.FindProperty(nameof(TenantSubscription.PlanPriceId))!.GetColumnName(store));
    }

    [Fact]
    public void ExistingRegistryTablesKeepTheirOriginalColumns()
    {
        using var db = new MasterDbContext(new DbContextOptionsBuilder<MasterDbContext>().UseNpgsql("Host=localhost;Database=none").Options);
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Tenant))!;
        Assert.Equal("tenants", entity.GetTableName());
        Assert.Equal("DatabaseName", entity.FindProperty(nameof(Tenant.DatabaseName))!.GetColumnName(StoreObjectIdentifier.Table("tenants")));
    }
}

public sealed class SaasRulesTests
{
    private static readonly DateTime Now = new(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);

    private static TenantSubscription Sub(SaasSubscriptionStatus status, Action<TenantSubscription>? tweak = null)
    {
        var sub = new TenantSubscription { Status = status };
        tweak?.Invoke(sub);
        return sub;
    }

    [Fact]
    public void UnusedCreditIsProportionalToTheRemainingPeriod()
    {
        var start = Now.AddDays(-10);
        var end = Now.AddDays(10);
        Assert.Equal(500m, SaasRules.UnusedCredit(1000m, start, end, Now));
        Assert.Equal(0m, SaasRules.UnusedCredit(1000m, start, end, end.AddDays(1)));
        Assert.Equal(1000m, SaasRules.UnusedCredit(1000m, Now, end, Now.AddDays(-5)));
    }

    [Fact]
    public void UpgradeChargeIsNeverNegative()
    {
        Assert.Equal(1500m, SaasRules.UpgradeCharge(2000m, 500m));
        Assert.Equal(0m, SaasRules.UpgradeCharge(500m, 800m));
    }

    [Fact]
    public void GstIsRoundedToTwoDecimals() => Assert.Equal(539.82m, SaasRules.TaxFor(2999m, 18m));

    [Theory]
    [InlineData(true, "INR", 18)]
    [InlineData(true, "inr", 18)]
    [InlineData(false, "INR", 0)]
    [InlineData(true, "USD", 0)]
    [InlineData(false, "USD", 0)]
    public void GstIsOnlyChargedOnRupeeInvoices(bool applyGst, string currency, int expected) =>
        Assert.Equal(expected, SaasRules.TaxRateFor(applyGst, currency, 18m));

    [Fact]
    public void YearlyPriceIsNormalisedToMonthly()
    {
        Assert.Equal(2499.17m, SaasRules.MonthlyEquivalent(29990m, BillingInterval.Year));
        Assert.Equal(2999m, SaasRules.MonthlyEquivalent(2999m, BillingInterval.Month));
    }

    [Fact]
    public void PeriodsAdvanceByTheBillingInterval()
    {
        Assert.Equal(new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc), SaasRules.AddInterval(Now, BillingInterval.Month));
        Assert.Equal(new DateTime(2027, 10, 20, 12, 0, 0, DateTimeKind.Utc), SaasRules.AddInterval(Now, BillingInterval.Year));
    }

    [Theory]
    [InlineData(-1, 5, 0, true)]
    [InlineData(100, 99, 1, true)]
    [InlineData(100, 100, 1, false)]
    [InlineData(0, 0, 0, true)]
    public void LimitsTreatMinusOneAsUnlimited(long limit, long current, long adding, bool allowed) =>
        Assert.Equal(allowed, SaasRules.WithinLimit(limit, current, adding));

    [Fact]
    public void OverridesBeatThePlanUnlessExpired()
    {
        var plan = new[]
        {
            new PlanEntitlement { Key = EntitlementKeys.MaxStudents, Value = 100 },
            new PlanEntitlement { Key = EntitlementKeys.WhiteLabel, Value = 0 },
        };
        var overrides = new[]
        {
            new TenantEntitlementOverride { Key = EntitlementKeys.MaxStudents, Value = 250 },
            new TenantEntitlementOverride { Key = EntitlementKeys.WhiteLabel, Value = 1, ExpiresAtUtc = Now.AddDays(-1) },
        };
        var resolved = SaasRules.ResolveEntitlements(plan, overrides, Now);
        Assert.Equal(250, resolved[EntitlementKeys.MaxStudents]);
        Assert.Equal(0, resolved[EntitlementKeys.WhiteLabel]);
    }

    [Fact]
    public void ExpiredTrialIsFlaggedForExpiry() => Assert.Equal(LifecycleAction.ExpireTrial,
        SaasRules.EvaluateLifecycle(Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddMinutes(-1)), Now, 7, false));

    [Fact]
    public void RunningTrialIsLeftAlone() => Assert.Equal(LifecycleAction.None,
        SaasRules.EvaluateLifecycle(Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddDays(3)), Now, 7, false));

    [Fact]
    public void RenewalInvoiceIsIssuedInsideTheLeadWindowOnlyOnce()
    {
        var sub = Sub(SaasSubscriptionStatus.Active, s => s.CurrentPeriodEndUtc = Now.AddDays(6));
        Assert.Equal(LifecycleAction.GenerateRenewalInvoice, SaasRules.EvaluateLifecycle(sub, Now, 7, false));
        Assert.Equal(LifecycleAction.None, SaasRules.EvaluateLifecycle(sub, Now, 7, true));
        sub.CurrentPeriodEndUtc = Now.AddDays(20);
        Assert.Equal(LifecycleAction.None, SaasRules.EvaluateLifecycle(sub, Now, 7, false));
    }

    [Fact]
    public void UnpaidSubscriptionBecomesPastDueAtPeriodEnd()
    {
        var sub = Sub(SaasSubscriptionStatus.Active, s => s.CurrentPeriodEndUtc = Now.AddHours(-1));
        Assert.Equal(LifecycleAction.MarkPastDue, SaasRules.EvaluateLifecycle(sub, Now, 7, true));
        Assert.Equal(LifecycleAction.GenerateRenewalInvoice, SaasRules.EvaluateLifecycle(sub, Now, 7, false));
    }

    [Fact]
    public void CancelledSubscriptionEndsAtPeriodEndAndIsNeverInvoiced()
    {
        var sub = Sub(SaasSubscriptionStatus.Active, s => { s.CancelAtPeriodEnd = true; s.CurrentPeriodEndUtc = Now.AddDays(2); });
        Assert.Equal(LifecycleAction.None, SaasRules.EvaluateLifecycle(sub, Now, 7, false));
        sub.CurrentPeriodEndUtc = Now.AddMinutes(-5);
        Assert.Equal(LifecycleAction.CancelAtPeriodEnd, SaasRules.EvaluateLifecycle(sub, Now, 7, false));
    }

    [Fact]
    public void PastDueSubscriptionIsSuspendedOnlyAfterGrace()
    {
        var sub = Sub(SaasSubscriptionStatus.PastDue, s => s.GraceEndsAtUtc = Now.AddDays(1));
        Assert.Equal(LifecycleAction.None, SaasRules.EvaluateLifecycle(sub, Now, 7, true));
        sub.GraceEndsAtUtc = Now.AddMinutes(-1);
        Assert.Equal(LifecycleAction.SuspendAfterGrace, SaasRules.EvaluateLifecycle(sub, Now, 7, true));
    }

    [Fact]
    public void ComplimentarySubscriptionWithoutAPeriodNeverChanges() => Assert.Equal(LifecycleAction.None,
        SaasRules.EvaluateLifecycle(Sub(SaasSubscriptionStatus.Active), Now.AddYears(5), 7, false));

    [Theory]
    [InlineData(6, "trial_ending_7")]
    [InlineData(2.5, "trial_ending_3")]
    [InlineData(0.5, "trial_ending_1")]
    public void TrialReminderSendsOnlyTheMostUrgentThreshold(double daysLeft, string expected)
    {
        var sub = Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddDays(daysLeft));
        var due = Assert.Single(SaasRules.TimeBasedReminders(sub, Now));
        Assert.Equal(expected, due.RuleKey);
    }

    [Fact]
    public void InactiveTrialGetsSetupHelpAfterTwoDays_ActiveOneDoesNot()
    {
        var trial = Sub(SaasSubscriptionStatus.Trialing, s => { s.CreatedAtUtc = Now.AddDays(-3); s.TrialEndsAtUtc = Now.AddDays(11); });
        Assert.Equal("trial_setup_help", Assert.Single(SaasRules.LifecycleNudges(trial, null, Now)).RuleKey);
        Assert.Equal("trial_setup_help", Assert.Single(SaasRules.LifecycleNudges(trial, new TenantUsageSnapshot { ActiveStudents = 5, SessionsMonth = 0 }, Now)).RuleKey);
        Assert.Empty(SaasRules.LifecycleNudges(trial, new TenantUsageSnapshot { ActiveStudents = 5, SessionsMonth = 2 }, Now));
        Assert.Empty(SaasRules.LifecycleNudges(trial, null, Now.AddDays(-2)));                  // too early
        trial.TrialEndsAtUtc = Now.AddHours(12);
        Assert.Empty(SaasRules.LifecycleNudges(trial, null, Now));                              // the ending reminders take over
    }

    [Fact]
    public void ReviewRequestOnlyForAPaidAcademyUsingItAfterSixtyDays()
    {
        var busy = new TenantUsageSnapshot { ActiveStudents = 40, SessionsMonth = 12 };
        var paid = Sub(SaasSubscriptionStatus.Active, s => { s.CreatedAtUtc = Now.AddDays(-61); s.PlanPrice = new PlanPrice { Amount = 2499 }; });
        var due = Assert.Single(SaasRules.LifecycleNudges(paid, busy, Now));
        Assert.Equal(("review_request", "once"), (due.RuleKey, due.CycleKey));
        Assert.Empty(SaasRules.LifecycleNudges(paid, new TenantUsageSnapshot(), Now));            // not using it
        Assert.Empty(SaasRules.LifecycleNudges(paid, busy, Now.AddDays(-5)));                     // too soon
        var free = Sub(SaasSubscriptionStatus.Active, s => { s.CreatedAtUtc = Now.AddDays(-90); s.PlanPrice = new PlanPrice { Amount = 0 }; });
        Assert.Empty(SaasRules.LifecycleNudges(free, busy, Now));
    }

    [Fact]
    public void NoTrialReminderMoreThanSevenDaysOut() => Assert.Empty(
        SaasRules.TimeBasedReminders(Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddDays(10)), Now));

    [Fact]
    public void PastDueRemindersFollowTheDunningSchedule()
    {
        var sub = Sub(SaasSubscriptionStatus.PastDue, s =>
        {
            s.CurrentPeriodEndUtc = Now.AddDays(-3.5);
            s.GraceEndsAtUtc = Now.AddHours(20);
        });
        var rules = SaasRules.TimeBasedReminders(sub, Now).Select(x => x.RuleKey).ToList();
        Assert.Contains("past_due_day_3", rules);
        Assert.Contains("grace_ending_24h", rules);
        Assert.DoesNotContain("past_due_day_1", rules);
    }

    [Fact]
    public void ReminderCycleKeyIsStableSoItCannotRepeat()
    {
        var sub = Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddDays(2));
        Assert.Equal(SaasRules.TimeBasedReminders(sub, Now)[0], SaasRules.TimeBasedReminders(sub, Now.AddHours(5))[0]);
    }

    [Fact]
    public void BannerWarnsOnlyWhenSomethingNeedsAttention()
    {
        Assert.Null(SaasRules.Banner(Sub(SaasSubscriptionStatus.Active, s => s.CurrentPeriodEndUtc = Now.AddDays(20)), Now));
        Assert.Equal("danger", SaasRules.Banner(Sub(SaasSubscriptionStatus.PastDue), Now)!.Value.Level);
        Assert.Equal("warning", SaasRules.Banner(Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddDays(2)), Now)!.Value.Level);
        Assert.Equal("info", SaasRules.Banner(Sub(SaasSubscriptionStatus.Trialing, s => s.TrialEndsAtUtc = Now.AddDays(10)), Now)!.Value.Level);
    }
}

public sealed class SaasSeederTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly TestFactory _factory;

    private sealed class TestFactory(DbContextOptions<MasterDbContext> options) : IDbContextFactory<MasterDbContext>
    {
        public MasterDbContext CreateDbContext() => new(options);
    }

    public SaasSeederTests()
    {
        _connection.Open();
        _factory = new TestFactory(new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task ExistingPlansReceiveNewUsageLimitsWithoutOverwritingOperatorValues()
    {
        var options = Options.Create(new SaasOptions());
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);

        await using (var db = _factory.CreateDbContext())
        {
            var starter = await db.Plans.Include(x => x.Entitlements).SingleAsync(x => x.Code == "starter");
            Assert.Equal(1_000, starter.Entitlements.Single(x => x.Key == EntitlementKeys.MaxSessionsPerMonth).Value);
            Assert.Equal(1_000, starter.Entitlements.Single(x => x.Key == EntitlementKeys.MaxRecordingsPerMonth).Value);
            starter.Entitlements.Single(x => x.Key == EntitlementKeys.MaxSessionsPerMonth).Value = 321;
            await db.SaveChangesAsync();
        }

        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);

        await using var check = _factory.CreateDbContext();
        var saved = await check.PlanEntitlements.SingleAsync(x => x.Plan.Code == "starter"
            && x.Key == EntitlementKeys.MaxSessionsPerMonth);
        Assert.Equal(321, saved.Value);
    }

    [Fact]
    public async Task PlanCreatedBeforeUsageMeteringIsBackfilledWithoutAConcurrencyError()
    {
        // Production hit DbUpdateConcurrencyException here on every startup: a limit row added through the tracked plan's
        // collection (client-generated key) was saved as an UPDATE of 0 rows, aborting the rest of the seeder.
        var options = Options.Create(new SaasOptions());
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        await using (var db = _factory.CreateDbContext())
        {
            db.PlanEntitlements.RemoveRange(db.PlanEntitlements.Where(x => x.Plan.Code == "starter"
                && (x.Key == EntitlementKeys.MaxSessionsPerMonth || x.Key == EntitlementKeys.MaxRecordingsPerMonth)));
            await db.SaveChangesAsync();
        }

        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);

        await using var check = _factory.CreateDbContext();
        var starter = await check.Plans.Include(x => x.Entitlements).SingleAsync(x => x.Code == "starter");
        Assert.Equal(1_000, starter.Entitlements.Single(x => x.Key == EntitlementKeys.MaxSessionsPerMonth).Value);
        Assert.Equal(1_000, starter.Entitlements.Single(x => x.Key == EntitlementKeys.MaxRecordingsPerMonth).Value);
    }

    [Fact]
    public async Task SeedsPublicFreePlanWithCoreModulesAndKeepsEveryModuleOnExistingPlans()
    {
        var options = Options.Create(new SaasOptions());
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance); // idempotent

        await using var db = _factory.CreateDbContext();
        var free = await db.Plans.Include(x => x.Entitlements).Include(x => x.Prices).SingleAsync(x => x.Code == SaasSeeder.FreePlanCode);
        Assert.True(free.IsPublic);
        Assert.Equal(0, free.TrialDays);
        Assert.All(free.Prices, p => Assert.Equal(0m, p.Amount));
        var plan = new TenantEntitlements(true, free.Code, free.Name, SaasSubscriptionStatus.Active, free.Entitlements.ToDictionary(x => x.Key, x => x.Value));
        Assert.True(plan.HasModule(EntitlementKeys.ModuleKey(domain.Enums.PermissionModule.CourseBatchManagement)));
        Assert.False(plan.HasModule(EntitlementKeys.ModuleKey(domain.Enums.PermissionModule.BillingFinance)));
        Assert.Contains(nameof(domain.Enums.PermissionModule.Payouts), plan.DisabledModules);

        var starter = await db.Plans.Include(x => x.Entitlements).SingleAsync(x => x.Code == "starter");
        Assert.All(EntitlementKeys.Modules, m => Assert.Equal(1, starter.Entitlements.Single(x => x.Key == m.Key).Value));
        Assert.Equal(1, await db.Plans.CountAsync(x => x.Code == SaasSeeder.FreePlanCode));
    }

    [Fact]
    public async Task PremiumMonthlyPricesKeepAnnualRatesAndLegacyPriceRows()
    {
        var options = Options.Create(new SaasOptions());
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance); // idempotent

        await using var db = _factory.CreateDbContext();
        var plans = await db.Plans.Include(x => x.Entitlements).Include(x => x.Prices).ToListAsync();
        decimal? Monthly(string code) => plans.Single(x => x.Code == code).Prices
            .SingleOrDefault(p => p.IsActive && p.BillingInterval == BillingInterval.Month)?.Amount;
        TenantEntitlements Granted(string code)
        {
            var plan = plans.Single(x => x.Code == code);
            return new TenantEntitlements(true, plan.Code, plan.Name, SaasSubscriptionStatus.Active, plan.Entitlements.ToDictionary(x => x.Key, x => x.Value));
        }

        Assert.Equal(1_499m, Monthly("basic"));
        Assert.Equal(3_499m, Monthly("pro"));
        Assert.Equal(7_999m, Monthly("growth"));
        Assert.Equal(1, plans.Count(x => x.Code == "basic"));
        Assert.Equal("Pro Basic", plans.Single(x => x.Code == "basic").Name);
        foreach (var (code, oldMonthly, yearly) in new[] { ("basic", 999m, 9_990m), ("pro", 2_499m, 24_990m), ("growth", 5_999m, 59_990m) })
        {
            var prices = plans.Single(x => x.Code == code).Prices;
            Assert.Contains(prices, price => !price.IsActive && price.BillingInterval == BillingInterval.Month && price.Amount == oldMonthly);
            Assert.Equal(yearly, Assert.Single(prices, price => price.IsActive && price.BillingInterval == BillingInterval.Year).Amount);
        }
        // Starter is hidden from new buyers but still exists for its subscribers.
        Assert.False(plans.Single(x => x.Code == "starter").IsPublic);

        Assert.False(Granted("basic").AllowsServerRecording);
        Assert.False(Granted("pro").AllowsServerRecording);
        Assert.True(Granted("growth").AllowsServerRecording);
        Assert.True(Granted("starter").AllowsServerRecording); // plans that never mention it keep it
        Assert.False(Granted("basic").HasModule(EntitlementKeys.ModuleKey(domain.Enums.PermissionModule.Admission)));
        Assert.True(Granted("pro").HasModule(EntitlementKeys.ModuleKey(domain.Enums.PermissionModule.Admission)));
        Assert.Equal(750, Granted("growth").Limit(EntitlementKeys.MaxStudents));
        Assert.Equal(25, Granted(SaasSeeder.FreePlanCode).Limit(EntitlementKeys.MaxStudents));
    }

    [Fact]
    public async Task NovemberPriceListLeavesAGrowthPriceTheOperatorChangedAlone()
    {
        var options = Options.Create(new SaasOptions());
        await using (var db = _factory.CreateDbContext())
        {
            // A catalogue whose Growth price the operator already edited in the console.
            await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        }
        await using (var db = _factory.CreateDbContext())
        {
            var growth = await db.Plans.Include(x => x.Prices).SingleAsync(x => x.Code == "growth");
            foreach (var p in growth.Prices) p.Amount = p.BillingInterval == BillingInterval.Month ? 6_500m : 65_000m;
            await db.SaveChangesAsync();
        }
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);

        await using var check = _factory.CreateDbContext();
        var active = await check.PlanPrices.Where(x => x.Plan.Code == "growth" && x.IsActive && x.BillingInterval == BillingInterval.Month).ToListAsync();
        Assert.Equal(6_500m, Assert.Single(active).Amount);
    }

    [Fact]
    public async Task PlatformRulesDefaultFromConfigAndRefuseAPaidFallbackPlan()
    {
        var options = Options.Create(new SaasOptions());
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        var rules = new PlatformRulesService(_factory, options, new MemoryCache(new MemoryCacheOptions()));

        var defaults = await rules.GetAsync();
        Assert.Equal(3, defaults.NotStartedAfterDays);
        Assert.Equal(80, defaults.UsageWarningPercent);
        Assert.Equal("free", defaults.TrialFallbackPlanCode);

        Assert.NotNull(await rules.SaveAsync(defaults with { TrialFallbackPlanCode = "starter" })); // paid
        Assert.NotNull(await rules.SaveAsync(defaults with { TrialFallbackPlanCode = "nope" }));    // unknown
        Assert.NotNull(await rules.SaveAsync(defaults with { UsageWarningPercent = 100 }));
        Assert.NotNull(await rules.SaveAsync(defaults with { NotStartedAfterDays = 0 }));

        Assert.Null(await rules.SaveAsync(defaults with { NotStartedAfterDays = 5, TrialEndingWindowDays = 10, UsageWarningPercent = 90, TrialFallbackPlanCode = "" }));
        var saved = await rules.GetAsync();
        Assert.Equal(5, saved.NotStartedAfterDays);
        Assert.Equal(10, saved.TrialEndingWindowDays);
        Assert.Equal(90, saved.UsageWarningPercent);
        Assert.Null(saved.TrialFallbackPlanCode); // empty = pause, overriding the server default
    }

    [Fact]
    public async Task TrialPlanGetsEveryFeatureItPromisesButOperatorEditsAreKept()
    {
        var options = Options.Create(new SaasOptions());
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        await using (var db = _factory.CreateDbContext())
        {
            var trial = await db.Plans.Include(x => x.Entitlements).SingleAsync(x => x.Code == "trial");
            Assert.Equal(1, trial.Entitlements.Single(x => x.Key == EntitlementKeys.WhiteLabel).Value);
            Assert.Equal(1, trial.Entitlements.Single(x => x.Key == EntitlementKeys.Whatsapp).Value);
            // the operator turns WhatsApp off again: a later start must not undo that
            trial.Entitlements.Single(x => x.Key == EntitlementKeys.Whatsapp).Value = 0;
            trial.Entitlements.Single(x => x.Key == EntitlementKeys.WhiteLabel).Value = 0;
            trial.Entitlements.Single(x => x.Key == EntitlementKeys.PaymentGateway).Value = 0;
            trial.Entitlements.Single(x => x.Key == EntitlementKeys.Recordings).Value = 0;
            await db.SaveChangesAsync();
        }
        await SaasSeeder.SeedAsync(_factory, options, NullLogger.Instance);
        await using var check = _factory.CreateDbContext();
        Assert.Equal(0, (await check.PlanEntitlements.SingleAsync(x => x.Plan.Code == "trial" && x.Key == EntitlementKeys.Whatsapp)).Value);
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class SaasModuleTests
{
    [Theory]
    [InlineData("Aarav", "Aarav")]
    [InlineData("Sharma, Priya", "\"Sharma, Priya\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("-250.50", "-250.50")]
    public void ExportCellsAreQuotedAndNeverRunAsFormulas(string value, string expected) =>
        Assert.Equal(expected, api.Controllers.AcademyDataController.Cell(value));

    [Theory]
    [InlineData("{\"childName\":\" Aarav QA \",\"courseInterest\":\"QA Phonics Level 1\"}", "Aarav QA", "QA Phonics Level 1")]
    [InlineData("{}", "your child", null)]
    [InlineData("not json", "your child", null)]
    public void EnrollmentEmailsReadChildAndCourseFromTheForm(string json, string child, string? course)
    {
        var (c, k) = application.Services.EnrollmentService.ReadNames(json);
        Assert.Equal(child, c);
        Assert.Equal(course, k);
    }

    [Fact]
    public void MonthlyCountersNeverBlockADowngrade()
    {
        Assert.DoesNotContain(EntitlementKeys.MaxRecordingsPerMonth, SaasRules.DowngradeMustFitKeys);
        Assert.DoesNotContain(EntitlementKeys.MaxSessionsPerMonth, SaasRules.DowngradeMustFitKeys);
        Assert.Contains(EntitlementKeys.MaxStudents, SaasRules.DowngradeMustFitKeys);
        Assert.Contains(EntitlementKeys.MaxStaff, SaasRules.DowngradeMustFitKeys);
    }

    [Fact]
    public void ResavingUnchangedOrDefaultBrandingIsNotABrandingChange()
    {
        var stored = new Dictionary<string, string?> { ["brand.name"] = "Meet to Manage", ["brand.primaryColor"] = "#1E3A5F", ["brand.logoUrl"] = null };
        // the Settings page sends never-stored keys with their defaults: not a change
        Assert.False(api.Controllers.SettingsController.BrandChanged(stored, "brand.fontFamily", "DM Sans"));
        Assert.False(api.Controllers.SettingsController.BrandChanged(stored, "brand.logoUrl", ""));
        Assert.False(api.Controllers.SettingsController.BrandChanged(stored, "brand.primaryColor", "#1e3a5f"));
        // real changes are
        Assert.True(api.Controllers.SettingsController.BrandChanged(stored, "brand.primaryColor", "#123456"));
        Assert.True(api.Controllers.SettingsController.BrandChanged(stored, "brand.fontFamily", "Poppins"));
        Assert.True(api.Controllers.SettingsController.BrandChanged(stored, "brand.name", "Bright Minds"));
    }

    [Fact]
    public void PlanWithoutModuleKeysIncludesEveryModule()
    {
        var plan = new TenantEntitlements(true, "old", "Old", SaasSubscriptionStatus.Active, new Dictionary<string, long>());
        Assert.True(plan.HasModule(EntitlementKeys.ModuleKey(domain.Enums.PermissionModule.ReportsAnalytics)));
        Assert.Empty(plan.DisabledModules);
        Assert.True(TenantEntitlements.Unmanaged.HasModule(EntitlementKeys.ModuleKey("Anything")));
    }

    [Theory]
    [InlineData("/admin/enrollments", true)]
    [InlineData("/executive/enrollments", true)]
    [InlineData("/admin/leads", false)]
    [InlineData("/admin/billing", false)]
    public void EnrollmentReviewStaysOnEveryPlan(string path, bool anyPlan) =>
        Assert.Equal(anyPlan, EntitlementKeys.IsAnyPlanMenuPath(path));

    private static Plan PlanWith(string code, bool active, int trialDays, params decimal[] prices)
    {
        var plan = new Plan { Code = code, Name = code, IsActive = active, TrialDays = trialDays };
        foreach (var amount in prices) plan.Prices.Add(new PlanPrice { Amount = amount, BillingInterval = BillingInterval.Month });
        return plan;
    }

    [Fact]
    public void ExpiredTrialFallsBackOnlyToAnActiveZeroPricePlan()
    {
        Assert.Equal("free", SaasRules.TrialFallback([PlanWith("free", true, 0, 0m)], "free")!.Value.Plan.Code);
        Assert.Null(SaasRules.TrialFallback([PlanWith("free", true, 0, 0m)], ""));          // turned off
        Assert.Null(SaasRules.TrialFallback([PlanWith("free", false, 0, 0m)], "free"));     // inactive
        Assert.Null(SaasRules.TrialFallback([PlanWith("starter", true, 0, 2999m)], "starter")); // never a paid plan
        Assert.Null(SaasRules.TrialFallback([], "free"));                                   // no such plan
    }

    [Fact]
    public void ScheduledMoveToFreeAppliesOnlyAfterThePaidPeriodEnds()
    {
        var free = Guid.NewGuid();
        var end = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var sub = new TenantSubscription { Status = SaasSubscriptionStatus.Active, PendingPlanPriceId = free, CurrentPeriodEndUtc = end };
        Assert.False(SaasRules.ScheduledFreeMoveIsDue(sub, free, end.AddDays(-3)));   // still inside the paid month
        Assert.True(SaasRules.ScheduledFreeMoveIsDue(sub, free, end));
        Assert.False(SaasRules.ScheduledFreeMoveIsDue(sub, Guid.NewGuid(), end));     // a different pending price
        Assert.True(SaasRules.FreeMoveWaitsForPeriodEnd(isOperator: false));
        Assert.False(SaasRules.FreeMoveWaitsForPeriodEnd(isOperator: true));
    }

    [Theory]
    [InlineData(domain.Enums.IntegrationCategory.Messaging, "whatsapp", EntitlementKeys.Whatsapp)]
    [InlineData(domain.Enums.IntegrationCategory.Messaging, "sms", EntitlementKeys.Whatsapp)]
    [InlineData(domain.Enums.IntegrationCategory.Messaging, "fcm", null)]
    [InlineData(domain.Enums.IntegrationCategory.PaymentGateway, "razorpay", EntitlementKeys.PaymentGateway)]
    [InlineData(domain.Enums.IntegrationCategory.PaymentGateway, "cash", null)]
    [InlineData(domain.Enums.IntegrationCategory.Email, "email", null)]
    [InlineData(domain.Enums.IntegrationCategory.VideoConferencing, "zoom", null)]
    public void TurningOnAnIntegrationNeedsTheMatchingPlanFeature(domain.Enums.IntegrationCategory category, string key, string? feature) =>
        Assert.Equal(feature, PlanFeatures.ForIntegration(category, key));

    [Fact]
    public void TrialBannerMentionsFreeFallbackWhenEnabled()
    {
        var sub = new TenantSubscription { Status = SaasSubscriptionStatus.Trialing, TrialEndsAtUtc = DateTime.UtcNow.AddDays(5) };
        Assert.Contains("Free plan", SaasRules.Banner(sub, DateTime.UtcNow, trialFallsBackToFree: true)!.Value.Message);
        Assert.DoesNotContain("Free plan", SaasRules.Banner(sub, DateTime.UtcNow)!.Value.Message);
    }

    [Fact]
    public void EveryPermissionModuleHasAPlanKey()
    {
        foreach (var module in Enum.GetValues<domain.Enums.PermissionModule>())
            Assert.NotNull(EntitlementKeys.Find(EntitlementKeys.ModuleKey(module)));
    }
}

public sealed class SaasEntitlementServiceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly Tenant _tenant = new() { Code = "acme", Name = "Acme", DatabaseName = "mt_x", Status = TenantStatus.Active };
    private readonly Factory _factory;

    private sealed class Factory(DbContextOptions<MasterDbContext> options) : IDbContextFactory<MasterDbContext>
    {
        public MasterDbContext CreateDbContext() => new(options);
    }

    public SaasEntitlementServiceTests()
    {
        _connection.Open();
        _factory = new Factory(new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
        var plan = new Plan { Code = "starter", Name = "Starter" };
        plan.Entitlements.Add(new PlanEntitlement { Key = EntitlementKeys.MaxStudents, Value = 100 });
        plan.Entitlements.Add(new PlanEntitlement { Key = EntitlementKeys.WhiteLabel, Value = 1 });
        db.Tenants.Add(_tenant);
        db.Plans.Add(plan);
        db.TenantSubscriptions.Add(new TenantSubscription { TenantId = _tenant.Id, PlanId = plan.Id, Status = SaasSubscriptionStatus.Active });
        db.SaveChanges();
    }

    private EntitlementService Service() => new(_factory, new MemoryCache(new MemoryCacheOptions()));

    [Fact]
    public async Task TenantWithoutASubscriptionIsUnrestricted()
    {
        var granted = await Service().GetAsync(Guid.NewGuid());
        Assert.False(granted.Managed);
        Assert.Equal(EntitlementKeys.Unlimited, granted.Limit(EntitlementKeys.MaxStudents));
        Assert.True(granted.Can(EntitlementKeys.ApiAccess));
    }

    [Fact]
    public async Task ManagedTenantGetsItsPlanLimitsAndOnlyGrantedFeatures()
    {
        var granted = await Service().GetAsync(_tenant.Id);
        Assert.True(granted.Managed);
        Assert.Equal(100, granted.Limit(EntitlementKeys.MaxStudents));
        Assert.Equal(EntitlementKeys.Unlimited, granted.Limit(EntitlementKeys.MaxStaff)); // plan does not define it
        Assert.True(granted.Can(EntitlementKeys.WhiteLabel));
        Assert.False(granted.Can(EntitlementKeys.ApiAccess)); // not granted
    }

    [Fact]
    public async Task OverrideAppliesAfterInvalidation()
    {
        var service = Service();
        Assert.Equal(100, (await service.GetAsync(_tenant.Id)).Limit(EntitlementKeys.MaxStudents));
        using (var db = _factory.CreateDbContext())
        {
            db.TenantEntitlementOverrides.Add(new TenantEntitlementOverride { TenantId = _tenant.Id, Key = EntitlementKeys.MaxStudents, Value = 300 });
            db.SaveChanges();
        }
        Assert.Equal(100, (await service.GetAsync(_tenant.Id)).Limit(EntitlementKeys.MaxStudents)); // still cached
        service.Invalidate(_tenant.Id);
        Assert.Equal(300, (await service.GetAsync(_tenant.Id)).Limit(EntitlementKeys.MaxStudents));
    }

    [Fact]
    public async Task OneTenantPerSubscriptionIsEnforcedByTheDatabase()
    {
        using var db = _factory.CreateDbContext();
        var plan = await db.Plans.FirstAsync();
        db.TenantSubscriptions.Add(new TenantSubscription { TenantId = _tenant.Id, PlanId = plan.Id, Status = SaasSubscriptionStatus.Active });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    public void Dispose() => _connection.Dispose();
}
