using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations.Master
{
    /// <inheritdoc />
    public partial class AddTicketApplicationAndClient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "application_name",
                table: "it_ticket",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "Meet to Manage");

            migrationBuilder.AddColumn<string>(
                name: "client_name",
                table: "it_ticket",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            // Tickets raised before this column existed came from a tenant of this application.
            migrationBuilder.Sql("UPDATE it_ticket SET client_name = tenant_name WHERE client_name IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "application_name",
                table: "it_ticket");

            migrationBuilder.DropColumn(
                name: "client_name",
                table: "it_ticket");
        }
    }
}
