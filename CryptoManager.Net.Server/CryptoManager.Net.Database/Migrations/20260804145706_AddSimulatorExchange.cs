using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddSimulatorExchange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SimulatorBalances",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserApiKeyId = table.Column<int>(type: "int", nullable: false),
                    Equity = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    WalletBalance = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    AvailableMargin = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatorBalances", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SimulatorBalances_UserApiKeys_UserApiKeyId",
                        column: x => x.UserApiKeyId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SimulatorPlans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserApiKeyId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SourceFileName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ImportedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatorPlans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SimulatorPlans_UserApiKeys_UserApiKeyId",
                        column: x => x.UserApiKeyId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SimulatorPositions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserApiKeyId = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PositionSide = table.Column<int>(type: "int", nullable: false),
                    Qty = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    AverageOpenPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    TakeProfitPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    StopLossPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatorPositions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SimulatorPositions_UserApiKeys_UserApiKeyId",
                        column: x => x.UserApiKeyId,
                        principalTable: "UserApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SimulatorPlanEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SimulatorPlanId = table.Column<int>(type: "int", nullable: false),
                    SequenceNumber = table.Column<int>(type: "int", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EventType = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BaseAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    QuoteAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PositionSide = table.Column<int>(type: "int", nullable: false),
                    Qty = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    ExchangeOrderId = table.Column<string>(type: "nvarchar(450)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatorPlanEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SimulatorPlanEntries_SimulatorPlans_SimulatorPlanId",
                        column: x => x.SimulatorPlanId,
                        principalTable: "SimulatorPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SimulatorBalances_UserApiKeyId",
                table: "SimulatorBalances",
                column: "UserApiKeyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SimulatorPlanEntries_SimulatorPlanId_ExchangeOrderId",
                table: "SimulatorPlanEntries",
                columns: new[] { "SimulatorPlanId", "ExchangeOrderId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SimulatorPlans_UserApiKeyId",
                table: "SimulatorPlans",
                column: "UserApiKeyId");

            migrationBuilder.CreateIndex(
                name: "IX_SimulatorPositions_UserApiKeyId_Symbol_PositionSide",
                table: "SimulatorPositions",
                columns: new[] { "UserApiKeyId", "Symbol", "PositionSide" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SimulatorBalances");

            migrationBuilder.DropTable(
                name: "SimulatorPlanEntries");

            migrationBuilder.DropTable(
                name: "SimulatorPositions");

            migrationBuilder.DropTable(
                name: "SimulatorPlans");
        }
    }
}
