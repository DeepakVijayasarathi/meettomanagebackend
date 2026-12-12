using System.Text.Json;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Saas;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Entities.Saas;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class LearningGameRulesTests
{
    private static LearningGameRequest Choice(string content) => new()
    {
        Slug = "a-or-an", Title = "A or An", Category = "Grammar", GameType = "choice",
        Content = JsonDocument.Parse(content).RootElement.Clone(),
    };

    [Fact]
    public void AValidChoiceGameIsAcceptedAndNormalised()
    {
        var game = new LearningGame();
        LearningGameRules.Apply(game, Choice("""{"rounds":[{"prompt":"Pick one","visual":"apple","answer":"an","choices":["a","an"],"extra":"dropped"}]}"""));
        Assert.Equal("a-or-an", game.Slug);
        Assert.DoesNotContain("extra", game.ContentJson);
    }

    [Fact]
    public void AnAnswerThatIsNotAChoiceIsRefused()
    {
        Assert.Throws<DomainValidationException>(() => LearningGameRules.Apply(new LearningGame(),
            Choice("""{"rounds":[{"prompt":"Pick one","visual":"apple","answer":"the","choices":["a","an"]}]}""")));
    }

    [Fact]
    public void AnAbacusGameNeedsWholeNumberTargets()
    {
        var request = Choice("""{"targets":[3,"x"]}"""); request.GameType = "abacus"; request.Category = "Abacus";
        Assert.Throws<DomainValidationException>(() => LearningGameRules.Apply(new LearningGame(), request));
    }

    [Fact]
    public void EverySubjectIsInTheCatalogueAndOnUntilSwitchedOff()
    {
        foreach (var subject in EntitlementKeys.GameSubjects)
            Assert.NotNull(EntitlementKeys.Find(EntitlementKeys.SubjectKey(subject)));

        var phonics = EntitlementKeys.SubjectKey("Phonics");
        var plan = new TenantEntitlements(true, "basic", "Basic", null, new Dictionary<string, long> { [phonics] = 0 });
        Assert.False(plan.HasModule(phonics));
        Assert.True(plan.HasModule(EntitlementKeys.SubjectKey("Grammar")));
    }
}
