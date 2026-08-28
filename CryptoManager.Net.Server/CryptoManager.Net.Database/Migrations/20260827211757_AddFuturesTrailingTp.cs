using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddFuturesTrailingTp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ClosedIndependentlyOfMaster",
                table: "CopyTrades",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "FuturesTrailingTps",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserApiKeyId = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PositionSide = table.Column<int>(type: "int", nullable: false),
                    ActivationPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    TrailingDistance = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    HighWatermark = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FuturesTrailingTps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FuturesTrailingTps_UserApiKeys_UserApiKeyId",
                        column: x => x.UserApiKeyId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FuturesTrailingTps_UserApiKeyId_Symbol_PositionSide",
                table: "FuturesTrailingTps",
                columns: new[] { "UserApiKeyId", "Symbol", "PositionSide" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FuturesTrailingTps");

            migrationBuilder.DropColumn(
                name: "ClosedIndependentlyOfMaster",
                table: "CopyTrades");
        }
    }
}
