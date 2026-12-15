using iucs.meettomanage.domain.Entities.Saas;

namespace iucs.meettomanage.api.Saas;

public enum LifecycleAction { None, ExpireTrial, GenerateRenewalInvoice, MarkPastDue, CancelAtPeriodEnd, SuspendAfterGrace }

public sealed record ReminderDue(string RuleKey, string CycleKey);

/// <summary>
/// The commercial rules of the subscription lifecycle as pure functions (no database, no clock),
/// so every transition and amount can be unit tested.
/// </summary>
public static class SaasRules
{
    public static DateTime AddInterval(DateTime from, BillingInterval interval) =>
        interval == BillingInterval.Year ? from.AddYears(1) : from.AddMonths(1);

    /// <summary>Price normalised to one month, to compare monthly and yearly prices and to compute MRR.</summary>
    public static decimal MonthlyEquivalent(decimal amount, BillingInterval interval) =>
        interval == BillingInterval.Year ? Math.Round(amount / 12m, 2) : amount;

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The discount in currency for <paramref name="type"/> ("Percent" or "Amount"; anything else means none), never more
    /// than <paramref name="basis"/>. Throws <see cref="ArgumentOutOfRangeException"/> for a negative value or a percentage above 100.
    /// </summary>
    public static decimal DiscountFor(decimal basis, string? type, decimal value)
    {
        if (string.IsNullOrWhiteSpace(type) || value == 0m || basis <= 0m) return 0m;
        if (value < 0m) throw new ArgumentOutOfRangeException(nameof(value), "A discount cannot be negative.");
        if (type.Equals("Percent", StringComparison.OrdinalIgnoreCase))
        {
            if (value > 100m) throw new ArgumentOutOfRangeException(nameof(value), "A percentage discount cannot exceed 100.");
            return Round(basis * value / 100m);
        }
        if (type.Equals("Amount", StringComparison.OrdinalIgnoreCase)) return Math.Min(Round(value), Round(basis));
        throw new ArgumentOutOfRangeException(nameof(type), "Discount type must be Percent or Amount.");
    }

    public static decimal TaxFor(decimal subtotal, decimal ratePercent) => Round(subtotal * ratePercent / 100m);

    /// <summary>
    /// The GST rate for an invoice. GST is an Indian tax, so an invoice in any other currency (an export of services) carries none,
    /// and the operator can also switch it off on an INR invoice. Have your accountant confirm the zero-rating position (LUT).
    /// </summary>
    public static decimal TaxRateFor(bool applyGst, string? currency, decimal configuredRatePercent) =>
        applyGst && string.Equals(currency, "INR", StringComparison.OrdinalIgnoreCase) ? configuredRatePercent : 0m;

    /// <summary>Value of the unused part of the current period, credited when moving to a higher plan.</summary>
    public static decimal UnusedCredit(decimal paidAmount, DateTime periodStart, DateTime periodEnd, DateTime now)
    {
        var total = (periodEnd - periodStart).TotalSeconds;
        if (total <= 0 || now >= periodEnd) return 0m;
        var remaining = (periodEnd - (now < periodStart ? periodStart : now)).TotalSeconds;
        return Round(paidAmount * (decimal)(remaining / total));
    }

    /// <summary>What an upgrade costs: the new price less the unused credit, never negative.</summary>
    public static decimal UpgradeCharge(decimal newAmount, decimal credit) => Math.Max(0m, Round(newAmount - credit));

    /// <summary>Applies a limit: -1 is unlimited, otherwise current + adding must not exceed it.</summary>
    public static bool WithinLimit(long limit, long current, long adding = 0) =>
        limit == EntitlementKeys.Unlimited || current + adding <= limit;

    /// <summary>Plan values with the tenant's non-expired overrides on top.</summary>
    public static Dictionary<string, long> ResolveEntitlements(
        IEnumerable<PlanEntitlement> plan, IEnumerable<TenantEntitlementOverride> overrides, DateTime now)
    {
        var values = plan.ToDictionary(x => x.Key, x => x.Value);
        foreach (var item in overrides.Where(x => x.ExpiresAtUtc is null || x.ExpiresAtUtc > now))
            values[item.Key] = item.Value;
        return values;
    }

