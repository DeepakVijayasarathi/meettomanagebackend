using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations
{
    /// <inheritdoc />
    public partial class AddMenuFeatureGovernance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "active_from_utc",
                table: "menu_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "active_until_utc",
                table: "menu_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disabled_message",
                table: "menu_items",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            // Older UI versions allowed individual rows sharing one permission module to
            // diverge. Feature API enforcement is module-backed, so normalize each portal's
            // dependency group to disabled when any member was disabled.
            migrationBuilder.Sql("""
                UPDATE menu_items AS item
                SET is_active = FALSE
                WHERE item.required_module IS NOT NULL
                  AND EXISTS (
                    SELECT 1
                    FROM menu_items AS sibling
                    WHERE sibling.portal = item.portal
                      AND sibling.required_module = item.required_module
                      AND sibling.is_active = FALSE
                  );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "active_from_utc",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "active_until_utc",
                table: "menu_items");

            migrationBuilder.DropColumn(
                name: "disabled_message",
                table: "menu_items");
        }
    }
}
