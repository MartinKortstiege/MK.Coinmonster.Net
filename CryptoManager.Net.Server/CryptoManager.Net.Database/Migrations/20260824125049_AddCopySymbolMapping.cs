using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCopySymbolMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CopySymbolMappings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    ChildExchange = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    MasterBaseAsset = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    MasterQuoteAsset = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ChildBaseAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChildQuoteAsset = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CopySymbolMappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CopySymbolMappings_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CopySymbolMappings_UserId_ChildExchange_MasterBaseAsset_MasterQuoteAsset",
                table: "CopySymbolMappings",
                columns: new[] { "UserId", "ChildExchange", "MasterBaseAsset", "MasterQuoteAsset" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CopySymbolMappings");
        }
    }
}
