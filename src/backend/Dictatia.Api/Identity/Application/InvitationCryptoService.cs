using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed class InvitationCryptoService(
    DictatiaDbContext db,
    IDataProtectionProvider dataProtectionProvider)
{
    private const int KeySize = 32;
    private readonly IDataProtector keyProtector = dataProtectionProvider.CreateProtector("Dictatia.Identity.InvitationOtpHmacKey.v1");

    public async Task<byte[]> GetOrCreateKeyAsync(CancellationToken cancellationToken)
    {
        var instance = await db.Instances.SingleAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(instance.OtpHmacKeyCiphertext))
        {
            await db.Database.ExecuteSqlRawAsync(
                "SELECT \"Id\" FROM dictatia.\"Instance\" WHERE \"Id\" = '00000000-0000-0000-0000-000000000001' FOR UPDATE",
                cancellationToken);
            await db.Entry(instance).ReloadAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(instance.OtpHmacKeyCiphertext))
        {
            var rawKey = RandomNumberGenerator.GetBytes(KeySize);
            instance.SetOtpHmacKeyCiphertext(keyProtector.Protect(Convert.ToBase64String(rawKey)));
            await db.SaveChangesAsync(cancellationToken);
        }

        try
        {
            return Convert.FromBase64String(keyProtector.Unprotect(instance.OtpHmacKeyCiphertext!));
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            throw new InvalidOperationException("The invitation verification key is unavailable.", exception);
        }
    }

    public static byte[] ComputeDigest(byte[] key, Guid invitationId, Guid challengeId, string code)
    {
        // Keep the invitation input stable so pending invitation challenges
        // remain verifiable when the shared crypto component evolves.
        using var hmac = new HMACSHA256(key);
        var input = Encoding.UTF8.GetBytes($"{invitationId:N}:{challengeId:N}:{code}");
        return hmac.ComputeHash(input);
    }

    public static byte[] ComputeRecoveryDigest(byte[] key, Guid userId, Guid challengeId, string code)
    {
        using var hmac = new HMACSHA256(key);
        var input = Encoding.UTF8.GetBytes($"password-recovery:v1:{userId:N}:{challengeId:N}:{code}");
        return hmac.ComputeHash(input);
    }

    public static bool Matches(byte[] expected, byte[] actual) => CryptographicOperations.FixedTimeEquals(expected, actual);
}
