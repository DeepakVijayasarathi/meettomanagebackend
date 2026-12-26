using System.ComponentModel.DataAnnotations;

namespace iucs.meettomanage.domain.Entities.Saas;

/// <summary>What a finance entry is. Vendor and owner payments are shares of profit, so they never count as expenses.</summary>
public enum FinanceEntryKind { Income, Expense, VendorPayment, OwnerPayment }

public enum FinanceEntryStatus { Pending, Paid }

/// <summary>
/// One client project of the business owner (not a tenant's): what was agreed, and how its profit is
/// shared. Every total is worked out from the entries, never stored.
/// </summary>
public class FinanceProject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(200)] public string Name { get; set; } = "";
    /// <summary>The agreed price including GST; 0 when nothing fixed was agreed.</summary>
    public decimal AgreedAmount { get; set; }
    /// <summary>GST percentage contained in the amounts received; 0 when no GST applies.</summary>
    public decimal TaxPercent { get; set; }
    [MaxLength(200)] public string? VendorName { get; set; }
    /// <summary>The vendor's commission as a percentage of profit (after GST and expenses).</summary>
    public decimal VendorPercent { get; set; }
    [MaxLength(200)] public string? OwnerName { get; set; }
    public decimal OwnerPercent { get; set; }
    /// <summary>False while the GST or the split still has to be agreed; the console marks the figures as provisional.</summary>
    public bool TermsConfirmed { get; set; }
    [MaxLength(2000)] public string? Notes { get; set; }
    public bool IsArchived { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<FinanceEntry> Entries { get; set; } = [];
}

/// <summary>Money in or out. Entries without a project are company-wide (office costs, other income).</summary>
public class FinanceEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ProjectId { get; set; }
    public FinanceProject? Project { get; set; }
    public FinanceEntryKind Kind { get; set; }
    public FinanceEntryStatus Status { get; set; } = FinanceEntryStatus.Pending;
    [MaxLength(200)] public string Title { get; set; } = "";
    public decimal Amount { get; set; }
    /// <summary>When it was paid, or is due. Optional: older payments often have no recorded date.</summary>
    public DateOnly? Date { get; set; }
    [MaxLength(1000)] public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
