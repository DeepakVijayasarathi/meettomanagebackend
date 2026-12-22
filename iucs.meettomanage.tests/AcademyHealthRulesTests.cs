using iucs.meettomanage.application.Services;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class AcademyHealthRulesTests
    {
        private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

        private static AcademyHealthInput Quiet() => new(120, true, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        [Fact]
        public void A_quiet_healthy_academy_is_all_clear_with_four_checks()
        {
            var r = AcademyHealthRules.Evaluate(Quiet(), Now);
            Assert.Equal("healthy", r.Overall);
            Assert.Equal(["app", "classes", "connections", "recordings"], r.Checks.Select(c => c.Key));
            Assert.All(r.Checks, c => Assert.Equal("ok", c.Status));
            Assert.Contains("No classes are scheduled", r.Checks.Single(c => c.Key == "classes").Summary);
        }

        [Fact]
        public void A_teacher_no_show_is_critical_and_tells_the_owner_what_to_do()
        {
            var r = AcademyHealthRules.Evaluate(Quiet() with { Scheduled = 4, TeacherNoShow = 2, Completed = 1 }, Now);
            var c = r.Checks.Single(x => x.Key == "classes");
            Assert.Equal("critical", r.Overall);
            Assert.Equal("bad", c.Status);
            Assert.Contains("2 classes did not start", c.Summary);
            Assert.Contains("Sessions", c.Hint);
        }

        [Fact]
        public void Repeated_drops_for_one_person_escalate_but_a_few_brief_drops_stay_green()
        {
            Assert.Equal("ok", AcademyHealthRules.Evaluate(Quiet() with { DropsStudent = 2, WorstDropsOneParticipant = 2, ClassesWithDrops = 1 }, Now).Checks.Single(c => c.Key == "connections").Status);
            Assert.Equal("warn", AcademyHealthRules.Evaluate(Quiet() with { DropsStudent = 3, WorstDropsOneParticipant = 3, ClassesWithDrops = 1 }, Now).Checks.Single(c => c.Key == "connections").Status);
            var bad = AcademyHealthRules.Evaluate(Quiet() with { DropsStudent = 5, DropsTeacher = 1, WorstDropsOneParticipant = 5 + 1, ClassesWithDrops = 1 }, Now);
            Assert.Equal("bad", bad.Checks.Single(c => c.Key == "connections").Status);
            Assert.Contains("own network", bad.Checks.Single(c => c.Key == "connections").Hint);
        }

        [Fact]
        public void Missing_recordings_and_slow_or_unreadable_data_are_flagged()
        {
            var rec = AcademyHealthRules.Evaluate(Quiet() with { RecordingsStarted = 5, RecordingsSucceeded = 4, RecordingsFailed = 1 }, Now);
            Assert.Equal("warn", rec.Checks.Single(c => c.Key == "recordings").Status);
            Assert.Equal("attention", rec.Overall);

            Assert.Equal("warn", AcademyHealthRules.Evaluate(Quiet() with { DatabaseMs = 2500 }, Now).Checks[0].Status);
            var down = AcademyHealthRules.Evaluate(Quiet() with { DatabaseOk = false }, Now);
            Assert.Equal("bad", down.Checks[0].Status);
            Assert.Equal("critical", down.Overall);
        }
    }
}
