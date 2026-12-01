using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Helinho.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ContratoV301126 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InventoryItems_StudentId_Type",
                table: "InventoryItems");

            migrationBuilder.AlterColumn<string>(
                name: "OptionKey",
                table: "QuizAnswers",
                type: "character varying(1)",
                maxLength: 1,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(1)",
                oldMaxLength: 1);

            migrationBuilder.AddColumn<string>(
                name: "Slot",
                table: "InventoryItems",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "Curiosities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    QuizType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Curiosities", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_StudentId_Slot",
                table: "InventoryItems",
                columns: new[] { "StudentId", "Slot" },
                unique: true,
                filter: "\"Slot\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_Curiosities_Code",
                table: "Curiosities",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Curiosities");

            migrationBuilder.DropIndex(
                name: "IX_InventoryItems_StudentId_Slot",
                table: "InventoryItems");

            migrationBuilder.DropColumn(
                name: "Slot",
                table: "InventoryItems");

            migrationBuilder.AlterColumn<string>(
                name: "OptionKey",
                table: "QuizAnswers",
                type: "character varying(1)",
                maxLength: 1,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(1)",
                oldMaxLength: 1,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_StudentId_Type",
                table: "InventoryItems",
                columns: new[] { "StudentId", "Type" },
                unique: true);
        }
    }
}
