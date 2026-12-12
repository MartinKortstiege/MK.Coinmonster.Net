using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class SignalGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SignalGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    SignalSourceId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalGroups_SignalSources_SignalSourceId",
                        column: x => x.SignalSourceId,
                        principalTable: "SignalSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SignalGroups_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SignalLinks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalGroupId = table.Column<int>(type: "int", nullable: false),
                    ChildApiKeyId = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    SizingMode = table.Column<int>(type: "int", nullable: false),
                    SizingValue = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    MaxSlDistancePct = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: true),
                    DailyOpenLimit = table.Column<int>(type: "int", nullable: true),
                    ApprovalRequired = table.Column<bool>(type: "bit", nullable: false),
                    RequiresManualSync = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalLinks_SignalGroups_SignalGroupId",
                        column: x => x.SignalGroupId,
                        principalTable: "SignalGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SignalLinks_UserApiKeys_ChildApiKeyId",
                        column: x => x.ChildApiKeyId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SignalLinkSymbolBlocks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalLinkId = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PositionSide = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalLinkSymbolBlocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalLinkSymbolBlocks_SignalLinks_SignalLinkId",
                        column: x => x.SignalLinkId,
                        principalTable: "SignalLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SignalJournalEntries_SignalGroupId",
                table: "SignalJournalEntries",
                column: "SignalGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_SignalGroups_SignalSourceId",
                table: "SignalGroups",
                column: "SignalSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_SignalGroups_UserId",
                table: "SignalGroups",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SignalLinks_ChildApiKeyId",
                table: "SignalLinks",
                column: "ChildApiKeyId");

            migrationBuilder.CreateIndex(
                name: "IX_SignalLinks_SignalGroupId_ChildApiKeyId",
                table: "SignalLinks",
                columns: new[] { "SignalGroupId", "ChildApiKeyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SignalLinkSymbolBlocks_SignalLinkId_Symbol_PositionSide",
                table: "SignalLinkSymbolBlocks",
                columns: new[] { "SignalLinkId", "Symbol", "PositionSide" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SignalJournalEntries_SignalGroups_SignalGroupId",
                table: "SignalJournalEntries",
                column: "SignalGroupId",
                principalTable: "SignalGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SignalJournalEntries_SignalGroups_SignalGroupId",
                table: "SignalJournalEntries");

            migrationBuilder.DropTable(
                name: "SignalLinkSymbolBlocks");

            migrationBuilder.DropTable(
                name: "SignalLinks");

            migrationBuilder.DropTable(
                name: "SignalGroups");

            migrationBuilder.DropIndex(
                name: "IX_SignalJournalEntries_SignalGroupId",
                table: "SignalJournalEntries");
        }
    }
}
