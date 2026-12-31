using System.Text.Json;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Billing;
using iucs.meettomanage.application.Dto.Common;
using iucs.meettomanage.application.Dto.Enrollment;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public class EnrollmentService : IEnrollmentService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuditLogService _auditLog;
        private readonly IBillingService _billingService;
        private readonly IBatchService _batchService;
        private readonly IBulkFileReader _bulkFileReader;
        private readonly INotificationService _notifications;

        public EnrollmentService(
            IUnitOfWork unitOfWork,
            IAuditLogService auditLog,
            IBillingService billingService,
            IBatchService batchService,
            IBulkFileReader bulkFileReader,
            INotificationService notifications)
        {
            _notifications = notifications;
            _unitOfWork = unitOfWork;
            _auditLog = auditLog;
            _billingService = billingService;
            _batchService = batchService;
            _bulkFileReader = bulkFileReader;
        }

        /// <summary>
        /// Answer keys the admin review screen is actually built around (docs/ENROLLMENT_FORM_FIELDS.md
        /// marks all four required) — display name, age and course all come straight from these.
        /// The wizard already enforces this client-side, but that's only ever a UX nicety: nothing
        /// stopped a direct API call from posting "{}" and landing a form the review queue can't
        /// meaningfully show (blank name, "Age 0", no course) or even approve into a real child
        /// record with any accuracy. Enforcing it here closes that off for every caller, not just
        /// the wizard.
        /// </summary>
        /// <summary>A missing date binds to 0001-01-01; anything before this is a typo/placeholder, not a birth date.</summary>
        public static readonly DateOnly MinimumDateOfBirth = new(1900, 1, 1);

        private static readonly string[] RequiredFormFields = ["childName", "dob", "grade", "courseInterest"];

        public async Task<EnrollmentFormDto> SubmitAsync(
            Guid parentUserId,
            SubmitEnrollmentFormRequest request,
            CancellationToken cancellationToken = default)
        {
            ValidateRequiredFields(request.FormDataJson, await RequiredOnSubmitAsync(cancellationToken));

            var parent = await GetParentAsync(parentUserId, cancellationToken);

            // Details for a child who already exists (created by the admission counselor at
            // enrollment): the family used to send the preferred schedule etc. over WhatsApp.
            // One open form per child -- resubmitting edits it in place until staff approve it.
            if (request.ChildId is { } existingChildId)
            {
                var ownsChild = await _unitOfWork.Repository<Child>()
                    .ExistsAsync(c => c.Id == existingChildId && c.ParentProfileId == parent.Id, cancellationToken);
                if (!ownsChild)
                {
                    throw new NotFoundException(nameof(Child), existingChildId);
                }

                var childForm = await _unitOfWork.Repository<EnrollmentForm>().FirstOrDefaultAsync(
                    f => f.ParentProfileId == parent.Id && f.ChildId == existingChildId && f.Status != EnrollmentFormStatus.Approved,
                    cancellationToken);
                if (childForm is null)
                {
                    childForm = new EnrollmentForm { ParentProfileId = parent.Id, ChildId = existingChildId };
                    await _unitOfWork.Repository<EnrollmentForm>().AddAsync(childForm, cancellationToken);
                }

                childForm.FormDataJson = request.FormDataJson;
                childForm.Status = EnrollmentFormStatus.Submitted;
                childForm.SubmittedAtUtc = DateTime.UtcNow;

                await _auditLog.StageAsync(AuditAction.Create, nameof(EnrollmentForm), childForm.Id.ToString(), cancellationToken: cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                var updated = await GetAsync(childForm.Id, cancellationToken);
                await NotifyStaffOfSubmissionAsync(updated, cancellationToken);
                return updated;
            }

            // A rejected form is resubmitted in place; otherwise every submission is a new child enrollment
            var form = await _unitOfWork.Repository<EnrollmentForm>().FirstOrDefaultAsync(
                f => f.ParentProfileId == parent.Id && f.ChildId == null && f.Status == EnrollmentFormStatus.Rejected,
                cancellationToken);

            if (form is null)
            {
                form = new EnrollmentForm { ParentProfileId = parent.Id };

                // Best-effort traceability: if this parent booked a demo before an account
                // existed for them, link the two so approving this form can auto-mark that
                // lead Enrolled instead of leaving conversion tracking as a disconnected,
                // manually-set label with nothing behind it.
                var user = await _unitOfWork.Repository<User>().GetByIdAsync(parentUserId, cancellationToken);
                if (user is not null)
                {
                    // A correlated NOT EXISTS instead of pulling every ever-linked booking id
                    // into memory first — that list only grows, system-wide, across all-time
                    // enrollments, on every single submission.
                    var enrollmentForms = _unitOfWork.Repository<EnrollmentForm>().Query();
                    var matchedBooking = await _unitOfWork.Repository<DemoBooking>().Query()
                        .Where(b => b.ParentEmail == user.Email
                            && !enrollmentForms.Any(f => f.DemoBookingId == b.Id))
                        .OrderByDescending(b => b.CreatedAtUtc)
                        .FirstOrDefaultAsync(cancellationToken);
                    form.DemoBookingId = matchedBooking?.Id;
                }

                await _unitOfWork.Repository<EnrollmentForm>().AddAsync(form, cancellationToken);
            }

            form.FormDataJson = request.FormDataJson;
            form.Status = EnrollmentFormStatus.Submitted;
            form.SubmittedAtUtc = DateTime.UtcNow;

            await _auditLog.StageAsync(AuditAction.Create, nameof(EnrollmentForm), form.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            var submitted = await GetAsync(form.Id, cancellationToken);
            await NotifyStaffOfSubmissionAsync(submitted, cancellationToken);
            return submitted;
        }

        public async Task<IReadOnlyList<EnrollmentFormDto>> ListForParentUserAsync(
            Guid parentUserId,
            CancellationToken cancellationToken = default)
        {
            var parent = await GetParentAsync(parentUserId, cancellationToken);
            var forms = await BaseQuery()
                .Where(f => f.ParentProfileId == parent.Id)
                .OrderByDescending(f => f.CreatedAtUtc)
                .ToListAsync(cancellationToken);
            return forms.Select(ToDto).ToList();
        }

        public async Task<IReadOnlyList<EnrollmentFormDto>> ListAsync(
            EnrollmentFormStatus? status,
            CancellationToken cancellationToken = default)
        {
            IQueryable<EnrollmentForm> query = BaseQuery();
            if (status.HasValue)
            {
                query = query.Where(f => f.Status == status.Value);
            }

            var forms = await query.OrderByDescending(f => f.SubmittedAtUtc).ToListAsync(cancellationToken);
            return forms.Select(ToDto).ToList();
        }

        public async Task<EnrollmentFormDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var form = await BaseQuery().FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(EnrollmentForm), id);
            return ToDto(form);
        }

        public async Task<EnrollmentFormDto> UpdateFormDataAsync(
            Guid id,
            SubmitEnrollmentFormRequest request,
            CancellationToken cancellationToken = default)
        {
            // Staff correcting an older submission are not held to fields added since it was sent:
            // only what approval itself needs is required.
            var fields = await GetFieldsAsync(cancellationToken);
            var gradeRequired = fields.Any(f => f.Key == "grade" && f.Required);
            ValidateRequiredFields(request.FormDataJson,
                gradeRequired ? RequiredFormFields : [.. RequiredFormFields.Where(k => k != "grade")]);

            // Load tracked so the mutation persists (BaseQuery is AsNoTracking).
            var form = await _unitOfWork.Repository<EnrollmentForm>()
                .FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(EnrollmentForm), id);

            if (form.Status == EnrollmentFormStatus.Approved)
            {
                throw new ConflictException("An approved enrollment form can no longer be edited.");
            }

            form.FormDataJson = request.FormDataJson;
            _unitOfWork.Repository<EnrollmentForm>().Update(form);

            await _auditLog.StageAsync(AuditAction.Update, nameof(EnrollmentForm), form.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return await GetAsync(form.Id, cancellationToken);
        }

        public async Task<EnrollmentFormDto> ReviewAsync(
            Guid id,
            ReviewEnrollmentFormRequest request,
            CancellationToken cancellationToken = default)
        {
            // Load TRACKED (not via BaseQuery's AsNoTracking) so the status change
            // and the parent's EnrollmentFormCompleted flag actually persist.
            var form = await _unitOfWork.Repository<EnrollmentForm>().FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(EnrollmentForm), id);

            if (form.Status != EnrollmentFormStatus.Submitted)
            {
                throw new DomainValidationException($"Only a submitted form can be reviewed; this one is {form.Status}.");
            }

            Child? child = null;
            if (request.Approve)
            {
                // Load the profile tracked so the unlock flag saves; also needed for the
                // billing pre-checks (parents can be pinned to a specific payment account).
                var parentProfile = await _unitOfWork.Repository<ParentProfile>()
                    .GetByIdAsync(form.ParentProfileId, cancellationToken);

                // Billing plan chosen at approval: validate everything the subscription's
                // first invoice will need BEFORE mutating anything, so a bad pick fails the
                // review cleanly instead of leaving an approved form with broken billing.
                if (request.PackagePlanId.HasValue)
                {
                    await ValidatePlanForBillingAsync(request.PackagePlanId.Value, parentProfile, cancellationToken);
                }

                // Same fail-fast intent as the plan check above: a bad/full/inactive batch
                // should reject the review before anything is mutated, not after the Child
                // and form status are already committed.
                if (request.BatchId.HasValue)
                {
                    await ValidateBatchForAssignmentAsync(request.BatchId.Value, cancellationToken);
                }

                if (request.ChildDateOfBirth > DateOnly.FromDateTime(DateTime.UtcNow))
                {
                    throw new DomainValidationException("Child's date of birth cannot be in the future.");
                }
                if (request.ChildDateOfBirth < MinimumDateOfBirth)
                {
                    throw new DomainValidationException("Child's date of birth is not a valid date.");
                }

                if (form.ChildId is { } existingChildId)
                {
                    // Details for a child who already exists (see SubmitAsync): nothing to create,
                    // just fill in a missing date of birth if the reviewer gave one.
                    child = await _unitOfWork.Repository<Child>().GetByIdAsync(existingChildId, cancellationToken)
                        ?? throw new NotFoundException(nameof(Child), existingChildId);
                    if (child.DateOfBirth is null && request.ChildDateOfBirth is not null)
                    {
                        child.DateOfBirth = request.ChildDateOfBirth;
                        _unitOfWork.Repository<Child>().Update(child);
                    }
                }
                else
                {
                    // Not [Required] on the DTO — that would also reject Approve=false requests,
                    // which never touch this field. DateOfBirth stays optional on Child itself
                    // (age display already handles null), but a genuinely missing value at
                    // approval is worth catching explicitly rather than silently creating a
                    // Child nobody can show an age for.
                    if (request.ChildDateOfBirth is null)
                    {
                        throw new DomainValidationException("Child's date of birth is required to approve this enrollment.");
                    }

                    var (firstName, lastName) = ResolveChildName(form, request);

                    // Reported live: one family ended up with the same child three times -- the
                    // parent submitted the form more than once and approving each created another
                    // Child. A child of this parent with the same name is the same child: link the
                    // form to it instead of creating a duplicate.
                    var first = firstName.Trim().ToLower();
                    var last = (lastName ?? string.Empty).Trim().ToLower();
                    var sameNamed = await _unitOfWork.Repository<Child>().TrackedQuery()
                        .Where(c => c.ParentProfileId == form.ParentProfileId && c.FirstName.ToLower() == first)
                        .ToListAsync(cancellationToken);
                    child = sameNamed.FirstOrDefault(c => (c.LastName ?? string.Empty).Trim().ToLower() == last);
                    if (child is null)
                    {
                        child = new Child
                        {
                            ParentProfileId = form.ParentProfileId,
                            FirstName = firstName,
                            LastName = lastName ?? string.Empty,
                            DateOfBirth = request.ChildDateOfBirth,
                        };
                        await _unitOfWork.Repository<Child>().AddAsync(child, cancellationToken);
                    }
                    else if (child.DateOfBirth is null)
                    {
                        child.DateOfBirth = request.ChildDateOfBirth;
                    }
                    form.Child = child;
                }
                form.Status = EnrollmentFormStatus.Approved;

                // The wizard's schedule answers live in the form JSON; the dashboard's "tell us when
                // you'd like classes" card reads the child's saved preference. Without this bridge the
                // parent is asked for the same schedule again right after approval.
                if (child is not null
                    && !await _unitOfWork.Repository<ChildSchedulePreference>().ExistsAsync(p => p.ChildId == child.Id, cancellationToken))
                {
                    var seeded = ChildSchedulePreferenceService.FromFormJson(child.Id, form.FormDataJson);
                    if (seeded is not null)
                    {
                        await _unitOfWork.Repository<ChildSchedulePreference>().AddAsync(seeded, cancellationToken);
                    }
                }

                if (parentProfile is not null)
                {
                    parentProfile.EnrollmentFormCompleted = true;
                    _unitOfWork.Repository<ParentProfile>().Update(parentProfile);
                }

                // Close the admissions loop: this form's linked demo booking (if any)
                // just produced a real Child record, so mark it Enrolled with actual
                // evidence behind the label instead of requiring a separate manual flip.
                if (form.DemoBookingId.HasValue)
                {
                    var linkedBooking = await _unitOfWork.Repository<DemoBooking>()
                        .GetByIdAsync(form.DemoBookingId.Value, cancellationToken);
                    if (linkedBooking is not null && linkedBooking.ConversionStatus != ConversionStatus.Enrolled)
                    {
                        linkedBooking.ConversionStatus = ConversionStatus.Enrolled;
                        _unitOfWork.Repository<DemoBooking>().Update(linkedBooking);
                    }

                    // Portal admission flow: the course fee was paid before this child existed, so
                    // its invoice is family-level. Attach it to the child now so their fee status
                    // and paid classes show against them rather than as an unassigned family invoice.
                    if (linkedBooking?.InvoiceId is { } paidInvoiceId && child is not null)
                    {
                        var paidInvoice = await _unitOfWork.Repository<Invoice>()
                            .GetByIdAsync(paidInvoiceId, cancellationToken);
                        if (paidInvoice is not null && paidInvoice.ChildId is null
                            && paidInvoice.ParentProfileId == form.ParentProfileId)
                        {
                            paidInvoice.ChildId = child.Id;
                            _unitOfWork.Repository<Invoice>().Update(paidInvoice);
                        }
                    }
                }
            }
            else
            {
                form.Status = EnrollmentFormStatus.Rejected;
            }

            form.ReviewedAtUtc = DateTime.UtcNow;
            _unitOfWork.Repository<EnrollmentForm>().Update(form);

            await _auditLog.StageAsync(AuditAction.Update, nameof(EnrollmentForm), form.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // Auto billing (WBS p.29/32): starting the plan today issues the first invoice
            // immediately and schedules the recurring cycle, so the amount shows up on the
            // parent's Payments & Billing the moment the enrollment is approved.
            if (request.Approve && request.PackagePlanId.HasValue && child is not null)
            {
                await _billingService.CreateSubscriptionAsync(
                    new CreateSubscriptionRequest
                    {
                        ParentProfileId = form.ParentProfileId,
                        ChildId = child.Id,
                        PackagePlanId = request.PackagePlanId.Value,
                        PriceOverride = request.PackagePlanPriceOverride,
                        StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                    },
                    cancellationToken);
            }

            // Places the new child straight onto the batch's roster — same "act immediately
            // on approval" pattern as billing above. Runs after the plan is validated but the
            // batch's own capacity/active check happens for real inside AssignStudentAsync
            // (it needs a fresh, serializable read; the pre-check above only rejects garbage
            // input early).
            if (request.Approve && request.BatchId.HasValue && child is not null)
            {
                await _batchService.AssignStudentAsync(request.BatchId.Value, child.Id, cancellationToken);
            }

            var reviewed = await GetAsync(form.Id, cancellationToken);
            if (request.Approve) await NotifyParentOfApprovalAsync(reviewed, cancellationToken);
            return reviewed;
        }

        /// <summary>
        /// Mirrors what CreateSubscription/CreateInvoice will require: an active plan and an
        /// active payment account to route the invoice to (the parent's pinned account or the
        /// plan department's default). Throws an actionable error while nothing is saved yet.
        /// </summary>
        private async Task ValidatePlanForBillingAsync(
            Guid packagePlanId,
            ParentProfile? parentProfile,
            CancellationToken cancellationToken)
        {
            var plan = await _unitOfWork.Repository<PackagePlan>().Query()
                .Include(p => p.Course)
                .FirstOrDefaultAsync(p => p.Id == packagePlanId, cancellationToken)
                ?? throw new NotFoundException(nameof(PackagePlan), packagePlanId);

            if (!plan.IsActive)
            {
                throw new DomainValidationException(
                    $"Package plan '{plan.Name}' is inactive — pick an active plan or approve without billing.");
            }

            var pinnedAccountActive = parentProfile?.PaymentAccountId is { } pinned
                && await _unitOfWork.Repository<PaymentAccount>().ExistsAsync(
                    a => a.Id == pinned && a.IsActive, cancellationToken);
            if (pinnedAccountActive)
            {
                return;
            }

            var departmentId = plan.Course?.DepartmentId ?? WellKnownDepartments.Phonics;
            var departmentAccountActive = await _unitOfWork.Repository<PaymentAccount>().ExistsAsync(
                a => a.DepartmentId == departmentId && a.IsActive, cancellationToken);
            if (!departmentAccountActive)
            {
                var departmentName = (await _unitOfWork.Repository<Department>().GetByIdAsync(departmentId, cancellationToken))?.Name
                    ?? "that";
                throw new DomainValidationException(
                    $"Cannot start billing: no active payment account is configured for the {departmentName} department. " +
                    "Set one up under Payment Gateway Mapping, or approve without a plan and assign it later.");
            }
        }

        /// <summary>
        /// Fail-fast check before anything is mutated: the real, race-safe capacity check
        /// still happens inside <see cref="IBatchService.AssignStudentAsync"/> once the child
        /// exists, but there's no reason to create a Child and mark the form Approved only to
        /// discover the chosen batch doesn't exist, is Archived/Dormant, or is already full.
        /// </summary>
        private async Task ValidateBatchForAssignmentAsync(Guid batchId, CancellationToken cancellationToken)
        {
            var batch = await _unitOfWork.Repository<Batch>().GetByIdAsync(batchId, cancellationToken)
                ?? throw new NotFoundException(nameof(Batch), batchId);

            if (batch.Status != BatchStatus.Active)
            {
                throw new DomainValidationException(
                    $"Batch '{batch.Name}' is {batch.Status} and cannot take new enrollments — pick another batch or approve without one.");
            }

            var activeCount = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .CountAsync(e => e.BatchId == batchId && e.Status == EnrollmentStatus.Active, cancellationToken);
            if (activeCount >= batch.Capacity)
            {
                throw new DomainValidationException(
                    $"Batch '{batch.Name}' is at capacity ({batch.Capacity}/{batch.Capacity}). Choose another batch or approve without one.");
            }
        }

        public async Task<IReadOnlyList<ChildDto>> ListChildrenForParentUserAsync(
            Guid parentUserId,
            CancellationToken cancellationToken = default)
        {
            var parent = await GetParentAsync(parentUserId, cancellationToken);
            var children = await _unitOfWork.Repository<Child>().Query()
                .Where(c => c.ParentProfileId == parent.Id)
                .OrderBy(c => c.FirstName)
                .ToListAsync(cancellationToken);

            return children.Select(c => new ChildDto
            {
                Id = c.Id,
                ParentProfileId = c.ParentProfileId,
                FirstName = c.FirstName,
                LastName = c.LastName,
                DateOfBirth = c.DateOfBirth,
                AcademicLevel = c.AcademicLevel,
                IsActive = c.IsActive,
            }).ToList();
        }

        public async Task<IReadOnlyList<StudentDto>> ListAllStudentsAsync(CancellationToken cancellationToken = default)
        {
            var children = await _unitOfWork.Repository<Child>().Query()
                .Include(c => c.ParentProfile).ThenInclude(p => p.User)
                .OrderBy(c => c.FirstName).ThenBy(c => c.LastName)
                .ToListAsync(cancellationToken);

            if (children.Count == 0)
            {
                return [];
            }

            // Resolve each child's current course in one pass (child → batch enrollment → batch → course).
            var childIds = children.Select(c => c.Id).ToList();
            // Only the course name is needed — project it rather than loading every enrollment
            // with its full Batch and Course entities.
            var enrollments = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => childIds.Contains(e.ChildId))
                .OrderByDescending(e => e.Status == EnrollmentStatus.Active)
                .Select(e => new { e.ChildId, CourseName = e.Batch.Course.Name })
                .ToListAsync(cancellationToken);
            // Active enrolments first, so a withdrawn old batch never masks the child's current course.
            var courseByChild = enrollments
                .GroupBy(e => e.ChildId)
                .ToDictionary(g => g.Key, g => g.First().CourseName);

            // Paid total per child — surfaced so the delete/withdraw flow can warn admin/
            // coordinator staff that money was actually collected before they remove the record.
            // Only Paid invoices count: Pending/PartiallyPaid/Overdue already block deletion
            // outright in RemoveChildAsync, so by the time this total is shown, only Paid (and
            // Cancelled, which collected nothing) invoices can exist for a deletable child.
            var paidTotalByChild = await _unitOfWork.Repository<Invoice>().Query()
                .Where(i => i.ChildId != null && childIds.Contains(i.ChildId.Value) && i.Status == InvoiceStatus.Paid)
                .GroupBy(i => i.ChildId!.Value)
                .Select(g => new { ChildId = g.Key, Total = g.Sum(i => i.AmountPaid) })
                .ToDictionaryAsync(g => g.ChildId, g => g.Total, cancellationToken);

            var preferences = await _unitOfWork.Repository<ChildSchedulePreference>().Query()
                .Include(p => p.Course)
                .Where(p => childIds.Contains(p.ChildId))
                .ToDictionaryAsync(p => p.ChildId, cancellationToken);

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            return children.Select(c => new StudentDto
            {
                Id = c.Id,
                ParentProfileId = c.ParentProfileId,
                ParentUserId = c.ParentProfile?.UserId ?? Guid.Empty,
                FullName = $"{c.FirstName} {c.LastName}".Trim(),
                Age = c.DateOfBirth is { } dob ? AgeInYears(dob, today) : null,
                AcademicLevel = c.AcademicLevel,
                ParentName = c.ParentProfile?.User is { } u ? $"{u.FirstName} {u.LastName}".Trim() : "—",
                CourseName = courseByChild.TryGetValue(c.Id, out var name) ? name : null,
                RmNotes = c.RmNotes,
                IsActive = c.IsActive,
                PaidInvoiceTotal = paidTotalByChild.GetValueOrDefault(c.Id),
                SchedulePreference = preferences.TryGetValue(c.Id, out var preference)
                    ? ChildSchedulePreferenceMapper.ToDto(c, preference)
                    : null,
            }).ToList();
        }

        /// <summary>Completed years on <paramref name="today"/> (calendar-correct; days/365 drifts by a day per leap year).</summary>
        public static int AgeInYears(DateOnly dob, DateOnly today)
        {
            var age = today.Year - dob.Year;
            if (today < dob.AddYears(age)) age--;
            return Math.Max(0, age);
        }

        public async Task UpdateChildNotesAsync(Guid childId, string? notes, CancellationToken cancellationToken = default)
        {
            // Load tracked so the mutation persists (Query() is AsNoTracking).
            var child = await _unitOfWork.Repository<Child>().FirstOrDefaultAsync(c => c.Id == childId, cancellationToken)
                ?? throw new NotFoundException(nameof(Child), childId);

            child.RmNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
            await _auditLog.StageAsync(AuditAction.Update, nameof(Child), child.Id.ToString(),
                changesJson: "{\"rmNotes\":\"updated\"}", cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task RemoveChildAsync(Guid childId, bool withdrawFromBatches = false, CancellationToken cancellationToken = default)
        {
            var child = await _unitOfWork.Repository<Child>().FirstOrDefaultAsync(c => c.Id == childId, cancellationToken)
                ?? throw new NotFoundException(nameof(Child), childId);

            // Checked BEFORE withdrawing: the withdrawal below is committed immediately (set-based),
            // so refusing afterwards would leave the child silently pulled out of every batch.
            var hasOutstandingInvoice = await _unitOfWork.Repository<Invoice>().ExistsAsync(
                i => i.ChildId == childId
                    && (i.Status == InvoiceStatus.Pending || i.Status == InvoiceStatus.PartiallyPaid || i.Status == InvoiceStatus.Overdue),
                cancellationToken);
            if (hasOutstandingInvoice)
            {
                throw new DomainValidationException(
                    "This child has an unpaid or overdue invoice. Settle or cancel it first.");
            }

            var activeEnrollmentIds = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.ChildId == childId && e.Status == EnrollmentStatus.Active)
                .Select(e => e.Id)
                .ToListAsync(cancellationToken);
            if (activeEnrollmentIds.Count > 0)
            {
                if (!withdrawFromBatches)
                {
                    throw new DomainValidationException(
                        "This child has an active batch enrolment. Withdraw them from every batch first.");
                }

                // Set-based update (no entities attached to the tracker) rather than the usual
                // load-mutate-save pattern: a tracked BatchEnrollment still pointing (by its
                // required FK) at a Child the same call is about to Remove() a few lines down
                // makes EF throw ("association... has been severed") the instant Remove() runs,
                // even though the FK is Restrict, not cascading — Child has no inverse
                // BatchEnrollments navigation to .Include() and fix up the graph with. Same
                // effect as BatchService.RemoveStudentAsync (withdraw one batch at a time), just
                // done for every active enrolment here instead of requiring the admin to
                // separately visit each batch's own roster first.
                await _unitOfWork.Repository<BatchEnrollment>().Query()
                    .Where(e => e.ChildId == childId && e.Status == EnrollmentStatus.Active)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EnrollmentStatus.Withdrawn), cancellationToken);
                foreach (var enrollmentId in activeEnrollmentIds)
                {
                    await _auditLog.StageAsync(AuditAction.Update, nameof(BatchEnrollment), enrollmentId.ToString(),
                        changesJson: "{\"status\":\"Withdrawn\"}", cancellationToken: cancellationToken);
                }
            }

            _unitOfWork.Repository<Child>().Remove(child);
            await _auditLog.StageAsync(AuditAction.Delete, nameof(Child), child.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<BulkImportResult> BulkImportStudentsAsync(
            Stream file, string fileName, CancellationToken cancellationToken = default)
        {
            var rows = _bulkFileReader.ReadRows(file, fileName);
            var result = new BulkImportResult { TotalRows = rows.Count };

            for (var i = 0; i < rows.Count; i++)
            {
                var rowNumber = i + 2;
                try
                {
                    var row = rows[i];
                    var parentEmail = row.GetOrNull("ParentEmail")
                        ?? throw new DomainValidationException("ParentEmail is required.");
                    var studentName = row.GetOrNull("StudentFullName")
                        ?? throw new DomainValidationException("StudentFullName is required.");

                    var normalizedEmail = parentEmail.Trim().ToLowerInvariant();
                    var parentProfile = await _unitOfWork.Repository<ParentProfile>().Query()
                        .Include(p => p.User)
                        .FirstOrDefaultAsync(p => p.User.Email == normalizedEmail, cancellationToken)
                        ?? throw new NotFoundException(
                            $"No parent account found with email '{parentEmail}' — create the parent first, then import their students.");

                    DateOnly? dateOfBirth = null;
                    var dobText = row.GetOrNull("DateOfBirth");
                    if (dobText is not null)
                    {
                        if (!DateOnly.TryParse(dobText, out var parsedDob))
                        {
                            throw new DomainValidationException($"DateOfBirth '{dobText}' is not a valid date — use YYYY-MM-DD.");
                        }
                        dateOfBirth = parsedDob;
                    }

                    if (dateOfBirth is { } importedDob
                        && (importedDob > DateOnly.FromDateTime(DateTime.UtcNow) || importedDob < MinimumDateOfBirth))
                    {
                        throw new DomainValidationException($"DateOfBirth '{dobText}' is not a plausible birth date.");
                    }

                    var nameParts = studentName.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    var firstName = nameParts[0];
                    var lastName = nameParts.Length > 1 ? nameParts[1].Trim() : string.Empty;

                    // Re-running the same file (or an overlapping one) must not silently
                    // multiply this child under the same parent — that's exactly how the
                    // wise.live migration and later re-imports produced dozens of duplicate
                    // profiles indistinguishable in the batch "assign student" picker.
                    var alreadyExists = await _unitOfWork.Repository<Child>().ExistsAsync(
                        c => c.ParentProfileId == parentProfile.Id
                            && c.FirstName.ToLower() == firstName.ToLower()
                            && c.LastName.ToLower() == lastName.ToLower(),
                        cancellationToken);
                    if (alreadyExists)
                    {
                        throw new ConflictException(
                            $"'{studentName}' already exists under parent '{parentEmail}' — skipped to avoid a duplicate profile.");
                    }

                    var child = new Child
                    {
                        ParentProfileId = parentProfile.Id,
                        FirstName = firstName,
                        LastName = lastName,
                        DateOfBirth = dateOfBirth,
                        AcademicLevel = row.GetOrNull("AcademicLevel"),
                        IsActive = true,
                    };
                    await _unitOfWork.Repository<Child>().AddAsync(child, cancellationToken);
                    await _auditLog.StageAsync(AuditAction.Create, nameof(Child), child.Id.ToString(), cancellationToken: cancellationToken);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);

                    result.SucceededCount++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result.FailedCount++;
                    result.Errors.Add(new BulkImportRowError { RowNumber = rowNumber, Message = ex.Message });
                }
            }

            return result;
        }

        public async Task<string> ExportStudentsCsvAsync(CancellationToken cancellationToken = default)
        {
            var students = await ListAllStudentsAsync(cancellationToken);
            string[] headers = ["FullName", "ParentName", "Age", "AcademicLevel", "CourseName", "IsActive"];
            var rows = students.Select(s => new List<string?>
            {
                s.FullName, s.ParentName, s.Age?.ToString(), s.AcademicLevel, s.CourseName, s.IsActive ? "true" : "false",
            });
            return CsvWriter.BuildCsv(headers, rows);
        }

        public async Task<IReadOnlyList<EnrollmentFieldDto>> GetFieldsAsync(CancellationToken cancellationToken = default) =>
            EnrollmentFields.Parse(await StoredFieldsAsync(cancellationToken));

        private Task<string?> StoredFieldsAsync(CancellationToken cancellationToken) =>
            _unitOfWork.Repository<AppSetting>().Query()
                .Where(s => s.Key == EnrollmentFields.SettingKey)
                .Select(s => s.Value)
                .FirstOrDefaultAsync(cancellationToken);

        /// <summary>A tenant with a chosen field list requires exactly what it marked; one without keeps the original four.</summary>
        private async Task<IReadOnlyList<string>> RequiredOnSubmitAsync(CancellationToken cancellationToken)
        {
            var stored = await StoredFieldsAsync(cancellationToken);
            return string.IsNullOrWhiteSpace(stored)
                ? RequiredFormFields
                : [.. EnrollmentFields.Parse(stored).Where(f => f.Required).Select(f => f.Key), "courseInterest"];
        }

        /// <summary>
        /// Parses <paramref name="formDataJson"/> and requires every <paramref name="required"/>
        /// key to be present with a non-blank string value. Shared by Submit and the admin Edit
        /// dialog's save — both write the same document the review queue reads back.
        /// </summary>
        private static void ValidateRequiredFields(string formDataJson, IReadOnlyList<string> required)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(formDataJson);
            }
            catch (JsonException)
            {
                throw new DomainValidationException("The submitted form data is not valid JSON.");
            }

            using (document)
            {
                var missing = required.Where(field =>
                    !document.RootElement.TryGetProperty(field, out var value)
                    || value.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(value.GetString())).ToList();

                if (missing.Count > 0)
                {
                    throw new DomainValidationException(
                        $"The enrollment form is missing required field(s): {string.Join(", ", missing)}.");
                }
            }
        }

        private static (string FirstName, string LastName) ResolveChildName(EnrollmentForm form, ReviewEnrollmentFormRequest request)
        {
            if (!string.IsNullOrWhiteSpace(request.ChildFirstName))
            {
                return (request.ChildFirstName.Trim(), request.ChildLastName?.Trim() ?? "");
            }

            // Fall back to the form's own answer (proposed field id: child full name)
            using var document = JsonDocument.Parse(form.FormDataJson);
            if (document.RootElement.TryGetProperty("childName", out var nameElement)
                && nameElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(nameElement.GetString()))
            {
                var parts = nameElement.GetString()!.Trim().Split(' ', 2);
                return (parts[0], parts.Length > 1 ? parts[1] : "");
            }

            throw new DomainValidationException(
                "Provide the child's name for approval: the form has no 'childName' answer to fall back on.");
        }

        private async Task<ParentProfile> GetParentAsync(Guid parentUserId, CancellationToken cancellationToken)
        {
            return await _unitOfWork.Repository<ParentProfile>()
                .FirstOrDefaultAsync(p => p.UserId == parentUserId, cancellationToken)
                ?? throw new NotFoundException("No parent profile is linked to the current account.");
        }

        private IQueryable<EnrollmentForm> BaseQuery()
        {
            return _unitOfWork.Repository<EnrollmentForm>().Query()
                .Include(f => f.ParentProfile).ThenInclude(p => p.User);
        }

        private static EnrollmentFormDto ToDto(EnrollmentForm form)
        {
            var parentUser = form.ParentProfile.User;
            return new EnrollmentFormDto
            {
                Id = form.Id,
                ParentProfileId = form.ParentProfileId,
                ParentName = $"{parentUser.FirstName} {parentUser.LastName}".Trim(),
                ParentEmail = parentUser.Email,
                ChildId = form.ChildId,
                FormDataJson = form.FormDataJson,
                Status = form.Status,
                SubmittedAtUtc = form.SubmittedAtUtc,
                ReviewedAtUtc = form.ReviewedAtUtc,
            };
        }

        // ---------------------------------------------------------------- notifications

        /// <summary>Tells every active Admin/Sub Admin there is an enrollment to approve. Never fails the submission.</summary>
        private async Task NotifyStaffOfSubmissionAsync(EnrollmentFormDto form, CancellationToken cancellationToken)
        {
            try
            {
                var (childName, course) = ReadNames(form.FormDataJson);
                var staff = await _unitOfWork.Repository<User>().Query()
                    .Where(u => (u.Role == UserRole.Admin || u.Role == UserRole.SubAdmin) && u.Status == UserStatus.Active)
                    .Select(u => new { u.Id, u.Email }).ToListAsync(cancellationToken);
                foreach (var member in staff)
                {
                    await _notifications.SendTemplatedEmailAsync(member.Id, member.Email, NotificationType.General, "enrollment-submitted-staff",
                        new Dictionary<string, string>
                        {
                            ["ParentName"] = form.ParentName,
                            ["ChildName"] = childName,
                            ["CourseLine"] = string.IsNullOrWhiteSpace(course) ? "" : $" ({course})",
                        }, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The enrollment is saved; a notification problem must not turn it into an error for the family.
            }
        }

        /// <summary>Tells the parent their child is enrolled. Never fails the approval.</summary>
        private async Task NotifyParentOfApprovalAsync(EnrollmentFormDto form, CancellationToken cancellationToken)
        {
            try
            {
                var parentUser = await _unitOfWork.Repository<ParentProfile>().Query()
                    .Where(p => p.Id == form.ParentProfileId).Select(p => p.User).FirstOrDefaultAsync(cancellationToken);
                if (parentUser is null) return;
                var (childName, _) = ReadNames(form.FormDataJson);
                await _notifications.SendTemplatedEmailAsync(parentUser.Id, parentUser.Email, NotificationType.General, "enrollment-approved-parent",
                    new Dictionary<string, string> { ["ParentFirstName"] = parentUser.FirstName, ["ChildName"] = childName }, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The approval stands; a notification problem must not undo it for staff.
            }
        }

        /// <summary>Child and course names from the submitted form (fields childName / courseInterest).</summary>
        public static (string ChildName, string? Course) ReadNames(string formDataJson)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(formDataJson) ? "{}" : formDataJson);
                string? Read(string name) => doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                var child = Read("childName");
                return (string.IsNullOrWhiteSpace(child) ? "your child" : child.Trim(), Read("courseInterest")?.Trim());
            }
            catch (System.Text.Json.JsonException)
            {
                return ("your child", null);
            }
        }
    }
}
