using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Learning
{
    /// <summary>One finished step of the phonics quest by a child. Every play is kept: the best one gives the stars, all of them the sound report.</summary>
    [Index(nameof(ChildId))]
    public class QuestAttempt : BaseEntity
    {
        public Guid ChildId { get; set; }

        public Child? Child { get; set; }

        public int Level { get; set; }

        public int Step { get; set; }

        public int Stars { get; set; }

        /// <summary>JSON list of the questions asked: the sounds in each and the ones missed.</summary>
        public string ResultsJson { get; set; } = "[]";
    }

    /// <summary>Something a child bought for their owl with quest stars.</summary>
    [Index(nameof(ChildId))]
    public class QuestPurchase : BaseEntity
    {
        public Guid ChildId { get; set; }

        public Child? Child { get; set; }

        [MaxLength(40)]
        public string ItemKey { get; set; } = null!;

        public int Cost { get; set; }
    }
}
