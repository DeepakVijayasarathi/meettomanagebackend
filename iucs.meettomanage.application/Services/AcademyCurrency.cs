using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    /// <summary>
    /// The one currency an academy bills in, stored as the public setting <c>org.currency</c>. Defaults to INR
    /// so every existing academy keeps working untouched. Only INR and USD are supported.
    /// </summary>
    public static class AcademyCurrency
    {
        public const string SettingKey = "org.currency";
        public const string Default = "INR";

        public static bool IsSupported(string? value) => Normalize(value) is not null;

        /// <summary>Upper-cased code when supported, otherwise null.</summary>
        public static string? Normalize(string? value)
        {
            var code = value?.Trim().ToUpperInvariant();
            return code is "INR" or "USD" ? code : null;
        }

        public static async Task<string> GetAsync(IUnitOfWork unitOfWork, CancellationToken cancellationToken = default)
        {
            var stored = await unitOfWork.Repository<AppSetting>().Query()
                .Where(s => s.Key == SettingKey)
                .Select(s => s.Value)
                .FirstOrDefaultAsync(cancellationToken);
            return Normalize(stored) ?? Default;
        }
    }
}
