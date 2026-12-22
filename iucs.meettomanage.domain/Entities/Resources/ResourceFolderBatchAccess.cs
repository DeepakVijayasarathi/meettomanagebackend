using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Resources
{
    /// <summary>
    /// Shares a whole folder (and every subfolder and file under it) with a batch: every parent with
    /// an actively enrolled child in that batch can view and download it. Resolved at read time, so a
    /// parent who enrols later gets access with no further step, and one whose child leaves the batch
    /// loses it. A folder can be shared with any number of batches, alongside (not instead of) the
    /// per-parent shares in <see cref="ResourceFolderAccess"/>. Created and removed only by staff with
    /// Content Access edit rights.
    /// </summary>
    [Index(nameof(FolderId), nameof(BatchId), IsUnique = true)]
    public class ResourceFolderBatchAccess : BaseEntity
    {
        public Guid FolderId { get; set; }

        public ResourceFolder Folder { get; set; } = null!;

        public Guid BatchId { get; set; }

        public Batch Batch { get; set; } = null!;

        public Guid? GrantedBy { get; set; }

        /// <summary>
        /// Who in the batch gets the folder: its teacher, its parents, or both. Rows that existed before
        /// this setting were parent-only (teachers never saw folder shares) and were migrated to
        /// <see cref="ResourceAudience.ParentsOnly"/>.
        /// </summary>
        public ResourceAudience Audience { get; set; } = ResourceAudience.Both;
    }
}
