using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Common
{
    /// <summary>
    /// Guards the "account takeover" actions on someone else's account — editing their login
    /// email, resetting/resending/revealing their PIN, clearing their two-step sign-in. A routine
    /// UserManagement:Edit grant must not let a Sub Admin seize an account that holds more power
    /// than they do:
    /// <list type="bullet">
    ///   <item>an Admin account can only be handled by another Admin;</item>
    ///   <item>a Sub Admin account only by an Admin, or by a Sub Admin who already holds every grant
    ///   the target has (otherwise: change the target's email, then Forgot PIN, and log in with
    ///   permissions the caller was never given).</item>
    /// </list>
    /// Parents, teachers and admission staff stay manageable by anyone holding the endpoint's permission.
    /// </summary>
    public static class CredentialActionGuard
    {
        public static async Task EnsureCanManageAsync(IUnitOfWork unitOfWork, Guid actorUserId, Guid targetUserId, CancellationToken cancellationToken = default)
        {
            if (actorUserId == targetUserId) return;

            var users = unitOfWork.Repository<User>().Query();
            var target = await users.Where(u => u.Id == targetUserId).Select(u => new { u.Role }).FirstOrDefaultAsync(cancellationToken);
            // Unknown target: let the action itself produce its normal 404.
            if (target is null || target.Role is not (UserRole.Admin or UserRole.SubAdmin)) return;

            var actor = await users.Where(u => u.Id == actorUserId).Select(u => new { u.Role }).FirstOrDefaultAsync(cancellationToken)
                ?? throw new ForbiddenException("You don't have access to change this account.");
            if (actor.Role == UserRole.Admin) return;

            if (target.Role == UserRole.Admin)
                throw new ForbiddenException("Only an Admin can change another Admin's sign-in details.");

            var grants = unitOfWork.Repository<SubAdminPermission>().Query();
            var actorGrants = await grants.Where(p => p.UserId == actorUserId).ToListAsync(cancellationToken);
            var targetGrants = await grants.Where(p => p.UserId == targetUserId).ToListAsync(cancellationToken);
            var held = actorGrants.ToDictionary(p => p.Module, StringComparer.OrdinalIgnoreCase);

            static bool Exceeds(bool wanted, bool has) => wanted && !has;
            foreach (var grant in targetGrants)
            {
                held.TryGetValue(grant.Module, out var mine);
                if (Exceeds(grant.CanView, mine?.CanView ?? false) || Exceeds(grant.CanCreate, mine?.CanCreate ?? false)
                    || Exceeds(grant.CanEdit, mine?.CanEdit ?? false) || Exceeds(grant.CanDelete, mine?.CanDelete ?? false)
                    || Exceeds(grant.CanApprove, mine?.CanApprove ?? false))
                {
                    throw new ForbiddenException("This account has access you don't hold, so only an Admin can change its sign-in details.");
                }
            }
        }
    }
}
