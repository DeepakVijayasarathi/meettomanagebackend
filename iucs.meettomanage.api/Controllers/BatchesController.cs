using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Dto.Batches;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    [ApiController]
    [Route("api/batches")]
    public class BatchesController : ControllerBase
    {
        private readonly IBatchService _batchService;
        private readonly ISessionService _sessionService;

        public BatchesController(IBatchService batchService, ISessionService sessionService)
        {
            _batchService = batchService;
            _sessionService = sessionService;
        }

        [HttpGet]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<BatchDto>>> List(
            [FromQuery] BatchStatus? status,
            CancellationToken cancellationToken)
        {
            return Ok(await _batchService.ListAsync(status, cancellationToken));
        }

        [HttpGet("{id:guid}")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.View)]
        public async Task<ActionResult<BatchDto>> Get(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _batchService.GetAsync(id, cancellationToken));
        }

        [HttpPost]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Create)]
        public async Task<ActionResult<BatchDto>> Create(SaveBatchRequest request, CancellationToken cancellationToken)
        {
            var batch = await _batchService.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = batch.Id }, batch);
        }

        [HttpPut("{id:guid}")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)]
        public async Task<ActionResult<BatchDto>> Update(Guid id, SaveBatchRequest request, CancellationToken cancellationToken)
        {
            return Ok(await _batchService.UpdateAsync(id, request, cancellationToken));
        }

        /// <summary>Soft-deletes the batch — refused while it still has an active student (withdraw them, or move them to another batch, first).</summary>
        [HttpDelete("{id:guid}")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Delete)]
        public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        {
            await _batchService.DeleteAsync(id, cancellationToken);
            return NoContent();
        }

        /// <summary>Dry run of generate-schedule: the sessions it would create and the existing ones it would skip.</summary>
        [HttpPost("{id:guid}/generate-schedule/preview")]
        [HasPermission(PermissionModule.SessionCalendarManagement, PermissionAction.Create)]
        public async Task<ActionResult<GenerateSchedulePreviewDto>> PreviewGenerateSchedule(
            Guid id,
            GenerateScheduleRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _sessionService.PreviewGenerateScheduleAsync(id, request, cancellationToken));
        }

        /// <summary>Automated scheduling: places every course session on the chosen weekdays, skipping holidays.</summary>
        [HttpPost("{id:guid}/generate-schedule")]
        [HasPermission(PermissionModule.SessionCalendarManagement, PermissionAction.Create)]
        public async Task<ActionResult<IReadOnlyList<ClassSessionDto>>> GenerateSchedule(
            Guid id,
            GenerateScheduleRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _sessionService.GenerateScheduleAsync(id, request, cancellationToken));
        }

        /// <summary>
        /// Edits a batch's already-generated schedule from now on (new weekday/time pattern
        /// and/or remaining session count) — the "Manage" dialog's answer to a schedule that
        /// already has sessions, where GenerateSchedule above refuses to run. Only still-upcoming
        /// sessions are touched; anything already completed/in progress is untouched.
        /// </summary>
        /// <summary>
        /// Cancels all of the batch's upcoming classes at once, keeping the batch, its students and
        /// its history — the alternative to deleting and recreating a batch to change its schedule.
        /// A fresh schedule can then be generated from Manage.
        /// </summary>
        [HttpPost("{id:guid}/cancel-upcoming")]
        [HasPermission(PermissionModule.SessionCalendarManagement, PermissionAction.Edit)]
        public async Task<ActionResult<object>> CancelUpcoming(Guid id, CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            var cancelled = await _batchService.CancelUpcomingSessionsAsync(id, userId, cancellationToken);
            return Ok(new { cancelled });
        }

        [HttpPut("{id:guid}/schedule")]
        [HasPermission(PermissionModule.SessionCalendarManagement, PermissionAction.Edit)]
        public async Task<ActionResult<IReadOnlyList<ClassSessionDto>>> UpdateFutureSchedule(
            Guid id,
            UpdateFutureScheduleRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _sessionService.UpdateFutureScheduleAsync(id, request, cancellationToken));
        }

        /// <summary>
        /// One-time data repair for batches reassigned before UpdateAsync's teacher-reassignment
        /// cascade existed: moves any still-undelivered ClassSession that's out of sync with its
        /// own batch's current teacher onto that teacher. Safe to call repeatedly.
        /// </summary>
        [HttpPost("reconcile-stale-teachers")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)]
        public async Task<ActionResult<ReconcileStaleSessionTeachersResultDto>> ReconcileStaleTeachers(
            CancellationToken cancellationToken)
        {
            return Ok(await _batchService.ReconcileStaleSessionTeachersAsync(cancellationToken));
        }

        /// <summary>
        /// One-time data repair for batches whose duration was edited before UpdateAsync's
        /// duration cascade existed: corrects any still-undelivered ClassSession whose real
        /// length is out of sync with its own batch's current effective duration. Safe to call
        /// repeatedly.
        /// </summary>
        [HttpPost("reconcile-stale-durations")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)]
        public async Task<ActionResult<ReconcileStaleSessionDurationsResultDto>> ReconcileStaleDurations(
            CancellationToken cancellationToken)
        {
            return Ok(await _batchService.ReconcileStaleSessionDurationsAsync(cancellationToken));
        }

        [HttpPut("{id:guid}/status")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)]
        public async Task<ActionResult<BatchDto>> SetStatus(
            Guid id,
            UpdateBatchStatusRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _batchService.SetStatusAsync(id, request.Status, cancellationToken));
        }

        /// <summary>The batch's current student roster (WBS p.17 "Assign Students").</summary>
        [HttpGet("{id:guid}/enrollments")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<BatchStudentDto>>> ListEnrollments(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _batchService.ListEnrollmentsAsync(id, cancellationToken));
        }

        /// <summary>Active, approved children not yet in this batch — candidates for the assign picker.</summary>
        [HttpGet("{id:guid}/unassigned-students")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<UnassignedChildDto>>> ListUnassigned(Guid id, CancellationToken cancellationToken)
        {
            return Ok(await _batchService.ListUnassignedStudentsAsync(id, cancellationToken));
        }

        /// <summary>A teacher's own "My Students" roster — see TeacherStudentDto's own doc
        /// comment for the feedback this answers. Same "mine" shape as SessionsController's
        /// mine/recordings: caller identity from the token, not a route parameter.</summary>
        [HttpGet("mine/students")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("classes")]
        public async Task<ActionResult<IReadOnlyList<TeacherStudentDto>>> ListMyStudents(CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _batchService.ListMyStudentsAsync(userId, cancellationToken));
        }

        /// <summary>Places a child in the batch (rejected once the batch is at capacity).</summary>
        [HttpPost("{id:guid}/enrollments")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)]
        public async Task<ActionResult<BatchStudentDto>> AssignStudent(
            Guid id,
            AssignStudentRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _batchService.AssignStudentAsync(id, request.ChildId, cancellationToken));
        }

        /// <summary>Withdraws a child from the batch, freeing a seat.</summary>
        [HttpDelete("{id:guid}/enrollments/{childId:guid}")]
        [HasPermission(PermissionModule.CourseBatchManagement, PermissionAction.Edit)]
        public async Task<IActionResult> RemoveStudent(Guid id, Guid childId, CancellationToken cancellationToken)
        {
            await _batchService.RemoveStudentAsync(id, childId, cancellationToken);
            return NoContent();
        }
    }
}
