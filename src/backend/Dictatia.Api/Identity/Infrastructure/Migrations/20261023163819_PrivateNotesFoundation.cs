using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PrivateNotesFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PrivateNotes",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Text = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivateNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PrivateNotes_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dictatia",
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrivateNotes_Users_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PrivateNotes_CustomerId",
                schema: "dictatia",
                table: "PrivateNotes",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_PrivateNotes_OwnerCreatedId",
                schema: "dictatia",
                table: "PrivateNotes",
                columns: new[] { "OwnerUserId", "CreatedAtUtc", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PrivateNotes",
                schema: "dictatia");
        }
    }
}
