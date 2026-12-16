using iucs.meettomanage.application.Dto.Auth;
using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.application.Services
{
    public interface IAuthService
    {
        Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);

        /// <summary>Signs in a user whose passkey was just verified; lockout, deactivation and two-step rules still apply.</summary>
        Task<LoginResponse> LoginVerifiedUserAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Second step for accounts with two-step sign-in: exchanges the login challenge and a code for a session.</summary>
        Task<LoginResponse> CompleteTwoFactorLoginAsync(CompleteTwoFactorLoginRequest request, CancellationToken cancellationToken = default);

        Task<TwoFactorStatusDto> GetTwoFactorStatusAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Creates a new authenticator secret (not yet active) and returns it for the QR code.</summary>
        Task<TwoFactorSetupDto> BeginTwoFactorSetupAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Turns two-step sign-in on once a code from the new secret checks out; returns one-time recovery codes.</summary>
        Task<TwoFactorRecoveryCodesDto> EnableTwoFactorAsync(Guid userId, string code, CancellationToken cancellationToken = default);

        Task DisableTwoFactorAsync(Guid userId, string code, CancellationToken cancellationToken = default);

        /// <summary>Lets an admin clear another user's two-step sign-in after they lose their device and codes.</summary>
        Task ResetTwoFactorAsync(Guid actorUserId, Guid userId, CancellationToken cancellationToken = default);

        Task<LoginResponse> GetCurrentUserAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Starts a read-only "view as parent" session (see <see cref="Common.ViewAsParent"/>):
        /// returns a short-lived token that opens the parent's portal as them. Parent accounts
        /// only; audit-logged under <paramref name="actorUserId"/>. The caller's permission to do
        /// this is checked by the controller.
        /// </summary>
        Task<LoginResponse> StartViewAsParentAsync(Guid actorUserId, Guid parentUserId, CancellationToken cancellationToken = default);

        /// <summary>/auth/me for a view-as session: same read-only token, same original expiry.</summary>
        Task<LoginResponse> GetViewAsCurrentUserAsync(Guid parentUserId, Guid actorUserId, DateTime expiresAtUtc, CancellationToken cancellationToken = default);

        /// <summary>Records that the staff member closed their view-as session.</summary>
        Task EndViewAsParentAsync(Guid parentUserId, CancellationToken cancellationToken = default);

        /// <summary>
        /// The account's current role/status/permissions, read fresh from the database —
        /// deliberately not from anything baked into a JWT at login. Backs the per-request
        /// re-check in Program.cs's OnTokenValidated: a permission or role change (or a
        /// deactivation) now takes effect on that account's very next request instead of
        /// waiting for its token to expire or for the user to log in again.
        /// </summary>
        Task<CurrentAccessSnapshot?> GetCurrentAccessAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Emails a one-time reset link if the address/mobile number has an account.
        /// Throws <see cref="Common.Exceptions.NotFoundException"/> when it doesn't.
        /// </summary>
        Task RequestPinResetAsync(ForgotPinRequest request, CancellationToken cancellationToken = default);

        /// <summary>Redeems a reset-link token: sets the new PIN and burns the token.</summary>
        Task ResetPinAsync(ResetPinRequest request, CancellationToken cancellationToken = default);

        /// <summary>The signed-in user sets a new PIN after confirming their current one (any role, Admin included).</summary>
        Task ChangePinAsync(Guid userId, ChangePinRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// Self-service account deletion for a Parent (required by Google Play and the App Store for
        /// any app that creates accounts). Verifies the PIN, then permanently deletes the parent, their
        /// children and everything that is theirs through the same audited path staff use, so every
        /// removed row is snapshotted to the deletion log first.
        /// </summary>
        Task DeleteOwnAccountAsync(Guid userId, DeleteAccountRequest request, CancellationToken cancellationToken = default);
    }
}
