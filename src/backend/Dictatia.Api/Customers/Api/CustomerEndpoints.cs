using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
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
        customers.MapGet("", List).WithName("listCustomers")
            .Produces<CustomerListResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapGet("duplicate-check", DuplicateCheck).WithName("checkCustomerDuplicates")
            .Produces<IReadOnlyList<DuplicateCandidateResponse>>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapPost("address-suggestions", SuggestAddress).WithName("suggestCustomerAddresses")
            .Accepts<AddressSuggestionRequest>("application/json").Produces<AddressSuggestionListResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        customers.MapPost("", Create).WithName("createCustomer")
            .Accepts<CreateCustomerRequest>("application/json").Produces<CustomerResponse>(StatusCodes.Status201Created).Produces<CustomerResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapGet("{customerId:guid}", Get).WithName("getCustomer")
            .Produces<CustomerResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapPatch("{customerId:guid}", Patch).WithName("updateCustomer")
            .Accepts<JsonObject>("application/merge-patch+json").Produces<CustomerResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapDelete("{customerId:guid}", Delete).WithName("deleteCustomer")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapGet("{customerId:guid}/addresses", GetAddresses).WithName("listCustomerAddresses")
            .Produces<IReadOnlyList<CustomerAddressResponse>>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapPost("{customerId:guid}/addresses", CreateAddress).WithName("createCustomerAddress")
            .Accepts<CreateCustomerAddressRequest>("application/json").Produces<CustomerAddressResponse>(StatusCodes.Status201Created).Produces<CustomerAddressResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapPatch("{customerId:guid}/addresses/{addressId:guid}", PatchAddress).WithName("updateCustomerAddress")
            .Accepts<JsonObject>("application/merge-patch+json").Produces<CustomerAddressResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        customers.MapDelete("{customerId:guid}/addresses/{addressId:guid}", DeleteAddress).WithName("deleteCustomerAddress")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);

        endpoints.MapGet("/api/v1/reference/countries", Countries).RequireAuthorization().WithTags("Reference")
            .WithName("listReferenceCountries").Produces<IReadOnlyList<CountryReferenceResponse>>().Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> List(HttpContext context, AuthenticationService authentication, CustomerQueryService queryService, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        if (!TryParseListQuery(context, out var query, out var errors)) return await Validation(context, errors);
        var result = await queryService.ListAsync(query, cancellationToken);
        return Results.Ok(new CustomerListResponse(result.Items, result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> DuplicateCheck(HttpContext context, AuthenticationService authentication, CustomerQueryService queryService, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var legalName = context.Request.Query["legalName"].ToString();
        var tradeName = context.Request.Query["tradeName"].ToString();
        if (legalName.Length > 100 || tradeName.Length > 100 || (string.IsNullOrWhiteSpace(legalName) && string.IsNullOrWhiteSpace(tradeName)))
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        Guid? exclude = null;
        if (!string.IsNullOrWhiteSpace(context.Request.Query["excludeCustomerId"]) && !Guid.TryParse(context.Request.Query["excludeCustomerId"], out var parsed))
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        else if (Guid.TryParse(context.Request.Query["excludeCustomerId"], out parsed)) exclude = parsed;
        var result = await queryService.FindDuplicatesAsync(legalName, tradeName, exclude, cancellationToken);
        return Results.Ok(result.Select(item => new DuplicateCandidateResponse(item.Id, item.LegalName, item.TradeName, item.TaxIdentifier, item.TaxCountryCode, item.IsActive, item.Relevance)).ToArray());
    }

    private static async Task<IResult> SuggestAddress(
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        AuthRateLimiter rateLimiter,
        IAddressSuggestionProvider provider,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, write: true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!context.Request.HasJsonContentType())
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");

        var body = await ReadBodyAsync(context, cancellationToken, maximumBytes: 4_096);
        if (body is null) return Results.Empty;

        AddressSuggestionRequest? request;
        try
        {
            using var document = JsonDocument.Parse(body);
            request = document.RootElement.Deserialize<AddressSuggestionRequest>(JsonOptions);
        }
        catch (JsonException)
        {
            return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");

        var text = string.Join(' ', (request.Text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var countryCode = request.CountryCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (text.Length is < 3 or > 200) errors["text"] = ["text must contain between 3 and 200 characters."];
        if (countryCode.Length != 2 || !CountryCatalog.IsKnown(countryCode))
            errors["countryCode"] = ["countryCode must be a supported ISO alpha-2 code."];
        if (errors.Count > 0) return await Validation(context, errors);

        var identity = $"{actor.Kind}:{actor.Id:N}";
        var remoteIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var rateLimit = rateLimiter.TryConsumeAddressSuggestions(remoteIp, identity);
        if (!rateLimit.Allowed)
        {
            context.Response.Headers.RetryAfter = rateLimit.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return await Problem(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }

        var result = await provider.SuggestAsync(new AddressSuggestionLookup(text, countryCode), cancellationToken);
        if (result.Status is AddressSuggestionStatus.NotConfigured or AddressSuggestionStatus.ProviderUnavailable)
            return await Problem(context, StatusCodes.Status503ServiceUnavailable, "Address Suggestions Unavailable", "address_suggestions_unavailable");
        if (result.Status == AddressSuggestionStatus.InvalidProviderResponse)
            return await Problem(context, StatusCodes.Status502BadGateway, "Address Provider Error", "address_provider_error");

        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new AddressSuggestionListResponse(result.Items.Select(item => new AddressSuggestionResponse(
            item.FormattedAddress,
            item.AddressLine1,
            item.AddressLine2,
            null,
            item.PostalCode,
            item.Locality,
            item.Province,
            item.CountryCode,
            new CoordinatesResponse(item.Latitude, item.Longitude))).ToArray()));
    }

    private static async Task<IResult> Create(HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, ICustomerActorDisplayResolver actorDisplayResolver, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        CreateCustomerRequest? request;
        try { request = document.RootElement.Deserialize<CreateCustomerRequest>(JsonOptions); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        var command = new CreateCustomerCommand(request.LegalName, request.TradeName, request.TaxIdentifier, request.TaxCountryCode, request.Email, request.Phone, request.Website, request.Notes, request.CommercialGroupId,
            request.Addresses?.Select(address => new CreateAddressCommand(address.Label, address.AddressLine1, address.AddressLine2, address.AddressLine3, address.PostalCode, address.Locality, address.Province, address.CountryCode, address.IsPrimary, address.Coordinates?.Latitude, address.Coordinates?.Longitude)).ToArray());
        var result = await service.CreateAsync(command, actor, key, CanonicalJson.Fingerprint(document), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
        var customer = result.Result!.Customer;
        context.Response.Headers.ETag = ETagUtility.Format(customer.ConcurrencyToken);
        context.Response.Headers.Location = $"/api/v1/customers/{customer.Id:D}";
        var display = await actorDisplayResolver.ResolveAsync(ActorReferences(customer), cancellationToken);
        return result.Result.Replayed ? Results.Ok(ToResponse(customer, display)) : Results.Created(context.Response.Headers.Location.ToString(), ToResponse(customer, display));
    }

    private static async Task<IResult> Get(Guid customerId, HttpContext context, AuthenticationService authentication, CustomerService service, ICustomerActorDisplayResolver actorDisplayResolver, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var customer = await service.GetAsync(customerId, cancellationToken);
        if (customer is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(customer.ConcurrencyToken);
        return Results.Ok(ToResponse(customer, await actorDisplayResolver.ResolveAsync(ActorReferences(customer), cancellationToken)));
    }

    private static async Task<IResult> Delete(Guid customerId, HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAdminCookieAsync(context, authentication, cancellationToken);
        if (actor is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;

        var result = await service.DeleteAsync(customerId, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
        if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
        return Results.NoContent();
    }

    private static async Task<IResult> Patch(Guid customerId, HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, ICustomerActorDisplayResolver actorDisplayResolver, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!(context.Request.ContentType?.StartsWith("application/merge-patch+json", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonNode? node;
        try { node = JsonNode.Parse(body); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (node is not JsonObject patch) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await service.UpdateAsync(customerId, patch, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        return await HandleCustomerMutation(context, result, actorDisplayResolver, cancellationToken);
    }

    private static async Task<IResult> GetAddresses(Guid customerId, HttpContext context, AuthenticationService authentication, CustomerService service, CustomerQueryService queryService, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var customer = await service.GetAsync(customerId, cancellationToken);
        if (customer is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        return Results.Ok((await queryService.GetAddressesAsync(customerId, cancellationToken)).Select(ToResponse).ToArray());
    }

    private static async Task<IResult> CreateAddress(Guid customerId, HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        using (document)
        {
            CreateCustomerAddressRequest? request;
            try { request = document.RootElement.Deserialize<CreateCustomerAddressRequest>(JsonOptions); }
            catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
            if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
            var result = await service.CreateAddressAsync(customerId, new CreateAddressCommand(request.Label, request.AddressLine1, request.AddressLine2, request.AddressLine3, request.PostalCode, request.Locality, request.Province, request.CountryCode, request.IsPrimary, request.Coordinates?.Latitude, request.Coordinates?.Longitude), actor, context.Request.Headers.IfMatch.ToString(), key, CanonicalJson.Fingerprint(document), cancellationToken);
            if (result.Errors.Count > 0) return await Validation(context, result.Errors);
            if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
            if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
            if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
            if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
            context.Response.Headers.ETag = ETagUtility.Format(result.Customer!.ConcurrencyToken);
            context.Response.Headers.Location = $"/api/v1/customers/{customerId:D}/addresses/{result.Address!.Id:D}";
            return result.Replayed ? Results.Ok(ToResponse(result.Address)) : Results.Created(context.Response.Headers.Location.ToString(), ToResponse(result.Address));
        }
    }

    private static async Task<IResult> PatchAddress(Guid customerId, Guid addressId, HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!(context.Request.ContentType?.StartsWith("application/merge-patch+json", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonNode? node;
        try { node = JsonNode.Parse(body); } catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (node is not JsonObject patch) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await service.UpdateAddressAsync(customerId, addressId, patch, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
        if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Customer!.ConcurrencyToken);
        return Results.Ok(ToResponse(result.Address!));
    }

    private static async Task<IResult> DeleteAddress(Guid customerId, Guid addressId, HttpContext context, IAntiforgery antiforgery, AuthenticationService authentication, CustomerService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAddressAsync(customerId, addressId, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
        if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Customer!.ConcurrencyToken);
        return Results.NoContent();
    }

    private static async Task<IResult> Countries(HttpContext context, AuthenticationService authentication, CancellationToken cancellationToken)
    {
        var identity = context.User.IsIntegrationPrincipal() ? context.User.TryGetIntegrationId(out _) : await authentication.GetActiveActorAsync(context.User, cancellationToken) is not null;
        if (!identity) return await Problem(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        var etag = ETagUtility.Format(CountryCatalog.Version);
        context.Response.Headers.ETag = etag;
        context.Response.Headers.CacheControl = "private, no-cache";
        if (string.Equals(context.Request.Headers.IfNoneMatch.ToString(), etag, StringComparison.Ordinal)) { context.Response.StatusCode = StatusCodes.Status304NotModified; return Results.Empty; }
        return Results.Ok(CountryCatalog.All.Select(item => new CountryReferenceResponse(item.Code, item.Name)).ToArray());
    }

    private static async Task<CustomerActor?> AuthorizeAsync(HttpContext context, AuthenticationService authentication, bool write, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var required = write ? IntegrationPermissions.CustomersWrite : IntegrationPermissions.CustomersRead;
            if (!context.User.HasIntegrationPermission(required) || !context.User.TryGetIntegrationId(out var integrationId)) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden"); return null; }
            return new CustomerActor("integration", integrationId, null, integrationId);
        }
        if (await authentication.GetActiveActorAsync(context.User, cancellationToken) is not { } identity) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized"); return null; }
        return new CustomerActor("user", identity.UserId, identity.UserId, null);
    }

    private static async Task<CustomerActor?> AuthorizeAdminCookieAsync(HttpContext context, AuthenticationService authentication, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return null;
        }

        var identity = await authentication.GetActiveActorAsync(context.User, cancellationToken);
        if (identity is null)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return null;
        }

        if (identity.Role != WorkspaceRole.ADMIN)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return null;
        }

        return new CustomerActor("user", identity.UserId, identity.UserId, null);
    }

    private static bool TryParseListQuery(HttpContext context, out CustomerListQuery query, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, errors, "page");
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, errors, "pageSize");
        var activeText = context.Request.Query["isActive"].ToString();
        bool? active = null;
        var parsedActive = false;
        if (!string.IsNullOrWhiteSpace(activeText) && !bool.TryParse(activeText, out parsedActive)) errors["isActive"] = ["isActive must be a boolean."];
        else if (!string.IsNullOrWhiteSpace(activeText)) active = parsedActive;
        var sort = context.Request.Query["sort"].ToString();
        var direction = context.Request.Query["direction"].ToString();
        if (!string.IsNullOrWhiteSpace(direction) && direction is not ("asc" or "desc")) errors["direction"] = ["direction must be asc or desc."];
        var queryText = context.Request.Query["q"].ToString();
        if (queryText.Length > 100) errors["q"] = ["Search terms must not exceed 100 characters."];
        if (string.IsNullOrWhiteSpace(sort)) sort = string.IsNullOrWhiteSpace(queryText) ? "legalName" : "relevance";
        if (!new[] { "legalName", "updatedAt", "createdAt", "taxIdentifier", "relevance" }.Contains(sort, StringComparer.OrdinalIgnoreCase)) errors["sort"] = ["Unsupported sort field."];
        var country = context.Request.Query["countryCode"].ToString();
        if (!string.IsNullOrWhiteSpace(country) && (country.Length != 2 || !CountryCatalog.IsKnown(country.ToUpperInvariant()))) errors["countryCode"] = ["countryCode is not a known ISO alpha-2 code."];
        Guid? groupId = null;
        var groupIdText = context.Request.Query["groupId"].ToString();
        if (!string.IsNullOrWhiteSpace(groupIdText) && !Guid.TryParse(groupIdText, out var parsedGroupId)) errors["groupId"] = ["groupId must be a valid UUID."];
        else if (Guid.TryParse(groupIdText, out parsedGroupId)) groupId = parsedGroupId;
        var withoutGroupText = context.Request.Query["withoutGroup"].ToString();
        var withoutGroup = false;
        if (!string.IsNullOrWhiteSpace(withoutGroupText) && !bool.TryParse(withoutGroupText, out withoutGroup)) errors["withoutGroup"] = ["withoutGroup must be a boolean."];
        if (groupId is not null && withoutGroup) errors["groupId"] = ["groupId and withoutGroup cannot be used together."];
        query = new CustomerListQuery(active, EmptyToNull(context.Request.Query["locality"].ToString()), EmptyToNull(context.Request.Query["province"].ToString()), EmptyToNull(country)?.ToUpperInvariant(), EmptyToNull(queryText), EmptyToNull(context.Request.Query["taxIdentifier"].ToString()), groupId, withoutGroup, sort, direction.Equals("desc", StringComparison.OrdinalIgnoreCase), page, pageSize);
        return errors.Count == 0;
    }

    private static int ParsePositive(string value, int fallback, int max, Dictionary<string, string[]> errors, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= max) return parsed;
        errors[name] = [$"{name} must be between 1 and {max}."]; return fallback;
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static async Task<IResult> HandleCustomerMutation(HttpContext context, MutationResult result, ICustomerActorDisplayResolver actorDisplayResolver, CancellationToken cancellationToken)
    {
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
        if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Customer Conflict", result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Customer!.ConcurrencyToken);
        return Results.Ok(ToResponse(result.Customer, await actorDisplayResolver.ResolveAsync(ActorReferences(result.Customer), cancellationToken)));
    }

    private static CustomerActorReferences ActorReferences(Customer customer) =>
        new(customer.CreatedByUserId, customer.CreatedByIntegrationId, customer.UpdatedByUserId, customer.UpdatedByIntegrationId);

    private static async Task<IResult> Validation(HttpContext context, Dictionary<string, string[]> errors) { await ProblemDetailsResponse.WriteValidationAsync(context, errors); return Results.Empty; }
    private static async Task<IResult> Problem(HttpContext context, int status, string title, string code) { await ProblemDetailsResponse.WriteAsync(context, status, title, code); return Results.Empty; }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken, int maximumBytes = MaxBodyBytes)
    {
        if (context.Request.ContentLength > maximumBytes) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); return null; }
        await using var stream = new MemoryStream(); var buffer = new byte[8192]; var total = 0; int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0) { total += read; if (total > maximumBytes) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); return null; } await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken); }
        return stream.ToArray();
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    { try { await antiforgery.ValidateRequestAsync(context); return true; } catch (AntiforgeryValidationException) { await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed"); return false; } }

    private static CustomerResponse ToResponse(Customer customer, CustomerActorDisplay display) => new(customer.Id, customer.LegalName, customer.TradeName, customer.TaxIdentifier, customer.TaxCountryCode, customer.Email, customer.Phone, customer.Website, customer.Notes, customer.IsActive, customer.CreationOrigin, customer.CommercialGroupId, customer.CreatedAtUtc, customer.UpdatedAtUtc, customer.CreatedByUserId, customer.CreatedByIntegrationId, customer.UpdatedByUserId, customer.UpdatedByIntegrationId, display.CreatedByUserDisplayName, display.CreatedByIntegrationName, display.UpdatedByUserDisplayName, display.UpdatedByIntegrationName, customer.Addresses.OrderBy(address => address.Id).Select(ToResponse).ToArray());
    private static CustomerAddressResponse ToResponse(CustomerAddress address) => new(address.Id, address.CustomerId, address.Label, address.AddressLine1, address.AddressLine2, address.AddressLine3, address.PostalCode, address.Locality, address.Province, address.CountryCode, address.IsPrimary,
        address.Latitude is { } latitude && address.Longitude is { } longitude ? new CoordinatesResponse(latitude, longitude) : null,
        address.CreatedAtUtc, address.UpdatedAtUtc, address.CreatedByUserId, address.CreatedByIntegrationId, address.UpdatedByUserId, address.UpdatedByIntegrationId);
}

public static class ETagUtility
{
    public static string Format(Guid token) => $"\"{Convert.ToBase64String(token.ToByteArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_')}\"";
    public static string Format(string token) => $"\"{Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))).TrimEnd('=').Replace('+', '-').Replace('/', '_')}\"";
}
