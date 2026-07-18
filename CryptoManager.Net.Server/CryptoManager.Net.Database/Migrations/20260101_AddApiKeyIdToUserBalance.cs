using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddApiKeyIdToUserBalance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ApiKeyId",
                table: "UserBalances",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserBalances_ApiKeyId",
                table: "UserBalances",
                column: "ApiKeyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserBalances_ApiKeyId",
                table: "UserBalances");

            migrationBuilder.DropColumn(
                name: "ApiKeyId",
                table: "UserBalances");
        }
    }
}
