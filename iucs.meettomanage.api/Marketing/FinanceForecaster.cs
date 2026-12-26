using iucs.meettomanage.domain.Entities.Saas;

namespace iucs.meettomanage.api.Marketing;

/// <summary>
/// One month ahead. Income is money already agreed (dated payments) plus current subscriptions. LikelyFromLeads is the
/// weighted value of open leads; it is only a chance, so it stays outside income and profit.
/// </summary>
public sealed record FinanceForecastMonth(string Month, decimal ProjectIncome, decimal Subscriptions, decimal OtherIncome, decimal Income,
    decimal Tax, decimal Expenses, decimal VendorCommission, decimal Profit, decimal RunningProfit, decimal LikelyFromLeads);

/// <summary>A pending payment or cost. Month is null when it has no date yet, or falls after the forecast ends.</summary>
public sealed record FinanceForecastItem(Guid EntryId, Guid? ProjectId, string? Project, FinanceEntryKind Kind, string Title, decimal Amount,
    DateOnly? Date, string? Month, bool Overdue);

/// <summary>Part of an agreed price that has no payment entry at all, so it cannot be placed in any month.</summary>
public sealed record FinanceForecastGap(Guid ProjectId, string Project, decimal Amount);

public sealed record FinanceForecast(IReadOnlyList<FinanceForecastMonth> Months, IReadOnlyList<FinanceForecastItem> Items, IReadOnlyList<FinanceForecastGap> Gaps);

public static class FinanceForecaster
{
    /// <param name="monthlySubscriptions">Recurring income a month, GST excluded.</param>
    /// <param name="newRecurringByMonth">Weighted new monthly income from leads expected to close, keyed yyyy-MM.</param>
    public static FinanceForecast Build(DateOnly today, int months, IReadOnlyCollection<FinanceProject> projects, IReadOnlyCollection<FinanceEntry> entries,
        decimal monthlySubscriptions, IReadOnlyDictionary<string, decimal> newRecurringByMonth)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        var active = projects.Where(x => !x.IsArchived).ToDictionary(x => x.Id);
        var pending = entries.Where(x => x.Status == FinanceEntryStatus.Pending && x.Kind is (FinanceEntryKind.Income or FinanceEntryKind.Expense)
            && (x.ProjectId is null || active.ContainsKey(x.ProjectId.Value))).ToList();

        // An overdue amount is still expected, so it counts in the current month.
        int? IndexOf(FinanceEntry x)
        {
            if (x.Date is not { } d) return null;
            var i = Math.Max(0, (d.Year - first.Year) * 12 + d.Month - first.Month);
            return i < months ? i : null;
        }
        var placed = pending.ToLookup(IndexOf);
        static decimal Sum(IEnumerable<FinanceEntry> rows, FinanceEntryKind kind) => rows.Where(x => x.Kind == kind).Sum(x => x.Amount);

        // Commission depends on a project's whole profit, not one month's: each month adds the change in the running split.
        var running = active.Values.ToDictionary(p => p.Id, p =>
        {
            var paid = entries.Where(x => x.ProjectId == p.Id && x.Status == FinanceEntryStatus.Paid).ToList();
            return (Income: Sum(paid, FinanceEntryKind.Income), Expenses: Sum(paid, FinanceEntryKind.Expense));
        });
        FinanceSplit SplitOf(Guid id) => FinanceCalculator.Split(running[id].Income, running[id].Expenses, active[id].TaxPercent, active[id].VendorPercent, active[id].OwnerPercent);

        var result = new List<FinanceForecastMonth>();
        decimal total = 0, likely = 0;
        for (var i = 0; i < months; i++)
        {
            var key = first.AddMonths(i).ToString("yyyy-MM");
            var rows = placed[i].ToList();
            decimal tax = 0, commission = 0;
            foreach (var group in rows.Where(x => x.ProjectId is not null).GroupBy(x => x.ProjectId!.Value))
            {
                var before = SplitOf(group.Key);
                running[group.Key] = (running[group.Key].Income + Sum(group, FinanceEntryKind.Income), running[group.Key].Expenses + Sum(group, FinanceEntryKind.Expense));
                var after = SplitOf(group.Key);
                tax += after.Tax - before.Tax;
                commission += after.VendorShare - before.VendorShare;
            }
            var project = Sum(rows.Where(x => x.ProjectId is not null), FinanceEntryKind.Income);
            var other = Sum(rows.Where(x => x.ProjectId is null), FinanceEntryKind.Income);
            var expenses = Sum(rows, FinanceEntryKind.Expense);
            var income = project + monthlySubscriptions + other;
            var profit = income - tax - expenses - commission;
            total += profit;
            likely += newRecurringByMonth.GetValueOrDefault(key);   // a won customer keeps paying in later months
            result.Add(new(key, project, monthlySubscriptions, other, income, tax, expenses, commission, profit, total, likely));
        }

        var items = pending.OrderBy(x => x.Date is null).ThenBy(x => x.Date).ThenBy(x => x.CreatedAtUtc).Select(x => new FinanceForecastItem(x.Id, x.ProjectId,
            x.ProjectId is { } id ? active[id].Name : null, x.Kind, x.Title, x.Amount, x.Date, IndexOf(x) is { } m ? result[m].Month : null, x.Date < today)).ToList();
        var gaps = active.Values.Select(p => new FinanceForecastGap(p.Id, p.Name,
                p.AgreedAmount - entries.Where(x => x.ProjectId == p.Id && x.Kind == FinanceEntryKind.Income).Sum(x => x.Amount)))
            .Where(x => x.Amount > 0).ToList();
        return new(result, items, gaps);
    }
}
