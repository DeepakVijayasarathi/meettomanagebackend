using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Dto.Users;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// DB-maintained permission roles (presets). Applying a role to a Sub Admin
    /// goes through PUT /api/users/{id}/permissions/preset/{name}.
    /// </summary>
    [ApiController]
    [Route("api/roles")]
    public class RolesController : ControllerBase
    {
        private readonly IRoleService _roleService;

        public RolesController(IRoleService roleService)
        {
            _roleService = roleService;
        }

        // Gated on Settings, not UserManagement: a RoleDefinition IS the permission
        // matrix other Sub Admins run on, so it's platform configuration (same category
        // as Settings/Integrations/Menus) rather than routine user-record management —
        // a Sub Admin whose job is "manage user records" must not also be able to grant
        // or edit any role's permission matrix, including one already assigned to someone
        // else, through the same claim.
        [HttpGet]
        [HasPermission(PermissionModule.Settings, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<RoleDto>>> List(CancellationToken cancellationToken)
        {
            return Ok(await _roleService.ListAsync(cancellationToken));
        }

        [HttpPost]
        [HasPermission(PermissionModule.Settings, PermissionAction.Edit)]
        public async Task<ActionResult<RoleDto>> Create(SaveRoleRequest request, CancellationToken cancellationToken)
        {
            EnsureWithinCallerGrants(request);
            var role = await _roleService.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(List), null, role);
        }

        [HttpPut("{id:guid}")]
        [HasPermission(PermissionModule.Settings, PermissionAction.Edit)]
        public async Task<ActionResult<RoleDto>> Update(Guid id, SaveRoleRequest request, CancellationToken cancellationToken)
        {
            EnsureWithinCallerGrants(request);
            return Ok(await _roleService.UpdateAsync(id, request, cancellationToken));
        }

        /// <summary>
        /// QA-AUTH ceiling check, the same rule UserService.SetPermissionsAsync applies per user:
        /// saving a role pushes its matrix to every Sub Admin assigned it (and to every Teacher/
        /// Parent/Admission account for the system roles), so a Sub Admin holding Settings:Edit
        /// could otherwise widen their OWN preset — or the teacher role, then take over a teacher —
        /// and grant themselves modules they were never given. Admins pass. The caller's claims
        /// are re-read from the database on every request (Program.cs OnTokenValidated).
        /// </summary>
        private void EnsureWithinCallerGrants(SaveRoleRequest request)
        {
            if (User.IsInRole(nameof(UserRole.Admin))) return;
            var held = User.FindAll(JwtTokenService.PermissionClaimType).Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in request.Permissions)
            {
                var wanted = new (bool On, PermissionAction Action)[]
                {
                    (p.CanView, PermissionAction.View), (p.CanCreate, PermissionAction.Create), (p.CanEdit, PermissionAction.Edit),
                    (p.CanDelete, PermissionAction.Delete), (p.CanApprove, PermissionAction.Approve),
                };
                if (wanted.Any(w => w.On && !held.Contains($"{p.Module}:{w.Action}")))
                {
                    throw new iucs.meettomanage.application.Common.Exceptions.ForbiddenException(
                        $"You can't give a role '{p.Module}' permissions you don't hold yourself.");
                }
            }
        }

        [HttpDelete("{id:guid}")]
        [HasPermission(PermissionModule.Settings, PermissionAction.Edit)]
        public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        {
            await _roleService.DeleteAsync(id, cancellationToken);
            return NoContent();
        }
    }
}
