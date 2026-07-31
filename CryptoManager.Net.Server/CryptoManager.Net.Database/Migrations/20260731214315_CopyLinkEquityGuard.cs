using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class CopyLinkEquityGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CopyingStopped",
                table: "CopyLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EquityGuardEnabled",
                table: "CopyLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "EquityGuardLastWarnedTier",
                table: "CopyLinks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EquityGuardMaxLossAbs",
                table: "CopyLinks",
                type: "decimal(28,8)",
                precision: 28,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EquityGuardMaxLossPct",
                table: "CopyLinks",
                type: "decimal(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CopyingStopped",
                table: "CopyLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardEnabled",
                table: "CopyLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardLastWarnedTier",
                table: "CopyLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardMaxLossAbs",
                table: "CopyLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardMaxLossPct",
                table: "CopyLinks");
        }
    }
}
