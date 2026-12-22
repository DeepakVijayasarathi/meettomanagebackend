using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations
{
    /// <inheritdoc />
    public partial class ResourceAudience : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "audience",
                table: "resource_folder_batch_accesses",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Both");

            // Folder shares to a batch only ever reached parents before this setting existed (teachers
            // never saw them), so existing rows keep exactly that reach. New shares default to Both.
            migrationBuilder.Sql("UPDATE resource_folder_batch_accesses SET audience = 'ParentsOnly';");

            // Batch visibility rows already reached the batch's teacher and parents: Both preserves that.
            migrationBuilder.AddColumn<string>(
                name: "audience",
                table: "resource_batch_visibilities",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Both");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "audience",
                table: "resource_folder_batch_accesses");

            migrationBuilder.DropColumn(
                name: "audience",
                table: "resource_batch_visibilities");
        }
    }
}
