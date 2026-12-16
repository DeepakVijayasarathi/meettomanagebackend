using System.Globalization;
using System.Security.Claims;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Communication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

/// <summary>The signed-in user's own push notification settings.</summary>
[ApiController, Route("api/notifications/preferences"), Authorize]
public sealed class NotificationPreferencesController(MeetToManageDbContext db) : ControllerBase
{
    /// <summary>Quiet hours are "HH:mm" in the user's own time zone; both null means none.</summary>
    public sealed record PreferencesDto(bool Classes, bool Fees, bool Learning, bool Announcements,
        string? QuietHoursStart, string? QuietHoursEnd, bool ClassStartingDuringQuietHours);

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ActionResult<PreferencesDto>> Get(CancellationToken ct)
    {
        var userId = UserId;
        var row = await db.NotificationPreferences.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct);
        return ToDto(row ?? new NotificationPreference());
    }

    [HttpPut]
    public async Task<ActionResult<PreferencesDto>> Put(PreferencesDto request, CancellationToken ct)
    {
        TimeOnly? start = null, end = null;
        if (!string.IsNullOrEmpty(request.QuietHoursStart) || !string.IsNullOrEmpty(request.QuietHoursEnd))
        {
            if (!TryParse(request.QuietHoursStart, out var from) || !TryParse(request.QuietHoursEnd, out var to) || from == to)
                return BadRequest(new { error = "Quiet hours need a start and an end time that differ." });
            (start, end) = (from, to);
        }

        var userId = UserId;
        var row = await db.NotificationPreferences.FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (row is null) db.NotificationPreferences.Add(row = new NotificationPreference { UserId = userId });
        row.ClassesEnabled = request.Classes;
        row.FeesEnabled = request.Fees;
        row.LearningEnabled = request.Learning;
        row.AnnouncementsEnabled = request.Announcements;
        row.QuietHoursStart = start;
        row.QuietHoursEnd = end;
        row.ClassStartingDuringQuietHours = request.ClassStartingDuringQuietHours;
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    private static bool TryParse(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static PreferencesDto ToDto(NotificationPreference p) => new(
        p.ClassesEnabled, p.FeesEnabled, p.LearningEnabled, p.AnnouncementsEnabled,
        p.QuietHoursStart?.ToString("HH:mm", CultureInfo.InvariantCulture),
        p.QuietHoursEnd?.ToString("HH:mm", CultureInfo.InvariantCulture),
        p.ClassStartingDuringQuietHours);
}
