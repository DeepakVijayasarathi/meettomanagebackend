using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>Learning-game XP from finish to leaderboard: scoring, the daily cap, ownership and ranking.</summary>
public sealed class GameXpEndToEndTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    private GamificationService Service() => new(_db.UnitOfWork, null!);

    private async Task<(User Parent, Child Child)> FamilyAsync(string email, string first, string last)
    {
        var user = await _db.SeedUserAsync(email, "x");
        var profile = new ParentProfile { UserId = user.Id };
        var child = new Child { ParentProfile = profile, FirstName = first, LastName = last };
        _db.Context.AddRange(profile, child);
        await _db.Context.SaveChangesAsync();
        return (user, child);
    }

    private static GameCompletionRequest Done(Guid childId, int correct, int total, string slug = "plurals") =>
        new() { ChildId = childId, GameSlug = slug, GameTitle = "One or Many?", Correct = correct, Total = total };

    private async Task StarsAsync(string name, int points)
    {
        _db.Context.Add(new StudentAward { ParticipantName = name, Kind = AwardKind.Star, Points = points });
        await _db.Context.SaveChangesAsync();
    }

    [Fact]
    public async Task ImperfectScoreEarnsFiveXpPerAnswer()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        var result = await Service().CompleteGameAsync(parent.Id, Done(child.Id, 4, 6));
        Assert.Equal(20, result.XpEarned);
        Assert.False(result.DailyLimitReached);
        Assert.Equal(20, result.TotalXp);
    }

    [Fact]
    public async Task PerfectScoreAddsTenBonus()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        Assert.Equal(40, (await Service().CompleteGameAsync(parent.Id, Done(child.Id, 6, 6))).XpEarned);
    }

    [Fact]
    public async Task ZeroCorrectEarnsNothingAndSavesNothing()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        var result = await Service().CompleteGameAsync(parent.Id, Done(child.Id, 0, 5));
        Assert.Equal(0, result.XpEarned);
        Assert.Empty(_db.Context.Set<StudentAward>().Where(a => a.Kind == AwardKind.GameXp));
    }

    [Fact]
    public async Task ScoreAboveTotalIsRejected()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        await Assert.ThrowsAsync<DomainValidationException>(() => Service().CompleteGameAsync(parent.Id, Done(child.Id, 7, 6)));
    }

    [Fact]
    public async Task TotalCombinesClassStarsAtTenXpAndGameXp()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        await StarsAsync("Asha Kumar", 3); // 30 XP
        var result = await Service().CompleteGameAsync(parent.Id, Done(child.Id, 5, 5)); // 25 + 10
        Assert.Equal(35, result.XpEarned);
        Assert.Equal(65, result.TotalXp);
    }

    [Fact]
    public async Task DailyLimitCapsGameXpAndFlagsIt()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        var service = Service();
        var earned = 0;
        for (var i = 0; i < 3; i++) earned += (await service.CompleteGameAsync(parent.Id, Done(child.Id, 20, 20))).XpEarned; // 110 each
        Assert.Equal(GamificationService.DailyGameXpLimit, earned);
        var after = await service.CompleteGameAsync(parent.Id, Done(child.Id, 5, 5));
        Assert.Equal(0, after.XpEarned);
        Assert.True(after.DailyLimitReached);
        Assert.Equal(GamificationService.DailyGameXpLimit, after.TotalXp);
    }

    [Fact]
    public async Task YesterdaysXpDoesNotCountAgainstToday()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        var old = new StudentAward { ChildId = child.Id, ParticipantName = "Asha Kumar", Kind = AwardKind.GameXp, Points = 150 };
        _db.Context.Add(old);
        await _db.Context.SaveChangesAsync();
        // The context stamps CreatedAtUtc on insert, so move it back to yesterday afterwards.
        await _db.Context.Set<StudentAward>().Where(a => a.Id == old.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.CreatedAtUtc, DateTime.UtcNow.Date.AddHours(-2)));
        var result = await Service().CompleteGameAsync(parent.Id, Done(child.Id, 2, 4));
        Assert.Equal(10, result.XpEarned);
    }

    [Fact]
    public async Task AnotherFamilysChildLooksMissing()
    {
        var (parent, _) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        var (_, other) = await FamilyAsync("b@x.com", "Zoya", "Khan");
        await Assert.ThrowsAsync<NotFoundException>(() => Service().CompleteGameAsync(parent.Id, Done(other.Id, 5, 5)));
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetXpLeaderboardAsync(parent.Id, other.Id, 20));
    }

    [Theory]
    [InlineData(AwardKind.GameXp)]
    [InlineData(AwardKind.Milestone)]
    public async Task ClientsCannotMintServerOnlyAwards(AwardKind kind)
    {
        var (parent, _) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        await Assert.ThrowsAsync<DomainValidationException>(() => Service().GrantAsync(parent.Id,
            new GrantAwardRequest { ParticipantName = "Asha Kumar", Kind = kind, Points = 100 }));
    }

    [Fact]
    public async Task LeaderboardRanksByTotalXpWithPrivateNamesAndMarksOwnRow()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        await StarsAsync("Ravi Singh", 9);            // 90
        await StarsAsync("Zoya Khan", 4);               // 40
        await Service().CompleteGameAsync(parent.Id, Done(child.Id, 5, 5)); // 35
        await StarsAsync("Asha Kumar", 1);              // +10 = 45

        var board = await Service().GetXpLeaderboardAsync(parent.Id, child.Id, 20);

        Assert.Equal(["Ravi S.", "Asha K.", "Zoya K."], board.Entries.Select(e => e.DisplayName));
        Assert.Equal([90, 45, 40], board.Entries.Select(e => e.Xp));
        Assert.Equal([1, 2, 3], board.Entries.Select(e => e.Rank));
        var mine = Assert.Single(board.Entries, e => e.IsMine);
        Assert.Equal(2, mine.Rank);
        Assert.Equal(1, mine.Stars);
        Assert.Equal(35, mine.GameXp);
        Assert.Equal(1, mine.Level);
        Assert.Equal(mine.Rank, board.Mine!.Rank);
    }

    [Fact]
    public async Task OwnRowIsReturnedEvenOutsideTheTopList()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        for (var i = 0; i < 5; i++) await StarsAsync($"Kid{i} Test", 20 + i);
        await Service().CompleteGameAsync(parent.Id, Done(child.Id, 1, 5));
        var board = await Service().GetXpLeaderboardAsync(parent.Id, child.Id, 3);
        Assert.Equal(3, board.Entries.Count);
        Assert.DoesNotContain(board.Entries, e => e.IsMine);
        Assert.Equal(6, board.Mine!.Rank);
    }

    [Fact]
    public async Task ChildrenWithNoXpAreNotListedAndGameXpIsNotABadge()
    {
        var (parent, child) = await FamilyAsync("a@x.com", "Asha", "Kumar");
        await FamilyAsync("b@x.com", "Zoya", "Khan");
        await Service().CompleteGameAsync(parent.Id, Done(child.Id, 3, 5));
        var board = await Service().GetXpLeaderboardAsync(parent.Id, null, 20);
        Assert.Single(board.Entries);
        var rewards = await Service().GetChildRewardsAsync(parent.Id, child.Id);
        Assert.Empty(rewards.Rewards);
        Assert.Equal(0, rewards.TotalStars);
    }
}
