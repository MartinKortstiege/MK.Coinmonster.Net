using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class SignalCorrelationApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SignalCorrelationPendingApprovals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SignalGroupId = table.Column<int>(type: "int", nullable: false),
                    SignalJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CandidatePositionIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SelectedSignalPositionId = table.Column<int>(type: "int", nullable: true),
                    Answer = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AnsweredAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignalCorrelationPendingApprovals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SignalCorrelationPendingApprovals_SignalGroups_SignalGroupId",
                        column: x => x.SignalGroupId,
                        principalTable: "SignalGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SignalCorrelationPendingApprovals_SignalGroupId",
                table: "SignalCorrelationPendingApprovals",
                column: "SignalGroupId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SignalCorrelationPendingApprovals");
        }
    }
}
