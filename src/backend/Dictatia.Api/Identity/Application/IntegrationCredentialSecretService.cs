using System.Security.Cryptography;
using System.Text;

namespace Dictatia.Api.Identity.Application;

/// <summary>
/// Creates and verifies the one-time secret used by an inbound integration
/// credential. The service deliberately does not know about persistence or
/// HTTP so that the secret never crosses the infrastructure boundary except
/// when it is returned by the create use case.
/// </summary>
public interface IIntegrationCredentialSecretService
{
    GeneratedIntegrationCredentialSecret Generate();

    bool TryParse(string presentedToken, out ParsedIntegrationCredentialToken parsedToken);

    byte[] ComputeHash(ReadOnlySpan<byte> secretBytes);

    bool VerifyHash(ReadOnlySpan<byte> secretBytes, ReadOnlySpan<byte> expectedHash);
}

public sealed class IntegrationCredentialSecretService : IIntegrationCredentialSecretService
{
    public const string TokenPrefix = "dtia_";
    public const string HashPurpose = "Dictatia.IntegrationCredential.v1\0";
    public const int KeyIdByteLength = 16;
    public const int SecretByteLength = 32;

    private const int MaximumTokenLength = 256;

    public GeneratedIntegrationCredentialSecret Generate()
    {
        var keyIdBytes = RandomNumberGenerator.GetBytes(KeyIdByteLength);
        var secretBytes = RandomNumberGenerator.GetBytes(SecretByteLength);

        var keyId = Base64UrlEncode(keyIdBytes);
        var secret = Base64UrlEncode(secretBytes);
        var token = $"{TokenPrefix}{keyId}.{secret}";
        var hash = ComputeHash(secretBytes);

        CryptographicOperations.ZeroMemory(keyIdBytes);
        CryptographicOperations.ZeroMemory(secretBytes);

        return new GeneratedIntegrationCredentialSecret(keyId, secret, token, hash);
    }

    public bool TryParse(string presentedToken, out ParsedIntegrationCredentialToken parsedToken)
    {
        parsedToken = default!;

        if (string.IsNullOrWhiteSpace(presentedToken) || presentedToken.Length > MaximumTokenLength ||
            !presentedToken.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var payload = presentedToken.AsSpan(TokenPrefix.Length);
        var separator = payload.IndexOf('.');
        if (separator <= 0 || separator == payload.Length - 1 || payload[(separator + 1)..].IndexOf('.') >= 0)
        {
            return false;
        }

        var keyIdText = payload[..separator].ToString();
        var secretText = payload[(separator + 1)..].ToString();

        if (!TryBase64UrlDecode(keyIdText, out var keyIdBytes) ||
            !TryBase64UrlDecode(secretText, out var secretBytes))
        {
            return false;
        }

        if (keyIdBytes.Length != KeyIdByteLength || secretBytes.Length != SecretByteLength)
        {
            CryptographicOperations.ZeroMemory(keyIdBytes);
            CryptographicOperations.ZeroMemory(secretBytes);
            return false;
        }

        parsedToken = new ParsedIntegrationCredentialToken(keyIdText, secretBytes);
        CryptographicOperations.ZeroMemory(keyIdBytes);
        return true;
    }

    public byte[] ComputeHash(ReadOnlySpan<byte> secretBytes)
    {
        var purposeBytes = Encoding.UTF8.GetBytes(HashPurpose);
        var input = new byte[purposeBytes.Length + secretBytes.Length];
        purposeBytes.CopyTo(input, 0);
        secretBytes.CopyTo(input.AsSpan(purposeBytes.Length));

        try
        {
            return SHA256.HashData(input);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
            CryptographicOperations.ZeroMemory(purposeBytes);
        }
    }

    public bool VerifyHash(ReadOnlySpan<byte> secretBytes, ReadOnlySpan<byte> expectedHash)
    {
        if (expectedHash.Length != SHA256.HashSizeInBytes)
        {
            return false;
        }

        var computedHash = ComputeHash(secretBytes);
        try
        {
            return CryptographicOperations.FixedTimeEquals(computedHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computedHash);
        }
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static bool TryBase64UrlDecode(string value, out byte[] bytes)
    {
        bytes = [];
        if (value.Length == 0 || value.Any(character =>
                !(character is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
        {
            return false;
        }

        var padding = (4 - value.Length % 4) % 4;
        var base64 = value.Replace('-', '+').Replace('_', '/') + new string('=', padding);
        try
        {
            bytes = Convert.FromBase64String(base64);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

public sealed record GeneratedIntegrationCredentialSecret(
    string KeyId,
    string Secret,
    string Token,
    byte[] SecretHash);

public sealed record ParsedIntegrationCredentialToken(
    string KeyId,
    byte[] SecretBytes);
