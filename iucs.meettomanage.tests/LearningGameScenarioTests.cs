using System.Text.Json;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Saas;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Entities.Saas;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>Scenario coverage for the platform game catalogue: content rules and per-academy subject choices.</summary>
public sealed class LearningGameScenarioTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

    private static LearningGameRequest Req(string type, string category, string content, string slug = "game-one") => new()
    {
        Slug = slug, Title = "Game", Category = category, GameType = type, Content = JsonDocument.Parse(content).RootElement.Clone(),
    };

    private static string Rounds(int n) => "{\"rounds\":[" + string.Join(",", Enumerable.Range(0, n).Select(_ => "{\"prompt\":\"p\",\"visual\":\"v\",\"answer\":\"a\",\"choices\":[\"a\",\"b\"]}")) + "]}";

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public void ChoiceGamesNeedOneToFiftyRounds(int rounds, bool ok)
    {
        var act = () => LearningGameRules.Apply(new LearningGame(), Req("choice", "Grammar", Rounds(rounds)));
        if (ok) act(); else Assert.Throws<DomainValidationException>(act);
    }

    [Theory]
    [InlineData("""{"rounds":[{"prompt":"p","visual":"v","answer":"a","choices":["a"]}]}""")]                         // one choice
    [InlineData("""{"rounds":[{"prompt":"p","visual":"v","answer":"a","choices":["a","b","c","d","e","f"]}]}""")]  // six choices
    [InlineData("""{"rounds":[{"prompt":"p","visual":"v","answer":"a","choices":["a","a"]}]}""")]                  // duplicates
    [InlineData("""{"rounds":[{"prompt":"","visual":"v","answer":"a","choices":["a","b"]}]}""")]                   // no prompt
    [InlineData("""{"rounds":[{"prompt":"p","visual":"","answer":"a","choices":["a","b"]}]}""")]                   // no visual
    public void MalformedRoundsAreRefused(string content) =>
        Assert.Throws<DomainValidationException>(() => LearningGameRules.Apply(new LearningGame(), Req("choice", "Grammar", content)));

    [Theory]
    [InlineData("[]", false)]
    [InlineData("[0,5,10]", true)]
    [InlineData("[-1]", false)]
    [InlineData("[3.5]", false)]
    public void AbacusTargetsMustBeWholeNonNegativeNumbers(string targets, bool ok)
    {
        var act = () => LearningGameRules.Apply(new LearningGame(), Req("abacus", "Abacus", "{\"targets\":" + targets + "}"));
        if (ok) act(); else Assert.Throws<DomainValidationException>(act);
    }

    [Fact]
    public void UnknownSubjectOrTypeIsRefused()
    {
        Assert.Throws<DomainValidationException>(() => LearningGameRules.Apply(new LearningGame(), Req("choice", "Cookery", Rounds(1))));
        Assert.Throws<DomainValidationException>(() => LearningGameRules.Apply(new LearningGame(), Req("quiz", "Grammar", Rounds(1))));
    }

    [Fact]
    public void PhonicsOnlyAcademyAndBothSubjectsAcademyAreResolvedIndependently()
    {
        // Plan includes every subject; academy A turns Grammar and Abacus off, academy B keeps Phonics and Grammar.
        var planKeys = EntitlementKeys.GameSubjects.Select(s => new PlanEntitlement { Key = EntitlementKeys.SubjectKey(s), Value = 1 }).ToArray();
        var a = SaasRules.ResolveEntitlements(planKeys, new[]
        {
            new TenantEntitlementOverride { Key = EntitlementKeys.SubjectKey("Grammar"), Value = 0 },
            new TenantEntitlementOverride { Key = EntitlementKeys.SubjectKey("Abacus"), Value = 0 },
            new TenantEntitlementOverride { Key = EntitlementKeys.SubjectKey("English"), Value = 0 },
        }, Now);
        var b = SaasRules.ResolveEntitlements(planKeys, new[]
        {
            new TenantEntitlementOverride { Key = EntitlementKeys.SubjectKey("Abacus"), Value = 0 },
            new TenantEntitlementOverride { Key = EntitlementKeys.SubjectKey("English"), Value = 0 },
        }, Now);
        Assert.Equal(1, a[EntitlementKeys.SubjectKey("Phonics")]);
        Assert.Equal(0, a[EntitlementKeys.SubjectKey("Grammar")]);
        Assert.Equal(1, b[EntitlementKeys.SubjectKey("Grammar")]);
        Assert.Equal(0, b[EntitlementKeys.SubjectKey("Abacus")]);
    }

    [Fact]
    public void AnExpiredSubjectOverrideFallsBackToThePlan()
    {
        var plan = new[] { new PlanEntitlement { Key = EntitlementKeys.SubjectKey("Abacus"), Value = 1 } };
        var expired = new[] { new TenantEntitlementOverride { Key = EntitlementKeys.SubjectKey("Abacus"), Value = 0, ExpiresAtUtc = Now.AddDays(-1) } };
        Assert.Equal(1, SaasRules.ResolveEntitlements(plan, expired, Now)[EntitlementKeys.SubjectKey("Abacus")]);
    }

    [Fact]
    public void SubjectsNobodyConfiguredStayOnAndUnmanagedAcademiesGetEverything()
    {
        var unset = new TenantEntitlements(true, "basic", "Basic", null, new Dictionary<string, long>());
        foreach (var s in EntitlementKeys.GameSubjects)
        {
            Assert.True(unset.HasModule(EntitlementKeys.SubjectKey(s)));
            Assert.True(TenantEntitlements.Unmanaged.HasModule(EntitlementKeys.SubjectKey(s)));
        }
    }
}
