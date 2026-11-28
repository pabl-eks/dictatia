using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Customers.Application;

public sealed record CustomerListQuery(bool? IsActive, string? Locality, string? Province, string? CountryCode,
    string? Query, string? TaxIdentifier, Guid? CommercialGroupId, bool WithoutGroup, string Sort, bool Descending, int Page, int PageSize);

public sealed record CustomerListItem(Guid Id, string LegalName, string? TradeName, string? TaxIdentifier,
    string TaxCountryCode, Guid? CommercialGroupId, string? Email, string? Phone, bool IsActive,
    CustomerCreationOrigin CreationOrigin, DateTime UpdatedAtUtc);

public sealed record CustomerListResult(IReadOnlyList<CustomerListItem> Items, int Page, int PageSize, int Total);

public sealed record DuplicateCandidate(Guid Id, string LegalName, string? TradeName, string? TaxIdentifier,
    string TaxCountryCode, bool IsActive, double Relevance);
public sealed record ProposalCustomerMatchCandidate(Guid CustomerId, string DisplayName, bool IsExact);
public sealed record CustomerActivityReference(Guid Id, string LegalName);

public sealed class CustomerQueryService(DictatiaDbContext db)
{
    private const double SimilarityThreshold = 0.30;

    public Task<CustomerActivityReference?> FindActivityReferenceAsync(Guid id, CancellationToken cancellationToken) =>
        db.Customers.AsNoTracking().Where(customer => customer.Id == id)
            .Select(customer => new CustomerActivityReference(customer.Id, customer.LegalName))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<CustomerListResult> ListAsync(CustomerListQuery request, CancellationToken cancellationToken)
    {
        var query = db.Customers.AsNoTracking().AsQueryable();
        if (request.IsActive is { } isActive) query = query.Where(customer => customer.IsActive == isActive);
        var locality = string.IsNullOrWhiteSpace(request.Locality) ? null : request.Locality.Trim();
        var province = string.IsNullOrWhiteSpace(request.Province) ? null : request.Province.Trim();
        var countryCode = string.IsNullOrWhiteSpace(request.CountryCode) ? null : request.CountryCode.Trim().ToUpperInvariant();
        if (request.CommercialGroupId is { } groupId) query = query.Where(customer => customer.CommercialGroupId == groupId);
        if (request.WithoutGroup) query = query.Where(customer => customer.CommercialGroupId == null);
        if (locality is not null || province is not null || countryCode is not null)
            query = query.Where(customer => customer.Addresses.Any(address =>
                (locality == null || address.Locality == locality) &&
                (province == null || address.Province == province) &&
                (countryCode == null || address.CountryCode == countryCode)));
        if (!string.IsNullOrWhiteSpace(request.TaxIdentifier))
        {
            var normalizedTax = CustomerNormalization.NormalizeTaxIdentifier(request.TaxIdentifier, request.CountryCode?.Trim().ToUpperInvariant() ?? "ES");
            if (normalizedTax is not null) query = query.Where(customer => customer.NormalizedTaxIdentifier == normalizedTax);
        }

        var normalizedQuery = CustomerNormalization.NormalizeSearchValue(request.Query);
        if (!string.IsNullOrWhiteSpace(normalizedQuery))
        {
            var baseQuery = query;
            var terms = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
            var legalQuery = query;
            var tradeQuery = query;
            foreach (var term in terms)
            {
                var pattern = $"%{EscapeLike(term)}%";
                legalQuery = legalQuery.Where(customer => EF.Functions.ILike(customer.SearchLegalName, pattern));
                tradeQuery = tradeQuery.Where(customer => EF.Functions.ILike(customer.SearchTradeName ?? string.Empty, pattern));
            }
            query = legalQuery.Concat(tradeQuery).Distinct();
            if (normalizedQuery.Length >= 3)
            {
                var fuzzy = baseQuery.Where(customer => EF.Functions.TrigramsSimilarity(customer.SearchLegalName, normalizedQuery) >= SimilarityThreshold ||
                    EF.Functions.TrigramsWordSimilarity(customer.SearchLegalName, normalizedQuery) >= SimilarityThreshold ||
                    EF.Functions.TrigramsSimilarity(customer.SearchTradeName ?? string.Empty, normalizedQuery) >= SimilarityThreshold);
                query = query.Concat(fuzzy).Distinct();
            }
        }

        var total = await query.CountAsync(cancellationToken);
        var ordered = request.Sort.ToLowerInvariant() switch
        {
            "relevance" when !string.IsNullOrWhiteSpace(normalizedQuery) => query
                .OrderByDescending(customer =>
                    customer.SearchLegalName == normalizedQuery || (customer.SearchTradeName ?? string.Empty) == normalizedQuery ? 2 :
                    EF.Functions.ILike(customer.SearchLegalName, $"{EscapeLike(normalizedQuery)}%") || EF.Functions.ILike(customer.SearchTradeName ?? string.Empty, $"{EscapeLike(normalizedQuery)}%") ? 1 : 0)
                .ThenByDescending(customer => EF.Functions.TrigramsSimilarity(customer.SearchLegalName, normalizedQuery) >= EF.Functions.TrigramsSimilarity(customer.SearchTradeName ?? string.Empty, normalizedQuery)
                    ? EF.Functions.TrigramsSimilarity(customer.SearchLegalName, normalizedQuery)
                    : EF.Functions.TrigramsSimilarity(customer.SearchTradeName ?? string.Empty, normalizedQuery))
                .ThenBy(customer => customer.LegalName).ThenBy(customer => customer.Id),
            "taxidentifier" => request.Descending ? query.OrderByDescending(customer => customer.NormalizedTaxIdentifier).ThenBy(customer => customer.Id) : query.OrderBy(customer => customer.NormalizedTaxIdentifier).ThenBy(customer => customer.Id),
            "createdat" => request.Descending ? query.OrderByDescending(customer => customer.CreatedAtUtc).ThenBy(customer => customer.Id) : query.OrderBy(customer => customer.CreatedAtUtc).ThenBy(customer => customer.Id),
            "updatedat" => request.Descending ? query.OrderByDescending(customer => customer.UpdatedAtUtc).ThenBy(customer => customer.Id) : query.OrderBy(customer => customer.UpdatedAtUtc).ThenBy(customer => customer.Id),
            _ => request.Descending ? query.OrderByDescending(customer => customer.LegalName).ThenBy(customer => customer.Id) : query.OrderBy(customer => customer.LegalName).ThenBy(customer => customer.Id)
        };
        var items = await ordered.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(customer => new CustomerListItem(customer.Id, customer.LegalName, customer.TradeName, customer.TaxIdentifier,
                customer.TaxCountryCode, customer.CommercialGroupId, customer.Email, customer.Phone, customer.IsActive,
                customer.CreationOrigin, customer.UpdatedAtUtc))
            .ToListAsync(cancellationToken);
        return new CustomerListResult(items, request.Page, request.PageSize, total);
    }

