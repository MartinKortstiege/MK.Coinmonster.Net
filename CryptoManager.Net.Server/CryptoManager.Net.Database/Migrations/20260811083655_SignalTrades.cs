using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class SignalTrades : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SignalTradeId",
                table: "SignalJournalEntries",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SignalPositions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalGroupId = table.Column<int>(type: "int", nullable: false),
                    OpenSourceRef = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Side = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    OpenedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalPositions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalPositions_SignalGroups_SignalGroupId",
                        column: x => x.SignalGroupId,
                        principalTable: "SignalGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SignalTrades",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalLinkId = table.Column<int>(type: "int", nullable: false),
                    SignalPositionId = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BaseAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    QuoteAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Side = table.Column<int>(type: "int", nullable: false),
                    ChildQty = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    ChildEntryPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    ChildEntryOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ChildTpOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ChildSlOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ChildExitPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    ChildExitOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TpPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    SlPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    SlMode = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    SignalPriceEntry = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    SlippagePct = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: true),
                    EntryAmendCount = table.Column<int>(type: "int", nullable: false),
                    ExitAttemptCount = table.Column<int>(type: "int", nullable: false),
                    RejectReasonCode = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RejectDetailJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RealizedPnl = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    LastRealizedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalTrades", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalTrades_SignalLinks_SignalLinkId",
                        column: x => x.SignalLinkId,
                        principalTable: "SignalLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SignalTrades_SignalPositions_SignalPositionId",
                        column: x => x.SignalPositionId,
                        principalTable: "SignalPositions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SignalJournalEntries_SignalTradeId",
                table: "SignalJournalEntries",
                column: "SignalTradeId");

            migrationBuilder.CreateIndex(
                name: "IX_SignalPositions_SignalGroupId_OpenSourceRef",
                table: "SignalPositions",
                columns: new[] { "SignalGroupId", "OpenSourceRef" });

            migrationBuilder.CreateIndex(
                name: "IX_SignalPositions_SignalGroupId_Symbol_Side_Status",
                table: "SignalPositions",
                columns: new[] { "SignalGroupId", "Symbol", "Side", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SignalTrades_SignalLinkId_SignalPositionId",
                table: "SignalTrades",
                columns: new[] { "SignalLinkId", "SignalPositionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SignalTrades_SignalPositionId",
                table: "SignalTrades",
                column: "SignalPositionId");

            migrationBuilder.AddForeignKey(
                name: "FK_SignalJournalEntries_SignalTrades_SignalTradeId",
                table: "SignalJournalEntries",
                column: "SignalTradeId",
                principalTable: "SignalTrades",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SignalJournalEntries_SignalTrades_SignalTradeId",
                table: "SignalJournalEntries");

            migrationBuilder.DropTable(
                name: "SignalTrades");

            migrationBuilder.DropTable(
                name: "SignalPositions");

            migrationBuilder.DropIndex(
                name: "IX_SignalJournalEntries_SignalTradeId",
                table: "SignalJournalEntries");

            migrationBuilder.DropColumn(
                name: "SignalTradeId",
                table: "SignalJournalEntries");
        }
    }
}
