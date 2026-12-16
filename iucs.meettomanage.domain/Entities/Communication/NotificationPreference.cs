using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Communication;

/// <summary>
/// A user's push notification choices. Push only: the in-app bell and emails ignore this. No row means
/// every category is on and there are no quiet hours.
/// </summary>
[Index(nameof(UserId), IsUnique = true)]
public sealed class NotificationPreference : BaseEntity
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public bool ClassesEnabled { get; set; } = true;
    public bool FeesEnabled { get; set; } = true;
    public bool LearningEnabled { get; set; } = true;
    public bool AnnouncementsEnabled { get; set; } = true;

    /// <summary>Wall-clock times in the user's own time zone. Both set or both null; may cross midnight.</summary>
    public TimeOnly? QuietHoursStart { get; set; }
    public TimeOnly? QuietHoursEnd { get; set; }

    /// <summary>Opt-in: still push the "class starting soon" reminder during quiet hours.</summary>
    public bool ClassStartingDuringQuietHours { get; set; }
}
