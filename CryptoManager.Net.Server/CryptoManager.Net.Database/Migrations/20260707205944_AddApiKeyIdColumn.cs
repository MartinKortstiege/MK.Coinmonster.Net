using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddApiKeyIdColumn : Migration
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

            migrationBuilder.AddForeignKey(
                name: "FK_UserBalances_UserApiKeys_ApiKeyId",
                table: "UserBalances",
                column: "ApiKeyId",
                principalTable: "UserApiKeys",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_UserBalances_UserApiKeys_ApiKeyId",
                table: "UserBalances");

            migrationBuilder.DropIndex(
                name: "IX_UserBalances_ApiKeyId",
                table: "UserBalances");

            migrationBuilder.DropColumn(
                name: "ApiKeyId",
                table: "UserBalances");
        }
    }
}
