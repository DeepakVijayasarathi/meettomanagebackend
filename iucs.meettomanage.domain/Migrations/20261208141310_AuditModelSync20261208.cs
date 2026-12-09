using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations
{
    /// <summary>
    /// Re-baselines the EF model snapshot for the review tables. The original
    /// AddReviews migration created these tables directly, so changing the
    /// deployed schema here would drop audit columns and indexes.
    /// </summary>
    public partial class AuditModelSync20261208 : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Snapshot-only migration: the deployed review schema is already complete.
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // No database operation was applied by Up.
        }
    }
}
