using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.domain.Entities.Auditing;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>The admin "Teacher login timings" report reads Login entries from the audit trail.</summary>
public sealed class TeacherLoginTimingsTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    private async Task LoginAsync(Guid userId, DateTime atUtc, AuditAction action = AuditAction.Login, string entity = "User")
    {
        var row = new AuditLog { Action = action, EntityName = entity, EntityId = userId.ToString() };
        _db.Context.Add(row);
        await _db.Context.SaveChangesAsync();
        // CreatedAtUtc is stamped on insert, so set the time we want afterwards.
        await _db.Context.Set<AuditLog>().Where(a => a.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.CreatedAtUtc, atUtc));
    }

    private async Task<List<TeacherLoginTimingDto>> ListAsync(DateTime? from = null, DateTime? to = null)
    {
        var result = await new TeacherLoginTimingsController(_db.Context).List(from, to, default);
        return Assert.IsType<OkObjectResult>(result.Result).Value as List<TeacherLoginTimingDto> ?? throw new InvalidOperationException();
    }

    [Fact]
    public async Task ListsOnlyTeachersWithTheirOwnSignInsNewestFirst()
    {
        var t1 = await _db.SeedUserAsync("t1@x.com", "x", UserRole.Teacher);
        var t2 = await _db.SeedUserAsync("t2@x.com", "x", UserRole.Teacher);
        var parent = await _db.SeedUserAsync("p@x.com", "x", UserRole.Parent);
        var now = DateTime.UtcNow;
        await LoginAsync(t1.Id, now.AddHours(-30));
        await LoginAsync(t1.Id, now.AddHours(-2));
        await LoginAsync(t1.Id, now.AddHours(-1));
        await LoginAsync(parent.Id, now.AddHours(-1));

        var rows = await ListAsync(now.AddDays(-3), now);

        Assert.Equal(2, rows.Count);
        var first = rows.Single(r => r.Email == "t1@x.com");
        Assert.Equal(3, first.LoginCount);
        Assert.True(first.Logins[0] > first.Logins[1]);
        Assert.All(first.Logins, l => Assert.Equal(DateTimeKind.Utc, l.Kind));
        Assert.Equal(0, rows.Single(r => r.Email == "t2@x.com").LoginCount);
    }

    [Fact]
    public async Task IgnoresOtherActionsAndSignInsOutsideTheRange()
    {
        var t = await _db.SeedUserAsync("t@x.com", "x", UserRole.Teacher);
        var now = DateTime.UtcNow;
        await LoginAsync(t.Id, now.AddDays(-10));                        // too old
        await LoginAsync(t.Id, now.AddHours(-1), AuditAction.Update);   // not a sign-in
        await LoginAsync(t.Id, now.AddHours(-1), AuditAction.Login, "Child"); // other entity
        await LoginAsync(t.Id, now.AddHours(-1));                        // counts
        var row = Assert.Single(await ListAsync(now.AddDays(-2), now));
        Assert.Equal(1, row.LoginCount);
    }

    [Fact]
    public async Task RejectsBackwardsOrTooLongRanges()
    {
        var now = DateTime.UtcNow;
        var controller = new TeacherLoginTimingsController(_db.Context);
        Assert.IsType<BadRequestObjectResult>((await controller.List(now, now.AddDays(-1), default)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.List(now.AddDays(-93), now, default)).Result);
    }

    [Fact]
    public async Task ListsPerTeacherSignInsAreCappedButCountIsComplete()
    {
        var t = await _db.SeedUserAsync("t@x.com", "x", UserRole.Teacher);
        var now = DateTime.UtcNow;
        for (var i = 0; i < 305; i++) _db.Context.Add(new AuditLog { Action = AuditAction.Login, EntityName = "User", EntityId = t.Id.ToString() });
        await _db.Context.SaveChangesAsync();
        var row = Assert.Single(await ListAsync(now.AddDays(-1), now.AddMinutes(5)));
        Assert.Equal(305, row.LoginCount);
        Assert.Equal(300, row.Logins.Count);
    }
}
