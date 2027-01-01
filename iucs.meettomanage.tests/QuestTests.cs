using System.Reflection;
using System.Security.Claims;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>Phonics quest: the academy switch, ownership, unlock order, stars, the shop and the sound report.</summary>
public sealed class QuestTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    private async Task<(User Parent, Child Child)> FamilyAsync(string email)
    {
        var user = await _db.SeedUserAsync(email, "x");
        var profile = new ParentProfile { UserId = user.Id };
        var child = new Child { ParentProfile = profile, FirstName = "Asha", LastName = "Kumar" };
        _db.Context.AddRange(profile, child);
        await _db.Context.SaveChangesAsync();
        return (user, child);
    }

    private QuestController Controller(User parent, bool enabled = true)
    {
        var tenant = new TenantContext();
        typeof(TenantContext).GetMethod("Bind", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(tenant, [Guid.NewGuid(), "academy", "Host=unused", true, enabled]);
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, parent.Id.ToString())], "test"));
        return new QuestController(_db.Context, tenant)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } },
        };
    }

    private static QuestController.AttemptRequest Play(Guid childId, int level, int step, int right = 4, int total = 4) =>
        new(childId, level, step, Enumerable.Range(0, total)
            .Select(i => new QuestController.Answer(["s"], i < right ? [] : ["s"])).ToList());

    [Fact]
    public async Task It_is_off_unless_the_academy_has_the_switch()
    {
        var (parent, child) = await FamilyAsync("a@x.com");
        var off = Controller(parent, enabled: false);
        Assert.False((await off.Get(child.Id, default)).Value!.Enabled);
        await Assert.ThrowsAsync<ForbiddenException>(() => off.Attempt(Play(child.Id, 1, 1), default));
        await Assert.ThrowsAsync<ForbiddenException>(() => off.Buy(new(child.Id, "balloon"), default));
    }

    [Fact]
    public async Task Another_familys_child_cannot_be_read_or_played_for()
    {
        var (_, child) = await FamilyAsync("a@x.com");
        var (stranger, _) = await FamilyAsync("b@x.com");
        await Assert.ThrowsAsync<NotFoundException>(() => Controller(stranger).Get(child.Id, default));
        await Assert.ThrowsAsync<NotFoundException>(() => Controller(stranger).Attempt(Play(child.Id, 1, 1), default));
    }

    [Fact]
    public async Task Steps_unlock_in_order_across_levels()
    {
        var (parent, child) = await FamilyAsync("a@x.com");
        var quest = Controller(parent);
        await Assert.ThrowsAsync<DomainValidationException>(() => quest.Attempt(Play(child.Id, 1, 2), default));
        for (var step = 1; step <= 6; step++)
        {
            await Assert.ThrowsAsync<DomainValidationException>(() => quest.Attempt(Play(child.Id, 2, 1), default));
            await quest.Attempt(Play(child.Id, 1, step), default);
        }
        await quest.Attempt(Play(child.Id, 2, 1), default);
    }

    [Fact]
    public async Task Replaying_a_step_keeps_only_the_best_stars()
    {
        var (parent, child) = await FamilyAsync("a@x.com");
        var quest = Controller(parent);
        Assert.Equal(1, (await quest.Attempt(Play(child.Id, 1, 1, right: 1), default)).Value!.Stars);
        Assert.Equal(3, (await quest.Attempt(Play(child.Id, 1, 1), default)).Value!.Stars);
        Assert.Equal(3, (await quest.Attempt(Play(child.Id, 1, 1), default)).Value!.Stars);
    }

    [Fact]
    public async Task The_shop_takes_stars_once_and_refuses_what_cannot_be_afforded()
    {
        var (parent, child) = await FamilyAsync("a@x.com");
        var quest = Controller(parent);
        await quest.Attempt(Play(child.Id, 1, 1), default);
        await Assert.ThrowsAsync<DomainValidationException>(() => quest.Buy(new(child.Id, "balloon"), default));
        await quest.Attempt(Play(child.Id, 1, 2), default);
        Assert.Equal(1, (await quest.Buy(new(child.Id, "balloon"), default)).Value!.Stars);
        var again = (await quest.Buy(new(child.Id, "balloon"), default)).Value!;
        Assert.Equal(1, again.Stars);
        Assert.Equal(["balloon"], again.Owned);
        await Assert.ThrowsAsync<DomainValidationException>(() => quest.Buy(new(child.Id, "palace"), default));
    }

    [Fact]
    public async Task The_report_counts_each_sound_weakest_first()
    {
        var (parent, child) = await FamilyAsync("a@x.com");
        var quest = Controller(parent);
        var answers = new List<QuestController.Answer> { new(["s", "a", "t"], ["a"]), new(["s", "a", "t"], []) };
        var report = (await quest.Attempt(new(child.Id, 1, 1, answers), default)).Value!.Sounds;
        Assert.Equal(new QuestController.SoundScore("a", 1, 2), report[0]);
        Assert.Contains(new QuestController.SoundScore("s", 2, 2), report);
    }
}
