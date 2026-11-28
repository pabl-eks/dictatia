using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Customers.Application;
using Microsoft.AspNetCore.DataProtection;

namespace Dictatia.Api.Maps.Application;

public sealed record MapCoordinates(decimal Latitude, decimal Longitude);

public sealed record MapCustomerAddressItem(
    Guid AddressId,
    Guid CustomerId,
    string LegalName,
    string? TradeName,
    MapCoordinates Coordinates);

public sealed record MapVisitItem(
    Guid ActivityId,
    Guid CustomerId,
    string CustomerLegalName,
    string Title,
    ActivityStatus Status,
    DateTime StartsAtUtc,
    MapCoordinates Coordinates);

public sealed record MapViewport(decimal West, decimal South, decimal East, decimal North)
{
    public bool IsValid => West is >= -180m and <= 180m && East is >= -180m and <= 180m &&
        South is >= -90m and <= 90m && North is >= -90m and <= 90m && South < North && West != East;
}

public sealed record MapCustomerQuery(
    MapViewport Viewport,
    Guid? CustomerId,
    Guid? CommercialGroupId,
    bool? IsActive,
    int Limit,
    string? Cursor);

public sealed record MapCustomerExtentQuery(Guid? CustomerId, Guid? CommercialGroupId, bool? IsActive);
public sealed record MapCustomerExtent(decimal South, decimal West, decimal North, decimal East);

public sealed record MapVisitQuery(
    MapViewport Viewport,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    Guid? CustomerId,
    Guid? CommercialGroupId,
    Guid? ResponsibleUserId,
    ActivityStatus? Status,
    int Limit,
    string? Cursor);

