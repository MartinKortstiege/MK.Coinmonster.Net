using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class SignalIngest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProcessedSignalEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalSourceId = table.Column<int>(type: "int", nullable: false),
                    SourceRef = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedSignalEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessedSignalEvents_SignalSources_SignalSourceId",
                        column: x => x.SignalSourceId,
                        principalTable: "SignalSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SignalJournalEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    SignalSourceId = table.Column<int>(type: "int", nullable: true),
                    SignalGroupId = table.Column<int>(type: "int", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Level = table.Column<int>(type: "int", nullable: false),
                    EventType = table.Column<int>(type: "int", nullable: false),
                    MessageJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalJournalEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalJournalEntries_SignalSources_SignalSourceId",
                        column: x => x.SignalSourceId,
                        principalTable: "SignalSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SignalJournalEntries_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedSignalEvents_SignalSourceId_SourceRef",
                table: "ProcessedSignalEvents",
                columns: new[] { "SignalSourceId", "SourceRef" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SignalJournalEntries_SignalSourceId",
                table: "SignalJournalEntries",
                column: "SignalSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_SignalJournalEntries_UserId",
                table: "SignalJournalEntries",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProcessedSignalEvents");

            migrationBuilder.DropTable(
                name: "SignalJournalEntries");
        }
    }
}
