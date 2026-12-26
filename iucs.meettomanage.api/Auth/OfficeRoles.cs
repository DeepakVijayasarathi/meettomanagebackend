using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.api.Auth
{
    /// <summary>
    /// The back-office account types. Teachers and parents also hold a few module permissions for
    /// their own screens (Payouts for "My Earnings", Communication for notifications), so an
    /// endpoint that lists everyone's data needs this role check as well as the permission.
    /// </summary>
    public static class OfficeRoles
    {
        public const string All = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}";
    }
}
