using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class Copytrading : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CopyGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    MasterAccountId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CopyGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CopyGroups_UserApiKeys_MasterAccountId",
                        column: x => x.MasterAccountId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CopyGroups_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CopyLinks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CopyGroupId = table.Column<int>(type: "int", nullable: false),
                    ChildAccountId = table.Column<int>(type: "int", nullable: false),
                    Factor = table.Column<decimal>(type: "decimal(18,8)", precision: 18, scale: 8, nullable: false),
                    MinProfitRatePct = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: true),
                    MinProfitAmount = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    MaxSlPct = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: true),
                    TrailingSlPct = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: true),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CopyLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CopyLinks_CopyGroups_CopyGroupId",
                        column: x => x.CopyGroupId,
                        principalTable: "CopyGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CopyLinks_UserApiKeys_ChildAccountId",
                        column: x => x.ChildAccountId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CopyTrades",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CopyLinkId = table.Column<int>(type: "int", nullable: false),
                    MasterOrderId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    MasterTradeIds = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Side = table.Column<int>(type: "int", nullable: false),
                    MasterQty = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    MasterEntryPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    ChildQty = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    ChildEntryPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    ChildEntryOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ChildTpOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ChildSlOrderId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TpPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    SlPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    TrailingHighWatermark = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    SlMode = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RejectReasonCode = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RejectDetailJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CopyTrades", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CopyTrades_CopyLinks_CopyLinkId",
                        column: x => x.CopyLinkId,
                        principalTable: "CopyLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CopyJournalEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    CopyGroupId = table.Column<int>(type: "int", nullable: false),
                    CopyTradeId = table.Column<int>(type: "int", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Level = table.Column<int>(type: "int", nullable: false),
                    EventType = table.Column<int>(type: "int", nullable: false),
                    MessageJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CopyJournalEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CopyJournalEntries_CopyGroups_CopyGroupId",
                        column: x => x.CopyGroupId,
                        principalTable: "CopyGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CopyJournalEntries_CopyTrades_CopyTradeId",
                        column: x => x.CopyTradeId,
                        principalTable: "CopyTrades",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CopyJournalEntries_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CopyGroups_MasterAccountId",
                table: "CopyGroups",
                column: "MasterAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CopyGroups_UserId",
                table: "CopyGroups",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CopyJournalEntries_CopyGroupId",
                table: "CopyJournalEntries",
                column: "CopyGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_CopyJournalEntries_CopyTradeId",
                table: "CopyJournalEntries",
                column: "CopyTradeId");

            migrationBuilder.CreateIndex(
                name: "IX_CopyJournalEntries_UserId",
                table: "CopyJournalEntries",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CopyLinks_ChildAccountId",
                table: "CopyLinks",
                column: "ChildAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CopyLinks_CopyGroupId_ChildAccountId",
                table: "CopyLinks",
                columns: new[] { "CopyGroupId", "ChildAccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CopyTrades_CopyLinkId_MasterOrderId",
                table: "CopyTrades",
                columns: new[] { "CopyLinkId", "MasterOrderId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CopyJournalEntries");

            migrationBuilder.DropTable(
                name: "CopyTrades");

            migrationBuilder.DropTable(
                name: "CopyLinks");

            migrationBuilder.DropTable(
                name: "CopyGroups");
        }
    }
}
