using iucs.meettomanage.api.Saas;
using iucs.meettomanage.application.Common.Exceptions;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class TestRunStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "trs-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

        private static TestRunInput Run(params TestSuiteInput[] suites) => new() { Source = "unit", Suites = suites.ToList() };

        private static TestSuiteInput Suite(string module, int passed, int failed = 0, int skipped = 0, string area = "backend") => new()
        {
            Area = area, Module = module, Passed = passed, Failed = failed, Skipped = skipped, Total = passed + failed + skipped, DurationMs = 10,
            Failures = Enumerable.Range(0, failed).Select(i => new TestFailureInput { Name = $"t{i}", Message = "boom" }).ToList(),
        };

        [Fact]
        public void Add_then_list_and_get_round_trips_per_module_totals()
        {
            var store = new TestRunStore(_dir);
            var run = store.Add(Run(Suite("Billing", 8, 2), Suite("Auth", 5), Suite("platform", 3, area: "web")));

            var summary = Assert.Single(store.List());
            Assert.Equal(run.Id, summary.Id);
            Assert.Equal(18, summary.Totals.Total);
            Assert.Equal(16, summary.Totals.Passed);
            Assert.Equal(2, summary.Totals.Failed);
            Assert.Equal(3, summary.Modules);
            Assert.Equal(1, summary.FailedModules);

            var detail = store.Get(run.Id.ToString("N"))!;
            Assert.Equal(3, detail.Suites.Count);
            Assert.Equal(2, detail.Suites.Single(s => s.Module == "Billing").Failures.Count);
        }

        [Fact]
        public void Levels_default_to_regression_and_are_totalled_per_level()
        {
            var store = new TestRunStore(_dir);
            var smoke = Suite("Public pages", 2, area: "e2e"); smoke.Level = "smoke";
            var uat = Suite("Child journey", 3, 1, area: "e2e"); uat.Level = "uat";
            store.Add(Run(smoke, uat, Suite("Billing", 5)));

            var levels = Assert.Single(store.List()).Levels;
            Assert.Equal(2, levels["smoke"].Total);
            Assert.Equal(4, levels["uat"].Total);
            Assert.Equal(1, levels["uat"].Failed);
            Assert.Equal(5, levels["regression"].Total);
        }

        [Fact]
        public void Case_lists_must_match_the_suite_counts()
        {
            var store = new TestRunStore(_dir);
            var ok = Suite("Journey", 1, 1, area: "e2e");
            ok.Cases = [new() { Name = "a", Status = "passed" }, new() { Name = "b", Status = "failed", Message = "boom" }];
            store.Add(Run(ok));
            Assert.Equal(2, store.Get(store.List()[0].Id.ToString("N"))!.Suites[0].Cases!.Count);

            var bad = Suite("Journey", 2, area: "e2e");
            bad.Cases = [new() { Name = "a", Status = "passed" }];
            Assert.Throws<DomainValidationException>(() => store.Add(Run(bad)));
        }

        [Fact]
        public void An_unknown_level_is_rejected_by_validation()
        {
            var suite = Suite("x", 1); suite.Level = "nightly";
            var results = new List<ValidationResult>();
            Assert.False(Validator.TryValidateObject(suite, new ValidationContext(suite), results, true));
        }

        [Fact]
        public void List_is_newest_first()
        {
            var store = new TestRunStore(_dir);
            var older = store.Add(Run(Suite("A", 1)), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var newer = store.Add(Run(Suite("A", 1)), new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.Equal([newer.Id, older.Id], store.List().Select(r => r.Id).ToArray());
        }

        [Fact]
        public void Rejects_counts_that_do_not_add_up()
        {
            var store = new TestRunStore(_dir);
            var bad = Suite("Billing", 3);
            bad.Total = 99;
            Assert.Throws<DomainValidationException>(() => store.Add(Run(bad)));
            Assert.Empty(store.List());
        }

        [Theory]
        [InlineData("../../etc/passwd")]
        [InlineData("*")]
        [InlineData("not-a-guid")]
        [InlineData("")]
        public void Get_never_resolves_a_path_or_wildcard(string id)
        {
            var store = new TestRunStore(_dir);
            store.Add(Run(Suite("A", 1)));
            Assert.Null(store.Get(id));
        }

        // Exactly the JSON shape scripts/qa-run.mjs posts (camelCase, nulls for absent optional values).
        private const string RunnerPayload = """
            {"source":"qa-run","environment":null,"commit":"abc123","startedAtUtc":"2026-12-12T10:00:00.000Z","suites":[
              {"area":"backend","module":"Billing, Fees & Payouts","total":3,"passed":2,"failed":1,"skipped":0,"durationMs":1200,
               "failures":[{"name":"Invoice_total","message":null}]},
              {"area":"e2e","module":"Critical Flows","total":1,"passed":1,"failed":0,"skipped":0,"durationMs":5,"failures":[]}]}
            """;

        [Fact]
        public void Runner_payload_deserializes_validates_and_stores()
        {
            var input = JsonSerializer.Deserialize<TestRunInput>(RunnerPayload, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var errors = new List<ValidationResult>();
            Assert.True(Validator.TryValidateObject(input, new ValidationContext(input), errors, true), string.Join("; ", errors.Select(e => e.ErrorMessage)));
            foreach (var suite in input.Suites)
                Assert.True(Validator.TryValidateObject(suite, new ValidationContext(suite), errors, true), string.Join("; ", errors.Select(e => e.ErrorMessage)));

            var store = new TestRunStore(_dir);
            var run = store.Add(input);
            Assert.Equal(4, run.Totals.Total);
            Assert.Equal(1, run.Totals.Failed);
        }

        [Fact]
        public void Unknown_area_fails_validation()
        {
            var suite = Suite("X", 1, area: "mainframe");
            Assert.False(Validator.TryValidateObject(suite, new ValidationContext(suite), [], true));
        }

        [Fact]
        public void Missing_directory_lists_empty_and_corrupt_files_are_skipped()
        {
            var store = new TestRunStore(_dir);
            Assert.Empty(store.List());
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, "99999999999999999-" + Guid.NewGuid().ToString("N") + ".json"), "{ not json");
            store.Add(Run(Suite("A", 1)));
            Assert.Single(store.List());
        }

        [Fact]
        public void Null_suite_failure_or_case_items_are_a_validation_error_not_a_crash()
        {
            var store = new TestRunStore(_dir);
            Assert.Throws<DomainValidationException>(() => store.Add(new TestRunInput { Source = "unit", Suites = [null!] }));
            var withNullFailure = Suite("A", 0, failed: 1); withNullFailure.Failures = [null!];
            Assert.Throws<DomainValidationException>(() => store.Add(Run(withNullFailure)));
            var withNullCase = Suite("B", 1); withNullCase.Cases = [null!];
            Assert.Throws<DomainValidationException>(() => store.Add(Run(withNullCase)));

            var nullFailures = Suite("C", 1); nullFailures.Failures = null!;
            var run = store.Add(Run(nullFailures));
            Assert.Empty(run.Suites.Single().Failures);
        }
    }
}
