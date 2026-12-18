using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Academics;

[Index(nameof(CourseId), nameof(ParentItemId), nameof(Sequence), IsUnique = true)]
public class CurriculumItem : AuditEntity
{
    public Guid CourseId { get; set; }
    public Course Course { get; set; } = null!;
    public Guid? ParentItemId { get; set; }
    public CurriculumItem? ParentItem { get; set; }
    public CurriculumItemType Type { get; set; }
    [MaxLength(200)] public string Title { get; set; } = null!;
    [MaxLength(2000)] public string? Description { get; set; }
    public int Sequence { get; set; }
    public decimal? PassMarkPercent { get; set; }
    public bool IsRequired { get; set; } = true;
    public bool IsActive { get; set; } = true;
}

[Index(nameof(ChildId), nameof(CurriculumItemId), IsUnique = true)]
public class StudentCurriculumProgress : AuditEntity
{
    public Guid ChildId { get; set; }
    public Child Child { get; set; } = null!;
    public Guid CurriculumItemId { get; set; }
    public CurriculumItem CurriculumItem { get; set; } = null!;
    public StudentProgressStatus Status { get; set; } = StudentProgressStatus.NotStarted;
    public decimal? ScorePercent { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public Guid? AssessedByUserId { get; set; }
    public User? AssessedByUser { get; set; }
    [MaxLength(2000)] public string? Notes { get; set; }
}
