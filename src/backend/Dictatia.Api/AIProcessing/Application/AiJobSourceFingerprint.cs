using System.Security.Cryptography;
using System.Text;

namespace Dictatia.Api.AIProcessing.Application;

internal static class AiJobSourceFingerprint
{
    public static string Compute(Guid privateNoteId, IEnumerable<Guid> orderedClipIds)
    {
        var orderedPayload = $"{privateNoteId:N}|{string.Join('|', orderedClipIds.Select(clipId => clipId.ToString("N")))}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(orderedPayload)));
    }

    public static string ToCanonicalHex(string fingerprint) => fingerprint.ToLowerInvariant();

    public static bool IsValid(string? fingerprint) =>
        fingerprint is { Length: 64 } && fingerprint.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    public static bool Matches(string? actual, string? expected) =>
        IsValid(actual) && IsValid(expected) &&
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
}
