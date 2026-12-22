using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Resources
{
    /// <summary>
    /// Which batch(es) a resource is visible to — the uploader (teacher) chooses them
    /// at upload time. Complements the legacy single Resource.BatchId.
    /// </summary>
    [Index(nameof(ResourceId), nameof(BatchId), IsUnique = true)]
    public class ResourceBatchVisibility : BaseEntity
    {
        public Guid ResourceId { get; set; }

        public Resource Resource { get; set; } = null!;

        public Guid BatchId { get; set; }

        public Batch Batch { get; set; } = null!;

        /// <summary>Who in the batch may open it: its teacher, its parents, or both.</summary>
        public ResourceAudience Audience { get; set; } = ResourceAudience.Both;
    }
}
