using System.ComponentModel.DataAnnotations;

namespace iucs.meettomanage.domain.Entities.Saas;

/// <summary>
/// A game in the platform-wide Learning Game Centre catalogue. Operators manage these once and every
/// academy sees the active ones. <see cref="ContentJson"/> holds the rounds (type "choice") or the
/// target numbers (type "abacus"); the API validates its shape before saving.
/// </summary>
public class LearningGame
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(60)] public string Slug { get; set; } = null!;
    [MaxLength(120)] public string Title { get; set; } = null!;
    [MaxLength(400)] public string Description { get; set; } = "";
    /// <summary>Phonics, Grammar, English or Abacus.</summary>
    [MaxLength(24)] public string Category { get; set; } = "Phonics";
    [MaxLength(40)] public string AgeLabel { get; set; } = "";
    [MaxLength(40)] public string DurationLabel { get; set; } = "";
    [MaxLength(80)] public string Skill { get; set; } = "";
    /// <summary>"choice" (pick the right answer) or "abacus" (build a number with beads).</summary>
    [MaxLength(16)] public string GameType { get; set; } = "choice";
    public string ContentJson { get; set; } = "{}";
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