public sealed record MapQueryResult<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore,
    Dictionary<string, string[]> Errors)
{
    public static MapQueryResult<T> Validation(string field, string message) =>
        new([], null, false, new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}

/// <summary>
/// Coordinates the two owning-module map projections and protects their stable
/// keyset cursors. It stores no map state and returns only the public map DTOs.
/// </summary>
public sealed class MapQueryService(
    CustomerMapQueryService customers,
    ActivityMapQueryService activities,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider)
{
    private const int CursorVersion = 1;
    private const int CustomerScanBatch = 200;
    private const int MaximumActivityScanPerRequest = 2_000;
    private static readonly TimeSpan CursorLifetime = TimeSpan.FromMinutes(30);
    private readonly IDataProtector cursorProtector = dataProtectionProvider.CreateProtector("Dictatia.Maps.Cursor.v1");

    public async Task<MapQueryResult<MapCustomerAddressItem>> ListCustomersAsync(
        MapCustomerQuery request, CancellationToken cancellationToken)
    {
        var validation = ValidateCommon(request.Viewport, request.Limit);
        if (validation is not null) return MapQueryResult<MapCustomerAddressItem>.Validation(validation.Value.Field, validation.Value.Message);

        var fingerprint = Fingerprint(new
        {
            layer = "customers",
            request.Viewport.West,
            request.Viewport.South,
            request.Viewport.East,
            request.Viewport.North,
            request.CustomerId,
            request.CommercialGroupId,
            request.IsActive,
            request.Limit
        });
        var position = DecodeCursor(request.Cursor, "customers", fingerprint);
        if (position.Error is not null) return MapQueryResult<MapCustomerAddressItem>.Validation("cursor", position.Error);

        var page = await customers.ListAddressesAsync(new CustomerMapProjectionQuery(
            request.Viewport.West, request.Viewport.South, request.Viewport.East, request.Viewport.North,
            request.CustomerId, request.CommercialGroupId, request.IsActive, position.AddressId, request.Limit), cancellationToken);
        var items = page.Items.Select(address => new MapCustomerAddressItem(address.AddressId, address.CustomerId,
            address.LegalName, address.TradeName, new MapCoordinates(address.Latitude, address.Longitude))).ToArray();
        var next = page.HasMore && items.Length > 0
            ? EncodeCursor("customers", fingerprint, addressId: items[^1].AddressId)
            : null;
        return new MapQueryResult<MapCustomerAddressItem>(items, next, page.HasMore, []);
    }

    public async Task<MapCustomerExtent?> GetCustomerExtentAsync(
        MapCustomerExtentQuery request,
        CancellationToken cancellationToken)
    {
        var bounds = await customers.GetPrimaryAddressBoundsAsync(new CustomerMapAddressBoundsQuery(
            request.CustomerId, request.CommercialGroupId, request.IsActive), cancellationToken);
        return bounds is null ? null : new MapCustomerExtent(bounds.South, bounds.West, bounds.North, bounds.East);
    }

    public async Task<MapQueryResult<MapVisitItem>> ListVisitsAsync(MapVisitQuery request, CancellationToken cancellationToken)
    {
        var validation = ValidateCommon(request.Viewport, request.Limit);
        if (validation is not null) return MapQueryResult<MapVisitItem>.Validation(validation.Value.Field, validation.Value.Message);
        if (request.FromUtc >= request.ToUtc)
            return MapQueryResult<MapVisitItem>.Validation("toUtc", "toUtc must be later than fromUtc.");
        if (request.ToUtc - request.FromUtc > TimeSpan.FromDays(93))
            return MapQueryResult<MapVisitItem>.Validation("toUtc", "The visit map range cannot exceed 93 elapsed days.");

        var fingerprint = Fingerprint(new
        {
            layer = "visits",
            request.Viewport.West,
            request.Viewport.South,
            request.Viewport.East,
            request.Viewport.North,
            fromUtc = request.FromUtc.ToUniversalTime(),
            toUtc = request.ToUtc.ToUniversalTime(),
            request.CustomerId,
            request.CommercialGroupId,
            request.ResponsibleUserId,
            status = request.Status?.ToString(),
            request.Limit
        });
        var cursor = DecodeCursor(request.Cursor, "visits", fingerprint);
        if (cursor.Error is not null) return MapQueryResult<MapVisitItem>.Validation("cursor", cursor.Error);

        var items = new List<MapVisitItem>(request.Limit);
        var afterStart = cursor.StartsAtUtc;
        var afterId = cursor.ActivityId;
        var scanned = 0;
        var sourceHasMore = false;
        var canContinueScan = true;

        while (items.Count <= request.Limit && scanned < MaximumActivityScanPerRequest && canContinueScan)
        {
            var batchSize = request.CommercialGroupId is null
                ? request.Limit
                : Math.Min(CustomerScanBatch, MaximumActivityScanPerRequest - scanned);
            var page = await activities.ListVisitsAsync(new ActivityMapProjectionQuery(
                request.Viewport.West, request.Viewport.South, request.Viewport.East, request.Viewport.North,
                request.FromUtc.UtcDateTime, request.ToUtc.UtcDateTime, request.CustomerId,
                request.ResponsibleUserId, request.Status, afterStart, afterId, batchSize), cancellationToken);
            if (page.Items.Count == 0)
            {
                sourceHasMore = false;
                break;
            }

            var labels = await customers.GetMapLabelsAsync(page.Items.Select(item => item.CustomerId).Distinct().ToArray(),
                request.CommercialGroupId, cancellationToken);
            var legalNameByCustomerId = labels.ToDictionary(label => label.CustomerId, label => label.LegalName);

            foreach (var activity in page.Items)
            {
                if (!legalNameByCustomerId.TryGetValue(activity.CustomerId, out var legalName)) continue;
                items.Add(new MapVisitItem(activity.ActivityId, activity.CustomerId, legalName, activity.Title,
                    activity.Status, activity.StartsAtUtc, new MapCoordinates(activity.Latitude, activity.Longitude)));
                if (items.Count > request.Limit) break;
            }

            scanned += page.Items.Count;
            sourceHasMore = page.HasMore;
            var lastScanned = page.Items[^1];
            afterStart = lastScanned.StartsAtUtc;
            afterId = lastScanned.ActivityId;
            canContinueScan = page.HasMore && items.Count <= request.Limit && scanned < MaximumActivityScanPerRequest;
        }

        if (items.Count > request.Limit)
        {
            items.RemoveAt(items.Count - 1);
            var lastReturned = items[^1];
            return new MapQueryResult<MapVisitItem>(items,
                EncodeCursor("visits", fingerprint, startsAtUtc: lastReturned.StartsAtUtc, activityId: lastReturned.ActivityId),
                true, []);
        }

        if (sourceHasMore && afterStart is not null && afterId is not null)
            return new MapQueryResult<MapVisitItem>(items,
                EncodeCursor("visits", fingerprint, startsAtUtc: afterStart, activityId: afterId), true, []);

        return new MapQueryResult<MapVisitItem>(items, null, false, []);
    }

    private static (string Field, string Message)? ValidateCommon(MapViewport viewport, int limit)
    {
        if (!viewport.IsValid) return ("bounds", "Bounds must be valid WGS84 coordinates with south less than north and unequal west/east; west greater than east denotes antimeridian crossing.");
        if (limit is < 1 or > 200) return ("limit", "limit must be between 1 and 200.");
        return null;
    }

    private (MapCursor? Cursor, Guid? AddressId, DateTime? StartsAtUtc, Guid? ActivityId, string? Error) DecodeCursor(
        string? value, string layer, string expectedFingerprint)
    {
        if (string.IsNullOrWhiteSpace(value)) return (null, null, null, null, null);
        if (value.Length > 2048) return (null, null, null, null, "Cursor exceeds the maximum length.");
        try
        {
            var protectedText = Encoding.UTF8.GetString(Base64UrlDecode(value));
            var json = cursorProtector.Unprotect(protectedText);
            var cursor = JsonSerializer.Deserialize<MapCursor>(json);
            if (cursor is null || cursor.Version != CursorVersion || cursor.Layer != layer ||
                string.IsNullOrWhiteSpace(cursor.FilterFingerprint) || cursor.ExpiresAtUtc == default ||
                cursor.ExpiresAtUtc <= timeProvider.GetUtcNow().UtcDateTime ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cursor.FilterFingerprint), Encoding.UTF8.GetBytes(expectedFingerprint)))
                return (null, null, null, null, "Cursor is invalid, expired, or does not match the current map filters.");

            if (layer == "customers" && Guid.TryParse(cursor.AddressId, out var addressId))
                return (cursor, addressId, null, null, null);
            if (layer == "visits" && Guid.TryParse(cursor.ActivityId, out var activityId) &&
                DateTime.TryParse(cursor.StartsAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var startsAt))
                return (cursor, null, DateTime.SpecifyKind(startsAt, DateTimeKind.Utc), activityId, null);
            return (null, null, null, null, "Cursor position is invalid.");
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException or InvalidOperationException)
        {
            return (null, null, null, null, "Cursor is invalid.");
        }
    }

    private string EncodeCursor(string layer, string fingerprint, Guid? addressId = null,
        DateTime? startsAtUtc = null, Guid? activityId = null)
    {
        var cursor = new MapCursor(CursorVersion, layer, fingerprint,
            addressId?.ToString("D"), startsAtUtc?.ToUniversalTime().ToString("O"), activityId?.ToString("D"),
            timeProvider.GetUtcNow().UtcDateTime.Add(CursorLifetime));
        var protectedText = cursorProtector.Protect(JsonSerializer.Serialize(cursor));
        return Base64UrlEncode(Encoding.UTF8.GetBytes(protectedText));
    }

    private static string Fingerprint<T>(T filters) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(filters)));
    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        return Convert.FromBase64String(base64);
    }

    private sealed record MapCursor(int Version, string Layer, string FilterFingerprint, string? AddressId,
        string? StartsAtUtc, string? ActivityId, DateTime ExpiresAtUtc);
}
