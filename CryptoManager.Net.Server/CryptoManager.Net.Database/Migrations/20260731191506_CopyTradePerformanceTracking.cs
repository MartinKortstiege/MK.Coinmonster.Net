using System;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class CopyTradePerformanceTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastRealizedAt",
                table: "CopyTrades",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RealizedPnl",
                table: "CopyTrades",
                type: "decimal(28,8)",
                precision: 28,
                scale: 8,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MasterTrades",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CopyGroupId = table.Column<int>(type: "int", nullable: false),
                    ExchangeOrderId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BaseAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    QuoteAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Side = table.Column<int>(type: "int", nullable: false),
                    PositionSide = table.Column<int>(type: "int", nullable: false),
                    Qty = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    EntryPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    ExitPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    RealizedPnl = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    LastRealizedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MasterTrades", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MasterTrades_CopyGroups_CopyGroupId",
                        column: x => x.CopyGroupId,
                        principalTable: "CopyGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MasterTrades_CopyGroupId_ExchangeOrderId",
                table: "MasterTrades",
                columns: new[] { "CopyGroupId", "ExchangeOrderId" },
                unique: true);

            // One-time backfill: before this migration, RealizedPnl was only ever journaled as unstructured
            // JSON (never a queryable column), and the old computation had no sign correction for Short
            // trades (see CopyTradeExecutor.cs's fix in the same commit as this migration). A trade closed
            // across multiple partial closes has one journal row per close, each carrying only that chunk's
            // own RealizedPnl (not a running total) - SUM them per CopyTradeId to match the new in-app
            // accumulation logic (trade.RealizedPnl += each close's contribution), then apply the sign
            // correction once to the aggregate (valid by distributivity: -1*(a+b) = -1*a + -1*b).
            // LastRealizedAt is backfilled from the latest matching journal entry's own Timestamp, so a
            // trade backfilled by this migration can still correctly show up in a "today" query if its real
            // last close genuinely happened today (before this migration ran). Only fills rows that are
            // still NULL, so re-running this migration (or a manual backfill later) never clobbers values
            // the app has since written itself.
            migrationBuilder.Sql($@"
UPDATE ct
SET ct.RealizedPnl = agg.TotalRealizedPnl * CASE WHEN ct.Side = {(int)SharedOrderSide.Sell} THEN -1 ELSE 1 END,
    ct.LastRealizedAt = agg.LastTimestamp
FROM CopyTrades ct
JOIN (
    SELECT CopyTradeId,
           SUM(CAST(JSON_VALUE(MessageJson, '$.After.RealizedPnl') AS decimal(28,8))) AS TotalRealizedPnl,
           MAX(Timestamp) AS LastTimestamp
    FROM CopyJournalEntries
    WHERE EventType IN ({(int)CopyJournalEventType.Closed}, {(int)CopyJournalEventType.PartiallyClosed})
        AND CopyTradeId IS NOT NULL
        AND JSON_VALUE(MessageJson, '$.After.RealizedPnl') IS NOT NULL
    GROUP BY CopyTradeId
) agg ON agg.CopyTradeId = ct.Id
WHERE ct.RealizedPnl IS NULL;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MasterTrades");

            migrationBuilder.DropColumn(
                name: "LastRealizedAt",
                table: "CopyTrades");

            migrationBuilder.DropColumn(
                name: "RealizedPnl",
                table: "CopyTrades");
        }
    }
}
