using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

public sealed record TeacherLoginTimingDto(Guid Id, string Name, string Email, string Status, DateTime? LastLoginAtUtc, int LoginCount, List<DateTime> Logins);

/// <summary>When each teacher signed in. Built from the audit trail's Login entries; the page groups them by day in the viewer's time zone.</summary>
[ApiController, Route("api/teacher-login-timings"), Authorize(Roles = nameof(UserRole.Admin))]
public sealed class TeacherLoginTimingsController(MeetToManageDbContext db) : ControllerBase
{
    private const int MaxLoginsPerTeacher = 300;

    [HttpGet]
    public async Task<ActionResult<List<TeacherLoginTimingDto>>> List([FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken ct)
    {
        var to = toUtc ?? DateTime.UtcNow;
        var from = fromUtc ?? to.AddDays(-7);
        if (from > to) return BadRequest("The start must be before the end.");
        if ((to - from).TotalDays > 92) return BadRequest("Choose a range of 92 days or less.");

        var teachers = await db.Users.AsNoTracking().Where(u => u.Role == UserRole.Teacher)
            .OrderBy(u => u.FirstName).ThenBy(u => u.LastName)
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email, u.Status, u.LastLoginAtUtc })
            .ToListAsync(ct);
        var ids = teachers.Select(t => t.Id.ToString()).ToList();

        var events = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == AuditAction.Login && a.EntityName == "User" && a.EntityId != null && ids.Contains(a.EntityId)
                        && a.CreatedAtUtc >= from && a.CreatedAtUtc <= to)
            .OrderByDescending(a => a.CreatedAtUtc)
            .Select(a => new { a.EntityId, a.CreatedAtUtc })
            .ToListAsync(ct);
        var byTeacher = events.GroupBy(e => e.EntityId!).ToDictionary(g => g.Key, g => g.Select(e => DateTime.SpecifyKind(e.CreatedAtUtc, DateTimeKind.Utc)).ToList());

        return Ok(teachers.Select(t =>
        {
            var all = byTeacher.GetValueOrDefault(t.Id.ToString()) ?? [];
            return new TeacherLoginTimingDto(t.Id, $"{t.FirstName} {t.LastName}".Trim(), t.Email, t.Status.ToString(),
                t.LastLoginAtUtc is { } l ? DateTime.SpecifyKind(l, DateTimeKind.Utc) : null, all.Count, all.Take(MaxLoginsPerTeacher).ToList());
        }).ToList());
    }
}
