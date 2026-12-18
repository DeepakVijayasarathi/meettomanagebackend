using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Navigation;
using iucs.meettomanage.domain.Entities.Navigation;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace iucs.meettomanage.application.Services
{
    public class MenuService : IMenuService
    {
        /// <summary>Portal keys matching the frontend role shells.</summary>
        public static readonly IReadOnlyList<string> Portals =
            ["admin", "teacher", "parent", "subadmin", "admission", "coordinator", "management", "student", "itadmin", "executive"];

        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuditLogService _auditLog;

        public MenuService(IUnitOfWork unitOfWork, IAuditLogService auditLog)
        {
            _unitOfWork = unitOfWork;
            _auditLog = auditLog;
        }

        public async Task<IReadOnlyList<MenuItemDto>> GetForUserAsync(
            Guid userId,
            UserRole role,
            IReadOnlyCollection<string> viewableModules,
            CancellationToken cancellationToken = default)
        {
            var isAdmin = role == UserRole.Admin;
            var key = await ResolvePortalAsync(userId, role, cancellationToken);
            var now = DateTime.UtcNow;

            var items = await _unitOfWork.Repository<MenuItem>().Query()
                .Where(m => m.Portal == key && m.IsActive
                    && (!m.ActiveFromUtc.HasValue || m.ActiveFromUtc <= now)
                    && (!m.ActiveUntilUtc.HasValue || m.ActiveUntilUtc > now))
                .OrderBy(m => m.SectionOrder).ThenBy(m => m.SortOrder)
                .ToListAsync(cancellationToken);

            // A menu item with no RequiredModule is always visible; a gated item shows
            // only when the user's assigned role grants View on that module (Admin bypasses).
            var visible = items.Where(m =>
                (Common.TenantExecution.Current is null || m.RequiredModule != nameof(PermissionModule.SystemMonitoring))
                && (m.RequiredModule is null || isAdmin || viewableModules.Contains(m.RequiredModule)));

            return visible.Select(ToDto).ToList();
        }

        public async Task<bool> IsModuleEnabledForUserAsync(
            Guid userId,
            UserRole role,
            string module,
            CancellationToken cancellationToken = default)
        {
            var portal = await ResolvePortalAsync(userId, role, cancellationToken);
            var now = DateTime.UtcNow;
            var configuredStates = await _unitOfWork.Repository<MenuItem>().Query()
                .Where(m => m.Portal == portal && m.RequiredModule != null && m.RequiredModule.ToLower() == module.ToLower())
                .Select(m => m.IsActive
                    && (!m.ActiveFromUtc.HasValue || m.ActiveFromUtc <= now)
                    && (!m.ActiveUntilUtc.HasValue || m.ActiveUntilUtc > now))
                .ToListAsync(cancellationToken);

            // A permission module without a menu-backed feature is not controlled here.
            // This preserves APIs such as shared profile/settings helpers that have no
            // academy feature switch of their own.
            return configuredStates.Count == 0 || configuredStates.Any(active => active);
        }

        public async Task<bool> ArePathsEnabledForUserAsync(
            Guid userId,
            UserRole role,
            IReadOnlyCollection<string> portalRelativePaths,
            CancellationToken cancellationToken = default)
        {
            var portal = await ResolvePortalAsync(userId, role, cancellationToken);
            var paths = portalRelativePaths
                .Select(path => $"/{portal}/{path.Trim('/')}".TrimEnd('/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var now = DateTime.UtcNow;
            var configuredStates = await _unitOfWork.Repository<MenuItem>().Query()
                .Where(item => item.Portal == portal && paths.Contains(item.Path))
                .Select(item => item.IsActive
                    && (!item.ActiveFromUtc.HasValue || item.ActiveFromUtc <= now)
                    && (!item.ActiveUntilUtc.HasValue || item.ActiveUntilUtc > now))
                .ToListAsync(cancellationToken);
            return configuredStates.Count == 0 || configuredStates.Any(active => active);
        }

        /// <summary>
        /// Portal key for a user. Sub Admins take the portal from their assigned role's
        /// DefaultRoute (e.g. "/coordinator/..." → "coordinator") so a Coordinator/Management
        /// preset lands on its own sidebar; everyone else maps straight from the account role.
        /// </summary>
        private async Task<string> ResolvePortalAsync(Guid userId, UserRole role, CancellationToken cancellationToken)
        {
            if (role == UserRole.SubAdmin)
            {
                var user = await _unitOfWork.Repository<domain.Entities.Users.User>()
                    .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
                if (user?.RoleDefinitionId is { } roleId)
                {
                    var roleDef = await _unitOfWork.Repository<domain.Entities.Users.RoleDefinition>()
                        .GetByIdAsync(roleId, cancellationToken);
                    var segment = roleDef?.DefaultRoute?.Trim('/').Split('/').FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(segment) && Portals.Contains(segment))
                    {
                        return segment;
                    }
                }

                return "subadmin";
            }

            return role switch
            {
                UserRole.Admin => "admin",
                UserRole.Teacher => "teacher",
                UserRole.Parent => "parent",
                UserRole.AdmissionTeam => "admission",
                // No menu rows exist for this portal: the marketing console has its own fixed
                // sidebar, and falling through to "admin" would hand it the academy's menu.
                UserRole.Marketing => "marketing",
                _ => "admin",
            };
        }

        public async Task<IReadOnlyList<MenuItemDto>> ListAsync(
            string? portal,
            CancellationToken cancellationToken = default)
        {
            var query = _unitOfWork.Repository<MenuItem>().Query();
            if (!string.IsNullOrWhiteSpace(portal))
            {
                var key = NormalizePortal(portal);
                query = query.Where(m => m.Portal == key);
            }

            var items = await query
                .OrderBy(m => m.Portal).ThenBy(m => m.SectionOrder).ThenBy(m => m.SortOrder)
                .ToListAsync(cancellationToken);

            return items.Select(ToDto).ToList();
        }

        public async Task<MenuItemDto> CreateAsync(
            SaveMenuItemRequest request,
            CancellationToken cancellationToken = default)
        {
            Validate(request);
            await ValidateRequiredModuleAsync(request.RequiredModule, cancellationToken);
            var repository = _unitOfWork.Repository<MenuItem>();
            var portal = NormalizePortal(request.Portal);
            var path = request.Path.Trim();
            ValidateRecoveryControl(portal, path, request);

            if (await repository.ExistsAsync(m => m.Portal == portal && m.Path == path, cancellationToken))
            {
                throw new ConflictException($"The {portal} portal already has a menu item for '{path}'.");
            }

            if (request.RequiredModule is not null)
            {
                var siblingPolicy = await repository.Query()
                    .Where(m => m.Portal == portal && m.RequiredModule == request.RequiredModule)
                    .Select(m => new { m.IsActive, m.ActiveFromUtc, m.ActiveUntilUtc })
                    .FirstOrDefaultAsync(cancellationToken);
                if (siblingPolicy is not null
                    && (siblingPolicy.IsActive != request.IsActive
                        || siblingPolicy.ActiveFromUtc != request.ActiveFromUtc?.ToUniversalTime()
                        || siblingPolicy.ActiveUntilUtc != request.ActiveUntilUtc?.ToUniversalTime()))
                {
                    throw new DomainValidationException($"New {request.RequiredModule} features must use the existing module access state and schedule.");
                }
            }

            var item = new MenuItem();
            Apply(item, request, portal, path);
            await repository.AddAsync(item, cancellationToken);

            var createdChanges = JsonSerializer.Serialize(new
            {
                feature = item.Label,
                portal = item.Portal,
                path = item.Path,
                previousIsActive = (bool?)null,
                newIsActive = item.IsActive,
            });
            await _auditLog.StageAsync(AuditAction.Create, nameof(MenuItem), path, createdChanges, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToDto(item);
        }

        public async Task<MenuItemDto> UpdateAsync(
            Guid id,
            SaveMenuItemRequest request,
            CancellationToken cancellationToken = default)
        {
            Validate(request);
            await ValidateRequiredModuleAsync(request.RequiredModule, cancellationToken);
            var repository = _unitOfWork.Repository<MenuItem>();
            var item = await repository.GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(MenuItem), id);

            var portal = NormalizePortal(request.Portal);
            var path = request.Path.Trim();
            ValidateRecoveryControl(portal, path, request);
            if (IsRecoveryControl(item.Portal, item.Path)
                && (portal != item.Portal || path != item.Path || !request.IsActive))
            {
                throw new DomainValidationException("Portal dashboards and Admin Settings are required recovery controls and cannot be disabled or moved.");
            }
            if (await repository.ExistsAsync(
                    m => m.Id != id && m.Portal == portal && m.Path == path, cancellationToken))
            {
                throw new ConflictException($"The {portal} portal already has a menu item for '{path}'.");
            }

            var previous = new
            {
                feature = item.Label,
                portal = item.Portal,
                path = item.Path,
                isActive = item.IsActive,
                activeFromUtc = item.ActiveFromUtc,
                activeUntilUtc = item.ActiveUntilUtc,
                requiredModule = item.RequiredModule,
                portalKey = item.Portal,
            };
            Apply(item, request, portal, path);
            repository.Update(item);

            var accessPolicyChanged = previous.isActive != item.IsActive
                || previous.activeFromUtc != item.ActiveFromUtc
                || previous.activeUntilUtc != item.ActiveUntilUtc
                || previous.requiredModule != item.RequiredModule
                || previous.portalKey != item.Portal;
            if (accessPolicyChanged && item.RequiredModule is not null)
            {
                var dependents = await repository.Query()
                    .Where(candidate => candidate.Id != item.Id
                        && candidate.Portal == item.Portal
                        && candidate.RequiredModule == item.RequiredModule)
                    .ToListAsync(cancellationToken);
                foreach (var dependent in dependents.Where(candidate => !IsRecoveryControl(candidate.Portal, candidate.Path)))
                {
                    var dependentPreviousActive = dependent.IsActive;
                    var dependentPreviousFrom = dependent.ActiveFromUtc;
                    var dependentPreviousUntil = dependent.ActiveUntilUtc;
                    dependent.IsActive = item.IsActive;
                    dependent.ActiveFromUtc = item.ActiveFromUtc;
                    dependent.ActiveUntilUtc = item.ActiveUntilUtc;
                    repository.Update(dependent);
                    var dependentChanges = JsonSerializer.Serialize(new
                    {
                        feature = dependent.Label,
                        portal = dependent.Portal,
                        path = dependent.Path,
                        dependencyOf = item.Path,
                        previousIsActive = dependentPreviousActive,
                        newIsActive = dependent.IsActive,
                        previousActiveFromUtc = dependentPreviousFrom,
                        newActiveFromUtc = dependent.ActiveFromUtc,
                        previousActiveUntilUtc = dependentPreviousUntil,
                        newActiveUntilUtc = dependent.ActiveUntilUtc,
                    });
                    await _auditLog.StageAsync(AuditAction.Update, nameof(MenuItem), dependent.Id.ToString(), dependentChanges, cancellationToken);
                }
            }

            var updatedChanges = JsonSerializer.Serialize(new
            {
                feature = item.Label,
                portal = item.Portal,
                path = item.Path,
                previousFeature = previous.feature,
                previousPortal = previous.portal,
                previousPath = previous.path,
                previousIsActive = previous.isActive,
                newIsActive = item.IsActive,
                previousActiveFromUtc = previous.activeFromUtc,
                newActiveFromUtc = item.ActiveFromUtc,
                previousActiveUntilUtc = previous.activeUntilUtc,
                newActiveUntilUtc = item.ActiveUntilUtc,
            });
            await _auditLog.StageAsync(AuditAction.Update, nameof(MenuItem), id.ToString(), updatedChanges, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToDto(item);
        }

        public async Task<IReadOnlyList<MenuItemDto>> UpdateAccessAsync(
            BulkMenuAccessRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request.Items.Count == 0 || request.Items.Count > 500)
            {
                throw new DomainValidationException("Select between 1 and 500 features to update.");
            }
            if (request.Items.Select(change => change.Id).Distinct().Count() != request.Items.Count)
            {
                throw new DomainValidationException("Each feature can appear only once in a bulk update.");
            }
            foreach (var change in request.Items)
            {
                ValidateSchedule(change.ActiveFromUtc, change.ActiveUntilUtc);
            }

            return await _unitOfWork.ExecuteInSerializableTransactionAsync<IReadOnlyList<MenuItemDto>>(async ct =>
            {
                var repository = _unitOfWork.Repository<MenuItem>();
                var requestedById = request.Items.ToDictionary(change => change.Id);
                var targets = await repository.TrackedQuery()
                    .Where(item => requestedById.Keys.Contains(item.Id))
                    .ToListAsync(ct);
                if (targets.Count != request.Items.Count)
                {
                    throw new DomainValidationException("One or more selected features no longer exist. Refresh and try again.");
                }

                var policies = new Dictionary<(string Portal, string Module), BulkMenuAccessChange>();
                foreach (var target in targets.Where(item => item.RequiredModule is not null))
                {
                    var requested = requestedById[target.Id];
                    var key = (target.Portal, target.RequiredModule!);
                    if (policies.TryGetValue(key, out var existing)
                        && (existing.IsActive != requested.IsActive
                            || existing.ActiveFromUtc != requested.ActiveFromUtc
                            || existing.ActiveUntilUtc != requested.ActiveUntilUtc))
                    {
                        throw new DomainValidationException($"Dependent features in {target.RequiredModule} must use the same access state and schedule.");
                    }
                    policies[key] = requested;
                }

                var affected = targets.ToDictionary(item => item.Id);
                foreach (var ((portal, module), _) in policies)
                {
                    var dependents = await repository.TrackedQuery()
                        .Where(item => item.Portal == portal && item.RequiredModule == module)
                        .ToListAsync(ct);
                    foreach (var dependent in dependents) affected[dependent.Id] = dependent;
                }

                var changed = new List<MenuItem>();
                foreach (var item in affected.Values)
                {
                    var requested = requestedById.GetValueOrDefault(item.Id);
                    if (requested is null && item.RequiredModule is not null)
                    {
                        policies.TryGetValue((item.Portal, item.RequiredModule), out requested);
                    }
                    if (requested is null) continue;
                    if (IsRecoveryControl(item.Portal, item.Path)
                        && (!requested.IsActive || requested.ActiveFromUtc.HasValue || requested.ActiveUntilUtc.HasValue))
                    {
                        throw new DomainValidationException("Portal dashboards and Admin Settings must remain permanently enabled.");
                    }

                    var nextFrom = requested.ActiveFromUtc?.ToUniversalTime();
                    var nextUntil = requested.ActiveUntilUtc?.ToUniversalTime();
                    if (item.IsActive == requested.IsActive
                        && item.ActiveFromUtc == nextFrom
                        && item.ActiveUntilUtc == nextUntil) continue;

                    var changes = JsonSerializer.Serialize(new
                    {
                        feature = item.Label,
                        portal = item.Portal,
                        path = item.Path,
                        previousIsActive = item.IsActive,
                        newIsActive = requested.IsActive,
                        previousActiveFromUtc = item.ActiveFromUtc,
                        newActiveFromUtc = nextFrom,
                        previousActiveUntilUtc = item.ActiveUntilUtc,
                        newActiveUntilUtc = nextUntil,
                        bulk = true,
                    });
                    item.IsActive = requested.IsActive;
                    item.ActiveFromUtc = nextFrom;
                    item.ActiveUntilUtc = nextUntil;
                    repository.Update(item);
                    changed.Add(item);
                    await _auditLog.StageAsync(AuditAction.Update, nameof(MenuItem), item.Id.ToString(), changes, ct);
                }

                await _unitOfWork.SaveChangesAsync(ct);
                return changed.Select(ToDto).ToList();
            }, cancellationToken);
        }

        public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var repository = _unitOfWork.Repository<MenuItem>();
            var item = await repository.GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(MenuItem), id);

            if (IsRecoveryControl(item.Portal, item.Path))
            {
                throw new DomainValidationException("Portal dashboards and Admin Settings are required recovery controls and cannot be deleted.");
            }

            repository.Remove(item);
            var deletedChanges = JsonSerializer.Serialize(new
            {
                feature = item.Label,
                portal = item.Portal,
                path = item.Path,
                previousIsActive = item.IsActive,
                newIsActive = (bool?)null,
            });
            await _auditLog.StageAsync(AuditAction.Delete, nameof(MenuItem), id.ToString(), deletedChanges, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        private static string NormalizePortal(string portal)
        {
            var key = portal.Trim().ToLowerInvariant();
            if (!Portals.Contains(key))
            {
                throw new DomainValidationException(
                    $"Unknown portal '{portal}'. Available: {string.Join(", ", Portals)}.");
            }

            return key;
        }

        private static void Validate(SaveMenuItemRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Label))
            {
                throw new DomainValidationException("Menu label is required.");
            }

            if (string.IsNullOrWhiteSpace(request.Path) || !request.Path.Trim().StartsWith('/'))
            {
                throw new DomainValidationException("Menu path is required and must start with '/'.");
            }

            if (string.IsNullOrWhiteSpace(request.Icon))
            {
                throw new DomainValidationException("Menu icon is required.");
            }

            ValidateSchedule(request.ActiveFromUtc, request.ActiveUntilUtc);
        }

        private static void ValidateSchedule(DateTime? activeFromUtc, DateTime? activeUntilUtc)
        {
            if (activeFromUtc.HasValue && activeUntilUtc.HasValue && activeUntilUtc <= activeFromUtc)
                throw new DomainValidationException("Feature schedule end time must be after its start time.");
        }

        private static bool IsRecoveryControl(string portal, string path) =>
            path == $"/{portal}" || (portal == "admin" && path == "/admin/settings");

        private static void ValidateRecoveryControl(string portal, string path, SaveMenuItemRequest request)
        {
            if (IsRecoveryControl(portal, path)
                && (!request.IsActive || request.ActiveFromUtc.HasValue || request.ActiveUntilUtc.HasValue))
            {
                throw new DomainValidationException("Portal dashboards and Admin Settings must remain permanently enabled so academy features can be restored.");
            }
        }

        /// <summary>
        /// RequiredModule was a compile-time-checked enum on the wire until it became a plain
        /// string key (to allow gating on an Admin-defined custom module) — model binding no
        /// longer rejects a bogus value on its own.
        /// </summary>
        private async Task ValidateRequiredModuleAsync(string? requiredModule, CancellationToken cancellationToken)
        {
            if (requiredModule is null)
            {
                return;
            }

            var exists = await _unitOfWork.Repository<domain.Entities.Users.PermissionModuleDefinition>()
                .ExistsAsync(m => m.Key.ToLower() == requiredModule.ToLower(), cancellationToken);
            if (!exists)
            {
                throw new DomainValidationException($"Unknown permission module '{requiredModule}'.");
            }
        }

        private static void Apply(MenuItem item, SaveMenuItemRequest request, string portal, string path)
        {
            item.Portal = portal;
            item.Section = string.IsNullOrWhiteSpace(request.Section) ? null : request.Section.Trim();
            item.SectionOrder = request.SectionOrder;
            item.Label = request.Label.Trim();
            item.Path = path;
            item.Icon = request.Icon.Trim();
            item.SortOrder = request.SortOrder;
            item.IsActive = request.IsActive;
            item.ActiveFromUtc = request.ActiveFromUtc?.ToUniversalTime();
            item.ActiveUntilUtc = request.ActiveUntilUtc?.ToUniversalTime();
            item.DisabledMessage = string.IsNullOrWhiteSpace(request.DisabledMessage) ? null : request.DisabledMessage.Trim();
            item.RequiredModule = request.RequiredModule;
        }

        private static MenuItemDto ToDto(MenuItem item) => new()
        {
            Id = item.Id,
            Portal = item.Portal,
            Section = item.Section,
            SectionOrder = item.SectionOrder,
            Label = item.Label,
            Path = item.Path,
            Icon = item.Icon,
            SortOrder = item.SortOrder,
            IsActive = item.IsActive
                && (!item.ActiveFromUtc.HasValue || item.ActiveFromUtc <= DateTime.UtcNow)
                && (!item.ActiveUntilUtc.HasValue || item.ActiveUntilUtc > DateTime.UtcNow),
            ConfiguredIsActive = item.IsActive,
            ActiveFromUtc = item.ActiveFromUtc,
            ActiveUntilUtc = item.ActiveUntilUtc,
            DisabledMessage = item.DisabledMessage,
            RequiredModule = item.RequiredModule,
        };
    }
}
