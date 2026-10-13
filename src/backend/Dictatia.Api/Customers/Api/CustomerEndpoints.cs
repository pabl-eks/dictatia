using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Customers.Api;

public static class CustomerEndpoints
{
    private const int MaxBodyBytes = 262_144;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var customers = endpoints.MapGroup("/api/v1/customers").RequireAuthorization().WithTags("Customers");
        customers.MapPost("", Create).WithName("createCustomer")
            .Accepts<CreateCustomerRequest>("application/json")
            .Produces<CustomerResponse>(StatusCodes.Status201Created).Produces<CustomerResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapGet("{customerId:guid}", Get).WithName("getCustomer")
            .Produces<CustomerResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        endpoints.MapGet("/api/v1/reference/countries", Countries).RequireAuthorization().WithTags("Reference")
            .WithName("listReferenceCountries").Produces<IReadOnlyList<CountryReferenceResponse>>()
            .Produces(StatusCodes.Status304NotModified).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> Create(HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, write: true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); return Results.Empty; }
        using (document)
        {
            CreateCustomerRequest? request;
            try { request = document.RootElement.Deserialize<CreateCustomerRequest>(JsonOptions); }
            catch (JsonException) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); return Results.Empty; }
            if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
            var fingerprint = CanonicalJson.Fingerprint(document);
            var command = new CreateCustomerCommand(request.LegalName, request.TradeName, request.TaxIdentifier, request.TaxCountryCode,
                request.Email, request.Phone, request.Website, request.Notes,
                request.Addresses?.Select(address => new CreateAddressCommand(address.Label, address.AddressLine1, address.AddressLine2,
                    address.AddressLine3, address.PostalCode, address.Locality, address.Province, address.CountryCode, address.IsPrimary)).ToArray());
            var result = await service.CreateAsync(command, actor, key, fingerprint, cancellationToken);
            if (result.Errors.Count > 0) { await ProblemDetailsResponse.WriteValidationAsync(context, result.Errors); return Results.Empty; }
            if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
            var customer = result.Result!.Customer;
            var response = ToResponse(customer);
            var location = $"/api/v1/customers/{customer.Id:D}";
            context.Response.Headers.ETag = ETagUtility.Format(customer.ConcurrencyToken);
            context.Response.Headers.Location = location;
            return result.Result.Replayed ? Results.Ok(response) : Results.Created(location, response);
        }
    }

    private static async Task<IResult> Get(Guid customerId, HttpContext context, AuthenticationService authentication, CustomerService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, write: false, cancellationToken);
        if (actor is null) return Results.Empty;
        var customer = await service.GetAsync(customerId, cancellationToken);
        if (customer is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(customer.ConcurrencyToken);
        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> Countries(HttpContext context, AuthenticationService authentication, CancellationToken cancellationToken)
    {
        var identity = context.User.IsIntegrationPrincipal()
            ? (context.User.TryGetIntegrationId(out _) ? true : false)
            : await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not null;
        if (!identity) return await Problem(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        var etag = ETagUtility.Format(CountryCatalog.Version);
        context.Response.Headers.ETag = etag;
        context.Response.Headers.CacheControl = "private, no-cache";
        if (string.Equals(context.Request.Headers.IfNoneMatch.ToString(), etag, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return Results.Empty;
        }
        return Results.Ok(CountryCatalog.All.Select(item => new CountryReferenceResponse(item.Code, item.Name)).ToArray());
    }

    private static async Task<CustomerActor?> AuthorizeAsync(HttpContext context, AuthenticationService authentication, bool write, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var required = write ? IntegrationPermissions.CustomersWrite : IntegrationPermissions.CustomersRead;
            if (!context.User.HasIntegrationPermission(required) || !context.User.TryGetIntegrationId(out var integrationId))
            { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden"); return null; }
            return new CustomerActor("integration", integrationId, null, integrationId);
        }
        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not { } identity)
        { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized"); return null; }
        return new CustomerActor("user", identity.User.Id, identity.User.Id, null);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
        { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); return null; }
        await using var stream = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxBodyBytes)
            { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); return null; }
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return stream.ToArray();
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed"); return false; }
    }

    private static async Task<IResult> Problem(HttpContext context, int status, string title, string code)
    { await ProblemDetailsResponse.WriteAsync(context, status, title, code); return Results.Empty; }

    private static CustomerResponse ToResponse(Customer customer) => new(
        customer.Id, customer.LegalName, customer.TradeName, customer.TaxIdentifier, customer.TaxCountryCode, customer.Email, customer.Phone,
        customer.Website, customer.Notes, customer.IsActive, customer.CreatedAtUtc, customer.UpdatedAtUtc, customer.CreatedByUserId,
        customer.CreatedByIntegrationId, customer.UpdatedByUserId, customer.UpdatedByIntegrationId,
        customer.Addresses.OrderBy(address => address.Id).Select(address => new CustomerAddressResponse(address.Id, address.CustomerId, address.Label, address.AddressLine1, address.AddressLine2, address.AddressLine3,
            address.PostalCode, address.Locality, address.Province, address.CountryCode, address.IsPrimary, address.CreatedAtUtc, address.UpdatedAtUtc,
            address.CreatedByUserId, address.CreatedByIntegrationId, address.UpdatedByUserId, address.UpdatedByIntegrationId)).ToArray());
}

public static class ETagUtility
{
    public static string Format(Guid token) => $"\"{Convert.ToBase64String(token.ToByteArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_')}\"";
    public static string Format(string token) => $"\"{Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))).TrimEnd('=').Replace('+', '-').Replace('/', '_')}\"";
}
