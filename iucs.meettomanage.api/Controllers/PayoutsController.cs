using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Dto.Payouts;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    [ApiController]
    [Route("api/payouts")]
    public class PayoutsController : ControllerBase
    {
        private readonly IPayoutService _payoutService;

        public PayoutsController(IPayoutService payoutService)
        {
            _payoutService = payoutService;
        }

        /// <summary>Visibility rule: admin (or a sub-admin role granted the Payouts module) sees all payouts.</summary>
        [HttpGet]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<PayoutDto>>> List(
            [FromQuery] int? year,
            [FromQuery] int? month,
            [FromQuery] Guid? teacherProfileId,
            CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.ListAsync(year, month, teacherProfileId, cancellationToken));
        }

        /// <summary>Visibility rule: a teacher sees only their own payouts.</summary>
        [HttpGet("mine")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("payout")]
        public async Task<ActionResult<IReadOnlyList<PayoutDto>>> Mine(CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _payoutService.ListForTeacherUserAsync(userId, cancellationToken));
        }

        /// <summary>"My Earnings": batch-wise breakdown (rate per class, classes taken, total) for one month, defaulting to the current month.</summary>
        [HttpGet("mine/summary")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("payout")]
        public async Task<ActionResult<TeacherEarningsSummaryDto>> MineSummary(
            [FromQuery] int? year, [FromQuery] int? month, CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _payoutService.GetMyEarningsSummaryAsync(userId, year, month, cancellationToken));
        }

        /// <summary>Adds a manual addition (positive) or deduction (negative) line to a payout, in any status.</summary>
        [HttpPost("{id:guid}/items")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<PayoutDto>> AddItem(
            Guid id,
            AddPayoutItemRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.AddItemAsync(id, request, cancellationToken));
        }

        /// <summary>Every manual correction made to a payout, newest first.</summary>
        [HttpGet("{id:guid}/history")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<PayoutChangeDto>>> History(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.GetHistoryAsync(id, cancellationToken));
        }

        /// <summary>Admin correction to one accrued line item -- the only way to act on a RequiresReview flag. Allowed after finalizing too; every correction is kept in the payout's history.</summary>
        [HttpPut("{id:guid}/items/{itemId:guid}")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<PayoutDto>> AdjustItem(
            Guid id,
            Guid itemId,
            AdjustPayoutItemRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.AdjustItemAsync(id, itemId, request, cancellationToken));
        }

        /// <summary>
        /// Payout Approvals (Admin + Management dashboards): classes that ran shorter than
        /// scheduled, waiting for a decision (pending=true) or already decided (pending=false).
        /// </summary>
        [HttpGet("approvals")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<PayoutApprovalDto>>> ListApprovals(
            [FromQuery] bool pending = true,
            CancellationToken cancellationToken = default)
        {
            return Ok(await _payoutService.ListApprovalsAsync(pending, cancellationToken));
        }

        /// <summary>The recordings of the class behind an approval row, so the reviewer can watch it before deciding.</summary>
        [HttpGet("approvals/{itemId:guid}/recordings")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<SessionRecordingDto>>> ListApprovalRecordings(
            Guid itemId,
            CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.ListApprovalRecordingsAsync(itemId, cancellationToken));
        }

        /// <summary>Approve a short class for full payout, partial payout, or reject it.</summary>
        [HttpPost("approvals/{itemId:guid}/decide")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Approve)]
        public async Task<ActionResult<PayoutApprovalDto>> DecideApproval(
            Guid itemId,
            DecidePayoutApprovalRequest request,
            CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _payoutService.DecideApprovalAsync(itemId, userId, request, cancellationToken));
        }

        /// <summary>Locks the month's total and emails the statement to the teacher.</summary>
        [HttpPost("{id:guid}/finalize")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Approve)]
        public async Task<ActionResult<PayoutDto>> Finalize(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.FinalizeAsync(id, cancellationToken));
        }

        [HttpPost("{id:guid}/mark-paid")]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<PayoutDto>> MarkPaid(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.MarkPaidAsync(id, cancellationToken));
        }
    }

    [ApiController]
    [Route("api/payout-rates")]
    public class PayoutRatesController : ControllerBase
    {
        private readonly IPayoutService _payoutService;

        public PayoutRatesController(IPayoutService payoutService)
        {
            _payoutService = payoutService;
        }

        [HttpGet]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<PayoutRateDto>>> List(
            [FromQuery] Guid? teacherProfileId,
            CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.ListRatesAsync(teacherProfileId, cancellationToken));
        }

        /// <summary>Configurable per-session rate by teacher and class duration.</summary>
        [HttpPost]
        [Authorize(Roles = OfficeRoles.All)]
        [HasPermission(PermissionModule.Payouts, PermissionAction.Edit)]
        public async Task<ActionResult<PayoutRateDto>> SetRate(
            SavePayoutRateRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _payoutService.SetRateAsync(request, cancellationToken));
        }
    }
}
