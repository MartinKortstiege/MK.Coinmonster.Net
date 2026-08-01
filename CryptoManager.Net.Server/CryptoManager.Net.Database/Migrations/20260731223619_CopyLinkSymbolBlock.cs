using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class CopyLinkSymbolBlock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CopyLinkSymbolBlocks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CopyLinkId = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PositionSide = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CopyLinkSymbolBlocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CopyLinkSymbolBlocks_CopyLinks_CopyLinkId",
                        column: x => x.CopyLinkId,
                        principalTable: "CopyLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CopyLinkSymbolBlocks_CopyLinkId_Symbol_PositionSide",
                table: "CopyLinkSymbolBlocks",
                columns: new[] { "CopyLinkId", "Symbol", "PositionSide" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CopyLinkSymbolBlocks");
        }
    }
}
