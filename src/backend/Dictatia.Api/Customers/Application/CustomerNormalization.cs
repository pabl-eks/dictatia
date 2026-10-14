using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.Customers.Application;

public static class CustomerNormalization
{
    public static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string NormalizeLegalName(string value) =>
        Regex.Replace(value.Trim().ToUpperInvariant(), "\\s+", " ", RegexOptions.CultureInvariant);

    public static string? NormalizeSearchValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var formD = value.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(formD.Length);
        foreach (var character in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark) builder.Append(character);
        }

        return Regex.Replace(builder.ToString().Normalize(NormalizationForm.FormC), "\\s+", " ", RegexOptions.CultureInvariant);
    }

    public static string? NormalizeTaxIdentifier(string? value, string countryCode)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = Regex.Replace(value.Trim().ToUpperInvariant(), "[ .\\-]", string.Empty, RegexOptions.CultureInvariant);
        if (countryCode == "ES" && normalized.Length > 2 && normalized[..2] == "ES") normalized = normalized[2..];
        return normalized;
    }

    public static string? ValidateTaxIdentifier(string? value, string countryCode, out string? normalized)
    {
        normalized = NormalizeTaxIdentifier(value, countryCode);
        if (normalized is null) return null;
        if (!CountryCatalog.IsKnown(countryCode)) return "taxCountryCode";
        if (countryCode == "ES") return SpanishTaxValidator.IsValid(normalized) ? null : "taxIdentifier";
        if (CountryCatalog.EuCodes.Contains(countryCode, StringComparer.Ordinal))
        {
            var ranges = EuTaxLengths.TryGetValue(countryCode, out var range) ? range : (1, 20);
            var requiredPrefix = countryCode == "GR" ? "EL" : countryCode;
            if (!normalized.StartsWith(requiredPrefix, StringComparison.Ordinal)) return "taxIdentifier";
            var suffix = normalized[requiredPrefix.Length..];
            if (suffix.Length < ranges.Item1 || suffix.Length > ranges.Item2 || !suffix.All(char.IsLetterOrDigit)) return "taxIdentifier";
            return null;
        }
        return normalized.Length is < 1 or > 20 || !normalized.All(char.IsLetterOrDigit) ? "taxIdentifier" : null;
    }

    private static readonly IReadOnlyDictionary<string, (int Min, int Max)> EuTaxLengths =
        new Dictionary<string, (int, int)>(StringComparer.Ordinal)
        {
            ["AT"] = (9, 9),
            ["BE"] = (10, 10),
            ["BG"] = (9, 10),
            ["HR"] = (11, 11),
            ["CY"] = (9, 9),
            ["CZ"] = (8, 10),
            ["DE"] = (9, 9),
            ["DK"] = (8, 8),
            ["EE"] = (9, 9),
            ["GR"] = (9, 9),
            ["ES"] = (9, 9),
            ["FI"] = (8, 8),
            ["FR"] = (11, 11),
            ["HU"] = (8, 8),
            ["IE"] = (8, 9),
            ["IT"] = (11, 11),
            ["LT"] = (9, 12),
            ["LU"] = (8, 8),
            ["LV"] = (11, 11),
            ["MT"] = (8, 8),
            ["NL"] = (12, 12),
            ["PL"] = (10, 10),
            ["PT"] = (9, 9),
            ["RO"] = (2, 10),
            ["SE"] = (12, 12),
            ["SI"] = (8, 8),
            ["SK"] = (10, 10)
        };
}

