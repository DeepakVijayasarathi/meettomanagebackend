using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Payouts;

[Index(nameof(TeacherProfileId), nameof(CourseId), nameof(EffectiveFrom))]
public class TeacherCompensationRule : AuditEntity
{
    public Guid? TeacherProfileId { get; set; }
    public TeacherProfile? TeacherProfile { get; set; }
    public Guid? CourseId { get; set; }
    public Course? Course { get; set; }
    public TeacherCompensationFormula Formula { get; set; }
    public decimal Rate { get; set; }
    [MaxLength(3)] public string Currency { get; set; } = "INR";
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool CountOnlyPresentStudents { get; set; } = true;
    public bool IsActive { get; set; } = true;
}
