using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AccountDefaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserApiKeys_UserId",
                table: "UserApiKeys");

            migrationBuilder.AlterColumn<string>(
                name: "Exchange",
                table: "UserApiKeys",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "UserApiKeys",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Backfill: the earliest-created key per (User, Exchange) becomes the default,
            // matching the existing behavior where that key was implicitly "the" key for the exchange.
            migrationBuilder.Sql(@"
UPDATE k SET IsDefault = 1
FROM UserApiKeys k
INNER JOIN (SELECT UserId, Exchange, MIN(Id) AS MinId FROM UserApiKeys GROUP BY UserId, Exchange) f
    ON k.Id = f.MinId");

            migrationBuilder.CreateIndex(
                name: "IX_UserApiKeys_UserId_Exchange",
                table: "UserApiKeys",
                columns: new[] { "UserId", "Exchange" },
                unique: true,
                filter: "[IsDefault] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserApiKeys_UserId_Exchange",
                table: "UserApiKeys");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "UserApiKeys");

            migrationBuilder.AlterColumn<string>(
                name: "Exchange",
                table: "UserApiKeys",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.CreateIndex(
                name: "IX_UserApiKeys_UserId",
                table: "UserApiKeys",
                column: "UserId");
        }
    }
}
