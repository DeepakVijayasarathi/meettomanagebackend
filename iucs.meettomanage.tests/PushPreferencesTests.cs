using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class PushPreferencesTests
    {
        private static Dictionary<string, string> Data(string category, bool startingSoon = false)
        {
            var data = new Dictionary<string, string> { [PushPreferences.CategoryKey] = category };
            if (startingSoon) data[PushPreferences.StartingSoonKey] = "true";
            return data;
        }

        private static DateTime Utc(int hour, int minute = 0) => new(2026, 1, 15, hour, minute, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(NotificationType.SessionReminder, null, PushPreferences.Classes)]
        [InlineData(NotificationType.General, NotificationTargets.Class, PushPreferences.Classes)]
        [InlineData(NotificationType.PaymentReminder, NotificationTargets.Invoice, PushPreferences.Fees)]
        [InlineData(NotificationType.PayoutStatement, null, PushPreferences.Fees)]
        [InlineData(NotificationType.Homework, NotificationTargets.Homework, PushPreferences.Learning)]
        [InlineData(NotificationType.General, NotificationTargets.Certificate, PushPreferences.Learning)]
        [InlineData(NotificationType.PerformanceSummary, null, PushPreferences.Learning)]
        [InlineData(NotificationType.General, NotificationTargets.Ticket, PushPreferences.Announcements)]
        [InlineData(NotificationType.General, null, PushPreferences.Announcements)]
        public void CategoryFor_MapsTargetThenType(NotificationType type, string? target, string expected) =>
            Assert.Equal(expected, PushPreferences.CategoryFor(type, target));

        [Theory]
        [InlineData(PushPreferences.Classes)]
        [InlineData(PushPreferences.Fees)]
        [InlineData(PushPreferences.Learning)]
        [InlineData(PushPreferences.Announcements)]
        public void Allows_DropsOnlyTheSwitchedOffCategory(string off)
        {
            var preference = new NotificationPreference
            {
                ClassesEnabled = off != PushPreferences.Classes,
                FeesEnabled = off != PushPreferences.Fees,
                LearningEnabled = off != PushPreferences.Learning,
                AnnouncementsEnabled = off != PushPreferences.Announcements,
            };
            foreach (var category in new[] { PushPreferences.Classes, PushPreferences.Fees, PushPreferences.Learning, PushPreferences.Announcements })
            {
                Assert.Equal(category != off, PushPreferences.Allows(preference, "UTC", Data(category), Utc(12)));
                Assert.True(PushPreferences.Allows(null, "UTC", Data(category), Utc(12)));
                Assert.True(PushPreferences.Allows(new NotificationPreference(), "UTC", Data(category), Utc(12)));
            }
        }

        [Theory]
        [InlineData(21, 59, false)]
        [InlineData(22, 0, true)]
        [InlineData(23, 59, true)]
        [InlineData(0, 0, true)]
        [InlineData(6, 59, true)]
        [InlineData(7, 0, false)]
        [InlineData(12, 0, false)]
        public void IsQuiet_HandlesHoursCrossingMidnight(int hour, int minute, bool quiet) =>
            Assert.Equal(quiet, PushPreferences.IsQuiet(new TimeOnly(22, 0), new TimeOnly(7, 0), "UTC", Utc(hour, minute)));

        [Fact]
        public void IsQuiet_UsesTheUsersTimeZone()
        {
            var (from, to) = (new TimeOnly(22, 0), new TimeOnly(7, 0));
            // 17:00 UTC is 22:30 in India and noon in New York.
            Assert.True(PushPreferences.IsQuiet(from, to, "Asia/Kolkata", Utc(17)));
            Assert.False(PushPreferences.IsQuiet(from, to, "America/New_York", Utc(17)));
            // An unknown zone falls back to the platform default.
            Assert.True(PushPreferences.IsQuiet(from, to, "Not/AZone", Utc(17)));
            Assert.False(PushPreferences.IsQuiet(null, null, "Asia/Kolkata", Utc(17)));
        }

        [Fact]
        public void StartingSoonReminder_PassesQuietHoursOnlyWhenOptedIn()
        {
            var preference = new NotificationPreference { QuietHoursStart = new(22, 0), QuietHoursEnd = new(7, 0) };
            var reminder = Data(PushPreferences.Classes, startingSoon: true);
            Assert.False(PushPreferences.Allows(preference, "UTC", reminder, Utc(23)));

            preference.ClassStartingDuringQuietHours = true;
            Assert.True(PushPreferences.Allows(preference, "UTC", reminder, Utc(23)));
            Assert.False(PushPreferences.Allows(preference, "UTC", Data(PushPreferences.Classes), Utc(23)));

            preference.ClassesEnabled = false;
            Assert.False(PushPreferences.Allows(preference, "UTC", reminder, Utc(23)));
        }

        [Fact]
        public async Task AllowsAsync_ReadsTheUsersRowAndTimeZone()
        {
            using var db = new TestDatabase();
            var user = await db.SeedUserAsync("quiet@test.example", "x");
            user.TimeZoneId = "Asia/Kolkata";
            db.Context.NotificationPreferences.Add(new NotificationPreference
            {
                UserId = user.Id, FeesEnabled = false, QuietHoursStart = new(22, 0), QuietHoursEnd = new(7, 0),
            });
            await db.Context.SaveChangesAsync();

            Assert.False(await PushPreferences.AllowsAsync(db.Context, user.Id, Data(PushPreferences.Fees), Utc(6)));
            Assert.True(await PushPreferences.AllowsAsync(db.Context, user.Id, Data(PushPreferences.Classes), Utc(6)));
            Assert.False(await PushPreferences.AllowsAsync(db.Context, user.Id, Data(PushPreferences.Classes), Utc(17)));
            Assert.True(await PushPreferences.AllowsAsync(db.Context, Guid.NewGuid(), Data(PushPreferences.Fees), Utc(17)));
        }

        [Fact]
        public async Task NotificationService_TagsPushDataWithCategoryAndStartingSoon()
        {
            using var db = new TestDatabase();
            var user = await db.SeedUserAsync("tags@test.example", "x");
            var push = new CapturingPushSender();
            var templates = new EmailTemplateService(db.UnitOfWork, new AuditLogService(db.UnitOfWork, db.CurrentUser),
                new MemoryCache(new MemoryCacheOptions()));
            var service = new NotificationService(db.UnitOfWork, new FakeEmailSender(), templates, push, NullLogger<NotificationService>.Instance);

            await service.NotifyInAppAsync(user.Id, NotificationType.SessionReminder, PushPreferences.StartingSoonSubject, "Soon", NotificationTargets.Class);
            await service.NotifyInAppAsync(user.Id, NotificationType.General, "Hello", "News");

            Assert.Equal(PushPreferences.Classes, push.Sent[0][PushPreferences.CategoryKey]);
            Assert.True(push.Sent[0].ContainsKey(PushPreferences.StartingSoonKey));
            Assert.Equal(PushPreferences.Announcements, push.Sent[1][PushPreferences.CategoryKey]);
            Assert.False(push.Sent[1].ContainsKey(PushPreferences.StartingSoonKey));
        }

        private sealed class CapturingPushSender : application.Common.Interfaces.IPushSender
        {
            public List<IReadOnlyDictionary<string, string>> Sent { get; } = [];

            public Task SendToUserAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string>? data = null, CancellationToken cancellationToken = default)
            {
                Sent.Add(data!);
                return Task.CompletedTask;
            }
        }
    }
}
