using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.IntegrationTests;

/// <summary>
/// Seeds the stable pre-localization user columns in tests that intentionally
/// stop at an earlier migration. The current EF model includes later columns
/// that are not present in those historical schemas.
/// </summary>
internal static class LegacyUserSeed
{
    public static async Task<Guid> InsertAsync(DictatiaDbContext db, string email, string displayName)
    {
        var userId = Guid.NewGuid();
        var normalizedEmail = email.ToUpperInvariant();
        var now = DateTime.UtcNow;
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "dictatia"."Users"
                    ("Id", "DisplayName", "CreatedAtUtc", "UserName", "NormalizedUserName", "Email", "NormalizedEmail",
                     "EmailConfirmed", "SecurityStamp", "ConcurrencyStamp", "PhoneNumberConfirmed", "TwoFactorEnabled",
                     "LockoutEnabled", "AccessFailedCount")
                VALUES (@id, @displayName, @now, @email, @normalizedEmail, @email, @normalizedEmail,
                        FALSE, @securityStamp, @concurrencyStamp, FALSE, FALSE, FALSE, 0)
                """, connection);
            command.Parameters.AddWithValue("id", userId);
            command.Parameters.AddWithValue("displayName", displayName);
            command.Parameters.AddWithValue("now", now);
            command.Parameters.AddWithValue("email", email);
            command.Parameters.AddWithValue("normalizedEmail", normalizedEmail);
            command.Parameters.AddWithValue("securityStamp", Guid.NewGuid().ToString());
            command.Parameters.AddWithValue("concurrencyStamp", Guid.NewGuid().ToString());
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        return userId;
    }
}
