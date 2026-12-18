using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services;

/// <summary>Updates installment aging and delivers course-completion/next-batch campaigns.</summary>
public class GrowthOperationsBackgroundService(IServiceScopeFactory scopeFactory, ILogger<GrowthOperationsBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunCycleAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Growth operations cycle failed."); }
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    private async Task RunCycleAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var email = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);

        var installments = await uow.Repository<InstallmentSchedule>().TrackedQuery()
            .Where(x => x.AmountPaid < x.Amount && x.Status != InstallmentStatus.Cancelled && x.Status != InstallmentStatus.Waived)
            .ToListAsync(ct);
        foreach (var item in installments)
            item.Status = item.DueDate < today ? InstallmentStatus.Overdue : item.DueDate == today ? InstallmentStatus.Due : item.AmountPaid > 0 ? InstallmentStatus.PartiallyPaid : InstallmentStatus.Scheduled;

        var campaigns = await uow.Repository<AdmissionCampaign>().Query().Where(x => x.Status == AdmissionCampaignStatus.Active).ToListAsync(ct);
        foreach (var campaign in campaigns)
        {
            var enrollments = await uow.Repository<BatchEnrollment>().Query()
                .Include(x => x.Batch).ThenInclude(x => x.Course)
                .Include(x => x.Child).ThenInclude(x => x.ParentProfile).ThenInclude(x => x.User)
                .Where(x => x.Batch.CourseId == campaign.TriggerCourseId && x.Status == EnrollmentStatus.Active)
                .ToListAsync(ct);
            var batchIds = enrollments.Select(x => x.BatchId).Distinct().ToList();
            var completed = await uow.Repository<ClassSession>().Query()
                .Where(x => x.BatchId != null && batchIds.Contains(x.BatchId.Value) && x.Status == SessionStatus.Completed)
                .GroupBy(x => x.BatchId!.Value).Select(g => new { BatchId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.BatchId, x => x.Count, ct);

            foreach (var enrollment in enrollments)
            {
                var sessionsLeft = Math.Max(0, enrollment.Batch.Course.TotalSessions - completed.GetValueOrDefault(enrollment.BatchId));
                // Convert the configured day window to the batch's weekly class cadence conservatively.
                var withinWindow = enrollment.Batch.Status == BatchStatus.Dormant || sessionsLeft == 0 || sessionsLeft * 7 <= campaign.DaysBeforeCompletion;
                if (!withinWindow || await uow.Repository<AdmissionCampaignRecipient>().ExistsAsync(x => x.AdmissionCampaignId == campaign.Id && x.ChildId == enrollment.ChildId, ct)) continue;
                await uow.Repository<AdmissionCampaignRecipient>().AddAsync(new()
                {
                    AdmissionCampaignId = campaign.Id, ChildId = enrollment.ChildId,
                    ParentProfileId = enrollment.Child.ParentProfileId,
                    ScheduledAtUtc = now.AddDays(campaign.DaysAfterCompletion)
                }, ct);
            }
        }
        await uow.SaveChangesAsync(ct);

        var due = await uow.Repository<AdmissionCampaignRecipient>().TrackedQuery()
            .Include(x => x.AdmissionCampaign).Include(x => x.Child)
            .Include(x => x.ParentProfile).ThenInclude(x => x.User)
            .Where(x => x.Status == CampaignRecipientStatus.Pending && x.ScheduledAtUtc <= now && x.AdmissionCampaign.Status == AdmissionCampaignStatus.Active)
            .Take(100).ToListAsync(ct);
        foreach (var recipient in due)
        {
            try
            {
                var body = recipient.AdmissionCampaign.Message.Replace("{{ChildName}}", recipient.Child.FirstName, StringComparison.OrdinalIgnoreCase);
                await email.SendAsync(recipient.ParentProfile.User.Email, recipient.AdmissionCampaign.Subject, body, ct);
                recipient.Status = CampaignRecipientStatus.Sent; recipient.SentAtUtc = now;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { recipient.Status = CampaignRecipientStatus.Failed; recipient.FailureReason = ex.Message[..Math.Min(1000, ex.Message.Length)]; }
        }
        await uow.SaveChangesAsync(ct);
    }
}