    /// <summary>The single next step the billing cycle should take for a subscription, if any.</summary>
    public static LifecycleAction EvaluateLifecycle(TenantSubscription sub, DateTime now, int invoiceLeadDays, bool hasOpenRenewalInvoice)
    {
        switch (sub.Status)
        {
            case SaasSubscriptionStatus.Trialing when sub.TrialEndsAtUtc is { } trialEnd && trialEnd <= now:
                return LifecycleAction.ExpireTrial;

            case SaasSubscriptionStatus.Active when sub.CurrentPeriodEndUtc is { } end:
                if (sub.CancelAtPeriodEnd) return now >= end ? LifecycleAction.CancelAtPeriodEnd : LifecycleAction.None;
                if (now >= end) return hasOpenRenewalInvoice ? LifecycleAction.MarkPastDue : LifecycleAction.GenerateRenewalInvoice;
                if (!hasOpenRenewalInvoice && now >= end.AddDays(-invoiceLeadDays)) return LifecycleAction.GenerateRenewalInvoice;
                return LifecycleAction.None;

            case SaasSubscriptionStatus.PastDue when sub.GraceEndsAtUtc is { } graceEnd && now >= graceEnd:
                return LifecycleAction.SuspendAfterGrace;
        }
        return LifecycleAction.None;
    }

    private static readonly int[] TrialThresholdDays = [7, 3, 1];
    private static readonly int[] PastDueDays = [1, 3, 5];
    private static readonly int[] GraceThresholdHours = [48, 24];

    /// <summary>
    /// Reminders that depend only on the passage of time. Only the most urgent threshold crossed is
    /// returned, so a worker that was offline does not flood the tenant with every missed step; the
    /// reminder log's unique key keeps each one at-most-once.
    /// </summary>
    public static IReadOnlyList<ReminderDue> TimeBasedReminders(TenantSubscription sub, DateTime now)
    {
        var due = new List<ReminderDue>();
        switch (sub.Status)
        {
            case SaasSubscriptionStatus.Trialing when sub.TrialEndsAtUtc is { } trialEnd && trialEnd > now:
                var days = TrialThresholdDays.Where(d => now >= trialEnd.AddDays(-d)).DefaultIfEmpty(0).Min();
                if (days > 0) due.Add(new($"trial_ending_{days}", trialEnd.ToString("yyyyMMdd")));
                break;

            case SaasSubscriptionStatus.PastDue when sub.CurrentPeriodEndUtc is { } end:
                var cycle = end.ToString("yyyyMMdd");
                var sinceDays = PastDueDays.Where(d => now >= end.AddDays(d)).DefaultIfEmpty(0).Max();
                if (sinceDays > 0) due.Add(new($"past_due_day_{sinceDays}", cycle));
                if (sub.GraceEndsAtUtc is { } graceEnd && graceEnd > now)
                {
                    var hours = GraceThresholdHours.Where(h => now >= graceEnd.AddHours(-h)).DefaultIfEmpty(0).Min();
                    if (hours > 0) due.Add(new($"grace_ending_{hours}h", graceEnd.ToString("yyyyMMdd")));
                }
                break;
        }
        return due;
    }

    /// <summary>Days into a trial before an academy that hasn't added students and held a class gets the setup-help e-mail.</summary>
    public const int TrialSetupHelpAfterDays = 2;
    /// <summary>Days on a subscription, actively used on a paid plan, before the review / referral request.</summary>
    public const int ReviewRequestAfterDays = 60;

