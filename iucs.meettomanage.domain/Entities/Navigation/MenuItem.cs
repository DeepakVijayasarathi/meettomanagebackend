using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Navigation
{
    /// <summary>
    /// One sidebar entry of a portal, maintained by the Admin instead of being
    /// hard-coded in the frontend. Icon is a Lucide icon name resolved client-side.
    /// </summary>
    [Index(nameof(Portal), nameof(Path), IsUnique = true)]
    public class MenuItem : AuditEntity
    {
        /// <summary>Portal key matching the frontend role shells: admin, teacher, parent, subadmin, admission, coordinator, management, student.</summary>
        [MaxLength(32)]
        public string Portal { get; set; } = null!;

        /// <summary>Section heading the item is grouped under; null for the top ungrouped block.</summary>
        [MaxLength(64)]
        public string? Section { get; set; }

        /// <summary>Order of the section within the sidebar; items sharing a section share this value.</summary>
        public int SectionOrder { get; set; }

        [MaxLength(100)]
        public string Label { get; set; } = null!;

        /// <summary>Route path, e.g. "/admin/courses".</summary>
        [MaxLength(200)]
        public string Path { get; set; } = null!;

        /// <summary>Lucide icon component name, e.g. "LayoutDashboard".</summary>
        [MaxLength(64)]
        public string Icon { get; set; } = null!;

        /// <summary>Order of the item within its section.</summary>
        public int SortOrder { get; set; }

        /// <summary>Inactive items stay configured but disappear from the sidebar.</summary>
        public bool IsActive { get; set; } = true;

        /// <summary>Optional UTC window for automatically activating/deactivating the feature.</summary>
        public DateTime? ActiveFromUtc { get; set; }

        public DateTime? ActiveUntilUtc { get; set; }

        [MaxLength(300)]
        public string? DisabledMessage { get; set; }

        /// <summary>Optional module gate: Sub Admins only see the item when granted View on this
        /// module. A PermissionModuleDefinition.Key — built-in enum name or a custom module.</summary>
        [MaxLength(64)]
        public string? RequiredModule { get; set; }
    }
}
