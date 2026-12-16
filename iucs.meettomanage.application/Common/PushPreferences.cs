using iucs.meettomanage.application.Helper;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Common
{
    /// <summary>Decides whether a user's notification settings let a push through.</summary>
    public static class PushPreferences
    {
        public const string Classes = "classes";
        public const string Fees = "fees";
        public const string Learning = "learning";
        public const string Announcements = "announcements";

        /// <summary>Keys in the push data payload.</summary>
        public const string CategoryKey = "category";
        public const string StartingSoonKey = "startingSoon";

        public const string StartingSoonSubject = "Class starting soon";

        /// <summary>The tap target is more specific than the type (many notices are "General"), so it wins.</summary>
        public static string CategoryFor(NotificationType? type, string? targetType) => targetType switch
        {
            NotificationTargets.Class or NotificationTargets.Recording => Classes,
            NotificationTargets.Invoice => Fees,
            NotificationTargets.Homework or NotificationTargets.Report or NotificationTargets.Certificate
                or NotificationTargets.Resource => Learning,
            _ => type switch
            {
                NotificationType.SessionReminder or NotificationType.BookingConfirmation or NotificationType.AttendanceUpdate
                    or NotificationType.NoShowAlert or NotificationType.DelayedSessionAlert
                    or NotificationType.LeaveStatusUpdate => Classes,
                NotificationType.PaymentReminder or NotificationType.PaymentReceived or NotificationType.FeeSuspension
                    or NotificationType.PayoutStatement => Fees,
                NotificationType.Homework or NotificationType.TestResult or NotificationType.PerformanceSummary => Learning,
                _ => Announcements,
            },
        };

        public static bool Allows(NotificationPreference? preference, string? timeZoneId,
            IReadOnlyDictionary<string, string>? data, DateTime nowUtc)
        {
            if (preference is null) return true;

            var category = data?.GetValueOrDefault(CategoryKey)
                ?? CategoryFor(null, data?.GetValueOrDefault("targetType"));
            var enabled = category switch
            {
                Classes => preference.ClassesEnabled,
                Fees => preference.FeesEnabled,
                Learning => preference.LearningEnabled,
                _ => preference.AnnouncementsEnabled,
            };
            if (!enabled) return false;

            if (preference.ClassStartingDuringQuietHours && data?.ContainsKey(StartingSoonKey) == true) return true;

            return !IsQuiet(preference.QuietHoursStart, preference.QuietHoursEnd, timeZoneId, nowUtc);
        }

        /// <summary>Start is inclusive, end exclusive; a start later than the end runs over midnight.</summary>
        public static bool IsQuiet(TimeOnly? start, TimeOnly? end, string? timeZoneId, DateTime nowUtc)
        {
            if (start is not { } from || end is not { } to || from == to) return false;

            if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId ?? DateTimeDisplay.DefaultTimeZoneId, out var zone))
                zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone));
            return local.IsBetween(from, to);
        }

        public static async Task<bool> AllowsAsync(MeetToManageDbContext db, Guid userId,
            IReadOnlyDictionary<string, string>? data, DateTime nowUtc, CancellationToken cancellationToken = default)
        {
            var row = await db.NotificationPreferences.AsNoTracking()
                .Where(p => p.UserId == userId)
                .Select(p => new { Preference = p, p.User.TimeZoneId })
                .FirstOrDefaultAsync(cancellationToken);
            return Allows(row?.Preference, row?.TimeZoneId, data, nowUtc);
        }
    }
}