    /// <summary>
    /// Usage-based nudges, each sent once per subscription (cycle "once"). A trial counts as active when the latest
    /// usage snapshot shows students and at least one live class this month; no snapshot means not active yet.
    /// </summary>
    public static IReadOnlyList<ReminderDue> LifecycleNudges(TenantSubscription sub, TenantUsageSnapshot? usage, DateTime now)
    {
        var active = usage is { ActiveStudents: > 0, SessionsMonth: > 0 };
        var due = new List<ReminderDue>();
        if (sub.Status == SaasSubscriptionStatus.Trialing && !active
            && now >= sub.CreatedAtUtc.AddDays(TrialSetupHelpAfterDays)
            && sub.TrialEndsAtUtc is { } trialEnd && trialEnd > now.AddDays(1))
            due.Add(new("trial_setup_help", "once"));
        if (sub.Status == SaasSubscriptionStatus.Active && (sub.PlanPrice?.Amount ?? 0) > 0 && active
            && now >= sub.CreatedAtUtc.AddDays(ReviewRequestAfterDays))
            due.Add(new("review_request", "once"));
        return due;
    }

    /// <summary>
    /// The plan (and its ₹0 price) an unpaid trial moves to when it ends: the configured code, only if that
    /// plan is active and costs nothing. Null means the trial pauses the workspace as before.
    /// </summary>
    public static (Plan Plan, PlanPrice? Price)? TrialFallback(IEnumerable<Plan> plans, string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var plan = plans.FirstOrDefault(x => x.Code == code.Trim().ToLowerInvariant() && x.IsActive && x.TrialDays == 0);
        if (plan is null) return null;
        var active = plan.Prices.Where(x => x.IsActive).ToList();
        if (active.Any(x => x.Amount > 0)) return null; // never move anyone onto a paid plan without paying
        return (plan, active.OrderBy(x => x.BillingInterval).FirstOrDefault());
    }

    /// <summary>Usage that must fit the target plan before a downgrade: current holdings, not monthly counters.</summary>
    public static readonly IReadOnlyList<string> DowngradeMustFitKeys =
        [EntitlementKeys.MaxStudents, EntitlementKeys.MaxStaff, EntitlementKeys.MaxStorageMb];

    /// <summary>A customer moving from a paid period to a free plan keeps what they paid for; an operator's move applies at once.</summary>
    public static bool FreeMoveWaitsForPeriodEnd(bool isOperator) => !isOperator;

    /// <summary>The scheduled move to the free price <paramref name="freePriceId"/> is due: the paid period has ended.</summary>
    public static bool ScheduledFreeMoveIsDue(TenantSubscription sub, Guid freePriceId, DateTime now) =>
        sub.PendingPlanPriceId == freePriceId && sub.CurrentPeriodEndUtc is { } end && now >= end;

    /// <summary>Banner shown inside the tenant's admin portal; null when nothing needs attention.</summary>
    public static (string Level, string Message)? Banner(TenantSubscription sub, DateTime now, bool trialFallsBackToFree = false)
    {
        switch (sub.Status)
        {
            case SaasSubscriptionStatus.Trialing when sub.TrialEndsAtUtc is { } end:
                var left = Math.Max(0, (int)Math.Ceiling((end - now).TotalDays));
                var after = trialFallsBackToFree
                    ? "After that you move to the Free plan. Choose a plan to keep every module."
                    : "Choose a plan to keep your workspace active.";
                return (left <= 3 ? "warning" : "info",
                    left == 0 ? $"Your free trial ends today. {after}"
                    : $"{left} day{(left == 1 ? "" : "s")} left in your free trial. {after}");
            case SaasSubscriptionStatus.PastDue:
                var grace = sub.GraceEndsAtUtc is { } g ? $" Your workspace will be suspended on {g:dd MMM yyyy}." : "";
                return ("danger", "Your subscription payment is overdue." + grace + " Please pay the open invoice.");
            case SaasSubscriptionStatus.Active when sub.CancelAtPeriodEnd && sub.CurrentPeriodEndUtc is { } cancelEnd:
                return ("warning", $"Your subscription is set to end on {cancelEnd:dd MMM yyyy}. You can resume it any time before then.");
        }
        return null;
    }
}
