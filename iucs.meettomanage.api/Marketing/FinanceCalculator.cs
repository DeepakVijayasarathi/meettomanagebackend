using iucs.meettomanage.domain.Entities.Saas;

namespace iucs.meettomanage.api.Marketing;

/// <summary>How one amount of project income divides up. Profit is what is left after GST and expenses.</summary>
public sealed record FinanceSplit(decimal Income, decimal Tax, decimal Expenses, decimal Profit,
    decimal VendorShare, decimal OwnerShare, decimal Unassigned, decimal ProfitAfterVendor);

public sealed record FinanceFigures(
    decimal Received, decimal Outstanding, decimal ExpensesPaid, decimal ExpensesPending,
    decimal VendorPaid, decimal OwnerPaid, decimal VendorDue, decimal OwnerDue,
    FinanceSplit SoFar, FinanceSplit FullProject);

/// <summary>The finance module's only arithmetic, kept apart from the database so it can be tested on its own.</summary>
public static class FinanceCalculator
{
    /// <param name="incomeInclTax">Money received, GST included.</param>
    public static FinanceSplit Split(decimal incomeInclTax, decimal expenses, decimal taxPercent, decimal vendorPercent, decimal ownerPercent)
    {
        var tax = Round(incomeInclTax - incomeInclTax / (1 + taxPercent / 100m));
        var profit = incomeInclTax - tax - expenses;
        // A loss is not shared out: nobody is owed commission until the project makes money.
        var shared = Math.Max(profit, 0m);
        var vendor = Round(shared * vendorPercent / 100m);
        // When the two shares cover everything, the owner takes the rounding paisa so nothing is left over.
        var owner = vendorPercent + ownerPercent == 100m ? shared - vendor : Round(shared * ownerPercent / 100m);
        return new(incomeInclTax, tax, expenses, profit, vendor, owner, shared - vendor - owner, profit - vendor);
    }

    public static FinanceFigures Figures(FinanceProject project, IReadOnlyCollection<FinanceEntry> entries)
    {
        decimal Sum(FinanceEntryKind kind, FinanceEntryStatus status) => entries.Where(x => x.Kind == kind && x.Status == status).Sum(x => x.Amount);
        var received = Sum(FinanceEntryKind.Income, FinanceEntryStatus.Paid);
        var incomePending = Sum(FinanceEntryKind.Income, FinanceEntryStatus.Pending);
        var paid = Sum(FinanceEntryKind.Expense, FinanceEntryStatus.Paid);
        var pending = Sum(FinanceEntryKind.Expense, FinanceEntryStatus.Pending);
        var vendorPaid = Sum(FinanceEntryKind.VendorPayment, FinanceEntryStatus.Paid);
        var ownerPaid = Sum(FinanceEntryKind.OwnerPayment, FinanceEntryStatus.Paid);

        // The full project is the agreed price, or everything recorded when that is more (extra work, or no fixed price).
        var full = Math.Max(project.AgreedAmount, received + incomePending);
        FinanceSplit Of(decimal income, decimal expenses) => Split(income, expenses, project.TaxPercent, project.VendorPercent, project.OwnerPercent);
        var soFar = Of(received, paid);
        // Due is negative when someone was paid more than their share so far; the console shows it as an advance.
        return new(received, full - received, paid, pending, vendorPaid, ownerPaid,
            soFar.VendorShare - vendorPaid, soFar.OwnerShare - ownerPaid, soFar, Of(full, paid + pending));
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
