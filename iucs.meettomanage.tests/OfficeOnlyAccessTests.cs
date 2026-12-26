using System.Reflection;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class OfficeOnlyAccessTests
    {
        // Parents and teachers hold Communication / Payouts / BillingFinance / LeaveManagement View
        // for their own screens, so these academy-wide lists need a role check too.
        [Theory]
        [InlineData(typeof(CommunicationsController), "EmailHistory")]
        [InlineData(typeof(CommunicationsController), "BulkEmailHistoryDetail")]
        [InlineData(typeof(PayoutsController), "List")]
        [InlineData(typeof(PayoutRatesController), "List")]
        [InlineData(typeof(StaffPayoutsController), "ListEligibleStaff")]
        [InlineData(typeof(StaffPayoutsController), "Get")]
        [InlineData(typeof(LeaveCancellationReportsController), "Get")]
        [InlineData(typeof(GrowthOperationsController), "ReferralLedger")]
        [InlineData(typeof(GrowthOperationsController), "Campaigns")]
        public void Teachers_and_parents_are_refused(Type controller, string action)
        {
            var method = controller.GetMethods().First(m => m.Name == action);
            var roles = controller.GetCustomAttributes<AuthorizeAttribute>()
                .Concat(method.GetCustomAttributes<AuthorizeAttribute>())
                .Select(a => a.Roles)
                .Where(r => r is not null)
                .ToList();

            Assert.Contains(OfficeRoles.All, roles);
        }

        [Fact]
        public async Task Email_history_does_not_say_sent_when_nothing_was_sent()
        {
            using var db = new TestDatabase();
            var user = await db.SeedUserAsync("history@test.com", "x", UserRole.Parent);
            var audit = new AuditLogService(db.UnitOfWork, db.CurrentUser);
            var templates = new EmailTemplateService(db.UnitOfWork, audit, new MemoryCache(new MemoryCacheOptions()));
            var notifications = new NotificationService(db.UnitOfWork, new FakeEmailSender { Delivers = false }, templates,
                new FakePushSender(), NullLogger<NotificationService>.Instance);

            var status = await notifications.SendEmailAsync(user.Id, user.Email, NotificationType.General, "Hello", "Body");

            Assert.Equal(NotificationStatus.Failed, status);
        }
    }
}
