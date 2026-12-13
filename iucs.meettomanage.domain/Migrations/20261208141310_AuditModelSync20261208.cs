using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations
{
    /// <summary>
    /// Re-baselines the EF model snapshot for the review tables; no database operation. AddReviews now creates the tables
    /// with the model's snake_case columns, so there is nothing for this step to change in the database.
    /// </summary>
    public partial class AuditModelSync20261208 : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Snapshot-only migration: AddReviews already creates the model's schema.
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // No database operation was applied by Up.
        }
    }
}
