using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCopytradingReconciliationFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExitOrderId",
                table: "MasterTrades",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ChildExitOrderId",
                table: "CopyTrades",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ChildExitPrice",
                table: "CopyTrades",
                type: "decimal(28,8)",
                precision: 28,
                scale: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExitOrderId",
                table: "MasterTrades");

            migrationBuilder.DropColumn(
                name: "ChildExitOrderId",
                table: "CopyTrades");

            migrationBuilder.DropColumn(
                name: "ChildExitPrice",
                table: "CopyTrades");
        }
    }
}
