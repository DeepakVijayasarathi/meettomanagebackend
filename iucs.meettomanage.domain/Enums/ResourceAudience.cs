namespace iucs.meettomanage.domain.Enums
{
    /// <summary>
    /// Who, inside a batch a resource or folder is shared with, can open it. Stored as an int
    /// (0 = Both) so a row that predates the setting keeps its old reach.
    /// </summary>
    public enum ResourceAudience
    {
        /// <summary>The batch's teacher and the parents of children enrolled in the batch.</summary>
        Both = 0,

        /// <summary>Only the teacher assigned to the batch; parents never see it.</summary>
        TeachersOnly = 1,

        /// <summary>Only parents of children enrolled in the batch; the teacher does not see it.</summary>
        ParentsOnly = 2,
    }
}
