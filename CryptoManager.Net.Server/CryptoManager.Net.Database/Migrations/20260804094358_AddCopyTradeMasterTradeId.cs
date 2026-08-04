using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCopyTradeMasterTradeId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MasterTradeId",
                table: "CopyTrades",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CopyTrades_MasterTradeId",
                table: "CopyTrades",
                column: "MasterTradeId");

            migrationBuilder.AddForeignKey(
                name: "FK_CopyTrades_MasterTrades_MasterTradeId",
                table: "CopyTrades",
                column: "MasterTradeId",
                principalTable: "MasterTrades",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CopyTrades_MasterTrades_MasterTradeId",
                table: "CopyTrades");

            migrationBuilder.DropIndex(
                name: "IX_CopyTrades_MasterTradeId",
                table: "CopyTrades");

            migrationBuilder.DropColumn(
                name: "MasterTradeId",
                table: "CopyTrades");
        }
    }
}
