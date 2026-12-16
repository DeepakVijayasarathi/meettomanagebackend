using iucs.meettomanage.api.Saas;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Entities.Tenancy;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>
/// The subscription engine end to end: signup, buying and changing plans, payments, cancellation and the billing cycle.
/// Runs the real service against an in-memory database; only the payment gateway, the reminder e-mails and the live
/// usage measurement are replaced, so each test can say exactly what the customer would have been sent or charged.
/// </summary>
public sealed class SaasSubscriptionServiceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<MasterDbContext> _options;
    private readonly SaasOptions _saas = new() { TrialFallbackPlanCode = "free", InvoicePrefix = "SAAS" };
    private readonly RecordingReminders _reminders;
    private readonly FakeUsage _usage;
    private readonly FakeEntitlements _entitlements = new();
    private readonly FakeGateway _gateway = new();
    private readonly SaasSubscriptionService _service;
    private long _invoiceSequence;

    public SaasSubscriptionServiceTests()
    {
        _connection.Open();
        // The invoice number comes from a Postgres sequence; give SQLite an equivalent so the real code path runs.
        _connection.CreateFunction("nextval", (string _) => ++_invoiceSequence);
        _options = new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options;
        using (var db = new MasterDbContext(_options)) db.Database.EnsureCreated();

        var factory = new Factory(_options);
        var opts = Options.Create(_saas);
        _reminders = new RecordingReminders(factory, opts);
        _usage = new FakeUsage(factory);
        _service = new SaasSubscriptionService(factory, _entitlements, _reminders, _usage, _gateway, opts,
            new PlatformRulesService(factory, opts, new MemoryCache(new MemoryCacheOptions())),
            NullLogger<SaasSubscriptionService>.Instance);
    }

    public void Dispose() => _connection.Dispose();

    // ------------------------------------------------------------------ signup

    [Fact]
    public async Task Signup_OnATrialPlan_StartsTheTrial_AndWelcomesTheCustomer()
    {
        var trial = await SeedPlanAsync("trial", trialDays: 14);
        var tenant = await SeedTenantAsync();

        var sub = await _service.EnsureSubscriptionAsync(tenant.Id, "trial", "signup", "Owner@Example.com", "Owl Phonics");

        Assert.Equal(SaasSubscriptionStatus.Trialing, sub.Status);
        Assert.Equal(trial.Id, sub.PlanId);
        Assert.InRange((sub.TrialEndsAtUtc!.Value - DateTime.UtcNow).TotalDays, 13.9, 14.0);
        Assert.Contains("trial_started", _reminders.Sent);
        Assert.Contains(await EventsAsync(tenant.Id), e => e == "trial_started");
        await using var db = Db();
        Assert.Equal("owner@example.com", (await db.TenantBillingProfiles.SingleAsync()).BillingEmail);
    }

    [Fact]
    public async Task Signup_OnAFreePlan_PointsAtTheFreePrice_AndIsSafeToRepeat()
    {
        var free = await SeedPlanAsync("free", prices: [(BillingInterval.Month, 0m, "INR")]);
        var tenant = await SeedTenantAsync();

        var first = await _service.EnsureSubscriptionAsync(tenant.Id, "free", "signup");
        var again = await _service.EnsureSubscriptionAsync(tenant.Id, "free", "signup");

        Assert.Equal(SaasSubscriptionStatus.Active, first.Status);
        Assert.Equal(free.Prices[0].Id, first.PlanPriceId);
        Assert.Equal(first.Id, again.Id);
        await using var db = Db();
        Assert.Equal(1, await db.TenantSubscriptions.CountAsync());
        Assert.Equal(1, _reminders.Sent.Count(x => x == "free_started")); // the repeat sends nothing
    }

    [Fact]
    public async Task Signup_OnAnUnknownPlan_IsRefused()
    {
        var tenant = await SeedTenantAsync();
        await Assert.ThrowsAsync<DomainValidationException>(() => _service.EnsureSubscriptionAsync(tenant.Id, "nope", "signup"));
    }

    // ------------------------------------------------------------------ buying a plan

    [Fact]
    public async Task FirstPurchase_IssuesAnInvoiceWithGst_AndKeepsThePlanUntilItIsPaid()
    {
        var (tenant, trial, pro) = await TrialingTenantAsync();

        var result = await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);

        Assert.Equal("invoice", result.Outcome);
        Assert.NotNull(result.PaymentUrl);
        var invoice = await SingleInvoiceAsync(tenant.Id);
        Assert.Equal(PlatformInvoiceStatus.Open, invoice.Status);
        Assert.StartsWith("SAAS-", invoice.InvoiceNumber);
        Assert.Equal((1000m, 18m, 180m, 1180m, "INR"), (invoice.Subtotal, invoice.TaxRatePercent, invoice.TaxAmount, invoice.Total, invoice.Currency));
        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal(trial.Id, sub.PlanId); // nothing changes until the money arrives
        Assert.Equal(SaasSubscriptionStatus.Trialing, sub.Status);
    }

    [Fact]
    public async Task PayingTheInvoice_ActivatesThePlan_StartsThePeriod_AndIsIdempotent()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);

        Assert.True(await _service.ApplyPaymentAsync(invoice.Id, "razorpay", "pay_1", 1180m, "webhook", default));
        Assert.False(await _service.ApplyPaymentAsync(invoice.Id, "razorpay", "pay_1", 1180m, "webhook", default)); // a replayed webhook

        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal(SaasSubscriptionStatus.Active, sub.Status);
        Assert.Equal(pro.Id, sub.PlanId);
        Assert.Equal(pro.Prices[0].Id, sub.PlanPriceId);
        Assert.Null(sub.TrialEndsAtUtc);
        Assert.Equal(sub.CurrentPeriodStartUtc!.Value.AddMonths(1), sub.CurrentPeriodEndUtc);
        var payment = await db.PlatformPayments.SingleAsync(); // exactly one, despite the replay
        Assert.Equal((1180m, PlatformPaymentStatus.Succeeded), (payment.Amount, payment.Status));
        var events = await EventsAsync(tenant.Id);
        Assert.Contains("payment_received", events);
        Assert.Contains("converted", events);
        Assert.Contains("plan_changed", events);
        Assert.Contains("payment_success", _reminders.Sent);
        Assert.Contains(tenant.Id, _entitlements.Invalidated);
    }

    [Fact]
    public async Task APaymentBelowTheInvoiceTotal_IsRefused_AndTheInvoiceStaysOpen()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);

        await Assert.ThrowsAsync<DomainValidationException>(() => _service.ApplyPaymentAsync(invoice.Id, "razorpay", "pay_1", 1000m, "webhook", default));

        Assert.Equal(PlatformInvoiceStatus.Open, (await SingleInvoiceAsync(tenant.Id)).Status);
    }

    [Fact]
    public async Task AVoidedInvoice_CanNoLongerBePaid()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);
        await _service.VoidInvoiceAsync(invoice.Id, "operator", default);

        await Assert.ThrowsAsync<ConflictException>(() => _service.ApplyPaymentAsync(invoice.Id, "razorpay", "pay_1", 1180m, "webhook", default));
        await Assert.ThrowsAsync<ConflictException>(() => _service.VoidInvoiceAsync(invoice.Id, "operator", default)); // already void
    }

    [Fact]
    public async Task ADollarInvoice_CarriesNoGst()
    {
        var (tenant, _, _) = await TrialingTenantAsync();
        var usd = await SeedPlanAsync("pro-usd", prices: [(BillingInterval.Month, 50m, "USD")]);

        await _service.ChangePlanAsync(tenant.Id, usd.Prices[0].Id, "tenant", false, default);

        var invoice = await SingleInvoiceAsync(tenant.Id);
        Assert.Equal(("USD", 0m, 50m), (invoice.Currency, invoice.TaxRatePercent, invoice.Total));
    }

    [Fact]
    public async Task ACustomerCannotBuyAHiddenPlan_ButAnOperatorCan()
    {
        var (tenant, _, _) = await TrialingTenantAsync();
        var hidden = await SeedPlanAsync("enterprise", isPublic: false, prices: [(BillingInterval.Month, 9000m, "INR")]);

        await Assert.ThrowsAsync<DomainValidationException>(() => _service.ChangePlanAsync(tenant.Id, hidden.Prices[0].Id, "tenant", false, default));
        var result = await _service.ChangePlanAsync(tenant.Id, hidden.Prices[0].Id, "operator", true, default);

        Assert.Equal("invoice", result.Outcome);
    }

    [Fact]
    public async Task ABuyerCannotBuyAnInactivePrice()
    {
        var (tenant, _, _) = await TrialingTenantAsync();
        var plan = await SeedPlanAsync("old", prices: [(BillingInterval.Month, 500m, "INR")]);
        await using (var db = Db())
        {
            (await db.PlanPrices.SingleAsync(x => x.PlanId == plan.Id)).IsActive = false;
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<DomainValidationException>(() => _service.ChangePlanAsync(tenant.Id, plan.Prices[0].Id, "tenant", false, default));
    }

    // ------------------------------------------------------------------ upgrades, downgrades, free moves

    [Fact]
    public async Task Upgrading_MidPeriod_CreditsTheUnusedTime_AndReplacesAnyOtherUnpaidInvoice()
    {
        var (tenant, basic, pro) = await PaidTenantAsync(periodDaysUsed: 15, periodLengthDays: 30);
        await using (var db = Db())
        {
            db.PlatformInvoices.Add(OpenInvoice(tenant, basic.Prices[0], DateTime.UtcNow.AddDays(15), 1180m));
            await db.SaveChangesAsync();
        }

        var result = await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);

        Assert.Equal("invoice", result.Outcome);
        await using var check = Db();
        var invoices = await check.PlatformInvoices.Include(x => x.Lines).Where(x => x.TenantId == tenant.Id).ToListAsync();
        var open = Assert.Single(invoices, x => x.Status == PlatformInvoiceStatus.Open);
        Assert.Equal(1, invoices.Count(x => x.Status == PlatformInvoiceStatus.Void)); // the stale one can't be paid twice
        Assert.Equal(2, open.Lines.Count);
        var credit = -open.Lines.Single(x => x.Amount < 0).Amount;
        Assert.InRange(credit, 490m, 510m); // half of a 1,000 month
        Assert.Equal(3000m - credit, open.Subtotal);
    }

    [Fact]
    public async Task Downgrading_MidPeriod_IsScheduledForRenewal_NotChargedOrApplied()
    {
        var (tenant, basic, pro) = await PaidTenantAsync(planIsPro: true);

        var result = await _service.ChangePlanAsync(tenant.Id, basic.Prices[0].Id, "tenant", false, default);

        Assert.Equal("scheduled", result.Outcome);
        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal(basic.Prices[0].Id, sub.PendingPlanPriceId);
        Assert.Equal(pro.Id, sub.PlanId); // the customer keeps what they paid for
        Assert.Empty(await db.PlatformInvoices.ToListAsync());
        Assert.Contains("downgrade_scheduled", _reminders.Sent);
    }

    [Fact]
    public async Task Downgrading_ToAPlanTheAcademyOutgrows_IsRefusedWithTheNumbers()
    {
        var (tenant, basic, _) = await PaidTenantAsync(planIsPro: true);
        await SetLimitAsync(basic, EntitlementKeys.MaxStudents, 50);
        _usage.Figures = new UsageFigures(ActiveStudents: 120, StaffCount: 2, StorageBytes: 0, SessionMinutesMonth: 0, SessionsMonth: 0, RecordingsMonth: 0);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => _service.ChangePlanAsync(tenant.Id, basic.Prices[0].Id, "tenant", false, default));

        Assert.Contains("120", ex.Message);
        Assert.Contains("50", ex.Message);
    }

    [Fact]
    public async Task MovingToAFreePlan_WaitsForThePaidPeriodToEnd_ForACustomer_ButNotForAnOperator()
    {
        var (tenant, _, _) = await PaidTenantAsync(planIsPro: true);
        var free = await SeedPlanAsync("free", prices: [(BillingInterval.Month, 0m, "INR")]);

        var byCustomer = await _service.ChangePlanAsync(tenant.Id, free.Prices[0].Id, "tenant", false, default);
        Assert.Equal("scheduled", byCustomer.Outcome);

        var byOperator = await _service.ChangePlanAsync(tenant.Id, free.Prices[0].Id, "operator", true, default);
        Assert.Equal("applied", byOperator.Outcome);
        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal(free.Id, sub.PlanId);
        Assert.Null(sub.CurrentPeriodEndUtc); // a free plan never renews
    }

    [Fact]
    public async Task ChoosingThePlanYouAreOn_IsRefused_UnlessItWasScheduledToEnd_ThenItResumes()
    {
        var (tenant, basic, _) = await PaidTenantAsync();

        await Assert.ThrowsAsync<ConflictException>(() => _service.ChangePlanAsync(tenant.Id, basic.Prices[0].Id, "tenant", false, default));

        await _service.CancelAsync(tenant.Id, immediate: false, "tenant", default);
        var result = await _service.ChangePlanAsync(tenant.Id, basic.Prices[0].Id, "tenant", false, default);

        Assert.Equal("applied", result.Outcome);
        await using var db = Db();
        Assert.False((await db.TenantSubscriptions.SingleAsync()).CancelAtPeriodEnd);
    }

    // ------------------------------------------------------------------ cancel, resume, extend

    [Fact]
    public async Task CancellingImmediately_EndsTheSubscription_SuspendsTheTenant_AndVoidsUnpaidInvoices()
    {
        var (tenant, basic, _) = await PaidTenantAsync();
        await using (var db = Db())
        {
            db.PlatformInvoices.Add(OpenInvoice(tenant, basic.Prices[0], DateTime.UtcNow.AddDays(20), 1180m));
            await db.SaveChangesAsync();
        }

        await _service.CancelAsync(tenant.Id, immediate: true, "tenant", default);

        await using var check = Db();
        var sub = await check.TenantSubscriptions.SingleAsync();
        Assert.Equal(SaasSubscriptionStatus.Cancelled, sub.Status);
        Assert.True(sub.SuspendedByBilling);
        Assert.Equal(TenantStatus.Suspended, (await check.Tenants.SingleAsync()).Status);
        Assert.All(await check.PlatformInvoices.ToListAsync(), x => Assert.Equal(PlatformInvoiceStatus.Void, x.Status));
        Assert.Contains("cancelled", _reminders.Sent);
        await Assert.ThrowsAsync<ConflictException>(() => _service.CancelAsync(tenant.Id, immediate: true, "tenant", default)); // already over
    }

    [Fact]
    public async Task CancellingAtPeriodEnd_KeepsAccess_AndASecondRequestSendsNothingMore()
    {
        var (tenant, _, _) = await PaidTenantAsync();

        await _service.CancelAsync(tenant.Id, immediate: false, "tenant", default);
        await _service.CancelAsync(tenant.Id, immediate: false, "tenant", default);

        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.True(sub.CancelAtPeriodEnd);
        Assert.Equal(SaasSubscriptionStatus.Active, sub.Status);
        Assert.Equal(TenantStatus.Active, (await db.Tenants.SingleAsync()).Status);
        Assert.Equal(1, (await EventsAsync(tenant.Id)).Count(x => x == "cancel_scheduled"));
        Assert.Equal(1, _reminders.Sent.Count(x => x == "cancelled"));
    }

    [Fact]
    public async Task Resume_OnlyWorksOnASubscriptionThatIsScheduledToEnd()
    {
        var (tenant, _, _) = await PaidTenantAsync();
        await Assert.ThrowsAsync<ConflictException>(() => _service.ResumeAsync(tenant.Id, "tenant", default));

        await _service.CancelAsync(tenant.Id, immediate: false, "tenant", default);
        await _service.ResumeAsync(tenant.Id, "tenant", default);

        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.False(sub.CancelAtPeriodEnd);
        Assert.Null(sub.CancelledAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task ExtendingATrial_RejectsAbsurdLengths(int days)
    {
        var (tenant, _, _) = await TrialingTenantAsync();
        await Assert.ThrowsAsync<DomainValidationException>(() => _service.ExtendTrialAsync(tenant.Id, days, "operator", default));
    }

    [Fact]
    public async Task ExtendingATrial_AddsDaysToTheRemainingTrial_AndCannotBeUsedOnAPayingCustomer()
    {
        var (tenant, _, _) = await TrialingTenantAsync();
        DateTime before;
        await using (var db = Db()) before = (await db.TenantSubscriptions.SingleAsync()).TrialEndsAtUtc!.Value;

        await _service.ExtendTrialAsync(tenant.Id, 10, "operator", default);

        await using (var db = Db())
            Assert.Equal(before.AddDays(10), (await db.TenantSubscriptions.SingleAsync()).TrialEndsAtUtc);

        var (paying, _, _) = await PaidTenantAsync(code: "paying", planCodeSuffix: "-p");
        await Assert.ThrowsAsync<ConflictException>(() => _service.ExtendTrialAsync(paying.Id, 10, "operator", default));
    }

    // ------------------------------------------------------------------ operator assignment

    [Fact]
    public async Task ComplimentaryAssignment_ActivatesThePlan_WithNoRenewal_AndReopensABillingSuspension()
    {
        var (tenant, basic, _) = await PaidTenantAsync();
        await _service.CancelAsync(tenant.Id, immediate: true, "tenant", default); // suspends the tenant

        await _service.AssignAsync(tenant.Id, "complimentary", null, basic.Prices[0].Id, null, "operator", default);

        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal(SaasSubscriptionStatus.Active, sub.Status);
        Assert.Null(sub.CurrentPeriodEndUtc);
        Assert.Equal(TenantStatus.Active, (await db.Tenants.SingleAsync()).Status);
        Assert.Contains("reactivated", _reminders.Sent);
        await Assert.ThrowsAsync<DomainValidationException>(() => _service.AssignAsync(tenant.Id, "bogus", null, null, null, "operator", default));
    }

    // ------------------------------------------------------------------ the billing cycle

    [Fact]
    public async Task AnUnpaidTrial_MovesToTheFreePlan_WhenOneIsConfigured_AndTheAcademyKeepsWorking()
    {
        var (tenant, _, _) = await TrialingTenantAsync(trialEndedHoursAgo: 2);
        var free = await SeedPlanAsync("free", prices: [(BillingInterval.Month, 0m, "INR")]);

        Assert.Equal(1, await _service.RunLifecycleAsync(DateTime.UtcNow, default));

        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal((SaasSubscriptionStatus.Active, free.Id), (sub.Status, sub.PlanId));
        Assert.Equal(TenantStatus.Active, (await db.Tenants.SingleAsync()).Status);
        Assert.Contains("trial_moved_to_free", _reminders.Sent);
    }

    [Fact]
    public async Task AnUnpaidTrial_WithNoFreePlanConfigured_ExpiresAndPausesTheWorkspace()
    {
        _saas.TrialFallbackPlanCode = "";
        var (tenant, _, _) = await TrialingTenantAsync(trialEndedHoursAgo: 2);

        await _service.RunLifecycleAsync(DateTime.UtcNow, default);

        await using var db = Db();
        Assert.Equal(SaasSubscriptionStatus.Expired, (await db.TenantSubscriptions.SingleAsync()).Status);
        Assert.Equal(TenantStatus.Suspended, (await db.Tenants.SingleAsync()).Status);
        Assert.Contains("trial_expired", _reminders.Sent);
    }

    [Fact]
    public async Task ARunningTrial_IsLeftAlone()
    {
        await TrialingTenantAsync();
        Assert.Equal(0, await _service.RunLifecycleAsync(DateTime.UtcNow, default));
    }

    [Fact]
    public async Task TheRenewalInvoice_IsIssuedOnceInsideTheLeadWindow_ForThePeriodThatFollows()
    {
        var (tenant, _, pro) = await PaidTenantAsync(planIsPro: true, periodDaysUsed: 27, periodLengthDays: 30);
        DateTime periodEnd;
        await using (var db = Db()) periodEnd = (await db.TenantSubscriptions.SingleAsync()).CurrentPeriodEndUtc!.Value;

        Assert.Equal(1, await _service.RunLifecycleAsync(DateTime.UtcNow, default));
        Assert.Equal(0, await _service.RunLifecycleAsync(DateTime.UtcNow, default)); // not again

        var invoice = await SingleInvoiceAsync(tenant.Id);
        Assert.Equal(periodEnd, invoice.PeriodStartUtc);
        Assert.Equal(periodEnd.AddMonths(1), invoice.PeriodEndUtc);
        Assert.Equal((3000m, 3540m, pro.Prices[0].Id), (invoice.Subtotal, invoice.Total, invoice.TargetPlanPriceId));
        Assert.NotNull(invoice.PaymentUrl);
        Assert.Contains("renewal_upcoming", _reminders.Sent);
    }

    [Fact]
    public async Task TheRenewalInvoice_KeepsTheDiscountAndNoGstTheCustomerLastPaidUnder()
    {
        var (tenant, basic, _) = await PaidTenantAsync(periodDaysUsed: 27, periodLengthDays: 30);
        await using (var db = Db())
        {
            var sub = await db.TenantSubscriptions.SingleAsync();
            db.PlatformInvoices.Add(new PlatformInvoice
            {
                InvoiceNumber = "SAAS-OLD-1", TenantId = tenant.Id, SubscriptionId = sub.Id, Status = PlatformInvoiceStatus.Paid,
                TargetPlanPriceId = basic.Prices[0].Id, Subtotal = 1000m, DiscountType = "Percent", DiscountPercent = 10m,
                DiscountAmount = 100m, TaxRatePercent = 0m, Total = 900m, IssuedAtUtc = DateTime.UtcNow.AddDays(-27),
                PeriodStartUtc = DateTime.UtcNow.AddDays(-27), PeriodEndUtc = DateTime.UtcNow.AddDays(3),
            });
            await db.SaveChangesAsync();
        }

        await _service.RunLifecycleAsync(DateTime.UtcNow, default);

        await using var check = Db();
        var renewal = await check.PlatformInvoices.SingleAsync(x => x.Status == PlatformInvoiceStatus.Open);
        Assert.Equal((100m, 0m, 900m), (renewal.DiscountAmount, renewal.TaxRatePercent, renewal.Total));
    }

    [Fact]
    public async Task APaidRenewal_ContinuesFromTheOldPeriodEnd_NotFromTheDayItWasPaid()
    {
        var (tenant, _, _) = await PaidTenantAsync(periodDaysUsed: 27, periodLengthDays: 30);
        await _service.RunLifecycleAsync(DateTime.UtcNow, default);
        var renewal = await SingleInvoiceAsync(tenant.Id);
        DateTime oldEnd;
        await using (var db = Db()) oldEnd = (await db.TenantSubscriptions.SingleAsync()).CurrentPeriodEndUtc!.Value;

        await _service.ApplyPaymentAsync(renewal.Id, "razorpay", "pay_2", renewal.Total, "webhook", default);

        await using var check = Db();
        var sub = await check.TenantSubscriptions.SingleAsync();
        Assert.Equal((oldEnd, oldEnd.AddMonths(1)), (sub.CurrentPeriodStartUtc, sub.CurrentPeriodEndUtc));
        Assert.DoesNotContain("plan_changed", await EventsAsync(tenant.Id)); // same plan: no change notice
    }

    [Fact]
    public async Task AScheduledDowngrade_IsInvoicedAtTheLowerPrice_WhenTheRenewalComes()
    {
        var (tenant, basic, _) = await PaidTenantAsync(planIsPro: true, periodDaysUsed: 27, periodLengthDays: 30);
        await _service.ChangePlanAsync(tenant.Id, basic.Prices[0].Id, "tenant", false, default); // scheduled

        await _service.RunLifecycleAsync(DateTime.UtcNow, default);

        var renewal = await SingleInvoiceAsync(tenant.Id);
        Assert.Equal((basic.Prices[0].Id, 1000m), (renewal.TargetPlanPriceId, renewal.Subtotal));
    }

    [Fact]
    public async Task AScheduledMoveToAFreePlan_TakesEffectOnceThePaidPeriodIsOver()
    {
        var (tenant, _, _) = await PaidTenantAsync(planIsPro: true, periodDaysUsed: 30, periodLengthDays: 30);
        var free = await SeedPlanAsync("free", prices: [(BillingInterval.Month, 0m, "INR")]);
        await _service.ChangePlanAsync(tenant.Id, free.Prices[0].Id, "tenant", false, default); // scheduled for the end

        await _service.RunLifecycleAsync(DateTime.UtcNow.AddHours(1), default);

        await using var db = Db();
        var sub = await db.TenantSubscriptions.SingleAsync();
        Assert.Equal((free.Id, SaasSubscriptionStatus.Active), (sub.PlanId, sub.Status));
        Assert.Null(sub.CurrentPeriodEndUtc);
        Assert.Empty(await db.PlatformInvoices.ToListAsync()); // nothing to bill
        Assert.Contains("plan_changed", await EventsAsync(tenant.Id));
    }

    [Fact]
    public async Task AnUnpaidRenewal_GoesPastDue_ThenSuspends_AndPayingReopensTheAccount()
    {
        var (tenant, _, _) = await PaidTenantAsync(periodDaysUsed: 31, periodLengthDays: 30);
        await _service.RunLifecycleAsync(DateTime.UtcNow, default);          // issues the renewal invoice
        await _service.RunLifecycleAsync(DateTime.UtcNow, default);          // period over, still unpaid
        await using (var db = Db())
        {
            var sub = await db.TenantSubscriptions.SingleAsync();
            Assert.Equal(SaasSubscriptionStatus.PastDue, sub.Status);
            Assert.InRange((sub.GraceEndsAtUtc!.Value - DateTime.UtcNow).TotalDays, _saas.GraceDays - 0.1, _saas.GraceDays + 0.1);
            Assert.Equal(TenantStatus.Active, (await db.Tenants.SingleAsync()).Status); // still working during grace
        }

        await _service.RunLifecycleAsync(DateTime.UtcNow.AddDays(_saas.GraceDays + 1), default);
        await using (var db = Db())
        {
            Assert.Equal(SaasSubscriptionStatus.Suspended, (await db.TenantSubscriptions.SingleAsync()).Status);
            Assert.Equal(TenantStatus.Suspended, (await db.Tenants.SingleAsync()).Status);
        }
        Assert.Contains("past_due_started", _reminders.Sent);
        Assert.Contains("suspended", _reminders.Sent);

        var renewal = await SingleInvoiceAsync(tenant.Id);
        await _service.ApplyPaymentAsync(renewal.Id, "razorpay", "pay_3", renewal.Total, "webhook", default);

        await using var check = Db();
        Assert.Equal(SaasSubscriptionStatus.Active, (await check.TenantSubscriptions.SingleAsync()).Status);
        Assert.Equal(TenantStatus.Active, (await check.Tenants.SingleAsync()).Status);
        Assert.Contains("reactivated", _reminders.Sent);
    }

    [Fact]
    public async Task APayment_NeverReopensATenantAnOperatorSuspendedByHand()
    {
        var (tenant, _, _) = await PaidTenantAsync(periodDaysUsed: 27, periodLengthDays: 30);
        await _service.RunLifecycleAsync(DateTime.UtcNow, default);
        var renewal = await SingleInvoiceAsync(tenant.Id);
        await using (var db = Db())
        {
            (await db.Tenants.SingleAsync()).Status = TenantStatus.Suspended; // by hand: billing did not do this
            await db.SaveChangesAsync();
        }

        await _service.ApplyPaymentAsync(renewal.Id, "razorpay", "pay_4", renewal.Total, "webhook", default);

        await using var check = Db();
        Assert.Equal(TenantStatus.Suspended, (await check.Tenants.SingleAsync()).Status);
        Assert.DoesNotContain("reactivated", _reminders.Sent);
    }

    [Fact]
    public async Task ASubscriptionCancelledAtPeriodEnd_EndsWhenThePeriodDoes_WithoutAnInvoice()
    {
        var (tenant, _, _) = await PaidTenantAsync(periodDaysUsed: 31, periodLengthDays: 30);
        await _service.CancelAsync(tenant.Id, immediate: false, "tenant", default);

        await _service.RunLifecycleAsync(DateTime.UtcNow, default);

        await using var db = Db();
        Assert.Equal(SaasSubscriptionStatus.Cancelled, (await db.TenantSubscriptions.SingleAsync()).Status);
        Assert.Equal(TenantStatus.Suspended, (await db.Tenants.SingleAsync()).Status);
        Assert.Empty(await db.PlatformInvoices.ToListAsync());
    }

    [Fact]
    public async Task OneTenantFailingInTheBillingCycle_DoesNotStopTheOthers()
    {
        var (_, _, _) = await PaidTenantAsync(code: "broken", periodDaysUsed: 27, periodLengthDays: 30);
        await using (var db = Db())
        {
            (await db.TenantSubscriptions.SingleAsync()).PendingPlanPriceId = Guid.NewGuid(); // points at a price that does not exist
            await db.SaveChangesAsync();
        }
        var (healthy, _, _) = await PaidTenantAsync(code: "healthy", periodDaysUsed: 27, periodLengthDays: 30, planCodeSuffix: "-b");

        var handled = await _service.RunLifecycleAsync(DateTime.UtcNow, default);

        Assert.Equal(1, handled);
        Assert.Single(await InvoicesAsync(healthy.Id));
    }

    // ------------------------------------------------------------------ adjusting and failing invoices

    [Fact]
    public async Task AdjustingAnOpenInvoice_AppliesTheDiscountBeforeGst_AndRefreshesThePaymentLink()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);
        var oldLink = invoice.PaymentUrl;

        var adjusted = await _service.AdjustInvoiceAsync(invoice.Id, new InvoiceTerms("Percent", 10m, true), "operator", default);

        Assert.Equal((100m, 900m, 162m, 1062m), (adjusted.DiscountAmount, adjusted.Subtotal - adjusted.DiscountAmount, adjusted.TaxAmount, adjusted.Total));
        Assert.NotEqual(oldLink, adjusted.PaymentUrl); // the old link carried the old amount

        var withoutGst = await _service.AdjustInvoiceAsync(invoice.Id, new InvoiceTerms(null, 0m, false), "operator", default);
        Assert.Equal((1000m, 0m), (withoutGst.Total, withoutGst.TaxRatePercent)); // terms replace, they do not stack
    }

    [Theory]
    [InlineData("Percent", 150)]
    [InlineData("Percent", -5)]
    [InlineData("Weekly", 10)]
    public async Task AdjustingAnInvoice_RejectsAnInvalidDiscount(string type, int value)
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);

        await Assert.ThrowsAsync<DomainValidationException>(() => _service.AdjustInvoiceAsync(invoice.Id, new InvoiceTerms(type, value, true), "operator", default));
    }

    [Fact]
    public async Task ADiscountToZero_SettlesTheInvoiceAndActivatesThePlan()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);

        await _service.AdjustInvoiceAsync(invoice.Id, new InvoiceTerms("Percent", 100m, true), "operator", default);

        Assert.Equal(PlatformInvoiceStatus.Paid, (await SingleInvoiceAsync(tenant.Id)).Status);
        await using var db = Db();
        Assert.Equal(pro.Id, (await db.TenantSubscriptions.SingleAsync()).PlanId);
    }

    [Fact]
    public async Task APaidInvoice_IsFinal()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);
        await _service.ApplyPaymentAsync(invoice.Id, "razorpay", "pay_5", invoice.Total, "webhook", default);

        await Assert.ThrowsAsync<ConflictException>(() => _service.AdjustInvoiceAsync(invoice.Id, new InvoiceTerms("Percent", 10m, true), "operator", default));
    }

    [Fact]
    public async Task AFailedPayment_IsRecorded_TheCustomerIsTold_AndTheInvoiceStaysPayable()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);

        await _service.RecordPaymentFailureAsync(invoice.Id, "razorpay", "pay_x", new string('x', 600), default);

        await using var db = Db();
        var failed = await db.PlatformPayments.SingleAsync();
        Assert.Equal(PlatformPaymentStatus.Failed, failed.Status);
        Assert.Equal(480, failed.FailureReason!.Length); // long gateway messages are cut to fit
        Assert.Contains("payment_failed", _reminders.Sent);
        Assert.Equal(PlatformInvoiceStatus.Open, (await SingleInvoiceAsync(tenant.Id)).Status);

        await _service.ApplyPaymentAsync(invoice.Id, "razorpay", "pay_y", invoice.Total, "webhook", default);
        await _service.RecordPaymentFailureAsync(invoice.Id, "razorpay", "pay_late", "late", default); // after it is paid: ignored
        Assert.Equal(1, await db.PlatformPayments.CountAsync(x => x.Status == PlatformPaymentStatus.Failed));
    }

    [Fact]
    public async Task PaymentLinks_AreOnlyHandedToTheTenantThatOwnsTheInvoice_AndReused()
    {
        var (tenant, _, pro) = await TrialingTenantAsync();
        var other = await SeedTenantAsync("other");
        await _service.ChangePlanAsync(tenant.Id, pro.Prices[0].Id, "tenant", false, default);
        var invoice = await SingleInvoiceAsync(tenant.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.EnsurePaymentLinkAsync(invoice.Id, other.Id, default));
        var links = _gateway.LinksCreated;
        var url = await _service.EnsurePaymentLinkAsync(invoice.Id, tenant.Id, default);

        Assert.Equal(invoice.PaymentUrl, url);
        Assert.Equal(links, _gateway.LinksCreated); // an existing link is returned, not recreated
    }

    // ------------------------------------------------------------------ helpers

    private MasterDbContext Db() => new(_options);

    private async Task<Tenant> SeedTenantAsync(string code = "acme")
    {
        await using var db = Db();
        var tenant = new Tenant { Code = code, Name = code.ToUpperInvariant(), DatabaseName = $"db_{code}", Status = TenantStatus.Active };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        return tenant;
    }

    private async Task<Plan> SeedPlanAsync(string code, int trialDays = 0, bool isPublic = true,
        (BillingInterval Interval, decimal Amount, string Currency)[]? prices = null)
    {
        await using var db = Db();
        var plan = new Plan { Code = code, Name = char.ToUpperInvariant(code[0]) + code[1..], TrialDays = trialDays, IsPublic = isPublic };
        foreach (var (interval, amount, currency) in prices ?? [])
            plan.Prices.Add(new PlanPrice { BillingInterval = interval, Amount = amount, Currency = currency });
        db.Plans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    private async Task SetLimitAsync(Plan plan, string key, long value)
    {
        await using var db = Db();
        db.PlanEntitlements.Add(new PlanEntitlement { PlanId = plan.Id, Key = key, ValueType = EntitlementValueType.Number, Value = value });
        await db.SaveChangesAsync();
    }

    /// <summary>A tenant on a trial of the "trial" plan, with a paid "pro" plan (1,000 a month) to buy.</summary>
    private async Task<(Tenant Tenant, Plan Trial, Plan Pro)> TrialingTenantAsync(int trialEndedHoursAgo = 0)
    {
        var trial = await SeedPlanAsync("trial", trialDays: 14);
        var pro = await SeedPlanAsync("pro", prices: [(BillingInterval.Month, 1000m, "INR")]);
        var tenant = await SeedTenantAsync();
        await _service.EnsureSubscriptionAsync(tenant.Id, "trial", "test");
        if (trialEndedHoursAgo > 0)
        {
            await using var db = Db();
            (await db.TenantSubscriptions.SingleAsync()).TrialEndsAtUtc = DateTime.UtcNow.AddHours(-trialEndedHoursAgo);
            await db.SaveChangesAsync();
        }
        _reminders.Sent.Clear();
        return (tenant, trial, pro);
    }

    /// <summary>
    /// A tenant already paying: "basic" (1,000 a month) or, with <paramref name="planIsPro"/>, "pro" (3,000 a month). The current
    /// period began <paramref name="periodDaysUsed"/> days ago and is <paramref name="periodLengthDays"/> long. Both plans exist.
    /// </summary>
    private async Task<(Tenant Tenant, Plan Basic, Plan Pro)> PaidTenantAsync(bool planIsPro = false, int periodDaysUsed = 5,
        int periodLengthDays = 30, string code = "acme", string planCodeSuffix = "")
    {
        var basic = await SeedPlanAsync("basic" + planCodeSuffix, prices: [(BillingInterval.Month, 1000m, "INR")]);
        var pro = await SeedPlanAsync("pro" + planCodeSuffix, prices: [(BillingInterval.Month, 3000m, "INR")]);
        var tenant = await SeedTenantAsync(code);
        var current = planIsPro ? pro : basic;
        await using var db = Db();
        var start = DateTime.UtcNow.AddDays(-periodDaysUsed);
        db.TenantSubscriptions.Add(new TenantSubscription
        {
            TenantId = tenant.Id, PlanId = current.Id, PlanPriceId = current.Prices[0].Id, Status = SaasSubscriptionStatus.Active,
            CurrentPeriodStartUtc = start, CurrentPeriodEndUtc = start.AddDays(periodLengthDays),
        });
        await db.SaveChangesAsync();
        _reminders.Sent.Clear();
        return (tenant, basic, pro);
    }

    private static PlatformInvoice OpenInvoice(Tenant tenant, PlanPrice price, DateTime periodStart, decimal total) => new()
    {
        InvoiceNumber = $"SAAS-SEED-{Guid.NewGuid():N}"[..20], TenantId = tenant.Id, TargetPlanPriceId = price.Id, PeriodStartUtc = periodStart,
        PeriodEndUtc = periodStart.AddMonths(1), Subtotal = total, Total = total, Status = PlatformInvoiceStatus.Open, DueAtUtc = periodStart,
    };

    private async Task<List<PlatformInvoice>> InvoicesAsync(Guid tenantId)
    {
        await using var db = Db();
        return await db.PlatformInvoices.AsNoTracking().Include(x => x.Lines).Where(x => x.TenantId == tenantId).ToListAsync();
    }

    private async Task<PlatformInvoice> SingleInvoiceAsync(Guid tenantId) =>
        Assert.Single(await InvoicesAsync(tenantId), x => x.Status != PlatformInvoiceStatus.Void);

    private async Task<List<string>> EventsAsync(Guid tenantId)
    {
        await using var db = Db();
        return await db.TenantSubscriptionEvents.AsNoTracking().Where(x => x.TenantId == tenantId).Select(x => x.EventType).ToListAsync();
    }

    // ------------------------------------------------------------------ test doubles

    private sealed class Factory(DbContextOptions<MasterDbContext> options) : IDbContextFactory<MasterDbContext>
    {
        public MasterDbContext CreateDbContext() => new(options);
        public Task<MasterDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class FakeEntitlements : IEntitlementService
    {
        public List<Guid> Invalidated { get; } = [];
        public Task<TenantEntitlements> GetAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public void Invalidate(Guid tenantId) => Invalidated.Add(tenantId);
        public void InvalidateAll() { }
    }

    private sealed class FakeGateway : IPlatformPaymentGateway
    {
        public int LinksCreated { get; private set; }
        public string Name => "fake";
        public Task<PaymentLink?> CreatePaymentLinkAsync(PlatformInvoice invoice, string tenantName, string? payerEmail, CancellationToken ct)
        {
            LinksCreated++;
            return Task.FromResult<PaymentLink?>(new PaymentLink($"ref-{LinksCreated}", $"https://pay.test/{LinksCreated}"));
        }
        public bool VerifyWebhookSignature(string body, string? signature) => true;
    }

    private sealed class RecordingReminders(IDbContextFactory<MasterDbContext> factory, IOptions<SaasOptions> options)
        : SaasReminderService(factory, null!, null!, options, null!, NullLogger<SaasReminderService>.Instance)
    {
        public List<string> Sent { get; } = [];
        public override Task<bool> NotifyAsync(Guid tenantId, string ruleKey, string cycleKey, Guid? invoiceId = null,
            IReadOnlyDictionary<string, string>? extra = null, CancellationToken ct = default)
        {
            Sent.Add(ruleKey);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeUsage(IDbContextFactory<MasterDbContext> factory) : SaasUsageService(factory, null!, NullLogger<SaasUsageService>.Instance)
    {
        public UsageFigures Figures { get; set; } = new(0, 0, 0, 0, 0, 0);
        public override Task<UsageFigures> GetLiveAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(Figures);
    }
}
