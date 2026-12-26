using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Dto.Operations;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

[ApiController]
// Office screen only: parents hold BillingFinance/Communication View and teachers Payouts View
// for their own pages, which is not a licence to read these academy-wide lists.
[Authorize(Roles = OfficeRoles.All)]
[Route("api/growth-operations")]
public class GrowthOperationsController(IGrowthOperationsService service) : ControllerBase
{
    [HttpGet("referral-programs")][HasPermission(PermissionModule.BillingFinance, PermissionAction.View)] public async Task<IActionResult> ReferralPrograms(CancellationToken ct)=>Ok(await service.ListReferralProgramsAsync(ct));
    [HttpPost("referral-programs")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> CreateReferralProgram(SaveReferralProgramRequest r,CancellationToken ct)=>Ok(await service.SaveReferralProgramAsync(null,r,ct));
    [HttpPut("referral-programs/{id:guid}")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> UpdateReferralProgram(Guid id,SaveReferralProgramRequest r,CancellationToken ct)=>Ok(await service.SaveReferralProgramAsync(id,r,ct));
    [HttpGet("referrals")][HasPermission(PermissionModule.BillingFinance, PermissionAction.View)] public async Task<IActionResult> Referrals(CancellationToken ct)=>Ok(await service.ListReferralsAsync(ct));
    [HttpPost("referrals")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> CreateReferral(CreateReferralRequest r,CancellationToken ct)=>Ok(await service.CreateReferralAsync(r,ct));
    [HttpPost("referrals/{id:guid}/review")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Approve)] public async Task<IActionResult> ReviewReferral(Guid id,ReviewReferralRequest r,CancellationToken ct)=>Ok(await service.ReviewReferralAsync(id,r,ct));
    [HttpGet("referral-ledger")][HasPermission(PermissionModule.BillingFinance, PermissionAction.View)] public async Task<IActionResult> ReferralLedger([FromQuery]Guid? parentProfileId,CancellationToken ct)=>Ok(await service.ListReferralLedgerAsync(parentProfileId,ct));
    [HttpPost("referral-payouts")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Approve)] public async Task<IActionResult> ReferralPayout(CreateReferralPayoutRequest r,CancellationToken ct)=>Ok(await service.CreateReferralPayoutAsync(r,ct));

    [HttpGet("compensation-rules")][HasPermission(PermissionModule.Payouts, PermissionAction.View)] public async Task<IActionResult> CompensationRules(CancellationToken ct)=>Ok(await service.ListCompensationRulesAsync(ct));
    [HttpPost("compensation-rules")][HasPermission(PermissionModule.Payouts, PermissionAction.Edit)] public async Task<IActionResult> CreateCompensationRule(SaveCompensationRuleRequest r,CancellationToken ct)=>Ok(await service.SaveCompensationRuleAsync(null,r,ct));
    [HttpPut("compensation-rules/{id:guid}")][HasPermission(PermissionModule.Payouts, PermissionAction.Edit)] public async Task<IActionResult> UpdateCompensationRule(Guid id,SaveCompensationRuleRequest r,CancellationToken ct)=>Ok(await service.SaveCompensationRuleAsync(id,r,ct));

    [HttpGet("installment-plans")][HasPermission(PermissionModule.BillingFinance, PermissionAction.View)] public async Task<IActionResult> InstallmentPlans(CancellationToken ct)=>Ok(await service.ListInstallmentPlansAsync(ct));
    [HttpPost("installment-plans")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> CreateInstallmentPlan(CreateInstallmentPlanRequest r,CancellationToken ct)=>Ok(await service.CreateInstallmentPlanAsync(r,ct));
    [HttpPost("installment-plans/{id:guid}/allocate")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> AllocatePayment(Guid id,AllocatePaymentRequest r,CancellationToken ct)=>Ok(await service.AllocatePaymentAsync(id,r,ct));
    [HttpGet("settlements")][HasPermission(PermissionModule.BillingFinance, PermissionAction.View)] public async Task<IActionResult> Settlements(CancellationToken ct)=>Ok(await service.ListSettlementsAsync(ct));
    [HttpPost("settlements")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> CreateSettlement(SaveSettlementRequest r,CancellationToken ct)=>Ok(await service.SaveSettlementAsync(null,r,ct));
    [HttpPut("settlements/{id:guid}")][HasPermission(PermissionModule.BillingFinance, PermissionAction.Edit)] public async Task<IActionResult> UpdateSettlement(Guid id,SaveSettlementRequest r,CancellationToken ct)=>Ok(await service.SaveSettlementAsync(id,r,ct));

    [HttpGet("curriculum/{courseId:guid}")][HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.View)] public async Task<IActionResult> Curriculum(Guid courseId,CancellationToken ct)=>Ok(await service.ListCurriculumAsync(courseId,ct));
    [HttpPost("curriculum")][HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)] public async Task<IActionResult> CreateCurriculum(SaveCurriculumItemRequest r,CancellationToken ct)=>Ok(await service.SaveCurriculumItemAsync(null,r,ct));
    [HttpPut("curriculum/{id:guid}")][HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)] public async Task<IActionResult> UpdateCurriculum(Guid id,SaveCurriculumItemRequest r,CancellationToken ct)=>Ok(await service.SaveCurriculumItemAsync(id,r,ct));
    [HttpGet("progress/{childId:guid}")][HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.View)] public async Task<IActionResult> Progress(Guid childId,CancellationToken ct)=>Ok(await service.ListProgressAsync(childId,ct));
    [HttpPut("progress")][HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)] public async Task<IActionResult> SaveProgress(SaveStudentProgressRequest r,CancellationToken ct)=>Ok(await service.SaveProgressAsync(r,Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),ct));

    [HttpGet("admission-campaigns")][HasPermission(PermissionModule.Communication, PermissionAction.View)] public async Task<IActionResult> Campaigns(CancellationToken ct)=>Ok(await service.ListCampaignsAsync(ct));
    [HttpPost("admission-campaigns")][HasPermission(PermissionModule.Communication, PermissionAction.Edit)] public async Task<IActionResult> CreateCampaign(SaveAdmissionCampaignRequest r,CancellationToken ct)=>Ok(await service.SaveCampaignAsync(null,r,ct));
    [HttpPut("admission-campaigns/{id:guid}")][HasPermission(PermissionModule.Communication, PermissionAction.Edit)] public async Task<IActionResult> UpdateCampaign(Guid id,SaveAdmissionCampaignRequest r,CancellationToken ct)=>Ok(await service.SaveCampaignAsync(id,r,ct));
    [HttpPost("admission-campaigns/{id:guid}/queue")][HasPermission(PermissionModule.Communication, PermissionAction.Edit)] public async Task<IActionResult> QueueCampaign(Guid id,CancellationToken ct)=>Ok(new{queued=await service.QueueCampaignRecipientsAsync(id,ct)});
}
