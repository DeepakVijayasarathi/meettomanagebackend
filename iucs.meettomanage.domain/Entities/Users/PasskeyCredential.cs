using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Users;

/// <summary>A device's fingerprint / face sign-in key. Only the public key is stored; the biometric never leaves the device.</summary>
[Index(nameof(CredentialId), IsUnique = true)]
[Index(nameof(UserId))]
public sealed class PasskeyCredential : BaseEntity
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    [MaxLength(1400)] public string CredentialId { get; set; } = null!;
    public byte[] PublicKey { get; set; } = null!;
    public long SignCount { get; set; }
    /// <summary>Hash of the PIN hash at enrolment: changing or resetting the PIN retires the passkey.</summary>
    [MaxLength(64)] public string PinStamp { get; set; } = null!;
    /// <summary>"Chrome on Android" style label from the browser at enrolment. Null for keys made before it was recorded.</summary>
    [MaxLength(100)] public string? DeviceName { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
}
