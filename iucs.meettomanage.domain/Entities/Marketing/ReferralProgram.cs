using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Marketing;

public class ReferralProgram : AuditEntity
{
    [MaxLength(150)] public string Name { get; set; } = null!;
    [MaxLength(3)] public string Currency { get; set; } = "INR";
    public decimal CashbackAmount { get; set; }
    public decimal? CashbackPercent { get; set; }
    public decimal MinimumQualifyingPayment { get; set; }
    public int CoolingOffDays { get; set; } = 7;
    public bool IsActive { get; set; } = true;
}

[Index(nameof(Code), IsUnique = true)]
public class Referral : AuditEntity
{
    public Guid ReferralProgramId { get; set; }
    public ReferralProgram ReferralProgram { get; set; } = null!;
    public Guid ReferrerParentProfileId { get; set; }
    public ParentProfile ReferrerParentProfile { get; set; } = null!;
    public Guid? ReferredParentProfileId { get; set; }
    public ParentProfile? ReferredParentProfile { get; set; }
    [MaxLength(32)] public string Code { get; set; } = null!;
    [MaxLength(120)] public string? Source { get; set; }
    public ReferralStatus Status { get; set; } = ReferralStatus.Pending;
    public DateTime? QualifiedAtUtc { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    [MaxLength(500)] public string? ReviewNote { get; set; }
}

public class ReferralLedgerEntry : AuditEntity
{
    public Guid ReferralId { get; set; }
    public Referral Referral { get; set; } = null!;
    public Guid ParentProfileId { get; set; }
    public ParentProfile ParentProfile { get; set; } = null!;
    public ReferralLedgerEntryType Type { get; set; }
    public decimal Amount { get; set; }
    [MaxLength(3)] public string Currency { get; set; } = "INR";
    [MaxLength(500)] public string Description { get; set; } = null!;
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? ReferralPayoutId { get; set; }
    public ReferralPayout? ReferralPayout { get; set; }
}

public class ReferralPayout : AuditEntity
{
    public Guid ParentProfileId { get; set; }
    public ParentProfile ParentProfile { get; set; } = null!;
    public decimal Amount { get; set; }
    [MaxLength(3)] public string Currency { get; set; } = "INR";
    public ReferralPayoutStatus Status { get; set; } = ReferralPayoutStatus.Pending;
    [MaxLength(120)] public string? PaymentReference { get; set; }
    public DateTime? PaidAtUtc { get; set; }
}
