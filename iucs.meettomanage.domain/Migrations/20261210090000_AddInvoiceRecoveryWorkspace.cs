using iucs.meettomanage.domain.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.meettomanage.domain.Migrations
{
    [DbContext(typeof(MeetToManageDbContext))]
    [Migration("20261210090000_AddInvoiceRecoveryWorkspace")]
    public partial class AddInvoiceRecoveryWorkspace : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "last_recovery_contact_at_utc",
                table: "invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "promise_to_pay_on",
                table: "invoices",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "promised_amount",
                table: "invoices",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recovery_notes",
                table: "invoices",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "last_recovery_contact_at_utc", table: "invoices");
            migrationBuilder.DropColumn(name: "promise_to_pay_on", table: "invoices");
            migrationBuilder.DropColumn(name: "promised_amount", table: "invoices");
            migrationBuilder.DropColumn(name: "recovery_notes", table: "invoices");
        }
    }
}
