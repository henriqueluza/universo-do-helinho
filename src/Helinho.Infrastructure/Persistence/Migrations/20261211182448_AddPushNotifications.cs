using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Helinho.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPushNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CreatedAt",
                table: "LiveEvents",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            // Os eventos que já existem recebem o instante da migração (ADR-0010 §12). O padrão sai em seguida, como no
            // modelo: INSERT sem CreatedAt falha em vez de gravar a hora do INSERT.
            migrationBuilder.Sql("ALTER TABLE \"LiveEvents\" ALTER COLUMN \"CreatedAt\" DROP DEFAULT;");

            migrationBuilder.CreateTable(
                name: "PushNotices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Body = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SendAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelledBy = table.Column<Guid>(type: "uuid", nullable: true),
                    RecipientCount = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushNotices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PushNotices_Units_UnitId",
                        column: x => x.UnitId,
                        principalTable: "Units",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PushNotifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RefKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    LocalDay = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushNotifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PushNotifications_Students_StudentId",
                        column: x => x.StudentId,
                        principalTable: "Students",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PushNotices_UnitId",
                table: "PushNotices",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_PushNotifications_StudentId_LocalDay",
                table: "PushNotifications",
                columns: new[] { "StudentId", "LocalDay" },
                unique: true,
                filter: "\"Trigger\" <> 'notice'");

            migrationBuilder.CreateIndex(
                name: "IX_PushNotifications_StudentId_Trigger_RefKey",
                table: "PushNotifications",
                columns: new[] { "StudentId", "Trigger", "RefKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PushNotices");

            migrationBuilder.DropTable(
                name: "PushNotifications");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "LiveEvents");
        }
    }
}
