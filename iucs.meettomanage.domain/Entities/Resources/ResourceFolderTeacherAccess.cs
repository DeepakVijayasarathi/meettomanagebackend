using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Resources
{
    /// <summary>
    /// Shares a whole folder (and every subfolder and file under it) with one teacher, whether or not
    /// it is tied to any of their batches. Created and removed only by staff with Content Access edit
    /// rights (Admin / RM).
    /// </summary>
    [Index(nameof(FolderId), nameof(TeacherProfileId), IsUnique = true)]
    public class ResourceFolderTeacherAccess : BaseEntity
    {
        public Guid FolderId { get; set; }

        public ResourceFolder Folder { get; set; } = null!;

        public Guid TeacherProfileId { get; set; }

        public TeacherProfile TeacherProfile { get; set; } = null!;

        public Guid? GrantedBy { get; set; }
    }
}
