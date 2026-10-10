using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PasswordRecoveryChallenge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PasswordRecoveryChallenges",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    NormalizedEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    Digest = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FailedAttemptCount = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeliveryFailedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeliveryFailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SupersededAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConsumedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordRecoveryChallenges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PasswordRecoveryChallenges_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordRecoveryChallenges_NormalizedEmail_IssuedAtUtc",
                schema: "dictatia",
                table: "PasswordRecoveryChallenges",
                columns: new[] { "NormalizedEmail", "IssuedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordRecoveryChallenges_UserId",
                schema: "dictatia",
                table: "PasswordRecoveryChallenges",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_PasswordRecoveryChallenges_ActiveNormalizedEmail",
                schema: "dictatia",
                table: "PasswordRecoveryChallenges",
                column: "NormalizedEmail",
                unique: true,
                filter: "\"SupersededAtUtc\" IS NULL AND \"ConsumedAtUtc\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PasswordRecoveryChallenges",
                schema: "dictatia");
        }
    }
}
