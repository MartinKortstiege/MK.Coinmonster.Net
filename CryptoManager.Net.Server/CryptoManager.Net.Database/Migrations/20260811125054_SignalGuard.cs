using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class SignalGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EquityGuardEnabled",
                table: "SignalLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "EquityGuardLastWarnedTier",
                table: "SignalLinks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EquityGuardMaxLossAbs",
                table: "SignalLinks",
                type: "decimal(28,8)",
                precision: 28,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EquityGuardMaxLossPct",
                table: "SignalLinks",
                type: "decimal(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OpeningStopped",
                table: "SignalLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SignalPendingApprovals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalTradeId = table.Column<int>(type: "int", nullable: false),
                    SignalJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Answer = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AnsweredAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalPendingApprovals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalPendingApprovals_SignalTrades_SignalTradeId",
                        column: x => x.SignalTradeId,
                        principalTable: "SignalTrades",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SignalPendingApprovals_SignalTradeId",
                table: "SignalPendingApprovals",
                column: "SignalTradeId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SignalPendingApprovals");

            migrationBuilder.DropColumn(
                name: "EquityGuardEnabled",
                table: "SignalLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardLastWarnedTier",
                table: "SignalLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardMaxLossAbs",
                table: "SignalLinks");

            migrationBuilder.DropColumn(
                name: "EquityGuardMaxLossPct",
                table: "SignalLinks");

            migrationBuilder.DropColumn(
                name: "OpeningStopped",
                table: "SignalLinks");
        }
    }
}
