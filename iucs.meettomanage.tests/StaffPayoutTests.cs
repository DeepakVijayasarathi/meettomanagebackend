using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Payouts;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Payouts;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>
/// Staff salary maths end to end: fixed monthly pay, percentage-of-collection pay (collection
/// floored to the nearest ₹10,000 first), month boundaries, whose payment counts, freezing a past
/// month, and admin corrections.
/// </summary>
public sealed class StaffPayoutTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly StaffPayoutService _payouts;
    private int _invoiceSeq;

    public StaffPayoutTests()
    {
        _payouts = new StaffPayoutService(_db.UnitOfWork, new AuditLogService(_db.UnitOfWork, _db.CurrentUser));
    }

    public void Dispose() => _db.Dispose();

    private static DateTime Now => DateTime.UtcNow;
    private static DateTime MonthStart(int monthsAgo) => new DateTime(Now.Year, Now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-monthsAgo);

    private Task<User> StaffAsync(UserRole role = UserRole.AdmissionTeam) => _db.SeedUserAsync($"s-{Guid.NewGuid():N}@test.com", "x", role);

    private Task SetPercentAsync(Guid userId, decimal percent, DateOnly? from = null) =>
        _payouts.SetCompensationAsync(userId, new SaveStaffCompensationRequest { Basis = CompensationBasis.PercentOfMonthlyCollection, CollectionPercentage = percent, EffectiveFrom = from });

    private Task SetFixedAsync(Guid userId, decimal amount, DateOnly? from = null) =>
        _payouts.SetCompensationAsync(userId, new SaveStaffCompensationRequest { Basis = CompensationBasis.FixedMonthly, FixedMonthlyAmount = amount, EffectiveFrom = from });

    private async Task<(ParentProfile Parent, PaymentAccount Account)> FamilyAsync()
    {
        var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
        var parent = new ParentProfile { UserId = parentUser.Id };
        _db.Context.Add(parent);
        var account = await _db.Context.PaymentAccounts.FirstOrDefaultAsync()
            ?? _db.Context.Add(new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" }).Entity;
        await _db.Context.SaveChangesAsync();
        return (parent, account);
    }

    /// <summary>An invoice created by <paramref name="creator"/>, with one payment per entry (amount, paidAt, status).</summary>
    private async Task<Invoice> InvoiceWithPaymentsAsync(User creator, params (decimal Amount, DateTime PaidAt, TransactionStatus Status)[] payments)
    {
        var (parent, account) = await FamilyAsync();
        _db.CurrentUser.UserId = creator.Id; // the audit interceptor stamps CreatedBy from this
        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-T-{++_invoiceSeq}",
            ParentProfileId = parent.Id,
            PaymentAccountId = account.Id,
            DepartmentId = WellKnownDepartments.Phonics,
            Amount = payments.Sum(p => p.Amount),
            DueDate = DateOnly.FromDateTime(Now),
            IssuedAtUtc = Now,
        };
        _db.Context.Add(invoice);
        foreach (var p in payments)
        {
            _db.Context.Add(new PaymentTransaction
            {
                Invoice = invoice,
                PaymentAccountId = account.Id,
                Amount = p.Amount,
                Status = p.Status,
                PaidAtUtc = p.PaidAt,
            });
        }
        await _db.Context.SaveChangesAsync();
        _db.CurrentUser.UserId = null;
        return invoice;
    }

    private static (decimal, DateTime, TransactionStatus) Paid(decimal amount, DateTime when) => (amount, when, TransactionStatus.Success);

    // ---------------------------------------------------------------- compensation settings

    [Theory]
    [InlineData(UserRole.Parent)]
    [InlineData(UserRole.Marketing)]
    [InlineData(UserRole.Teacher)]
    public async Task OnlyOfficeStaffCanHaveCompensation(UserRole role)
    {
        var user = await StaffAsync(role);
        await Assert.ThrowsAsync<DomainValidationException>(() => SetFixedAsync(user.Id, 1000));
    }

    [Fact]
    public async Task UnknownUserIsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => SetFixedAsync(Guid.NewGuid(), 1000));
    }

    [Fact]
    public async Task SavingTwiceOnTheSameDayUpdatesInPlace_AndClearsTheOtherBasisField()
    {
        var staff = await StaffAsync();
        await SetPercentAsync(staff.Id, 5);
        await SetFixedAsync(staff.Id, 20000);

        var rows = await _db.Context.Set<StaffCompensationSetting>().Where(s => s.UserId == staff.Id).ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal(CompensationBasis.FixedMonthly, row.Basis);
        Assert.Equal(20000m, row.FixedMonthlyAmount);
        Assert.Null(row.CollectionPercentage);
    }

    [Fact]
    public async Task ADifferentEffectiveDateAppendsARow()
    {
        var staff = await StaffAsync();
        await SetFixedAsync(staff.Id, 10000, new DateOnly(2026, 1, 1));
        await SetFixedAsync(staff.Id, 12000, new DateOnly(2026, 6, 1));
        Assert.Equal(2, await _db.Context.Set<StaffCompensationSetting>().CountAsync(s => s.UserId == staff.Id));
    }

    [Fact]
    public async Task EligibleStaffListShowsTheCurrentSetting_AndSkipsInactiveAndTeachers()
    {
        var active = await StaffAsync(UserRole.SubAdmin);
        await SetFixedAsync(active.Id, 15000);
        var teacher = await StaffAsync(UserRole.Teacher);
        var inactive = await _db.SeedUserAsync($"i-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin, UserStatus.Inactive);

        var list = await _payouts.ListEligibleStaffAsync();

        var entry = Assert.Single(list, s => s.UserId == active.Id);
        Assert.Equal(15000m, entry.Compensation!.FixedMonthlyAmount);
        Assert.DoesNotContain(list, s => s.UserId == teacher.Id);
        Assert.DoesNotContain(list, s => s.UserId == inactive.Id);
    }

    [Fact]
    public async Task AFutureDatedSettingIsNotCurrentYet()
    {
        var staff = await StaffAsync();
        await SetFixedAsync(staff.Id, 99999, DateOnly.FromDateTime(Now).AddDays(30));
        var entry = Assert.Single(await _payouts.ListEligibleStaffAsync(), s => s.UserId == staff.Id);
        Assert.Null(entry.Compensation);
    }

    // ---------------------------------------------------------------- fixed monthly

    [Fact]
    public async Task FixedMonthly_IsTheConfiguredAmount_AndTheLiveMonthIsNeverSaved()
    {
        var staff = await StaffAsync(UserRole.SubAdmin);
        await SetFixedAsync(staff.Id, 25000, new DateOnly(Now.Year, Now.Month, 1));

        var earnings = await _payouts.GetEarningsAsync(staff.Id);

        Assert.Equal(25000m, earnings.CurrentMonth.Amount);
        Assert.False(earnings.CurrentMonth.IsFinalized);
        Assert.Null(earnings.CurrentMonth.Id);
        Assert.Empty(earnings.History);
        Assert.Equal(0, await _db.Context.Set<StaffPayout>().CountAsync());
    }

    [Fact]
    public async Task NoSettingMeansZeroPay()
    {
        var staff = await StaffAsync();
        var earnings = await _payouts.GetEarningsAsync(staff.Id);
        Assert.Equal(0m, earnings.CurrentMonth.Amount);
        Assert.Empty(earnings.History);
    }

    // ---------------------------------------------------------------- percentage of collection

    [Theory]
    [InlineData(464_000, 460_000, 10, 46_000)]   // floored down, not rounded
    [InlineData(469_999.99, 460_000, 10, 46_000)]
    [InlineData(470_000, 470_000, 10, 47_000)]   // the next ₹10,000 step is reached
    [InlineData(9_999, 0, 10, 0)]                // below the first step earns nothing
    [InlineData(10_000, 10_000, 7.5, 750)]       // fractional percentage
    [InlineData(123_456, 120_000, 3.33, 3_996)]  // result rounded to 2 decimals (3,996.00)
    [InlineData(100_000, 100_000, 0, 0)]
    [InlineData(100_000, 100_000, 100, 100_000)]
    public async Task PercentOfCollection_FloorsToTenThousandBeforeApplyingThePercentage(double collected, double rounded, double percent, double expected)
    {
        var staff = await StaffAsync();
        await SetPercentAsync(staff.Id, (decimal)percent, new DateOnly(Now.Year, Now.Month, 1));
        await InvoiceWithPaymentsAsync(staff, Paid((decimal)collected, MonthStart(0).AddHours(1)));

        var current = (await _payouts.GetEarningsAsync(staff.Id)).CurrentMonth;

        Assert.Equal((decimal)collected, current.CollectionAmountRaw);
        Assert.Equal((decimal)rounded, current.CollectionAmountRounded);
        Assert.Equal((decimal)expected, current.Amount);
        Assert.Equal((decimal)percent, current.AppliedPercentage);
    }

    [Fact]
    public async Task OnlySuccessfulPaymentsInsideTheMonthCount()
    {
        var staff = await StaffAsync();
        await SetPercentAsync(staff.Id, 10, new DateOnly(Now.Year, Now.Month, 1));
        await InvoiceWithPaymentsAsync(staff,
            Paid(50_000, MonthStart(0).AddMinutes(1)),                                     // first minute of the month: counts
            (30_000, MonthStart(0).AddDays(2), TransactionStatus.Failed),                  // failed: ignored
            (20_000, MonthStart(0).AddDays(3), TransactionStatus.Pending));                // pending: ignored
        await InvoiceWithPaymentsAsync(staff, Paid(40_000, MonthStart(0).AddMinutes(-1))); // last minute of last month: ignored
        await InvoiceWithPaymentsAsync(staff, Paid(40_000, MonthStart(-1).AddMinutes(1))); // first minute of next month: ignored

        var current = (await _payouts.GetEarningsAsync(staff.Id)).CurrentMonth;

        Assert.Equal(50_000m, current.CollectionAmountRaw);
        Assert.Equal(5_000m, current.Amount);
    }

    [Fact]
    public async Task OnlyTheFirstPaymentOnAnInvoiceIsTheStaffMembersCollection()
    {
        var staff = await StaffAsync();
        await SetPercentAsync(staff.Id, 10, new DateOnly(Now.Year, Now.Month, 1));
        await InvoiceWithPaymentsAsync(staff,
            Paid(60_000, MonthStart(0).AddDays(1)),
            Paid(40_000, MonthStart(0).AddDays(2))); // later installment: "Others", not theirs

        var current = (await _payouts.GetEarningsAsync(staff.Id)).CurrentMonth;

        Assert.Equal(60_000m, current.CollectionAmountRaw);
        Assert.Equal(6_000m, current.Amount);
    }

    [Fact]
    public async Task EachStaffMemberOnlyGetsTheirOwnInvoices()
    {
        var a = await StaffAsync();
        var b = await StaffAsync();
        await SetPercentAsync(a.Id, 10, new DateOnly(Now.Year, Now.Month, 1));
        await SetPercentAsync(b.Id, 10, new DateOnly(Now.Year, Now.Month, 1));
        await InvoiceWithPaymentsAsync(a, Paid(70_000, MonthStart(0).AddDays(1)));
        await InvoiceWithPaymentsAsync(b, Paid(30_000, MonthStart(0).AddDays(1)));

        Assert.Equal(7_000m, (await _payouts.GetEarningsAsync(a.Id)).CurrentMonth.Amount);
        Assert.Equal(3_000m, (await _payouts.GetEarningsAsync(b.Id)).CurrentMonth.Amount);
    }

    [Fact]
    public async Task SeveralInvoicesInTheMonthAreSummedBeforeFlooring()
    {
        var staff = await StaffAsync();
        await SetPercentAsync(staff.Id, 10, new DateOnly(Now.Year, Now.Month, 1));
        await InvoiceWithPaymentsAsync(staff, Paid(6_000, MonthStart(0).AddDays(1)));
        await InvoiceWithPaymentsAsync(staff, Paid(6_000, MonthStart(0).AddDays(2)));

        var current = (await _payouts.GetEarningsAsync(staff.Id)).CurrentMonth;

        Assert.Equal(12_000m, current.CollectionAmountRaw);
        Assert.Equal(10_000m, current.CollectionAmountRounded); // 12,000 floors to 10,000, not 6,000 + 6,000 each floored
        Assert.Equal(1_000m, current.Amount);
    }

    // ---------------------------------------------------------------- freezing past months

    [Fact]
    public async Task APastMonthIsComputedOnceAndFrozen_SoLaterEditsNeverChangeIt()
    {
        var staff = await StaffAsync();
        var lastMonth = MonthStart(1);
        await SetPercentAsync(staff.Id, 10, DateOnly.FromDateTime(lastMonth));
        await InvoiceWithPaymentsAsync(staff, Paid(100_000, lastMonth.AddDays(5)));

        var first = (await _payouts.GetEarningsAsync(staff.Id)).History.Single();
        Assert.Equal(10_000m, first.Amount);
        Assert.True(first.IsFinalized);
        Assert.Equal(StaffPayoutStatus.Finalized, first.Status);

        // Edit the percentage and add another payment after the month has been frozen.
        await SetPercentAsync(staff.Id, 50, DateOnly.FromDateTime(lastMonth));
        await InvoiceWithPaymentsAsync(staff, Paid(100_000, lastMonth.AddDays(6)));

        var second = (await _payouts.GetEarningsAsync(staff.Id)).History.Single();
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(10_000m, second.Amount);
        Assert.Equal(1, await _db.Context.Set<StaffPayout>().CountAsync());
    }

    [Fact]
    public async Task HistoryHasOneRowPerMonthSinceFirstConfigured_NewestFirst()
    {
        var staff = await StaffAsync();
        await SetFixedAsync(staff.Id, 10_000, DateOnly.FromDateTime(MonthStart(3)));

        var history = (await _payouts.GetEarningsAsync(staff.Id)).History;

        Assert.Equal(3, history.Count);
        var months = history.Select(h => new DateTime(h.PeriodYear, h.PeriodMonth, 1)).ToList();
        Assert.Equal(months.OrderByDescending(m => m).ToList(), months);
        Assert.All(history, h => Assert.Equal(10_000m, h.Amount));
    }

    [Fact]
    public async Task APastMonthUsesTheSettingThatWasInForceThen_NotTheCurrentOne()
    {
        var staff = await StaffAsync();
        await SetFixedAsync(staff.Id, 10_000, DateOnly.FromDateTime(MonthStart(2)));
        await SetFixedAsync(staff.Id, 18_000, DateOnly.FromDateTime(MonthStart(0)));

        var earnings = await _payouts.GetEarningsAsync(staff.Id);

        Assert.Equal(18_000m, earnings.CurrentMonth.Amount);
        Assert.All(earnings.History, h => Assert.Equal(10_000m, h.Amount));
    }

    // ---------------------------------------------------------------- mark paid and adjust

    private async Task<StaffPayoutDto> FrozenPayoutAsync(User staff, decimal fixedAmount = 10_000)
    {
        await SetFixedAsync(staff.Id, fixedAmount, DateOnly.FromDateTime(MonthStart(1)));
        return (await _payouts.GetEarningsAsync(staff.Id)).History.Single();
    }

    [Fact]
    public async Task MarkPaid_WorksOnceThenRefusesToRepeat()
    {
        var staff = await StaffAsync();
        var payout = await FrozenPayoutAsync(staff);

        var paid = await _payouts.MarkPaidAsync(payout.Id!.Value);
        Assert.Equal(StaffPayoutStatus.Paid, paid.Status);
        Assert.NotNull(paid.PaidAtUtc);

        await Assert.ThrowsAsync<DomainValidationException>(() => _payouts.MarkPaidAsync(payout.Id.Value));
        await Assert.ThrowsAsync<NotFoundException>(() => _payouts.MarkPaidAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Adjust_ChangesTheAmount_AndKeepsAnAuditTrailOfBeforeAndAfter()
    {
        var staff = await StaffAsync();
        var payout = await FrozenPayoutAsync(staff, 10_000);

        var adjusted = await _payouts.AdjustAsync(payout.Id!.Value, new AdjustStaffPayoutRequest { NewAmount = 8_500, Reason = "  Unpaid leave  " });
        Assert.Equal(8_500m, adjusted.Amount);

        var change = Assert.Single(await _db.Context.Set<PayoutChange>().Where(c => c.StaffPayoutId == payout.Id).ToListAsync());
        Assert.Equal(10_000m, change.AmountBefore);
        Assert.Equal(8_500m, change.AmountAfter);
        Assert.Equal("Unpaid leave", change.Reason);
        Assert.Single(await _payouts.GetHistoryAsync(payout.Id.Value));

        // The corrected figure sticks when the month is read again.
        Assert.Equal(8_500m, (await _payouts.GetEarningsAsync(staff.Id)).History.Single().Amount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Adjust_NeedsAReason(string reason)
    {
        var staff = await StaffAsync();
        var payout = await FrozenPayoutAsync(staff);
        await Assert.ThrowsAsync<DomainValidationException>(() => _payouts.AdjustAsync(payout.Id!.Value, new AdjustStaffPayoutRequest { NewAmount = 1, Reason = reason }));
        Assert.Empty(await _payouts.GetHistoryAsync(payout.Id!.Value));
    }

    [Fact]
    public async Task Adjust_RejectsTheSameAmount_AndAnUnknownPayout()
    {
        var staff = await StaffAsync();
        var payout = await FrozenPayoutAsync(staff, 10_000);
        await Assert.ThrowsAsync<DomainValidationException>(() => _payouts.AdjustAsync(payout.Id!.Value, new AdjustStaffPayoutRequest { NewAmount = 10_000, Reason = "typo" }));
        await Assert.ThrowsAsync<NotFoundException>(() => _payouts.AdjustAsync(Guid.NewGuid(), new AdjustStaffPayoutRequest { NewAmount = 1, Reason = "x" }));
    }
}
