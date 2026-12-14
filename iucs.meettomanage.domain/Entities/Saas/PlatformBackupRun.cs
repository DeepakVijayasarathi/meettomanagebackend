using System.ComponentModel.DataAnnotations;

namespace iucs.meettomanage.domain.Entities.Saas;

/// <summary>
/// One database-backup run (manual or scheduled). Items and log are stored as JSON so every API instance
/// shows the same progress. Only the newest runs are kept.
/// </summary>
public class PlatformBackupRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(20)] public string Trigger { get; set; } = "manual";
    [MaxLength(20)] public string Status { get; set; } = "running";   // running | success | partial | failed
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAtUtc { get; set; }
    /// <summary>Heartbeat, so a run whose process died can be recognised and closed.</summary>
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public int Total { get; set; }
    public int Done { get; set; }
    public int Ok { get; set; }
    public int Failed { get; set; }
    [MaxLength(500)] public string? Error { get; set; }
    public string ItemsJson { get; set; } = "[]";
    public string LogJson { get; set; } = "[]";
}
