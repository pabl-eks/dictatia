using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InvitationEmailNotification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "InvitationEmailDeliveryFailedAtUtc",
                schema: "dictatia",
                table: "Invitations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvitationEmailFailureCode",
                schema: "dictatia",
                table: "Invitations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvitationEmailIdempotencyKey",
                schema: "dictatia",
                table: "Invitations",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "InvitationEmailLastAttemptAtUtc",
                schema: "dictatia",
                table: "Invitations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "InvitationEmailSentAtUtc",
                schema: "dictatia",
                table: "Invitations",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InvitationEmailDeliveryFailedAtUtc",
                schema: "dictatia",
                table: "Invitations");

            migrationBuilder.DropColumn(
                name: "InvitationEmailFailureCode",
                schema: "dictatia",
                table: "Invitations");

            migrationBuilder.DropColumn(
                name: "InvitationEmailIdempotencyKey",
                schema: "dictatia",
                table: "Invitations");

            migrationBuilder.DropColumn(
                name: "InvitationEmailLastAttemptAtUtc",
                schema: "dictatia",
                table: "Invitations");

            migrationBuilder.DropColumn(
                name: "InvitationEmailSentAtUtc",
                schema: "dictatia",
                table: "Invitations");
        }
    }
}
