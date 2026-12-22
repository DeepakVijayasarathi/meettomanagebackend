using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Dto.Billing;
using iucs.meettomanage.application.Dto.Enrollment;
using iucs.meettomanage.application.Dto.Portal;
using iucs.meettomanage.application.Dto.Resources;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>Everything the signed-in parent's unified dashboard needs.</summary>
    [ApiController]
    [Route("api/parent-portal")]
    [Authorize(Roles = nameof(UserRole.Parent))]
    public class ParentPortalController : ControllerBase
    {
        private readonly IParentPortalService _parentPortal;
        private readonly IEnrollmentService _enrollmentService;
        private readonly IIntegrationService _integrationService;
        private readonly IChildSchedulePreferenceService _schedulePreferences;

        public ParentPortalController(
            IParentPortalService parentPortal,
            IEnrollmentService enrollmentService,
            IIntegrationService integrationService,
            IChildSchedulePreferenceService schedulePreferences)
        {
            _parentPortal = parentPortal;
            _enrollmentService = enrollmentService;
            _integrationService = integrationService;
            _schedulePreferences = schedulePreferences;
        }

        [HttpGet("dashboard")]
        public async Task<ActionResult<ParentDashboardDto>> Dashboard(CancellationToken cancellationToken)
        {
            return Ok(await _parentPortal.GetDashboardAsync(UserId(), cancellationToken));
        }

        [HttpGet("children")]
        public async Task<ActionResult<IReadOnlyList<ChildDto>>> Children(CancellationToken cancellationToken)
        {
            return Ok(await _enrollmentService.ListChildrenForParentUserAsync(UserId(), cancellationToken));
        }

        /// <summary>A child's details + preferred class schedule (pre-filled with what the centre already has).</summary>
        [HttpGet("children/{childId:guid}/schedule-preference")]
        [AcademyFeaturePath("schedule")]
        public async Task<ActionResult<ChildSchedulePreferenceDto>> GetSchedulePreference(Guid childId, CancellationToken cancellationToken)
        {
            return Ok(await _schedulePreferences.GetForParentAsync(UserId(), childId, cancellationToken));
        }

        [HttpPut("children/{childId:guid}/schedule-preference")]
        [AcademyFeaturePath("schedule")]
        public async Task<ActionResult<ChildSchedulePreferenceDto>> SaveSchedulePreference(
            Guid childId, SaveChildSchedulePreferenceRequest request, CancellationToken cancellationToken)
        {
            return Ok(await _schedulePreferences.SaveForParentAsync(UserId(), childId, request, cancellationToken));
        }

        /// <summary>A parent's own child's stars and earned badges (never other children).</summary>
        [HttpGet("children/{childId:guid}/rewards")]
        public async Task<ActionResult<ChildRewardsDto>> ChildRewards(
            Guid childId,
            [FromServices] IGamificationService gamification,
            CancellationToken cancellationToken)
        {
            return Ok(await gamification.GetChildRewardsAsync(UserId(), childId, cancellationToken));
        }

        [HttpGet("schedule")]
        [AcademyFeaturePath("schedule")]
        public async Task<ActionResult<IReadOnlyList<ClassSessionDto>>> Schedule(
            [FromQuery] DateTime fromUtc,
            [FromQuery] DateTime toUtc,
            CancellationToken cancellationToken)
        {
            return Ok(await _parentPortal.GetScheduleAsync(UserId(), fromUtc, toUtc, cancellationToken));
        }

        /// <summary>Granted resources; returns 400 with the Pay Now message while fee-suspended.</summary>
        [HttpGet("resources")]
        [AcademyFeaturePath("resources")]
        public async Task<ActionResult<IReadOnlyList<ResourceDto>>> Resources(CancellationToken cancellationToken)
        {
            return Ok(await _parentPortal.GetResourcesAsync(UserId(), cancellationToken));
        }

        [HttpGet("invoices")]
        public async Task<ActionResult<IReadOnlyList<InvoiceDto>>> Invoices(CancellationToken cancellationToken)
        {
            return Ok(await _parentPortal.GetInvoicesAsync(UserId(), cancellationToken));
        }

        /// <summary>Whether the Terms and Conditions still need accepting -- only before a parent's first payment.</summary>
        [HttpGet("terms-status")]
        public async Task<ActionResult<TermsStatusDto>> TermsStatus(CancellationToken cancellationToken)
        {
            return Ok(new TermsStatusDto { Required = await _parentPortal.IsTermsAcceptanceRequiredAsync(UserId(), cancellationToken) });
        }

        [HttpPost("terms/accept")]
        public async Task<IActionResult> AcceptTerms(CancellationToken cancellationToken)
        {
            await _parentPortal.AcceptTermsAsync(UserId(), cancellationToken);
            return NoContent();
        }

        /// <summary>Enabled payment methods (gateways + Cash) for the Pay Now popup, from Settings → Integrations.</summary>
        [HttpGet("payment-methods")]
        public async Task<ActionResult<IReadOnlyList<PaymentMethodOptionDto>>> PaymentMethods(CancellationToken cancellationToken)
        {
            return Ok(await _integrationService.GetEnabledPaymentMethodsAsync(cancellationToken));
        }

        /// <summary>
        /// Downloadable invoice for the parent (ownership-checked): the same "Bill of Supply"
        /// PDF the admin side generates — was previously its own separate, unbranded HTML
        /// document with a generic "Meet to Manage" placeholder header, matching neither the
        /// org's real invoice design nor the admin-facing PDF.
        /// </summary>
        [HttpGet("invoices/{id:guid}/download")]
        public async Task<IActionResult> DownloadInvoice(
            Guid id,
            [FromServices] IBillingService billingService,
            CancellationToken cancellationToken)
        {
            var (content, fileName) = await billingService.GenerateParentInvoicePdfAsync(UserId(), id, cancellationToken);
            return File(content, "application/pdf", fileName);
        }

        /// <summary>
        /// Pay Now: "cash" records a pending intent for admin confirmation; a gateway key
        /// returns a checkout URL whose webhook settles the invoice automatically.
        /// </summary>
        [HttpPost("invoices/{id:guid}/pay")]
        public async Task<ActionResult<ParentPaymentResultDto>> PayInvoice(
            Guid id,
            InitiateParentPaymentRequest request,
            [FromServices] IBillingService billingService,
            CancellationToken cancellationToken)
        {
            return Ok(await billingService.InitiateParentPaymentAsync(UserId(), id, request, cancellationToken));
        }

        /// <summary>
        /// Pay Now, in-page variant: creates a gateway order and returns what the Razorpay
        /// popup (checkout.js) needs, so the payer completes payment without leaving the page.
        /// </summary>
        [HttpPost("invoices/{id:guid}/checkout")]
        public async Task<ActionResult<InlineCheckoutDto>> StartInlineCheckout(
            Guid id,
            InitiateParentPaymentRequest request,
            [FromServices] IBillingService billingService,
            CancellationToken cancellationToken)
        {
            return Ok(await billingService.StartParentInlineCheckoutAsync(UserId(), id, request, cancellationToken));
        }

        /// <summary>
        /// Settles an in-page checkout from the popup's success proof (order id, payment id,
        /// signature) after server-side signature verification. Returns the refreshed invoice
        /// so the UI flips to Paid immediately.
        /// </summary>
        [HttpPost("invoices/{id:guid}/checkout/verify")]
        public async Task<ActionResult<InvoiceDto>> VerifyInlineCheckout(
            Guid id,
            VerifyInlineCheckoutRequest request,
            [FromServices] IBillingService billingService,
            CancellationToken cancellationToken)
        {
            return Ok(await billingService.VerifyParentInlineCheckoutAsync(UserId(), id, request, cancellationToken));
        }

        /// <summary>
        /// After returning from the gateway checkout, asks the gateway directly whether the
        /// link is paid and settles the invoice if so — no webhook required. Returns the
        /// refreshed invoice so the UI can flip to Paid.
        /// </summary>
        [HttpPost("invoices/{id:guid}/refresh-payment")]
        public async Task<ActionResult<InvoiceDto>> RefreshPayment(
            Guid id,
            [FromServices] IBillingService billingService,
            CancellationToken cancellationToken)
        {
            return Ok(await billingService.ReconcileInvoicePaymentAsync(UserId(), id, cancellationToken));
        }

        /// <summary>Non-expired recordings for a session, once the caller's own child is confirmed enrolled in its batch.</summary>
        [HttpGet("sessions/{sessionId:guid}/recordings")]
        [AcademyFeaturePath("recordings")]
        public async Task<ActionResult<IReadOnlyList<SessionRecordingDto>>> SessionRecordings(
            Guid sessionId,
            CancellationToken cancellationToken)
        {
            return Ok(await _parentPortal.GetRecordingsAsync(UserId(), sessionId, cancellationToken));
        }

        /// <summary>Every non-expired recording across every one of the caller's children's
        /// batches in one call — replaces having to fetch the schedule then call the
        /// per-session endpoint above once for every completed session (the N+1 shape already
        /// found and fixed on the admin and teacher Recordings pages).</summary>
        [HttpGet("recordings")]
        [AcademyFeaturePath("recordings")]
        public async Task<ActionResult<IReadOnlyList<ParentRecordingDto>>> MyRecordings(CancellationToken cancellationToken)
        {
            return Ok(await _parentPortal.GetMyRecordingsAsync(UserId(), cancellationToken));
        }

        /// <summary>
        /// A short-lived link to watch a shared resource (e.g. a sold recording) in the browser. Grant-
        /// and suspension-checked like a download, but view-only: the link is inline and the portal
        /// player has no download button. Video bytes come straight from object storage.
        /// </summary>
        [HttpGet("resources/{id:guid}/play")]
        [AcademyFeaturePath("resources")]
        public async Task<ActionResult<ResourcePlaybackDto>> PlayResource(
            Guid id,
            [FromServices] IResourceService resourceService,
            [FromServices] application.Common.Interfaces.IDirectUploadStorage directUploads,
            CancellationToken cancellationToken)
        {
            await _parentPortal.GetResourceForViewAsync(UserId(), id, cancellationToken);
            var resource = await resourceService.GetForDownloadAsync(id, cancellationToken); // also audits the access
            // Video/audio: long enough to watch a whole recording -- the player keeps fetching byte ranges
            // with this same link (seeking, buffering) and nothing refreshes it, so at 30 minutes a long
            // video stopped mid-way. Documents and images are opened once, so their link is short-lived
            // (a forwarded copy stops working quickly). Still view-only and tied to this one file.
            var validFor = application.Common.ResourceLinkLifetime.For(resource.MimeType);
            // A class recording filed into Resources by reference keeps the recording's own
            // https URL as its file location — nothing to presign, play it as-is.
            var isExternal = Uri.TryCreate(resource.FileUrl, UriKind.Absolute, out var external)
                && (external.Scheme == Uri.UriSchemeHttps || external.Scheme == Uri.UriSchemeHttp);
            return Ok(new ResourcePlaybackDto
            {
                Url = isExternal ? resource.FileUrl : directUploads.GetReadUrl(resource.FileUrl, validFor, resource.MimeType),
                MimeType = resource.MimeType,
                ExpiresAtUtc = DateTime.UtcNow.Add(validFor),
            });
        }

        /// <summary>Grant-checked worksheet download (books stay view-only).</summary>
        [HttpGet("resources/{id:guid}/download")]
        [AcademyFeaturePath("resources")]
        public async Task<IActionResult> DownloadResource(
            Guid id,
            [FromServices] IResourceService resourceService,
            [FromServices] application.Common.Interfaces.IFileStorage fileStorage,
            CancellationToken cancellationToken)
        {
            await _parentPortal.GetResourceForDownloadAsync(UserId(), id, cancellationToken);

            var resource = await resourceService.GetForDownloadAsync(id, cancellationToken);
            var stream = await fileStorage.OpenReadAsync(resource.FileUrl, cancellationToken);
            if (stream is null)
            {
                return NotFound();
            }

            var mimeType = string.IsNullOrWhiteSpace(resource.MimeType) ? "application/octet-stream" : resource.MimeType;
            return File(stream, mimeType, $"{resource.Title}{Path.GetExtension(resource.FileUrl)}");
        }

        private Guid UserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    }
}
