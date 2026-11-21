namespace Dictatia.Api.Customers.Application;

public sealed record AddressSuggestionLookup(string Text, string CountryCode);

public sealed record AddressSuggestionCandidate(
    string FormattedAddress,
    string AddressLine1,
    string? AddressLine2,
    string? PostalCode,
    string? Locality,
    string? Province,
    string CountryCode,
    decimal Latitude,
    decimal Longitude);

public enum AddressSuggestionStatus
{
    Success,
    NotConfigured,
    ProviderUnavailable,
    InvalidProviderResponse
}

public sealed record AddressSuggestionResult(
    AddressSuggestionStatus Status,
    IReadOnlyList<AddressSuggestionCandidate> Items)
{
    public static AddressSuggestionResult Success(IReadOnlyList<AddressSuggestionCandidate> items) =>
        new(AddressSuggestionStatus.Success, items);

    public static AddressSuggestionResult NotConfigured() =>
        new(AddressSuggestionStatus.NotConfigured, []);

    public static AddressSuggestionResult ProviderUnavailable() =>
        new(AddressSuggestionStatus.ProviderUnavailable, []);

    public static AddressSuggestionResult InvalidProviderResponse() =>
        new(AddressSuggestionStatus.InvalidProviderResponse, []);
}

public interface IAddressSuggestionProvider
{
    Task<AddressSuggestionResult> SuggestAsync(AddressSuggestionLookup lookup, CancellationToken cancellationToken);
}
