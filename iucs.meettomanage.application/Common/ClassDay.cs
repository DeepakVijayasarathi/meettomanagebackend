using iucs.meettomanage.application.Helper;

namespace iucs.meettomanage.application.Common
{
    /// <summary>
    /// A class that nobody has started stays open for its whole day: its link works until the
    /// midnight that ends the day it was scheduled on (academy time), and only then does the
    /// teacher count as a no-show.
    /// </summary>
    public static class ClassDay
    {
        private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);

        /// <summary>The midnight (as UTC) that ends the academy-local day containing <paramref name="utc"/>.</summary>
        public static DateTime EndOfDayUtc(DateTime utc)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Date.AddDays(1), DateTimeKind.Unspecified), Zone);
        }
    }
}
