using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Marketing;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Automated reports: every Monday (07:00 UTC cycle) the admin team receives a
    /// KPI digest email generated from the live dashboard aggregates.
    /// </summary>
    public class ReportsDigestBackgroundService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ReportsDigestBackgroundService> _logger;

        public ReportsDigestBackgroundService(IServiceScopeFactory scopeFactory, ILogger<ReportsDigestBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var now = DateTime.UtcNow;
                    await RunMarketingAutomationAsync(now, stoppingToken);
                    if (now.DayOfWeek == DayOfWeek.Monday && now.Hour == 7)
                    {
                        await SendDigestAsync(stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Weekly report digest failed; retrying next cycle.");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }

        private async Task RunMarketingAutomationAsync(DateTime now, CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var setting = await unitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.MarketingReportSetting>()
                .TrackedQuery().OrderBy(x => x.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
            if (setting is null) return;

            var operations = scope.ServiceProvider.GetRequiredService<IMarketingOperationsService>();
            await operations.ApplyRetentionAsync(cancellationToken);
            var email = scope.ServiceProvider.GetRequiredService<iucs.meettomanage.application.Common.Interfaces.IEmailSender>();
            var overdue = await unitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.PlatformDemoRequest>().TrackedQuery()
                .Where(x => x.ArchivedAtUtc == null && x.NextFollowUpAtUtc < now && x.Status != StoreInquiryStatus.Converted && x.Status != StoreInquiryStatus.Closed
                    && (x.LastReminderSentAtUtc == null || x.LastReminderSentAtUtc < now.AddHours(-20)))
                .OrderBy(x => x.NextFollowUpAtUtc).Take(100).ToListAsync(cancellationToken);
            if (overdue.Count > 0 && !string.IsNullOrWhiteSpace(setting.RecipientEmail))
            {
                await email.SendAsync(setting.RecipientEmail, $"{overdue.Count} marketing follow-up(s) overdue",
                    $"<h2>Marketing follow-ups need attention</h2><p>{overdue.Count} active lead(s) are overdue. Open the Marketing Console → Demo Requests to assign or reschedule them.</p>", cancellationToken);
                foreach (var lead in overdue) lead.LastReminderSentAtUtc = now;
            }

            var localNow = now.AddMinutes(330);
            var due = setting.Enabled && localNow.Hour == 8 && (setting.LastSentAtUtc is null ||
                (setting.Frequency == "Daily" ? setting.LastSentAtUtc.Value.Date < now.Date : setting.LastSentAtUtc.Value < now.AddDays(-6)));
            if (due && !string.IsNullOrWhiteSpace(setting.RecipientEmail))
            {
                var analytics = scope.ServiceProvider.GetRequiredService<IMarketingAnalyticsService>();
                var days = setting.Frequency == "Daily" ? 1 : 7;
                var dashboard = await analytics.GetDashboardAsync(days, 330, cancellationToken);
                var t = dashboard.Totals;
                var assistant = scope.ServiceProvider.GetRequiredService<ISalesAssistant>();
                var insights = await assistant.AnalyzeMarketingAsync(dashboard, cancellationToken);
                var behaviour = await analytics.GetSiteBehaviourAsync(days, 330, cancellationToken: cancellationToken);
                var improvements = await assistant.SuggestSiteImprovementsAsync(behaviour, cancellationToken);
                var body = BuildGrowthReport(t.Visitors, t.DemoRequests, t.ConversionRate,
                    t.DemoPipelineConversionRate, overdue.Count, insights, improvements);
                await email.SendAsync(setting.RecipientEmail, $"{setting.Frequency} marketing performance report",
                    body, cancellationToken);
                setting.LastSentAtUtc = now;
            }
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        private static string BuildGrowthReport(int visitors, int demoRequests, double conversionRate,
            double pipelineConversionRate, int overdueCount, MarketingAiInsightsDto insights,
            MarketingSiteImprovementsDto improvements)
        {
            var body = new StringBuilder()
                .Append("<h2>Marketing growth report</h2>")
                .Append($"<p><b>{visitors}</b> visitors &middot; <b>{demoRequests}</b> demo requests &middot; <b>{conversionRate:0.#}%</b> visitor-to-demo &middot; <b>{pipelineConversionRate:0.#}%</b> demo-to-won.</p>")
                .Append($"<p>Overdue follow-ups: <b>{overdueCount}</b>.</p>")
                .Append("<h3>Growth priorities</h3>")
                .Append($"<p>{WebUtility.HtmlEncode(insights.Summary)}</p><ol>");
            foreach (var action in insights.NextActions.Take(5))
                body.Append($"<li>{WebUtility.HtmlEncode(action)}</li>");
            body.Append("</ol><h3>Website and SEO opportunities</h3><ul>");
            foreach (var item in improvements.Improvements.Take(5))
                body.Append($"<li><b>{WebUtility.HtmlEncode(item.Page)}</b> ({WebUtility.HtmlEncode(item.Impact)}): {WebUtility.HtmlEncode(item.Fix)}<br><small>Evidence: {WebUtility.HtmlEncode(item.Problem)}</small></li>");
            body.Append("</ul><p><a href=\"https://meettomanage.cloud/marketing/growth\">Open the AI Growth dashboard</a></p>")
                .Append($"<p><small>Recommendations are {(insights.AiPowered || improvements.AiPowered ? "AI-generated" : "rule-based fallback")} and are separate from the measured figures above.</small></p>");
            return body.ToString();
        }

        private async Task SendDigestAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var reports = scope.ServiceProvider.GetRequiredService<IReportsService>();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            // Settings → Notifications → "Weekly summary digest" turns this sender off.
            if (!await NotificationToggles.IsEnabledAsync(unitOfWork, NotificationToggles.WeeklyDigest, cancellationToken))
            {
                _logger.LogInformation("Weekly KPI digest skipped: turned off in Settings → Notifications.");
                return;
            }

            var summary = await reports.GetDashboardSummaryAsync(cancellationToken);
            var tokens = new Dictionary<string, string>
            {
                ["TotalStudents"] = summary.TotalStudents.ToString(),
                ["ActiveStudents"] = summary.ActiveStudents.ToString(),
                ["RevenueCollected"] = summary.RevenueCollected.ToString("0.00"),
                ["RevenuePending"] = summary.RevenuePending.ToString("0.00"),
                ["TotalEnrollments"] = summary.TotalEnrollments.ToString(),
                ["ActiveBatches"] = summary.ActiveBatches.ToString(),
                ["DormantBatches"] = summary.DormantBatches.ToString(),
                ["OccupancyPercent"] = summary.BatchOccupancyPercent.ToString(),
                ["ConversionRate"] = summary.ConversionRatePercent.ToString(),
                ["RefundRate"] = summary.RefundRatePercent.ToString(),
                ["Utilization"] = summary.TeacherUtilizationSessionsPerTeacher.ToString(),
            };

            var admins = await unitOfWork.Repository<User>().Query()
                .Where(u => u.Role == UserRole.Admin && u.Status == UserStatus.Active)
                .ToListAsync(cancellationToken);
            foreach (var admin in admins)
            {
                await notifications.SendTemplatedEmailAsync(
                    admin.Id, admin.Email, NotificationType.General,
                    "weekly-kpi-digest", tokens, cancellationToken);
            }

            _logger.LogInformation("Weekly KPI digest sent to {Count} admin(s).", admins.Count);
        }
    }
}
