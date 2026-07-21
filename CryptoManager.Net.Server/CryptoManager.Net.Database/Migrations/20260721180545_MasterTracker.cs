using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class MasterTracker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MasterTradingMode",
                table: "CopyGroups",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ProcessedMasterEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CopyGroupId = table.Column<int>(type: "int", nullable: false),
                    ExchangeEventId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedMasterEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessedMasterEvents_CopyGroups_CopyGroupId",
                        column: x => x.CopyGroupId,
                        principalTable: "CopyGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedMasterEvents_CopyGroupId_ExchangeEventId",
                table: "ProcessedMasterEvents",
                columns: new[] { "CopyGroupId", "ExchangeEventId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProcessedMasterEvents");

            migrationBuilder.DropColumn(
                name: "MasterTradingMode",
                table: "CopyGroups");
        }
    }
}
