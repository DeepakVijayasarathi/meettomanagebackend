using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Dto.Payouts;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// Non-teacher staff pay: fixed monthly salary (Coordinator, Relationship Manager, Admin) or
    /// a percentage of monthly collection (Admission). Teachers keep their own batch-wise/
    /// per-minute payout under /api/payouts.
    /// </summary>
    [ApiController]
    [Route("api/staff-payouts")]
    public class StaffPayoutsController : ControllerBase
    {
        private const string StaffRoles = $"{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)},{nameof(UserRole.Admin)}";

        private readonly IStaffPayoutService _staffPayoutService;

        public StaffPayoutsController(IStaffPayoutService staffPayoutService)
        {
            _staffPayoutService = staffPayoutService;
        }

        /// <summary>Every Coordinator/Relationship Manager/Admission/Admin account, for the compensation-settings screen.</summary>
        [HttpGet("eligible-staff")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<EligibleStaffDto>>> ListEligibleStaff(CancellationToken cancellationToken)
        {
            return Ok(await _staffPayoutService.ListEligibleStaffAsync(cancellationToken));
        }

        /// <summary>Sets or edits one staff member's fixed salary or collection percentage.</summary>
        [HttpPut("compensation/{userId:guid}")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<StaffCompensationSettingDto>> SetCompensation(
            Guid userId, SaveStaffCompensationRequest request, CancellationToken cancellationToken)
        {
            return Ok(await _staffPayoutService.SetCompensationAsync(userId, request, cancellationToken));
        }

        /// <summary>The caller's own current month plus every past month on record — "My Salary"/"My Earnings" for Coordinator/RM/Admission/Admin.</summary>
        [HttpGet("mine")]
        [Authorize(Roles = StaffRoles)]
        public async Task<ActionResult<StaffEarningsDto>> Mine(CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _staffPayoutService.GetEarningsAsync(userId, cancellationToken));
        }

        /// <summary>Admin/Management oversight: any one staff member's current month plus history.</summary>
        [HttpGet("{userId:guid}")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<StaffEarningsDto>> Get(Guid userId, CancellationToken cancellationToken)
        {
            return Ok(await _staffPayoutService.GetEarningsAsync(userId, cancellationToken));
        }

        /// <summary>Corrects a frozen (past-month) payout's payable amount, even after it was paid; kept in its history.</summary>
        [HttpPut("{id:guid}/amount")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<StaffPayoutDto>> Adjust(Guid id, AdjustStaffPayoutRequest request, CancellationToken cancellationToken)
        {
            return Ok(await _staffPayoutService.AdjustAsync(id, request, cancellationToken));
        }

        /// <summary>Every correction made to a frozen payout, newest first.</summary>
        [HttpGet("{id:guid}/history")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<PayoutChangeDto>>> History(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _staffPayoutService.GetHistoryAsync(id, cancellationToken));
        }

        /// <summary>Marks a frozen (past-month) payout as paid.</summary>
        [HttpPost("{id:guid}/mark-paid")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<StaffPayoutDto>> MarkPaid(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _staffPayoutService.MarkPaidAsync(id, cancellationToken));
        }
    }
}
