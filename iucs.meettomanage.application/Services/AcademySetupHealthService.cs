using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public interface IAcademySetupHealthService
    {
        Task<AcademySetupHealthDto> GetAsync(CancellationToken ct = default);
    }

    /// <summary>
    /// Finds setup gaps (batches with no classes, teachers on leave, expiring recordings, parents who never
    /// signed in...) from the signed-in academy's own data only. Every check is one bounded query (+ one for examples).
    /// Not supported without schema changes: teacher availability slots (no such entity; approved leave and
    /// inactive accounts are used instead) and storage-vs-plan (the plan limit lives in the master database).
    /// </summary>
    public sealed class AcademySetupHealthService(IUnitOfWork uow) : IAcademySetupHealthService
    {
        private static readonly UserRole[] StaffRoles = [UserRole.Admin, UserRole.SubAdmin, UserRole.AdmissionTeam, UserRole.Teacher, UserRole.Marketing];

        public async Task<AcademySetupHealthDto> GetAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            var items = new List<SetupHealthItemDto>
            {
                await BatchesWithoutSessionsAsync(now, ct),
                await TeacherUnavailableAsync(now, ct),
                await CapacityAsync(ct),
                await RecordingsAsync(now, ct),
                await OverdueInvoicesAsync(now, ct),
                await ParentsNeverSignedInAsync(ct),
                await ChildrenWithoutContactAsync(ct),
                await InactiveStaffAsync(now, ct),
            };
            var score = AcademySetupHealthRules.Score(items);
            return new AcademySetupHealthDto
            {
                GeneratedAtUtc = now, Score = score, Grade = AcademySetupHealthRules.Grade(score),
                Items = AcademySetupHealthRules.Prioritise(items),
            };
        }

        private async Task<SetupHealthItemDto> BatchesWithoutSessionsAsync(DateTime now, CancellationToken ct)
        {
            var until = now.AddDays(7);
            var today = DateOnly.FromDateTime(now);
            var sessions = uow.Repository<ClassSession>().Query();
            var q = uow.Repository<Batch>().Query()
                .Where(b => b.Status == BatchStatus.Active && (b.EndDate == null || b.EndDate >= today))
                .Where(b => !sessions.Any(s => s.BatchId == b.Id && s.Status == SessionStatus.Scheduled && s.ScheduledStartAtUtc >= now && s.ScheduledStartAtUtc <= until));
            var count = await q.CountAsync(ct);
            var names = count == 0 ? [] : await q.OrderBy(b => b.Name).Select(b => b.Name).Take(AcademySetupHealthRules.MaxExamples).ToListAsync(ct);
            return new SetupHealthItemDto
            {
                Key = "batches-no-sessions", Title = "Batches with no upcoming classes",
                Status = AcademySetupHealthRules.Classify(count, 3), Count = count,
                Summary = count == 0 ? "Every active batch has a class in the next 7 days." : $"{count} active batch{(count == 1 ? " has" : "es have")} no class scheduled in the next 7 days.",
                Hint = count == 0 ? null : "Schedule the next classes, or mark finished batches as dormant so they stop being flagged.",
                Link = "/admin/sessions", Examples = AcademySetupHealthRules.Examples(names),
            };
        }

        private async Task<SetupHealthItemDto> TeacherUnavailableAsync(DateTime now, CancellationToken ct)
        {
            var until = now.AddHours(48);
            var leaves = uow.Repository<LeaveRequest>().Query().Where(l => l.Status == LeaveStatus.Approved);
            var q = uow.Repository<ClassSession>().Query()
                .Where(s => s.Status == SessionStatus.Scheduled && s.ScheduledStartAtUtc >= now && s.ScheduledStartAtUtc <= until)
                .Where(s => s.TeacherProfile.User.Status != UserStatus.Active
                    || leaves.Any(l => l.TeacherProfileId == s.TeacherProfileId
                        && ((!l.IsClassWise && l.StartAtUtc < s.ScheduledEndAtUtc && l.EndAtUtc > s.ScheduledStartAtUtc)
                            || l.Sessions.Any(x => x.ClassSessionId == s.Id))));
            var count = await q.CountAsync(ct);
            var names = count == 0 ? [] : await q.OrderBy(s => s.ScheduledStartAtUtc)
                .Select(s => s.Batch != null ? s.Batch.Name : "One-off class").Take(AcademySetupHealthRules.MaxExamples).ToListAsync(ct);
            return new SetupHealthItemDto
            {
                Key = "sessions-teacher-unavailable", Title = "Classes in the next 48 hours without an available teacher",
                Status = count == 0 ? "ok" : "bad", Count = count,
                Summary = count == 0 ? "Every class in the next 48 hours has a teacher who is available." : $"{count} class{(count == 1 ? "" : "es")} in the next 48 hours {(count == 1 ? "has a teacher who is" : "have teachers who are")} on approved leave or inactive.",
                Hint = count == 0 ? null : "Reassign these classes to another teacher or reschedule them before families turn up.",
                Link = "/admin/sessions", Examples = AcademySetupHealthRules.Examples(names),
            };
        }

        private async Task<SetupHealthItemDto> CapacityAsync(CancellationToken ct)
        {
            var rows = await uow.Repository<Batch>().Query().Where(b => b.Status == BatchStatus.Active)
                .Select(b => new { b.Name, b.Capacity, Enrolled = b.Enrollments.Count(e => e.Status == EnrollmentStatus.Active) })
                .ToListAsync(ct);
            var over = rows.Where(r => r.Capacity > 0 && r.Enrolled > r.Capacity).ToList();
            var empty = rows.Where(r => r.Enrolled == 0).ToList();
            var under = rows.Where(r => r.Enrolled > 0 && r.Capacity > 0 && r.Enrolled * 2 < r.Capacity).ToList();
            var count = over.Count + empty.Count;
            var status = over.Count > 0 ? "bad" : empty.Count > 0 ? "warn" : under.Count > 0 ? "info" : "ok";
            var parts = new List<string>();
            if (over.Count > 0) parts.Add($"{over.Count} over capacity");
            if (empty.Count > 0) parts.Add($"{empty.Count} empty");
            if (under.Count > 0) parts.Add($"{under.Count} less than half full");
            return new SetupHealthItemDto
            {
                Key = "batch-capacity", Title = "Batch capacity", Status = status, Count = count + (status == "info" ? under.Count : 0),
                Summary = parts.Count == 0 ? "Every active batch has students and is within its capacity." : string.Join(", ", parts) + ".",
                Hint = status == "ok" ? null : "Move students out of over-full batches; merge or close empty ones; promote batches that are under half full.",
                Link = "/admin/batches",
                Examples = AcademySetupHealthRules.Examples((over.Count > 0 ? over : empty.Count > 0 ? empty : under).Select(r => r.Name)),
            };
        }

        private async Task<SetupHealthItemDto> RecordingsAsync(DateTime now, CancellationToken ct)
        {
            var recs = uow.Repository<SessionRecording>().Query();
            var expiring = recs.Where(r => r.ExpiresAtUtc != null && r.ExpiresAtUtc >= now && r.ExpiresAtUtc <= now.AddDays(14));
            var expiringCount = await expiring.CountAsync(ct);
            var since = now.AddDays(-7);
            var unrecorded = uow.Repository<ClassSession>().Query()
                .Where(s => s.Status == SessionStatus.Completed && s.ScheduledStartAtUtc >= since && s.ScheduledStartAtUtc <= now)
                .Where(s => !recs.Any(r => r.ClassSessionId == s.Id));
            var unrecordedCount = await unrecorded.CountAsync(ct);
            var names = unrecordedCount == 0 ? [] : await unrecorded.OrderByDescending(s => s.ScheduledStartAtUtc)
                .Select(s => s.Batch != null ? s.Batch.Name : "One-off class").Take(AcademySetupHealthRules.MaxExamples).ToListAsync(ct);
            var parts = new List<string>();
            if (expiringCount > 0) parts.Add($"{expiringCount} recording{(expiringCount == 1 ? "" : "s")} expire within 14 days");
            if (unrecordedCount > 0) parts.Add($"{unrecordedCount} class{(unrecordedCount == 1 ? "" : "es")} held in the last 7 days {(unrecordedCount == 1 ? "has" : "have")} no recording");
            return new SetupHealthItemDto
            {
                Key = "recordings", Title = "Recordings", Count = expiringCount + unrecordedCount,
                Status = parts.Count == 0 ? "ok" : "warn",
                Summary = parts.Count == 0 ? "No recordings are about to expire and recent classes are all recorded." : string.Join("; ", parts) + ".",
                Hint = parts.Count == 0 ? null : "Download or keep the recordings you still need, and check recording is switched on for the classes that were missed.",
                Link = "/admin/recordings", Examples = AcademySetupHealthRules.Examples(names),
            };
        }

        private async Task<SetupHealthItemDto> OverdueInvoicesAsync(DateTime now, CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(now);
            var groups = await uow.Repository<Invoice>().Query()
                .Where(i => i.Status == InvoiceStatus.Overdue || ((i.Status == InvoiceStatus.Pending || i.Status == InvoiceStatus.PartiallyPaid) && i.DueDate < today))
                .GroupBy(i => i.Currency)
                .Select(g => new { Currency = g.Key, Count = g.Count(), Due = g.Sum(i => (double)(i.Amount - i.AmountPaid)) })
                .ToListAsync(ct);
            var count = groups.Sum(g => g.Count);
            var amounts = string.Join(", ", groups.OrderByDescending(g => g.Due).Select(g => $"{g.Currency} {Math.Round((decimal)g.Due, 2):N0}"));
            return new SetupHealthItemDto
            {
                Key = "overdue-invoices", Title = "Unpaid invoice backlog", Status = count == 0 ? "ok" : "info", Count = count,
                Summary = count == 0 ? "No invoices are overdue." : $"{count} overdue invoice{(count == 1 ? "" : "s")}, {amounts} still to collect.",
                Hint = count == 0 ? null : "Send reminders or record promises to pay from Billing & Finance.",
                Link = "/admin/billing", Examples = [],
            };
        }

        private async Task<SetupHealthItemDto> ParentsNeverSignedInAsync(CancellationToken ct)
        {
            var q = uow.Repository<ParentProfile>().Query()
                .Where(p => p.User.Role == UserRole.Parent && p.User.Status == UserStatus.Active && p.User.LastLoginAtUtc == null)
                .Where(p => p.Children.Any(c => c.IsActive));
            var count = await q.CountAsync(ct);
            var names = count == 0 ? [] : await q.OrderBy(p => p.User.FirstName).Select(p => p.User.FirstName).Take(AcademySetupHealthRules.MaxExamples).ToListAsync(ct);
            return new SetupHealthItemDto
            {
                Key = "parents-never-signed-in", Title = "Parents who have never signed in",
                Status = count == 0 ? "ok" : count >= 10 ? "bad" : "warn", Count = count,
                Summary = count == 0 ? "Every parent with an active child has signed in at least once." : $"{count} parent{(count == 1 ? "" : "s")} with an active child {(count == 1 ? "has" : "have")} never signed in.",
                Hint = count == 0 ? null : "They cannot see classes, recordings or invoices. Resend their login details or call to help them get started.",
                Link = "/admin/users", Examples = AcademySetupHealthRules.Examples(names),
            };
        }

        private async Task<SetupHealthItemDto> ChildrenWithoutContactAsync(CancellationToken ct)
        {
            var q = uow.Repository<Child>().Query()
                .Where(c => c.IsActive && (c.ParentProfile.User.Phone == null || c.ParentProfile.User.Phone == ""));
            var count = await q.CountAsync(ct);
            var names = count == 0 ? [] : await q.OrderBy(c => c.FirstName).Select(c => c.FirstName).Take(AcademySetupHealthRules.MaxExamples).ToListAsync(ct);
            return new SetupHealthItemDto
            {
                Key = "children-no-contact", Title = "Active children with no parent phone number",
                Status = count == 0 ? "ok" : count >= 10 ? "bad" : "warn", Count = count,
                Summary = count == 0 ? "Every active child has a parent phone number on file." : $"{count} active child{(count == 1 ? " has" : "ren have")} a parent with no phone number.",
                Hint = count == 0 ? null : "Without a phone number you cannot reach the family if a class changes or a payment is late.",
                Link = "/admin/users", Examples = AcademySetupHealthRules.Examples(names),
            };
        }

        private async Task<SetupHealthItemDto> InactiveStaffAsync(DateTime now, CancellationToken ct)
        {
            var cutoff = now.AddDays(-60);
            var q = uow.Repository<User>().Query()
                .Where(u => StaffRoles.Contains(u.Role) && u.Status == UserStatus.Active)
                .Where(u => u.LastLoginAtUtc < cutoff || (u.LastLoginAtUtc == null && u.CreatedAtUtc < cutoff));
            var count = await q.CountAsync(ct);
            var names = count == 0 ? [] : await q.OrderBy(u => u.FirstName).Select(u => u.FirstName).Take(AcademySetupHealthRules.MaxExamples).ToListAsync(ct);
            return new SetupHealthItemDto
            {
                Key = "staff-inactive", Title = "Staff accounts not used in 60+ days",
                Status = count == 0 ? "ok" : "warn", Count = count,
                Summary = count == 0 ? "All staff accounts have been used recently." : $"{count} active staff account{(count == 1 ? " has" : "s have")} not signed in for 60 days or more.",
                Hint = count == 0 ? null : "Deactivate accounts of people who have left, so unused logins are not a security risk.",
                Link = "/admin/users", Examples = AcademySetupHealthRules.Examples(names),
            };
        }
    }
}
