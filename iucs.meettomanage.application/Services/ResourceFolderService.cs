using System.Text.Json;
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
    public class ResourceFolderService : IResourceFolderService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuditLogService _auditLog;

        public ResourceFolderService(IUnitOfWork unitOfWork, IAuditLogService auditLog)
        {
            _unitOfWork = unitOfWork;
            _auditLog = auditLog;
        }

        public async Task<IReadOnlyList<ResourceFolderDto>> ListAsync(CancellationToken cancellationToken = default)
        {
            var folders = await _unitOfWork.Repository<ResourceFolder>().Query()
                .OrderBy(f => f.Name)
                .ToListAsync(cancellationToken);

            var fileCounts = await _unitOfWork.Repository<Resource>().Query()
                .Where(r => r.FolderId != null)
                .GroupBy(r => r.FolderId!.Value)
                .Select(g => new { FolderId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.FolderId, x => x.Count, cancellationToken);
            var sharedCounts = await _unitOfWork.Repository<ResourceFolderAccess>().Query()
                .GroupBy(a => a.FolderId)
                .Select(g => new { FolderId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.FolderId, x => x.Count, cancellationToken);

            var batchSharedCounts = await _unitOfWork.Repository<ResourceFolderBatchAccess>().Query()
                .GroupBy(a => a.FolderId)
                .Select(g => new { FolderId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.FolderId, x => x.Count, cancellationToken);

            var teacherSharedCounts = await _unitOfWork.Repository<ResourceFolderTeacherAccess>().Query()
                .GroupBy(a => a.FolderId)
                .Select(g => new { FolderId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.FolderId, x => x.Count, cancellationToken);

            return folders.Select(f => ToDto(
                f,
                fileCounts.GetValueOrDefault(f.Id),
                folders.Count(c => c.ParentFolderId == f.Id),
                sharedCounts.GetValueOrDefault(f.Id),
                batchSharedCounts.GetValueOrDefault(f.Id),
                teacherSharedCounts.GetValueOrDefault(f.Id))).ToList();
        }

        public async Task<ResourceFolderDto> CreateAsync(CreateResourceFolderRequest request, CancellationToken cancellationToken = default)
        {
            var name = request.Name.Trim();
            if (name.Length == 0)
            {
                throw new DomainValidationException("Give the folder a name.");
            }

            if (request.ParentFolderId.HasValue)
            {
                await RequireFolderAsync(request.ParentFolderId.Value, cancellationToken);
            }
            await EnsureNameFreeAsync(name, request.ParentFolderId, exceptFolderId: null, cancellationToken);

            var folder = new ResourceFolder { Name = name, Description = Clean(request.Description), ParentFolderId = request.ParentFolderId };
            await _unitOfWork.Repository<ResourceFolder>().AddAsync(folder, cancellationToken);
            await _auditLog.StageAsync(AuditAction.Create, nameof(ResourceFolder), folder.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToDto(folder, 0, 0, 0, 0, 0);
        }

        public async Task<ResourceFolderDto> UpdateAsync(Guid id, UpdateResourceFolderRequest request, CancellationToken cancellationToken = default)
        {
            var folder = await _unitOfWork.Repository<ResourceFolder>().TrackedQuery()
                .FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(ResourceFolder), id);

            var name = request.Name.Trim();
            if (name.Length == 0)
            {
                throw new DomainValidationException("Give the folder a name.");
            }

            if (request.ParentFolderId != folder.ParentFolderId)
            {
                if (request.ParentFolderId.HasValue)
                {
                    await RequireFolderAsync(request.ParentFolderId.Value, cancellationToken);
                    var all = await LoadTreeAsync(cancellationToken);
                    // A folder can't be moved into itself or anything beneath it.
                    if (ResourceFolderTree.WithDescendants(all, [id]).Contains(request.ParentFolderId.Value))
                    {
                        throw new DomainValidationException("A folder can't be moved into itself or one of its own subfolders.");
                    }
                }
                folder.ParentFolderId = request.ParentFolderId;
            }

            await EnsureNameFreeAsync(name, folder.ParentFolderId, exceptFolderId: id, cancellationToken);
            folder.Name = name;
            folder.Description = Clean(request.Description);
            _unitOfWork.Repository<ResourceFolder>().Update(folder);
            await _auditLog.StageAsync(AuditAction.Update, nameof(ResourceFolder), folder.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            var files = await _unitOfWork.Repository<Resource>().Query().CountAsync(r => r.FolderId == id, cancellationToken);
            var subs = await _unitOfWork.Repository<ResourceFolder>().Query().CountAsync(f => f.ParentFolderId == id, cancellationToken);
            var shared = await _unitOfWork.Repository<ResourceFolderAccess>().Query().CountAsync(a => a.FolderId == id, cancellationToken);
            var sharedBatches = await _unitOfWork.Repository<ResourceFolderBatchAccess>().Query().CountAsync(a => a.FolderId == id, cancellationToken);
            var sharedTeachers = await _unitOfWork.Repository<ResourceFolderTeacherAccess>().Query().CountAsync(a => a.FolderId == id, cancellationToken);
            return ToDto(folder, files, subs, shared, sharedBatches, sharedTeachers);
        }

        public async Task DeleteAsync(Guid id, bool deleteContents = false, CancellationToken cancellationToken = default)
        {
            var folder = await _unitOfWork.Repository<ResourceFolder>().TrackedQuery()
                .FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(ResourceFolder), id);

            if (deleteContents)
            {
                await DeleteContentsAsync(id, cancellationToken);
                return;
            }

            if (await _unitOfWork.Repository<Resource>().ExistsAsync(r => r.FolderId == id, cancellationToken)
                || await _unitOfWork.Repository<ResourceFolder>().ExistsAsync(f => f.ParentFolderId == id, cancellationToken))
            {
                throw new DomainValidationException("This folder isn't empty. Move or delete its files and subfolders first.");
            }

            var access = await _unitOfWork.Repository<ResourceFolderAccess>().TrackedQuery()
                .Where(a => a.FolderId == id).ToListAsync(cancellationToken);
            foreach (var row in access)
            {
                _unitOfWork.Repository<ResourceFolderAccess>().Remove(row);
            }

            var batchAccess = await _unitOfWork.Repository<ResourceFolderBatchAccess>().TrackedQuery()
                .Where(a => a.FolderId == id).ToListAsync(cancellationToken);
            foreach (var row in batchAccess)
            {
                _unitOfWork.Repository<ResourceFolderBatchAccess>().Remove(row);
            }

            foreach (var row in await _unitOfWork.Repository<ResourceFolderTeacherAccess>().TrackedQuery()
                .Where(a => a.FolderId == id).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceFolderTeacherAccess>().Remove(row);
            }

            _unitOfWork.Repository<ResourceFolder>().Remove(folder);
            await _auditLog.StageAsync(AuditAction.Delete, nameof(ResourceFolder), id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        /// <summary>
        /// Deletes the folder together with every file and subfolder inside it. Foreign keys are Restrict, so
        /// grants and visibility rows go first (same as deleting a single file), then files, then folders.
        /// </summary>
        private async Task DeleteContentsAsync(Guid id, CancellationToken cancellationToken)
        {
            var all = await _unitOfWork.Repository<ResourceFolder>().Query()
                .Select(f => new { f.Id, f.ParentFolderId }).ToListAsync(cancellationToken);
            var ids = ResourceFolderTree.WithDescendants(all.Select(f => (f.Id, f.ParentFolderId)).ToList(), [id]).ToList();

            var resources = await _unitOfWork.Repository<Resource>().TrackedQuery()
                .Where(r => r.FolderId != null && ids.Contains(r.FolderId.Value)).ToListAsync(cancellationToken);
            var resourceIds = resources.Select(r => r.Id).ToList();

            foreach (var row in await _unitOfWork.Repository<ResourceAccess>().TrackedQuery()
                .Where(a => resourceIds.Contains(a.ResourceId)).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceAccess>().Remove(row);
            }
            foreach (var row in await _unitOfWork.Repository<ResourceBatchVisibility>().TrackedQuery()
                .Where(v => resourceIds.Contains(v.ResourceId)).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceBatchVisibility>().Remove(row);
            }
            foreach (var resource in resources)
            {
                _unitOfWork.Repository<Resource>().Remove(resource);
                await _auditLog.StageAsync(AuditAction.Delete, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            }

            foreach (var row in await _unitOfWork.Repository<ResourceFolderAccess>().TrackedQuery()
                .Where(a => ids.Contains(a.FolderId)).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceFolderAccess>().Remove(row);
            }
            foreach (var row in await _unitOfWork.Repository<ResourceFolderBatchAccess>().TrackedQuery()
                .Where(a => ids.Contains(a.FolderId)).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceFolderBatchAccess>().Remove(row);
            }
            foreach (var row in await _unitOfWork.Repository<ResourceFolderTeacherAccess>().TrackedQuery()
                .Where(a => ids.Contains(a.FolderId)).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceFolderTeacherAccess>().Remove(row);
            }
            foreach (var folder in await _unitOfWork.Repository<ResourceFolder>().TrackedQuery()
                .Where(f => ids.Contains(f.Id)).ToListAsync(cancellationToken))
            {
                _unitOfWork.Repository<ResourceFolder>().Remove(folder);
                await _auditLog.StageAsync(AuditAction.Delete, nameof(ResourceFolder), folder.Id.ToString(), cancellationToken: cancellationToken);
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<ResourceFolderAccessDto>> ListAccessAsync(Guid folderId, CancellationToken cancellationToken = default)
        {
            await RequireFolderAsync(folderId, cancellationToken);
            return await ReadAccessAsync(folderId, cancellationToken);
        }

        public async Task<IReadOnlyList<ResourceFolderAccessDto>> SetAccessAsync(
            Guid folderId, Guid actorUserId, SetResourceFolderAccessRequest request, CancellationToken cancellationToken = default)
        {
            await RequireFolderAsync(folderId, cancellationToken);
            var toAdd = request.AddParentProfileIds.Distinct().ToList();
            var toRemove = request.RemoveParentProfileIds.Distinct().Except(toAdd).ToList();

            var repo = _unitOfWork.Repository<ResourceFolderAccess>();
            var existing = await repo.TrackedQuery().Where(a => a.FolderId == folderId).ToListAsync(cancellationToken);

            if (toAdd.Count > 0)
            {
                var known = (await _unitOfWork.Repository<ParentProfile>().Query()
                        .Where(p => toAdd.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken)).ToHashSet();
                var missing = toAdd.FirstOrDefault(p => !known.Contains(p));
                if (missing != Guid.Empty)
                {
                    throw new NotFoundException(nameof(ParentProfile), missing);
                }

                var already = existing.Select(a => a.ParentProfileId).ToHashSet();
                foreach (var parentId in toAdd.Where(p => !already.Contains(p)))
                {
                    await repo.AddAsync(new ResourceFolderAccess { FolderId = folderId, ParentProfileId = parentId, GrantedBy = actorUserId }, cancellationToken);
                }
            }

            foreach (var row in existing.Where(a => toRemove.Contains(a.ParentProfileId)))
            {
                repo.Remove(row);
            }

            if (toAdd.Count > 0 || toRemove.Count > 0)
            {
                await _auditLog.StageAsync(
                    AuditAction.Update,
                    "ResourceFolderSharing",
                    folderId.ToString(),
                    JsonSerializer.Serialize(new { shared = toAdd, unshared = toRemove }),
                    cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return await ReadAccessAsync(folderId, cancellationToken);
        }

        public async Task<IReadOnlyList<ResourceFolderBatchAccessDto>> ListBatchAccessAsync(Guid folderId, CancellationToken cancellationToken = default)
        {
            await RequireFolderAsync(folderId, cancellationToken);
            return await ReadBatchAccessAsync(folderId, cancellationToken);
        }

        public async Task<IReadOnlyList<ResourceFolderBatchAccessDto>> SetBatchAccessAsync(
            Guid folderId, Guid actorUserId, SetResourceFolderBatchAccessRequest request, CancellationToken cancellationToken = default)
        {
            await RequireFolderAsync(folderId, cancellationToken);
            var toAdd = request.AddBatchIds.Distinct().ToList();
            var toRemove = request.RemoveBatchIds.Distinct().Except(toAdd).ToList();

            var repo = _unitOfWork.Repository<ResourceFolderBatchAccess>();
            var existing = await repo.TrackedQuery().Where(a => a.FolderId == folderId).ToListAsync(cancellationToken);

            if (toAdd.Count > 0)
            {
                var known = (await _unitOfWork.Repository<Batch>().Query()
                        .Where(b => toAdd.Contains(b.Id)).Select(b => b.Id).ToListAsync(cancellationToken)).ToHashSet();
                var missing = toAdd.FirstOrDefault(b => !known.Contains(b));
                if (missing != Guid.Empty)
                {
                    throw new NotFoundException(nameof(Batch), missing);
                }

                var already = existing.Select(a => a.BatchId).ToHashSet();
                foreach (var batchId in toAdd.Where(b => !already.Contains(b)))
                {
                    await repo.AddAsync(new ResourceFolderBatchAccess
                    {
                        FolderId = folderId, BatchId = batchId, GrantedBy = actorUserId, Audience = request.Audience,
                    }, cancellationToken);
                }

                // Re-sharing a batch that already has the folder just changes who it reaches.
                foreach (var row in existing.Where(a => toAdd.Contains(a.BatchId) && a.Audience != request.Audience))
                {
                    row.Audience = request.Audience;
                    repo.Update(row);
                }
            }

            foreach (var row in existing.Where(a => toRemove.Contains(a.BatchId)))
            {
                repo.Remove(row);
            }

            if (toAdd.Count > 0 || toRemove.Count > 0)
            {
                await _auditLog.StageAsync(
                    AuditAction.Update,
                    "ResourceFolderBatchSharing",
                    folderId.ToString(),
                    JsonSerializer.Serialize(new { shared = toAdd, unshared = toRemove, audience = request.Audience.ToString() }),
                    cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return await ReadBatchAccessAsync(folderId, cancellationToken);
        }

        public async Task<IReadOnlyList<ResourceFolderTeacherAccessDto>> ListTeacherAccessAsync(Guid folderId, CancellationToken cancellationToken = default)
        {
            await RequireFolderAsync(folderId, cancellationToken);
            return await ReadTeacherAccessAsync(folderId, cancellationToken);
        }

        public async Task<IReadOnlyList<ResourceFolderTeacherAccessDto>> SetTeacherAccessAsync(
            Guid folderId, Guid actorUserId, SetResourceFolderTeacherAccessRequest request, CancellationToken cancellationToken = default)
        {
            await RequireFolderAsync(folderId, cancellationToken);
            var toAdd = request.AddTeacherProfileIds.Distinct().ToList();
            var toRemove = request.RemoveTeacherProfileIds.Distinct().Except(toAdd).ToList();

            var repo = _unitOfWork.Repository<ResourceFolderTeacherAccess>();
            var existing = await repo.TrackedQuery().Where(a => a.FolderId == folderId).ToListAsync(cancellationToken);

            if (toAdd.Count > 0)
            {
                var known = (await _unitOfWork.Repository<TeacherProfile>().Query()
                        .Where(t => toAdd.Contains(t.Id)).Select(t => t.Id).ToListAsync(cancellationToken)).ToHashSet();
                var missing = toAdd.FirstOrDefault(t => !known.Contains(t));
                if (missing != Guid.Empty)
                {
                    throw new NotFoundException(nameof(TeacherProfile), missing);
                }

                var already = existing.Select(a => a.TeacherProfileId).ToHashSet();
                foreach (var teacherId in toAdd.Where(t => !already.Contains(t)))
                {
                    await repo.AddAsync(new ResourceFolderTeacherAccess { FolderId = folderId, TeacherProfileId = teacherId, GrantedBy = actorUserId }, cancellationToken);
                }
            }

            foreach (var row in existing.Where(a => toRemove.Contains(a.TeacherProfileId)))
            {
                repo.Remove(row);
            }

            if (toAdd.Count > 0 || toRemove.Count > 0)
            {
                await _auditLog.StageAsync(
                    AuditAction.Update,
                    "ResourceFolderTeacherSharing",
                    folderId.ToString(),
                    JsonSerializer.Serialize(new { shared = toAdd, unshared = toRemove }),
                    cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return await ReadTeacherAccessAsync(folderId, cancellationToken);
        }

        private async Task<IReadOnlyList<ResourceFolderTeacherAccessDto>> ReadTeacherAccessAsync(Guid folderId, CancellationToken cancellationToken)
        {
            var rows = await _unitOfWork.Repository<ResourceFolderTeacherAccess>().Query()
                .Include(a => a.TeacherProfile).ThenInclude(t => t.User)
                .Where(a => a.FolderId == folderId)
                .OrderBy(a => a.TeacherProfile.User.FirstName)
                .ToListAsync(cancellationToken);
            return rows.Select(a => new ResourceFolderTeacherAccessDto
            {
                TeacherProfileId = a.TeacherProfileId,
                TeacherName = $"{a.TeacherProfile.User.FirstName} {a.TeacherProfile.User.LastName}".Trim(),
                SharedAtUtc = a.CreatedAtUtc,
            }).ToList();
        }

        public async Task<ResourceDto> MoveResourceAsync(Guid resourceId, MoveResourceRequest request, CancellationToken cancellationToken = default)
        {
            var resource = await _unitOfWork.Repository<Resource>().TrackedQuery()
                .Include(r => r.Batch)
                .FirstOrDefaultAsync(r => r.Id == resourceId, cancellationToken)
                ?? throw new NotFoundException(nameof(Resource), resourceId);
            if (request.FolderId.HasValue)
            {
                await RequireFolderAsync(request.FolderId.Value, cancellationToken);
            }

            resource.FolderId = request.FolderId;
            _unitOfWork.Repository<Resource>().Update(resource);
            await _auditLog.StageAsync(AuditAction.Update, nameof(Resource), resource.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return resource.ToDto();
        }

        private async Task<IReadOnlyList<ResourceFolderAccessDto>> ReadAccessAsync(Guid folderId, CancellationToken cancellationToken)
        {
            var rows = await _unitOfWork.Repository<ResourceFolderAccess>().Query()
                .Include(a => a.ParentProfile).ThenInclude(p => p.User)
                .Include(a => a.ParentProfile).ThenInclude(p => p.Children)
                .Where(a => a.FolderId == folderId)
                .OrderBy(a => a.ParentProfile.User.FirstName)
                .ToListAsync(cancellationToken);
            return rows.Select(a => new ResourceFolderAccessDto
            {
                ParentProfileId = a.ParentProfileId,
                ParentName = $"{a.ParentProfile.User.FirstName} {a.ParentProfile.User.LastName}".Trim(),
                ParentEmail = a.ParentProfile.User.Email,
                ChildNames = string.Join(", ", a.ParentProfile.Children.Select(c => c.FirstName)),
                SharedAtUtc = a.CreatedAtUtc,
            }).ToList();
        }

        private async Task<IReadOnlyList<ResourceFolderBatchAccessDto>> ReadBatchAccessAsync(Guid folderId, CancellationToken cancellationToken)
        {
            var rows = await _unitOfWork.Repository<ResourceFolderBatchAccess>().Query()
                .Include(a => a.Batch).ThenInclude(b => b.Course)
                .Where(a => a.FolderId == folderId)
                .ToListAsync(cancellationToken);
            return rows.OrderBy(a => a.Batch.Name).Select(a => new ResourceFolderBatchAccessDto
            {
                BatchId = a.BatchId,
                BatchName = a.Batch.Name,
                CourseName = a.Batch.Course?.Name,
                SharedAtUtc = a.CreatedAtUtc,
                Audience = a.Audience,
            }).ToList();
        }

        private async Task<List<(Guid Id, Guid? ParentId)>> LoadTreeAsync(CancellationToken cancellationToken)
        {
            var rows = await _unitOfWork.Repository<ResourceFolder>().Query()
                .Select(f => new { f.Id, f.ParentFolderId })
                .ToListAsync(cancellationToken);
            return rows.Select(f => (f.Id, f.ParentFolderId)).ToList();
        }

        private async Task RequireFolderAsync(Guid id, CancellationToken cancellationToken)
        {
            if (!await _unitOfWork.Repository<ResourceFolder>().ExistsAsync(f => f.Id == id, cancellationToken))
            {
                throw new NotFoundException(nameof(ResourceFolder), id);
            }
        }

        private async Task EnsureNameFreeAsync(string name, Guid? parentId, Guid? exceptFolderId, CancellationToken cancellationToken)
        {
            var lower = name.ToLower();
            var clash = await _unitOfWork.Repository<ResourceFolder>().ExistsAsync(
                f => f.ParentFolderId == parentId && f.Name.ToLower() == lower && (exceptFolderId == null || f.Id != exceptFolderId),
                cancellationToken);
            if (clash)
            {
                throw new ConflictException($"A folder named \"{name}\" already exists here.");
            }
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static ResourceFolderDto ToDto(ResourceFolder f, int files, int subfolders, int shared, int sharedBatches, int sharedTeachers) => new()
        {
            Id = f.Id,
            Name = f.Name,
            Description = f.Description,
            ParentFolderId = f.ParentFolderId,
            FileCount = files,
            SubfolderCount = subfolders,
            SharedParentCount = shared,
            SharedBatchCount = sharedBatches,
            SharedTeacherCount = sharedTeachers,
            CreatedAtUtc = f.CreatedAtUtc,
        };
    }
}
