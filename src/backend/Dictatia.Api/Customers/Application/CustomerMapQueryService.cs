using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Customers.Application;

public sealed record CustomerMapProjectionQuery(
    decimal West,
    decimal South,
    decimal East,
    decimal North,
    Guid? CustomerId,
    Guid? CommercialGroupId,
    bool? IsActive,
    Guid? AfterAddressId,
    int Take);

public sealed record CustomerMapAddressProjection(
    Guid AddressId,
    Guid CustomerId,
    string LegalName,
    string? TradeName,
    decimal Latitude,
    decimal Longitude);

public sealed record CustomerMapProjectionPage(IReadOnlyList<CustomerMapAddressProjection> Items, bool HasMore);
public sealed record CustomerMapLabelProjection(Guid CustomerId, string LegalName);
public sealed record CustomerMapAddressBoundsProjection(decimal South, decimal West, decimal North, decimal East);
public sealed record CustomerMapAddressBoundsQuery(Guid? CustomerId, Guid? CommercialGroupId, bool? IsActive);

/// <summary>Customer-owned, bounded map projections. No address or customer detail is returned.</summary>
public sealed class CustomerMapQueryService(DictatiaDbContext db)
{
    public async Task<CustomerMapProjectionPage> ListAddressesAsync(CustomerMapProjectionQuery request, CancellationToken cancellationToken)
    {
        var query = from address in db.CustomerAddresses.AsNoTracking()
                    join customer in db.Customers.AsNoTracking() on address.CustomerId equals customer.Id
                    where address.IsPrimary && address.Latitude != null && address.Longitude != null &&
                        address.Latitude >= request.South && address.Latitude <= request.North &&
                        (request.West <= request.East
                            ? address.Longitude >= request.West && address.Longitude <= request.East
                            : address.Longitude >= request.West || address.Longitude <= request.East)
                    select new { Address = address, Customer = customer };

        if (request.CustomerId is { } customerId) query = query.Where(item => item.Address.CustomerId == customerId);
        if (request.CommercialGroupId is { } groupId)
            query = query.Where(item => item.Customer.CommercialGroupId == groupId);
        if (request.IsActive is { } isActive) query = query.Where(item => item.Customer.IsActive == isActive);
        if (request.AfterAddressId is { } afterAddressId)
            query = query.Where(item => item.Address.Id.CompareTo(afterAddressId) > 0);

        var rows = await query.OrderBy(item => item.Address.Id)
            .Select(item => new CustomerMapAddressProjection(
                item.Address.Id,
                item.Address.CustomerId,
                item.Customer.LegalName,
                item.Customer.TradeName,
                item.Address.Latitude!.Value,
                item.Address.Longitude!.Value))
            .Take(request.Take + 1)
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > request.Take;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        return new CustomerMapProjectionPage(rows, hasMore);
    }

    /// <summary>Returns server-side bounds for the filtered primary-address markers.</summary>
    public async Task<CustomerMapAddressBoundsProjection?> GetPrimaryAddressBoundsAsync(
        CustomerMapAddressBoundsQuery request,
        CancellationToken cancellationToken)
    {
        var query = from address in db.CustomerAddresses.AsNoTracking()
                    join customer in db.Customers.AsNoTracking() on address.CustomerId equals customer.Id
                    where address.IsPrimary && address.Latitude != null && address.Longitude != null
                    select new { Address = address, Customer = customer };

        if (request.CustomerId is { } customerId) query = query.Where(item => item.Address.CustomerId == customerId);
        if (request.CommercialGroupId is { } groupId)
            query = query.Where(item => item.Customer.CommercialGroupId == groupId);
        if (request.IsActive is { } isActive) query = query.Where(item => item.Customer.IsActive == isActive);

        return await query.GroupBy(_ => 1)
            .Select(group => new CustomerMapAddressBoundsProjection(
                group.Min(item => item.Address.Latitude!.Value),
                group.Min(item => item.Address.Longitude!.Value),
                group.Max(item => item.Address.Latitude!.Value),
                group.Max(item => item.Address.Longitude!.Value)))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Resolves labels and an optional group match for one bounded batch of Activity projections.</summary>
    public Task<List<CustomerMapLabelProjection>> GetMapLabelsAsync(
        IReadOnlyCollection<Guid> customerIds,
        Guid? commercialGroupId,
        CancellationToken cancellationToken)
    {
        var ids = customerIds.Distinct().ToArray();
        if (ids.Length > 200) throw new ArgumentOutOfRangeException(nameof(customerIds), "Map label batches are limited to 200 customers.");
        if (ids.Length == 0) return Task.FromResult(new List<CustomerMapLabelProjection>());

        var query = db.Customers.AsNoTracking().Where(customer => ids.Contains(customer.Id));
        if (commercialGroupId is { } groupId) query = query.Where(customer => customer.CommercialGroupId == groupId);
        return query.Select(customer => new CustomerMapLabelProjection(customer.Id, customer.LegalName))
            .ToListAsync(cancellationToken);
    }
}
