using iucs.meettomanage.application.Dto.Navigation;
using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.application.Services
{
    public interface IMenuService
    {
        /// <summary>
        /// The signed-in user's sidebar: resolves the portal from the user's account role
        /// (Sub Admins use their assigned role's default-route portal), then drops any item
        /// whose RequiredModule the user's role does not grant View on. Admins see all.
        /// </summary>
        Task<IReadOnlyList<MenuItemDto>> GetForUserAsync(
            Guid userId,
            UserRole role,
            IReadOnlyCollection<string> viewableModules,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Whether the user's academy portal has at least one enabled feature for the
        /// permission module. Modules with no configured menu remain enabled.
        /// </summary>
        Task<bool> IsModuleEnabledForUserAsync(
            Guid userId,
            UserRole role,
            string module,
            CancellationToken cancellationToken = default);

        Task<bool> ArePathsEnabledForUserAsync(
            Guid userId,
            UserRole role,
            IReadOnlyCollection<string> portalRelativePaths,
            CancellationToken cancellationToken = default);

        /// <summary>All items (including inactive), optionally filtered by portal, for the admin menu manager.</summary>
        Task<IReadOnlyList<MenuItemDto>> ListAsync(string? portal, CancellationToken cancellationToken = default);

        Task<MenuItemDto> CreateAsync(SaveMenuItemRequest request, CancellationToken cancellationToken = default);

        Task<MenuItemDto> UpdateAsync(Guid id, SaveMenuItemRequest request, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<MenuItemDto>> UpdateAccessAsync(
            BulkMenuAccessRequest request,
            CancellationToken cancellationToken = default);

        Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
