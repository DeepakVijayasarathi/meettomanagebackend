using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Billing;

[Index(nameof(InvoiceId), IsUnique = true)]
public class InstallmentPlan : AuditEntity
{
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public InstallmentPlanStatus Status { get; set; } = InstallmentPlanStatus.Draft;
    public DateTime? ActivatedAtUtc { get; set; }
    [MaxLength(500)] public string? Notes { get; set; }
    public ICollection<InstallmentSchedule> Schedules { get; set; } = new List<InstallmentSchedule>();
}

[Index(nameof(InstallmentPlanId), nameof(Sequence), IsUnique = true)]
public class InstallmentSchedule : AuditEntity
{
    public Guid InstallmentPlanId { get; set; }
    public InstallmentPlan InstallmentPlan { get; set; } = null!;
    public int Sequence { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal AmountPaid { get; set; }
    public InstallmentStatus Status { get; set; } = InstallmentStatus.Scheduled;
    public DateTime? PaidAtUtc { get; set; }
}

public class PaymentAllocation : BaseEntity
{
    public Guid PaymentTransactionId { get; set; }
    public PaymentTransaction PaymentTransaction { get; set; } = null!;
    public Guid InstallmentScheduleId { get; set; }
    public InstallmentSchedule InstallmentSchedule { get; set; } = null!;
    public decimal Amount { get; set; }
}

public class CurrencySettlement : AuditEntity
{
    public Guid PaymentTransactionId { get; set; }
    public PaymentTransaction PaymentTransaction { get; set; } = null!;
    [MaxLength(3)] public string ChargedCurrency { get; set; } = null!;
    public decimal ChargedAmount { get; set; }
    [MaxLength(3)] public string SettlementCurrency { get; set; } = null!;
    public decimal SettlementAmount { get; set; }
    [Precision(18, 8)] public decimal ExchangeRate { get; set; }
    public decimal GatewayFee { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal NetSettlementAmount { get; set; }
    public SettlementStatus Status { get; set; } = SettlementStatus.Pending;
    [MaxLength(120)] public string? GatewaySettlementId { get; set; }
    public DateTime? SettledAtUtc { get; set; }
}