public static class SpanishTaxValidator
{
    private const string NifLetters = "TRWAGMYFPDXBNJZSQVHLCKE";
    public static bool IsValid(string value)
    {
        if (Regex.IsMatch(value, "^[0-9]{8}[A-Z]$", RegexOptions.CultureInvariant))
            return value[^1] == NifLetters[int.Parse(value[..8], CultureInfo.InvariantCulture) % 23];
        if (Regex.IsMatch(value, "^[XYZ][0-9]{7}[A-Z]$", RegexOptions.CultureInvariant))
        {
            var translated = (value[0] switch { 'X' => '0', 'Y' => '1', _ => '2' }) + value[1..8];
            return value[^1] == NifLetters[int.Parse(translated, CultureInfo.InvariantCulture) % 23];
        }
        if (!Regex.IsMatch(value, "^[ABCDEFGHJNPQRSUVW][0-9]{7}[0-9A-J]$", RegexOptions.CultureInvariant)) return false;
        var sum = 0;
        for (var i = 0; i < 7; i++)
        {
            var digit = value[i + 1] - '0';
            sum += i % 2 == 0 ? digit / 5 + (digit * 2) % 10 : digit;
        }
        var control = (10 - sum % 10) % 10;
        var expectedLetter = "JABCDEFGHI"[control];
        var prefix = value[0];
        if ("ABEH".Contains(prefix, StringComparison.Ordinal)) return char.IsDigit(value[^1]) && value[^1] - '0' == control;
        if ("KPQS".Contains(prefix, StringComparison.Ordinal)) return !char.IsDigit(value[^1]) && value[^1] == expectedLetter;
        return char.IsDigit(value[^1]) ? value[^1] - '0' == control : value[^1] == expectedLetter;
    }
}

public static class CountryCatalog
{
    public const string Version = "iso3166-regioninfo-v1";
    public static readonly string[] EuCodes = ["AT", "BE", "BG", "HR", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HU", "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE", "SI", "SK"];
    // The assigned alpha-2 code list is versioned in source; RegionInfo only
    // supplies the framework's English display name for each code.
    private static readonly string[] AssignedCodes = [
        "AD", "AE", "AF", "AG", "AI", "AL", "AM", "AO", "AR", "AS", "AT", "AU", "AW", "AX", "AZ", "BA", "BB", "BD", "BE", "BF", "BG", "BH", "BI", "BJ", "BL", "BM", "BN", "BO", "BQ", "BR", "BS", "BT", "BW", "BY", "BZ", "CA", "CC", "CD", "CF", "CG", "CH", "CI", "CK", "CL", "CM", "CN", "CO", "CR", "CU", "CV", "CW", "CX", "CY", "CZ", "DE", "DJ", "DK", "DM", "DO", "DZ", "EC", "EE", "EG", "ER", "ES", "ET", "FI", "FJ", "FK", "FM", "FO", "FR", "GA", "GB", "GD", "GE", "GF", "GG", "GH", "GI", "GL", "GM", "GN", "GP", "GQ", "GR", "GT", "GU", "GW", "GY", "HK", "HN", "HR", "HT", "HU", "ID", "IE", "IL", "IM", "IN", "IO", "IQ", "IR", "IS", "IT", "JE", "JM", "JO", "JP", "KE", "KG", "KH", "KI", "KM", "KN", "KP", "KR", "KW", "KY", "KZ", "LA", "LB", "LC", "LI", "LK", "LR", "LS", "LT", "LU", "LV", "LY", "MA", "MC", "MD", "ME", "MF", "MG", "MH", "MK", "ML", "MM", "MN", "MO", "MP", "MQ", "MR", "MS", "MT", "MU", "MV", "MW", "MX", "MY", "MZ", "NA", "NC", "NE", "NF", "NG", "NI", "NL", "NO", "NP", "NR", "NU", "NZ", "OM", "PA", "PE", "PF", "PG", "PH", "PK", "PL", "PM", "PN", "PR", "PS", "PT", "PW", "PY", "QA", "RE", "RO", "RS", "RU", "RW", "SA", "SB", "SC", "SD", "SE", "SG", "SH", "SI", "SJ", "SK", "SL", "SM", "SN", "SO", "SR", "SS", "ST", "SV", "SX", "SY", "SZ", "TC", "TD", "TG", "TH", "TJ", "TK", "TL", "TM", "TN", "TO", "TR", "TT", "TV", "TW", "TZ", "UA", "UG", "UM", "US", "UY", "UZ", "VA", "VC", "VE", "VG", "VI", "VN", "VU", "WF", "WS", "YE", "YT", "ZA", "ZM", "ZW"
    ];
    private static readonly IReadOnlyList<(string Code, string Name)> _all =
        AssignedCodes
            .Select(code => new System.Globalization.RegionInfo(code))
            .Select(region => (region.TwoLetterISORegionName, region.EnglishName))
            .OrderBy(item => item.Item2, StringComparer.Ordinal)
            .ThenBy(item => item.Item1, StringComparer.Ordinal)
            .ToArray();
    public static IReadOnlyList<(string Code, string Name)> All => _all;
    public static bool IsKnown(string code) => _all.Any(item => item.Code == code);
}
