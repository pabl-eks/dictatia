using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Customers.Domain;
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

    public static async Task InsertCustomerAsync(DictatiaDbContext db, Customer customer)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "dictatia"."Customers"
                    ("Id", "LegalName", "TradeName", "TaxIdentifier", "TaxCountryCode", "NormalizedLegalName",
                     "SearchLegalName", "SearchTradeName", "NormalizedTaxIdentifier", "Email", "Phone", "Website",
                     "Notes", "CommercialGroupId", "IsActive", "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId",
                     "CreatedByIntegrationId", "UpdatedByUserId", "UpdatedByIntegrationId", "ConcurrencyToken")
                VALUES
                    (@id, @legalName, @tradeName, @taxIdentifier, @taxCountryCode, @normalizedLegalName,
                     @searchLegalName, @searchTradeName, @normalizedTaxIdentifier, @email, @phone, @website,
                     @notes, @commercialGroupId, @isActive, @createdAtUtc, @updatedAtUtc, @createdByUserId,
                     @createdByIntegrationId, @updatedByUserId, @updatedByIntegrationId, @concurrencyToken)
                """, connection);
            command.Parameters.AddWithValue("id", customer.Id);
            command.Parameters.AddWithValue("legalName", customer.LegalName);
            command.Parameters.AddWithValue("tradeName", (object?)customer.TradeName ?? DBNull.Value);
            command.Parameters.AddWithValue("taxIdentifier", (object?)customer.TaxIdentifier ?? DBNull.Value);
            command.Parameters.AddWithValue("taxCountryCode", customer.TaxCountryCode);
            command.Parameters.AddWithValue("normalizedLegalName", customer.NormalizedLegalName);
            command.Parameters.AddWithValue("searchLegalName", customer.SearchLegalName);
            command.Parameters.AddWithValue("searchTradeName", (object?)customer.SearchTradeName ?? DBNull.Value);
            command.Parameters.AddWithValue("normalizedTaxIdentifier", (object?)customer.NormalizedTaxIdentifier ?? DBNull.Value);
            command.Parameters.AddWithValue("email", (object?)customer.Email ?? DBNull.Value);
            command.Parameters.AddWithValue("phone", (object?)customer.Phone ?? DBNull.Value);
            command.Parameters.AddWithValue("website", (object?)customer.Website ?? DBNull.Value);
            command.Parameters.AddWithValue("notes", (object?)customer.Notes ?? DBNull.Value);
            command.Parameters.AddWithValue("commercialGroupId", (object?)customer.CommercialGroupId ?? DBNull.Value);
            command.Parameters.AddWithValue("isActive", customer.IsActive);
            command.Parameters.AddWithValue("createdAtUtc", customer.CreatedAtUtc);
            command.Parameters.AddWithValue("updatedAtUtc", customer.UpdatedAtUtc);
            command.Parameters.AddWithValue("createdByUserId", (object?)customer.CreatedByUserId ?? DBNull.Value);
            command.Parameters.AddWithValue("createdByIntegrationId", (object?)customer.CreatedByIntegrationId ?? DBNull.Value);
            command.Parameters.AddWithValue("updatedByUserId", (object?)customer.UpdatedByUserId ?? DBNull.Value);
            command.Parameters.AddWithValue("updatedByIntegrationId", (object?)customer.UpdatedByIntegrationId ?? DBNull.Value);
            command.Parameters.AddWithValue("concurrencyToken", customer.ConcurrencyToken);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
