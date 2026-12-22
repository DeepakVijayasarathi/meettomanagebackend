namespace iucs.meettomanage.application.Services
{
    /// <summary>One line of the setup checklist. Status is ok | warn | bad | info.</summary>
    public sealed class SetupHealthItemDto
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Status { get; set; } = "ok";
        public string Summary { get; set; } = "";
        public int Count { get; set; }
        public string? Hint { get; set; }
        public string? Link { get; set; }
        /// <summary>At most 5 first names / batch names. Never emails or phone numbers.</summary>
        public List<string> Examples { get; set; } = [];
    }

    public sealed class AcademySetupHealthDto
    {
        public DateTime GeneratedAtUtc { get; set; }
        public int Score { get; set; }
        /// <summary>good | needs_work | poor</summary>
        public string Grade { get; set; } = "good";
        public List<SetupHealthItemDto> Items { get; set; } = [];
    }

    /// <summary>
    /// Pure scoring rules for the setup checklist. Score = 100 minus a penalty per item: the full
    /// <see cref="Weights"/> value when the item is "bad", half of it when "warn", nothing for "ok"/"info".
    /// </summary>
    public static class AcademySetupHealthRules
    {
        public const int MaxExamples = 5;
        public const int GoodFrom = 80;
        public const int NeedsWorkFrom = 55;

        /// <summary>Max penalty per check key (sums to 100 so a fully broken academy scores 0).</summary>
        public static readonly IReadOnlyDictionary<string, int> Weights = new Dictionary<string, int>
        {
            ["batches-no-sessions"] = 20,
            ["sessions-teacher-unavailable"] = 25,
            ["batch-capacity"] = 10,
            ["recordings"] = 10,
            ["storage"] = 5,
            ["overdue-invoices"] = 0,   // informational only: money owed is not a setup gap
            ["parents-never-signed-in"] = 15,
            ["children-no-contact"] = 10,
            ["staff-inactive"] = 5,
        };

        public static int Penalty(string key, string status)
        {
            var w = Weights.TryGetValue(key, out var v) ? v : 0;
            return status switch { "bad" => w, "warn" => (w + 1) / 2, _ => 0 };
        }

        public static int Score(IEnumerable<SetupHealthItemDto> items)
            => Math.Clamp(100 - items.Sum(i => Penalty(i.Key, i.Status)), 0, 100);

        public static string Grade(int score) => score >= GoodFrom ? "good" : score >= NeedsWorkFrom ? "needs_work" : "poor";

        /// <summary>count == 0 → ok; below badAt → warn; otherwise bad.</summary>
        public static string Classify(int count, int badAt) => count <= 0 ? "ok" : count >= badAt ? "bad" : "warn";

        public static int Rank(string status) => status switch { "bad" => 0, "warn" => 1, "info" => 2, _ => 3 };

        public static List<SetupHealthItemDto> Prioritise(IEnumerable<SetupHealthItemDto> items)
            => items.OrderBy(i => Rank(i.Status)).ThenByDescending(i => Weights.GetValueOrDefault(i.Key)).ToList();

        public static List<string> Examples(IEnumerable<string?> names)
            => names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct().Take(MaxExamples).ToList();
    }
}
