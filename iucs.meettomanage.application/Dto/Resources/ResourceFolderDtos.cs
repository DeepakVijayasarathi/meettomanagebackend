using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.application.Dto.Resources
{
    /// <summary>Folder name/parent only, for the folders a teacher can reach (to browse their resources).</summary>
    public class TeacherResourceFolderDto
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = null!;

        public Guid? ParentFolderId { get; set; }
    }

    public class ResourceFolderDto
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = null!;

        public string? Description { get; set; }

        public Guid? ParentFolderId { get; set; }

        /// <summary>Files directly in this folder (not counting subfolders).</summary>
        public int FileCount { get; set; }

        public int SubfolderCount { get; set; }

        /// <summary>Parents this folder is shared with directly.</summary>
        public int SharedParentCount { get; set; }

        /// <summary>Batches this folder is shared with directly (every enrolled parent in them sees it).</summary>
        public int SharedBatchCount { get; set; }
        public int SharedTeacherCount { get; set; }

        public DateTime CreatedAtUtc { get; set; }
    }

    public class CreateResourceFolderRequest
    {
        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = null!;

        [MaxLength(500)]
        public string? Description { get; set; }

        public Guid? ParentFolderId { get; set; }
    }

    public class UpdateResourceFolderRequest
    {
        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = null!;

        [MaxLength(500)]
        public string? Description { get; set; }

        /// <summary>Where the folder should live; null = top level. Moving into itself or its own subfolder is refused.</summary>
        public Guid? ParentFolderId { get; set; }
    }

    /// <summary>A parent a folder is currently shared with.</summary>
    public class ResourceFolderAccessDto
    {
        public Guid ParentProfileId { get; set; }

        public string ParentName { get; set; } = null!;

        public string ParentEmail { get; set; } = null!;

        /// <summary>Comma-separated child names, to tell same-named parents apart.</summary>
        public string ChildNames { get; set; } = "";

        public DateTime SharedAtUtc { get; set; }
    }

    /// <summary>Adds and/or removes parents in one call; no cap on how many.</summary>
    public class SetResourceFolderAccessRequest
    {
        public List<Guid> AddParentProfileIds { get; set; } = [];

        public List<Guid> RemoveParentProfileIds { get; set; } = [];
    }

    /// <summary>A batch a folder is currently shared with.</summary>
    public class ResourceFolderBatchAccessDto
    {
        public Guid BatchId { get; set; }

        public string BatchName { get; set; } = null!;

        public string? CourseName { get; set; }

        public DateTime SharedAtUtc { get; set; }

        /// <summary>Who in the batch gets the folder: its teacher, its parents, or both.</summary>
        public ResourceAudience Audience { get; set; }
    }

    /// <summary>Adds and/or removes batches in one call; no cap on how many.</summary>
    public class SetResourceFolderBatchAccessRequest
    {
        public List<Guid> AddBatchIds { get; set; } = [];

        public List<Guid> RemoveBatchIds { get; set; } = [];

        /// <summary>
        /// Who gets the folder in every batch listed in <see cref="AddBatchIds"/>. A batch that is
        /// already shared has its audience changed to this value instead of being added twice.
        /// </summary>
        public ResourceAudience Audience { get; set; } = ResourceAudience.Both;
    }

    public class MoveResourceRequest
    {
        /// <summary>Destination folder; null = top level.</summary>
        public Guid? FolderId { get; set; }
    }

    public class ResourceFolderTeacherAccessDto
    {
        public Guid TeacherProfileId { get; set; }
        public string TeacherName { get; set; } = string.Empty;
        public DateTime SharedAtUtc { get; set; }
    }

    public class SetResourceFolderTeacherAccessRequest
    {
        public List<Guid> AddTeacherProfileIds { get; set; } = new();
        public List<Guid> RemoveTeacherProfileIds { get; set; } = new();
    }
}
