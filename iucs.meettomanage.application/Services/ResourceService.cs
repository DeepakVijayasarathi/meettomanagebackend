using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Resources;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Mappings;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Resources;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public class ResourceService : IResourceService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuditLogService _auditLog;

        public ResourceService(IUnitOfWork unitOfWork, IAuditLogService auditLog)
        {
            _unitOfWork = unitOfWork;
            _auditLog = auditLog;
        }

        public async Task<IReadOnlyList<ResourceDto>> ListAsync(
            ResourceType? type,
            CancellationToken cancellationToken = default)
        {
            var query = _unitOfWork.Repository<Resource>().Query();
            if (type.HasValue)
            {
                query = query.Where(r => r.Type == type.Value);
            }

            var resources = await query.OrderByDescending(r => r.CreatedAtUtc).ToListAsync(cancellationToken);
            return resources.Select(r => r.ToDto()).ToList();
        }

        public async Task<IReadOnlyList<ResourceDto>> ListForTeacherUserAsync(
            Guid userId,
            ResourceType? type,
            CancellationToken cancellationToken = default)
        {
            var (batchIds, _) = await ResolveTeacherScopeAsync(userId, cancellationToken);

            // A resource shared to a batch carries an audience (teachers / parents / both): the teacher
            // sees it only when it includes teachers. Folder shares to the teacher's batches count the
            // same way (a folder reaches every file in it and its subfolders).
            var visibleResourceIds = _unitOfWork.Repository<ResourceBatchVisibility>().Query()
                .Where(v => batchIds.Contains(v.BatchId) && v.Audience != ResourceAudience.ParentsOnly)
                .Select(v => v.ResourceId);
            var anyVisibilityRow = _unitOfWork.Repository<ResourceBatchVisibility>().Query()
                .Select(v => v.ResourceId);
            var teacherFolderIds = await GetTeacherFolderIdsAsync(userId, batchIds, cancellationToken);

            // The legacy single BatchId fallback applies only to resources with no per-batch share rows
            // at all; otherwise the rows (and their audience) are the whole answer. There is no
            // course-wide fallback: a teacher only ever sees what is tied to a batch assigned to them.
            var query = _unitOfWork.Repository<Resource>().Query()
                .Include(r => r.Batch)
                .Where(r =>
                    visibleResourceIds.Contains(r.Id) ||
                    (r.FolderId != null && teacherFolderIds.Contains(r.FolderId.Value)) ||
                    (!anyVisibilityRow.Contains(r.Id) && r.BatchId != null && batchIds.Contains(r.BatchId.Value)));

            if (type.HasValue)
            {
                query = query.Where(r => r.Type == type.Value);
            }

            var resources = await query.OrderByDescending(r => r.CreatedAtUtc).ToListAsync(cancellationToken);
            return await WithVisibleBatchNamesAsync(resources, cancellationToken);
        }

        public async Task<IReadOnlyList<TeacherResourceFolderDto>> ListFoldersForTeacherUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var (batchIds, _) = await ResolveTeacherScopeAsync(userId, cancellationToken);
            var visibleFolderIds = await GetTeacherFolderIdsAsync(userId, batchIds, cancellationToken);
            var visibleResources = await ListForTeacherUserAsync(userId, null, cancellationToken);
            visibleFolderIds.UnionWith(
                visibleResources.Where(resource => resource.FolderId.HasValue).Select(resource => resource.FolderId!.Value));
            if (visibleFolderIds.Count == 0)
            {
                return new List<TeacherResourceFolderDto>();
            }

            var all = await _unitOfWork.Repository<ResourceFolder>().Query()
                .Select(f => new { f.Id, f.Name, f.ParentFolderId })
                .ToListAsync(cancellationToken);
            var byId = all.ToDictionary(f => f.Id);

            // Include every folder reachable through a share, even if it is empty, plus
            // ancestors needed to preserve the folder tree without exposing their siblings.
            var keep = new HashSet<Guid>(visibleFolderIds);
            foreach (var id in visibleFolderIds)
            {
                var cursor = byId.TryGetValue(id, out var folder) ? folder.ParentFolderId : null;
                while (cursor.HasValue && byId.TryGetValue(cursor.Value, out var parent))
                {
                    keep.Add(parent.Id);
                    cursor = parent.ParentFolderId;
                }
            }

            return all.Where(f => keep.Contains(f.Id))
                .OrderBy(f => f.Name)
                .Select(f => new TeacherResourceFolderDto { Id = f.Id, Name = f.Name, ParentFolderId = f.ParentFolderId })
                .ToList();
        }

        /// <summary>Maps to DTOs with every visible batch's name resolved (multi-batch visibility).</summary>
        private async Task<IReadOnlyList<ResourceDto>> WithVisibleBatchNamesAsync(
            List<Resource> resources,
            CancellationToken cancellationToken)
        {
            var ids = resources.Select(r => r.Id).ToList();
            var names = await _unitOfWork.Repository<ResourceBatchVisibility>().Query()
                .Where(v => ids.Contains(v.ResourceId))
                .Select(v => new { v.ResourceId, v.Batch.Name })
                .ToListAsync(cancellationToken);
            var byResource = names.GroupBy(n => n.ResourceId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(n => n.Name).Distinct().ToList());

            return resources.Select(r =>
            {
                var dto = r.ToDto();
                if (byResource.TryGetValue(r.Id, out var batchNames))
                {
                    dto.VisibleBatchNames = batchNames;
                }
                else if (dto.BatchName is not null)
                {
                    dto.VisibleBatchNames = [dto.BatchName];
                }

                return dto;
            }).ToList();
        }

        public async Task<ResourceDto> CreateAsync(
            CreateResourceRequest request,
            string storedRelativePath,
            string? mimeType,
            long sizeBytes,
            CancellationToken cancellationToken = default)
        {
            // Multi-batch visibility: the uploader picks which batch(es) see the resource;
            // the legacy single BatchId stays as the primary batch for display.
            var visibleBatchIds = request.BatchIds.Distinct().ToList();
            if (request.BatchId.HasValue && !visibleBatchIds.Contains(request.BatchId.Value))
            {
                visibleBatchIds.Insert(0, request.BatchId.Value);
            }

            // CourseId/BatchId(s) were never checked against the DB before being written into
            // Resource/ResourceBatchVisibility rows that reference them — a stale dropdown
            // value (or one that got deleted between page-load and submit) hit the FK
            // constraint at SaveChanges as an unhandled DbUpdateException, surfacing as a raw
            // 500 with no indication of what was actually wrong. Checked up front instead, so
            // it's a clean 404 naming the missing id.
            if (request.CourseId.HasValue
                && !await _unitOfWork.Repository<Course>().ExistsAsync(c => c.Id == request.CourseId.Value, cancellationToken))
            {
                throw new NotFoundException(nameof(Course), request.CourseId.Value);
            }
            foreach (var batchId in visibleBatchIds)
            {
                if (!await _unitOfWork.Repository<Batch>().ExistsAsync(b => b.Id == batchId, cancellationToken))
                {
                    throw new NotFoundException(nameof(Batch), batchId);
                }
            }
            if (request.FolderId.HasValue
                && !await _unitOfWork.Repository<ResourceFolder>().ExistsAsync(f => f.Id == request.FolderId.Value, cancellationToken))
            {
                throw new NotFoundException(nameof(ResourceFolder), request.FolderId.Value);
            }

            var resource = new Resource
            {
                FolderId = request.FolderId,
                Title = request.Title.Trim(),
                Type = request.Type,
                FileUrl = storedRelativePath,
                MimeType = mimeType,
                FileSizeBytes = sizeBytes,
                CourseId = request.CourseId,
                BatchId = request.BatchId ?? (visibleBatchIds.Count > 0 ? visibleBatchIds[0] : null),
                // Business rule: reading books are view-only regardless of the flag sent
                IsDownloadable = request.Type == ResourceType.ReadingBook ? false : request.IsDownloadable,
                Description = request.Description,
            };
            await _unitOfWork.Repository<Resource>().AddAsync(resource, cancellationToken);
            foreach (var batchId in visibleBatchIds)
            {
                await _unitOfWork.Repository<ResourceBatchVisibility>().AddAsync(
                    new ResourceBatchVisibility { Resource = resource, BatchId = batchId, Audience = request.Audience }, cancellationToken);
            }

            await _auditLog.StageAsync(AuditAction.Create, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return resource.ToDto();
        }

        public async Task<ResourceDto> CreateFromRecordingAsync(
            AddRecordingResourceRequest request,
            CancellationToken cancellationToken = default)
        {
            var recording = await _unitOfWork.Repository<iucs.meettomanage.domain.Entities.Sessions.SessionRecording>().Query()
                .Include(r => r.ClassSession).ThenInclude(s => s.Batch)
                .FirstOrDefaultAsync(r => r.Id == request.RecordingId, cancellationToken)
                ?? throw new NotFoundException("SessionRecording", request.RecordingId);

            if (request.FolderId.HasValue
                && !await _unitOfWork.Repository<ResourceFolder>().ExistsAsync(f => f.Id == request.FolderId.Value, cancellationToken))
            {
                throw new NotFoundException(nameof(ResourceFolder), request.FolderId.Value);
            }

            // Same recording into the same folder twice is a double click, not a second entry.
            var existing = await _unitOfWork.Repository<Resource>().Query()
                .FirstOrDefaultAsync(r => r.FileUrl == recording.StorageUrl && r.FolderId == request.FolderId, cancellationToken);
            if (existing is not null)
            {
                return existing.ToDto();
            }

            var session = recording.ClassSession;
            var title = string.IsNullOrWhiteSpace(request.Title)
                ? $"{session.Batch?.Name ?? "Class"} — {session.ScheduledStartAtUtc:dd MMM yyyy}"
                : request.Title.Trim();
            if (title.Length > 200)
            {
                title = title[..200];
            }

            var resource = new Resource
            {
                FolderId = request.FolderId,
                Title = title,
                Type = ResourceType.Other,
                FileUrl = recording.StorageUrl,
                MimeType = "video/mp4",
                // Recordings are view-only for parents (the /play endpoint), never downloadable.
                IsDownloadable = false,
                Description = "Class recording",
            };
            await _unitOfWork.Repository<Resource>().AddAsync(resource, cancellationToken);
            await _auditLog.StageAsync(AuditAction.Create, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return resource.ToDto();
        }

        public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var resource = await _unitOfWork.Repository<Resource>().TrackedQuery()
                .FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(Resource), id);

            // Foreign keys are Restrict everywhere, so the grants have to go first.
            var grants = await _unitOfWork.Repository<ResourceAccess>().TrackedQuery()
                .Where(a => a.ResourceId == id).ToListAsync(cancellationToken);
            foreach (var grant in grants)
            {
                _unitOfWork.Repository<ResourceAccess>().Remove(grant);
            }

            var visibility = await _unitOfWork.Repository<ResourceBatchVisibility>().TrackedQuery()
                .Where(v => v.ResourceId == id).ToListAsync(cancellationToken);
            foreach (var row in visibility)
            {
                _unitOfWork.Repository<ResourceBatchVisibility>().Remove(row);
            }

            _unitOfWork.Repository<Resource>().Remove(resource);
            await _auditLog.StageAsync(AuditAction.Delete, nameof(Resource), id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<ResourceDto> CreateForTeacherUserAsync(
            Guid userId,
            CreateResourceRequest request,
            string storedRelativePath,
            string? mimeType,
            long sizeBytes,
            CancellationToken cancellationToken = default)
        {
            var (batchIds, _) = await ResolveTeacherScopeAsync(userId, cancellationToken);
            var requested = request.BatchIds.Concat(request.BatchId.HasValue ? [request.BatchId.Value] : []).Distinct().ToList();
            if (requested.Count == 0 || requested.Any(id => !batchIds.Contains(id)))
            {
                throw new ForbiddenException("You can only upload resources to your own batches.");
            }

            return await CreateAsync(request, storedRelativePath, mimeType, sizeBytes, cancellationToken);
        }

        public async Task<Resource> GetForDownloadAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var resource = await _unitOfWork.Repository<Resource>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(Resource), id);

            await _auditLog.StageAsync(AuditAction.Access, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return resource;
        }

        public async Task<Resource> GetForTeacherDownloadAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        {
            var (batchIds, _) = await ResolveTeacherScopeAsync(userId, cancellationToken);

            var resource = await _unitOfWork.Repository<Resource>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(Resource), id);

            var teacherFolderIds = await GetTeacherFolderIdsAsync(userId, batchIds, cancellationToken);
            var hasShareRows = await _unitOfWork.Repository<ResourceBatchVisibility>()
                .ExistsAsync(v => v.ResourceId == id, cancellationToken);
            var owns =
                await _unitOfWork.Repository<ResourceBatchVisibility>()
                    .ExistsAsync(v => v.ResourceId == id && batchIds.Contains(v.BatchId) && v.Audience != ResourceAudience.ParentsOnly, cancellationToken) ||
                (resource.FolderId.HasValue && teacherFolderIds.Contains(resource.FolderId.Value)) ||
                (!hasShareRows && resource.BatchId.HasValue && batchIds.Contains(resource.BatchId.Value));
            if (!owns)
            {
                throw new ForbiddenException("This resource is not tied to one of your batches.");
            }

            await _auditLog.StageAsync(AuditAction.Access, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return resource;
        }

        /// <summary>
        /// Folders shared with the teacher directly, or with any of their batches for teachers
        /// (audience not parents-only), with their subfolders.
        /// </summary>
        private async Task<HashSet<Guid>> GetTeacherFolderIdsAsync(Guid userId, List<Guid> batchIds, CancellationToken cancellationToken)
        {
            var roots = await _unitOfWork.Repository<ResourceFolderBatchAccess>().Query()
                .Where(a => batchIds.Contains(a.BatchId) && a.Audience != ResourceAudience.ParentsOnly)
                .Select(a => a.FolderId)
                .ToListAsync(cancellationToken);
            roots.AddRange(await _unitOfWork.Repository<ResourceFolderTeacherAccess>().Query()
                .Where(a => a.TeacherProfile.UserId == userId)
                .Select(a => a.FolderId)
                .ToListAsync(cancellationToken));
            if (roots.Count == 0)
            {
                return [];
            }

            var tree = await _unitOfWork.Repository<ResourceFolder>().Query()
                .Select(f => new { f.Id, f.ParentFolderId })
                .ToListAsync(cancellationToken);
            return ResourceFolderTree.WithDescendants(tree.Select(f => (f.Id, f.ParentFolderId)).ToList(), roots);
        }

        /// <summary>Resolves the teacher's batch ids and the distinct course ids of those batches.</summary>
        private async Task<(List<Guid> BatchIds, List<Guid> CourseIds)> ResolveTeacherScopeAsync(
            Guid userId,
            CancellationToken cancellationToken)
        {
            var teacher = await _unitOfWork.Repository<TeacherProfile>()
                .FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken)
                ?? throw new NotFoundException("No teacher profile is linked to the current account.");

            var batches = await _unitOfWork.Repository<Batch>().Query()
                .Where(b => b.TeacherProfileId == teacher.Id)
                .Select(b => new { b.Id, b.CourseId })
                .ToListAsync(cancellationToken);

            return (
                batches.Select(b => b.Id).ToList(),
                batches.Select(b => b.CourseId).Distinct().ToList());
        }

        public async Task GrantAccessAsync(
            Guid resourceId,
            GrantResourceAccessRequest request,
            CancellationToken cancellationToken = default)
        {
            var resourceExists = await _unitOfWork.Repository<Resource>()
                .ExistsAsync(r => r.Id == resourceId, cancellationToken);
            if (!resourceExists)
            {
                throw new NotFoundException(nameof(Resource), resourceId);
            }

            var accessRepository = _unitOfWork.Repository<ResourceAccess>();
            var parentProfileIds = request.ParentProfileIds.Distinct().ToList();

            // Two set-based lookups for the whole grant instead of two per parent id:
            // which of the requested parents actually exist, and which already have a row
            // for this resource. TrackedQuery so the existing rows below can be mutated
            // in place and persisted by the single SaveChangesAsync at the end.
            var knownParentIds = await _unitOfWork.Repository<ParentProfile>().Query()
                .Where(p => parentProfileIds.Contains(p.Id))
                .Select(p => p.Id)
                .ToListAsync(cancellationToken);
            var knownParentIdSet = knownParentIds.ToHashSet();

            var existingByParentId = await accessRepository.TrackedQuery()
                .Where(a => a.ResourceId == resourceId && parentProfileIds.Contains(a.ParentProfileId))
                .ToDictionaryAsync(a => a.ParentProfileId, cancellationToken);

            foreach (var parentProfileId in parentProfileIds)
            {
                if (!knownParentIdSet.Contains(parentProfileId))
                {
                    throw new NotFoundException(nameof(ParentProfile), parentProfileId);
                }

                existingByParentId.TryGetValue(parentProfileId, out var existing);

                if (existing is null)
                {
                    await accessRepository.AddAsync(
                        new ResourceAccess
                        {
                            ResourceId = resourceId,
                            ParentProfileId = parentProfileId,
                            VisibleOnDashboard = request.VisibleOnDashboard,
                        },
                        cancellationToken);
                }
                else
                {
                    existing.VisibleOnDashboard = request.VisibleOnDashboard;
                }
            }

            await _auditLog.StageAsync(AuditAction.Update, nameof(ResourceAccess), resourceId.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<ResourceDto> UpdateAsync(
            Guid id,
            UpdateResourceRequest request,
            CancellationToken cancellationToken = default)
        {
            var resource = await _unitOfWork.Repository<Resource>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(Resource), id);

            // Same rule CreateAsync enforces: reading books never become downloadable.
            resource.IsDownloadable = resource.Type == ResourceType.ReadingBook ? false : request.IsDownloadable;

            await _auditLog.StageAsync(AuditAction.Update, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return resource.ToDto();
        }
    }
}