    public async Task<IReadOnlyList<DuplicateCandidate>> FindDuplicatesAsync(string? legalName, string? tradeName, Guid? excludeCustomerId, CancellationToken cancellationToken)
    {
        var legal = CustomerNormalization.NormalizeSearchValue(legalName);
        var trade = CustomerNormalization.NormalizeSearchValue(tradeName);
        if (string.IsNullOrWhiteSpace(legal) && string.IsNullOrWhiteSpace(trade)) return [];
        var query = db.Customers.AsNoTracking().AsQueryable();
        if (excludeCustomerId is { } excluded) query = query.Where(customer => customer.Id != excluded);
        var escapedLegal = legal is null ? null : EscapeLike(legal);
        var escapedTrade = trade is null ? null : EscapeLike(trade);
        query = query.Where(customer =>
            (legal != null && (EF.Functions.ILike(customer.SearchLegalName, escapedLegal!) || EF.Functions.ILike(customer.SearchLegalName, $"%{escapedLegal}%") ||
                (legal.Length >= 3 && EF.Functions.TrigramsSimilarity(customer.SearchLegalName, legal) >= SimilarityThreshold))) ||
            (trade != null && (EF.Functions.ILike(customer.SearchTradeName ?? string.Empty, escapedTrade!) || EF.Functions.ILike(customer.SearchTradeName ?? string.Empty, $"%{escapedTrade}%") ||
                (trade.Length >= 3 && EF.Functions.TrigramsSimilarity(customer.SearchTradeName ?? string.Empty, trade) >= SimilarityThreshold))));
        return await query.OrderByDescending(customer => legal == null ? 0 : EF.Functions.TrigramsSimilarity(customer.SearchLegalName, legal))
            .ThenByDescending(customer => trade == null ? 0 : EF.Functions.TrigramsSimilarity(customer.SearchTradeName ?? string.Empty, trade))
            .ThenBy(customer => customer.Id).Take(10)
            .Select(customer => new DuplicateCandidate(customer.Id, customer.LegalName, customer.TradeName, customer.TaxIdentifier, customer.TaxCountryCode, customer.IsActive,
                legal == null ? (trade == null ? 0 : EF.Functions.TrigramsSimilarity(customer.SearchTradeName ?? string.Empty, trade)) : EF.Functions.TrigramsSimilarity(customer.SearchLegalName, legal)))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProposalCustomerMatchCandidate>> FindProposalMatchesAsync(
        string? mention, CancellationToken cancellationToken) =>
        await FindProposalMatchesAsync(mention, mention, cancellationToken);

    public async Task<IReadOnlyList<ProposalCustomerMatchCandidate>> FindProposalMatchesAsync(
        string? legalName, string? tradeName, CancellationToken cancellationToken)
    {
        var legal = CustomerNormalization.NormalizeSearchValue(legalName);
        var trade = CustomerNormalization.NormalizeSearchValue(tradeName);
        if (string.IsNullOrWhiteSpace(legal) && string.IsNullOrWhiteSpace(trade)) return [];
        var candidates = await FindDuplicatesAsync(legalName, tradeName, null, cancellationToken);
        return candidates.Select(candidate => new ProposalCustomerMatchCandidate(
            candidate.Id,
            string.IsNullOrWhiteSpace(candidate.TradeName) ? candidate.LegalName : $"{candidate.LegalName} ({candidate.TradeName})",
            string.Equals(CustomerNormalization.NormalizeSearchValue(candidate.LegalName), legal, StringComparison.Ordinal) ||
                string.Equals(CustomerNormalization.NormalizeSearchValue(candidate.TradeName), legal, StringComparison.Ordinal) ||
                string.Equals(CustomerNormalization.NormalizeSearchValue(candidate.LegalName), trade, StringComparison.Ordinal) ||
                string.Equals(CustomerNormalization.NormalizeSearchValue(candidate.TradeName), trade, StringComparison.Ordinal)))
            .ToArray();
    }

    public Task<List<CustomerAddress>> GetAddressesAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.CustomerAddresses.AsNoTracking().Where(address => address.CustomerId == customerId).OrderByDescending(address => address.IsPrimary).ThenBy(address => address.Id).ToListAsync(cancellationToken);

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
