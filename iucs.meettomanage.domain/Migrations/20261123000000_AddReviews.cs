using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations
{
    /// <summary>
    /// Adds reviews and review_requests tables for the review generation system.
    /// Platform-level tables (not per-tenant) — marketing site social proof + outbound invitations.
    /// </summary>
    public partial class AddReviews : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Column names/types mirror the EF model (snake_case, see SaasModelConfiguration.ApplySnakeCaseNames and the
            // model snapshot). The first version of this migration used PascalCase columns and unquoted PascalCase names in
            // the partial-index filters, which Postgres folds to lower case: the filter failed with 'column "isdeleted"
            // does not exist', which aborted every tenant's migration run at this step.
            migrationBuilder.CreateTable(
                name: "reviews",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    rating = table.Column<int>(type: "integer", nullable: false),
                    author_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    author_role = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    response = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    review_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_visible = table.Column<bool>(type: "boolean", nullable: false),
                    academy_tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reviews", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "review_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contact_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    contact_method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    contact_value = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    platform = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    academy_tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    sent_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_requests", x => x.id);
                });

            // Query-support indexes (not part of the EF model, so they do not appear in the snapshot).
            migrationBuilder.CreateIndex(
                name: "ix_reviews_visible_created",
                table: "reviews",
                columns: new[] { "is_visible", "created_at_utc", "id" },
                filter: "\"is_deleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_reviews_academy_created",
                table: "reviews",
                columns: new[] { "academy_tenant_id", "created_at_utc", "id" },
                filter: "\"is_deleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_review_requests_pending",
                table: "review_requests",
                columns: new[] { "status", "expires_at_utc", "created_at_utc", "id" },
                filter: "\"is_deleted\" = FALSE AND \"status\" = 'pending'");

            migrationBuilder.CreateIndex(
                name: "ix_review_requests_academy",
                table: "review_requests",
                columns: new[] { "academy_tenant_id", "created_at_utc", "id" },
                filter: "\"is_deleted\" = FALSE");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "review_requests");
            migrationBuilder.DropTable(name: "reviews");
        }
    }
}
