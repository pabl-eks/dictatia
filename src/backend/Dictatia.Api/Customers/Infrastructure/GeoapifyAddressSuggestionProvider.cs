using System.Text.Json;
using System.Text.RegularExpressions;
using Dictatia.Api.Customers.Application;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Customers.Infrastructure;

public sealed class GeoapifyOptions
{
    public const string SectionName = "Geoapify";
    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Queries only the address text selected by the user. Geoapify requires its
/// key in the URL, so this adapter never logs provider URLs or response bodies.
/// </summary>
public sealed class GeoapifyAddressSuggestionProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<GeoapifyOptions> options) : IAddressSuggestionProvider
{
    public const string HttpClientName = "GeoapifyAddressSuggestions";
    private const string Endpoint = "https://api.geoapify.com/v1/geocode/autocomplete";
    private const int MaximumResponseBytes = 256_000;
    private const int MaximumSuggestions = 5;

    public async Task<AddressSuggestionResult> SuggestAsync(
        AddressSuggestionLookup lookup,
        CancellationToken cancellationToken)
    {
        var apiKey = options.Value.ApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey)) return AddressSuggestionResult.NotConfigured();

        var uri = $"{Endpoint}?text={Uri.EscapeDataString(lookup.Text)}" +
            $"&filter=countrycode%3A{Uri.EscapeDataString(lookup.CountryCode.ToLowerInvariant())}" +
            $"&lang=es&limit={MaximumSuggestions}&format=json&apiKey={Uri.EscapeDataString(apiKey)}";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await httpClientFactory.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return AddressSuggestionResult.ProviderUnavailable();

            var body = await ReadBoundedBodyAsync(response, cancellationToken);
            if (body is null) return AddressSuggestionResult.InvalidProviderResponse();

            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 24 });
            if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return AddressSuggestionResult.InvalidProviderResponse();

            var candidates = new List<AddressSuggestionCandidate>(MaximumSuggestions);
            foreach (var result in results.EnumerateArray())
            {
                if (TryReadCandidate(result, lookup.CountryCode, out var candidate)) candidates.Add(candidate);
                if (candidates.Count == MaximumSuggestions) break;
            }

            return AddressSuggestionResult.Success(candidates);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AddressSuggestionResult.ProviderUnavailable();
        }
        catch (HttpRequestException)
        {
            return AddressSuggestionResult.ProviderUnavailable();
        }
        catch (IOException)
        {
            return AddressSuggestionResult.ProviderUnavailable();
        }
        catch (JsonException)
        {
            return AddressSuggestionResult.InvalidProviderResponse();
        }
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes) return null;

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[8_192];
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (output.Length + read > MaximumResponseBytes) return null;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return output.ToArray();
    }

    private static bool TryReadCandidate(JsonElement result, string requestedCountryCode, out AddressSuggestionCandidate candidate)
    {
        candidate = default!;
        var addressLine1 = ReadText(result, "address_line1");
        var formatted = ReadText(result, "formatted") ?? addressLine1;
        var countryCode = ReadText(result, "country_code")?.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(addressLine1) || string.IsNullOrWhiteSpace(formatted) ||
            addressLine1.Length > 200 || formatted.Length > 300 ||
            countryCode?.Length != 2 || !string.Equals(countryCode, requestedCountryCode, StringComparison.OrdinalIgnoreCase) ||
            !TryReadDecimal(result, "lat", out var latitude) || !TryReadDecimal(result, "lon", out var longitude) ||
            latitude is < -90m or > 90m || longitude is < -180m or > 180m)
            return false;

        candidate = new AddressSuggestionCandidate(
            formatted.Trim(),
            addressLine1.Trim(),
            ReadStreetAddressRemainder(result),
            ReadBoundedText(result, "postcode", 32),
            ReadBoundedText(result, "city", 120),
            ReadBoundedText(result, "state", 120),
            countryCode,
            decimal.Round(latitude, 6, MidpointRounding.AwayFromZero),
            decimal.Round(longitude, 6, MidpointRounding.AwayFromZero));
        return true;
    }

    private static string? ReadStreetAddressRemainder(JsonElement result)
    {
        var addressLine2 = ReadBoundedText(result, "address_line2", 200);
        if (addressLine2 is null) return null;

        var locationComponents = new[] { "postcode", "city", "state", "county", "district", "suburb", "country" }
            .Select(name => ReadText(result, name))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();

        var streetParts = addressLine2
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !locationComponents.Any(component => ContainsWholeAddressComponent(part, component)))
            .ToArray();
        var remaining = string.Join(", ", streetParts);
        return string.IsNullOrWhiteSpace(remaining) ? null : remaining;
    }

    private static bool ContainsWholeAddressComponent(string segment, string component)
    {
        if (component.Length < 2) return false;
        var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(component)}(?![\p{{L}}\p{{N}}])";
        return Regex.IsMatch(segment, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string? ReadText(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim()
            : null;

    private static string? ReadBoundedText(JsonElement parent, string name, int maximumLength)
    {
        var value = ReadText(parent, name);
        return string.IsNullOrWhiteSpace(value) || value.Length > maximumLength ? null : value;
    }

    private static bool TryReadDecimal(JsonElement parent, string name, out decimal value) =>
        parent.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetDecimal(out value)
            ? true
            : SetDefault(out value);

    private static bool SetDefault(out decimal value)
    {
        value = default;
        return false;
    }
}
