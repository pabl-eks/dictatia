using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.Contacts.Application;
using Dictatia.Api.Contacts.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Contacts.Api;

public static class ContactEndpoints
{
    private const int MaxBodyBytes = 262_144;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static IEndpointRouteBuilder MapContactEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var contacts = endpoints.MapGroup("/api/v1/customers/{customerId:guid}/contacts")
            .RequireAuthorization().WithTags("Contacts");
        contacts.MapGet("", List).WithName("listCustomerContacts")
            .Produces<ContactListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        contacts.MapPost("", Create).WithName("createCustomerContact")
            .Accepts<CreateContactRequest>("application/json")
            .Produces<Contact>(StatusCodes.Status201Created).Produces<Contact>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        contacts.MapGet("/{contactId:guid}", Get).WithName("getCustomerContact")
            .Produces<Contact>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
        contacts.MapPatch("/{contactId:guid}", Patch).WithName("updateCustomerContact")
            .Accepts<ContactMergePatch>("application/merge-patch+json").Produces<Contact>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        contacts.MapDelete("/{contactId:guid}", Delete).WithName("deleteCustomerContact")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> List(Guid customerId, HttpContext context, AuthenticationService authentication,
        ContactService service, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        if (!TryParseListQuery(context, out var query, out var errors)) return await Validation(context, errors);
        var result = await service.ListAsync(customerId, query, cancellationToken);
        if (result.Total < 0) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        return Results.Ok(new ContactListResponse(result.Items.Select(ToResponse).ToArray(), result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> Create(Guid customerId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, ContactService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        using var document = ParseDocument(body);
        if (document is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        CreateContactRequest? request;
        try { request = document.RootElement.Deserialize<CreateContactRequest>(JsonOptions); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        var result = await service.CreateAsync(customerId, request.Name, request.Role, request.Email, request.Phone,
            actor, key, cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
        var contact = result.Contact!;
        context.Response.Headers.ETag = ETagUtility.Format(contact.ConcurrencyToken);
        context.Response.Headers.Location = $"/api/v1/customers/{customerId:D}/contacts/{contact.Id:D}";
        return result.Replayed ? Results.Ok(ToResponse(contact)) : Results.Created(context.Response.Headers.Location.ToString(), ToResponse(contact));
    }

    private static async Task<IResult> Get(Guid customerId, Guid contactId, HttpContext context,
        AuthenticationService authentication, ContactService service, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var contact = await service.GetAsync(customerId, contactId, cancellationToken);
        if (contact is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(contact.ConcurrencyToken);
        return Results.Ok(ToResponse(contact));
    }

    private static async Task<IResult> Patch(Guid customerId, Guid contactId, HttpContext context,
        IAntiforgery antiforgery, AuthenticationService authentication, ContactService service,
        CancellationToken cancellationToken)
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
        var result = await service.UpdateAsync(customerId, contactId, patch, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Contact!.ConcurrencyToken);
        return Results.Ok(ToResponse(result.Contact));
    }

    private static async Task<IResult> Delete(Guid customerId, Guid contactId, HttpContext context,
        IAntiforgery antiforgery, AuthenticationService authentication, ContactService service,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAsync(customerId, contactId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        return Results.NoContent();
    }

    private static async Task<CustomerActor?> AuthorizeAsync(HttpContext context, AuthenticationService authentication,
        bool write, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var required = write ? IntegrationPermissions.ContactsWrite : IntegrationPermissions.ContactsRead;
            if (!context.User.HasIntegrationPermission(required) || !context.User.TryGetIntegrationId(out var integrationId))
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
                return null;
            }
            return new CustomerActor("integration", integrationId, null, integrationId);
        }
        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not { } identity)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return null;
        }
        return new CustomerActor("user", identity.User.Id, identity.User.Id, null);
    }

    private static bool TryParseListQuery(HttpContext context, out ContactListQuery query, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, errors, "page");
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, errors, "pageSize");
        var text = context.Request.Query["q"].ToString();
        if (text.Length > 100) errors["q"] = ["q must not exceed 100 characters."];
        query = new ContactListQuery(string.IsNullOrWhiteSpace(text) ? null : text, page, pageSize);
        return errors.Count == 0;
    }

    private static int ParsePositive(string value, int fallback, int max, Dictionary<string, string[]> errors, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= max) return parsed;
        errors[name] = [$"{name} must be between 1 and {max}."];
        return fallback;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
            return null;
        }
        await using var stream = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxBodyBytes)
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
                return null;
            }
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return stream.ToArray();
    }

    private static JsonDocument? ParseDocument(byte[] body)
    {
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { return null; }
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
    }

    private static async Task<IResult> Validation(HttpContext context, Dictionary<string, string[]> errors)
    {
        await ProblemDetailsResponse.WriteValidationAsync(context, errors);
        return Results.Empty;
    }

    private static Task<IResult> Problem(HttpContext context, int status, string title, string code) =>
        WriteProblem(context, status, title, code);

    private static async Task<IResult> WriteProblem(HttpContext context, int status, string title, string code)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }

    private static Task<IResult> HandleConflict(HttpContext context, string code) =>
        code == "not_found"
            ? Problem(context, StatusCodes.Status404NotFound, "Not Found", code)
            : Problem(context, StatusCodes.Status409Conflict, "Contact Conflict", code);

    private static Task<IResult> HandleMutationConflict(HttpContext context, string code) => code switch
    {
        "not_found" => Problem(context, StatusCodes.Status404NotFound, "Not Found", code),
        "precondition_required" => Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", code),
        "precondition_failed" => Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", code),
        _ => Problem(context, StatusCodes.Status409Conflict, "Contact Conflict", code)
    };

    private static Contact ToResponse(Dictatia.Api.Contacts.Domain.Contact contact) => new(contact.Id, contact.CustomerId, contact.Name,
        contact.Role, contact.Email, contact.Phone, contact.CreatedAtUtc, contact.UpdatedAtUtc,
        contact.CreatedByUserId, contact.CreatedByIntegrationId, contact.UpdatedByUserId, contact.UpdatedByIntegrationId);
}
