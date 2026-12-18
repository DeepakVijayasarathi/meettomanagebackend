using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Communication;

public class AdmissionCampaign : AuditEntity
{
    [MaxLength(200)] public string Name { get; set; } = null!;
    public Guid TriggerCourseId { get; set; }
    public Course TriggerCourse { get; set; } = null!;
    public Guid? NextCourseId { get; set; }
    public Course? NextCourse { get; set; }
    public Guid? NextBatchId { get; set; }
    public Batch? NextBatch { get; set; }
    public int DaysBeforeCompletion { get; set; } = 14;
    public int DaysAfterCompletion { get; set; }
    [MaxLength(200)] public string Subject { get; set; } = null!;
    [MaxLength(4000)] public string Message { get; set; } = null!;
    public AdmissionCampaignStatus Status { get; set; } = AdmissionCampaignStatus.Draft;
}

[Index(nameof(AdmissionCampaignId), nameof(ChildId), IsUnique = true)]
public class AdmissionCampaignRecipient : AuditEntity
{
    public Guid AdmissionCampaignId { get; set; }
    public AdmissionCampaign AdmissionCampaign { get; set; } = null!;
    public Guid ChildId { get; set; }
    public Child Child { get; set; } = null!;
    public Guid ParentProfileId { get; set; }
    public ParentProfile ParentProfile { get; set; } = null!;
    public CampaignRecipientStatus Status { get; set; } = CampaignRecipientStatus.Pending;
    public DateTime ScheduledAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    [MaxLength(1000)] public string? FailureReason { get; set; }
}
