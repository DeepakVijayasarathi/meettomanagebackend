using iucs.meettomanage.application.Services;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class GameXpTests
{
    [Theory]
    [InlineData(0, 6, 0)]
    [InlineData(4, 6, 20)]
    [InlineData(6, 6, 40)]
    [InlineData(7, 6, 0)]
    [InlineData(-1, 6, 0)]
    [InlineData(3, 0, 0)]
    public void GameXpIsFivePerAnswerPlusAPerfectBonus(int correct, int total, int expected) =>
        Assert.Equal(expected, GamificationService.GameXp(correct, total));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(99, 1)]
    [InlineData(100, 2)]
    [InlineData(250, 3)]
    public void LevelsRiseEveryHundredXp(int xp, int level) => Assert.Equal(level, GamificationService.LevelFor(xp));

    [Theory]
    [InlineData("Asha Kumar", "Asha K.")]
    [InlineData("Asha", "Asha")]
    [InlineData("  ", "Student")]
    [InlineData("Ravi Kumar Singh", "Ravi S.")]
    public void ChildrenAreShownByFirstNameAndLastInitial(string full, string shown) =>
        Assert.Equal(shown, GamificationService.ShortName(full));
}
