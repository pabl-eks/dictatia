using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Identity.Api;

/// <summary>
/// HTTP composition for the Identity-owned integration credential use cases.
/// Administrative routes deliberately use the interactive cookie session;
/// the self route deliberately uses the Bearer-only authorization policy.
/// </summary>
public static class IntegrationEndpoints
{
    private const string AdministrativeRateLimitOperation = "integration-management";

    public static IEndpointRouteBuilder MapIntegrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/v1/admin/integrations")
            .RequireAuthorization()
            .WithTags("Integrations");

        admin.MapPost("", CreateIntegration)
            .WithName("createIntegration")
            .Produces<IntegrationCredentialSecretResponse>(StatusCodes.Status201Created)
            .Produces<IntegrationCredentialSecretResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapGet("", ListIntegrations)
            .WithName("listIntegrations")
            .Produces<IntegrationListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapGet("{integrationId:guid}/credentials", ListCredentials)
            .WithName("listIntegrationCredentials")
            .Produces<IntegrationCredentialListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapPost("{integrationId:guid}/credentials", CreateCredential)
            .WithName("createIntegrationCredential")
            .Produces<IntegrationCredentialSecretResponse>(StatusCodes.Status201Created)
            .Produces<IntegrationCredentialSecretResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapPost("{integrationId:guid}/credentials/{credentialId:guid}/revoke", RevokeCredential)
            .WithName("revokeIntegrationCredential")
            .Produces<IntegrationCredentialMetadata>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapPost("{integrationId:guid}/deactivate", DeactivateIntegration)
            .WithName("deactivateIntegration")
            .Produces<IntegrationSummary>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        endpoints.MapGet("/api/v1/integrations/self", GetSelf)
            .WithName("getIntegrationSelf")
            .WithTags("Integrations")
            .RequireAuthorization(IntegrationAuthorizationPolicies.SelfRead)
            .Produces<IntegrationSelfResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return endpoints;
    }

    private static async Task<IResult> CreateIntegration(
        CreateIntegrationRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        IntegrationService integrations,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery) ||
            !TryValidate(request) ||
            !await TryRequireAdminAsync(context, authenticationService, rateLimiter, AdministrativeRateLimitOperation, cancellationToken))
        {
            return Results.Empty;
        }

        if (!IsAllowedPermissions(request!.Permissions))
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        if (!TryGetIdempotencyKey(context, out var idempotencyKey))
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var result = await integrations.CreateAsync(
            GetUserId(context.User),
            request.Identifier,
            request.Name,
            request.CredentialName,
            request.Permissions,
            request.ExpiresInDays,
            idempotencyKey,
            cancellationToken);

        return result.Kind switch
        {
            IntegrationCreationKind.Validation => await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error"),
            IntegrationCreationKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "Integration Conflict", "integration_conflict"),
            _ => CreateSecretResponse(context, result, $"/api/v1/admin/integrations/{result.Integration!.Id:D}")
        };
    }

    private static async Task<IResult> ListIntegrations(
        HttpContext context,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        IntegrationService integrations,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (!await TryRequireAdminAsync(context, authenticationService, rateLimiter, AdministrativeRateLimitOperation, cancellationToken))
        {
            return Results.Empty;
        }

        if (page < 1 || pageSize is < 1 or > 100)
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var result = await integrations.ListIntegrationsAsync(page, pageSize, cancellationToken);
        return Results.Ok(new IntegrationListResponse(
            result.Items.Select(ToResponse).ToArray(),
            result.Page,
            result.PageSize,
            result.TotalCount));
    }

    private static async Task<IResult> ListCredentials(
        Guid integrationId,
        HttpContext context,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        IntegrationService integrations,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (!await TryRequireAdminAsync(context, authenticationService, rateLimiter, AdministrativeRateLimitOperation, cancellationToken))
        {
            return Results.Empty;
        }

        if (page < 1 || pageSize is < 1 or > 100)
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var result = await integrations.ListCredentialsAsync(integrationId, page, pageSize, cancellationToken);
        if (!result.Found)
        {
            return await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        }

        return Results.Ok(new IntegrationCredentialListResponse(
            result.Items.Select(item => ToResponse(item, DateTime.UtcNow)).ToArray(),
            result.Page,
            result.PageSize,
            result.TotalCount));
    }

    private static async Task<IResult> CreateCredential(
        Guid integrationId,
        CreateIntegrationCredentialRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        IntegrationService integrations,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery) ||
            !TryValidate(request) ||
            !await TryRequireAdminAsync(context, authenticationService, rateLimiter, AdministrativeRateLimitOperation, cancellationToken))
        {
            return Results.Empty;
        }

        if (!IsAllowedPermissions(request!.Permissions) || !TryGetIdempotencyKey(context, out var idempotencyKey))
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var result = await integrations.CreateCredentialAsync(
            GetUserId(context.User),
            integrationId,
            request.CredentialName,
            request.Permissions,
            request.ExpiresInDays,
            idempotencyKey,
            cancellationToken);

        return result.Kind switch
        {
            IntegrationCredentialCreationKind.Validation => await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error"),
            IntegrationCredentialCreationKind.NotFound => await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found"),
            IntegrationCredentialCreationKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "Integration Conflict", "integration_conflict"),
            _ => CreateSecretResponse(context, result, $"/api/v1/admin/integrations/{integrationId:D}/credentials/{result.Credential!.Id:D}")
        };
    }

    private static async Task<IResult> RevokeCredential(
        Guid integrationId,
        Guid credentialId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        IntegrationService integrations,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery) ||
            !await TryRequireAdminAsync(context, authenticationService, rateLimiter, AdministrativeRateLimitOperation, cancellationToken))
        {
            return Results.Empty;
        }

        var result = await integrations.RevokeCredentialAsync(
            integrationId,
            credentialId,
            GetUserId(context.User),
            cancellationToken);
        return result.Kind switch
        {
            IntegrationCredentialMutationKind.NotFound => await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found"),
            IntegrationCredentialMutationKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "Integration Conflict", "integration_conflict"),
            _ => Results.Ok(ToResponse(result.Credential!, DateTime.UtcNow))
        };
    }

    private static async Task<IResult> DeactivateIntegration(
        Guid integrationId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        IntegrationService integrations,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery) ||
            !await TryRequireAdminAsync(context, authenticationService, rateLimiter, AdministrativeRateLimitOperation, cancellationToken))
        {
            return Results.Empty;
        }

        var result = await integrations.DeactivateAsync(
            integrationId,
            GetUserId(context.User),
            cancellationToken);
        return result.Kind switch
        {
            IntegrationMutationKind.NotFound => await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found"),
            IntegrationMutationKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "Integration Conflict", "integration_conflict"),
            _ => Results.Ok(ToResponse(result.Integration!))
        };
    }

    private static async Task<IResult> GetSelf(
        HttpContext context,
        IntegrationService integrations,
        CancellationToken cancellationToken)
    {
        if (!context.User.IsIntegrationPrincipal() ||
            !context.User.HasIntegrationPermission(IntegrationPermissions.SelfRead))
        {
            return await ProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
        }

        var result = await integrations.GetSelfAsync(context.User, cancellationToken);
        return result is null
            ? await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized")
            : Results.Ok(new IntegrationSelfResponse(
                result.IntegrationId,
                result.IntegrationIdentifier,
                result.IntegrationName,
                result.IntegrationStatus,
                result.CredentialId,
                result.CredentialStatus,
                result.Permissions,
                result.CreatedAtUtc,
                result.ExpiresAtUtc));
    }

    private static IResult CreateSecretResponse(HttpContext context, IntegrationCreationResult result, string location)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Location = location;
        var response = new IntegrationCredentialSecretResponse(
            ToResponse(result.Integration!),
            ToResponse(result.Credential!, DateTime.UtcNow),
            result.Secret,
            result.Replayed);
        return result.Replayed ? Results.Ok(response) : Results.Created(location, response);
    }

    private static IResult CreateSecretResponse(HttpContext context, IntegrationCredentialCreationResult result, string location)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Location = location;
        var response = new IntegrationCredentialSecretResponse(
            ToResponse(result.Integration!),
            ToResponse(result.Credential!, DateTime.UtcNow),
            result.Secret,
            result.Replayed);
        return result.Replayed ? Results.Ok(response) : Results.Created(location, response);
    }

    private static async Task<bool> TryRequireAdminAsync(
        HttpContext context,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        string operation,
        CancellationToken cancellationToken,
        bool enforceRateLimit = true)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return false;
        }

        if (!ActiveMembershipService.TryGetUserId(context.User, out var userId))
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return false;
        }

        var identity = await authenticationService.GetActiveIdentityAsync(context.User, cancellationToken);
        if (identity is null)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return false;
        }

        if (identity.Role != WorkspaceRole.ADMIN)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return false;
        }

        if (!enforceRateLimit)
        {
            return true;
        }

        var decision = rateLimiter.TryConsumeAdministrative(operation, RemoteIp(context), userId.ToString("D"));
        if (!decision.Allowed)
        {
            context.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
            return false;
        }

        return true;
    }

    private static bool IsAllowedPermissions(IEnumerable<string>? permissions)
    {
        if (permissions is null) return false;
        var values = permissions.Where(permission => !string.IsNullOrWhiteSpace(permission)).ToArray();
        return values.Length is >= 1 and <= 11 &&
               values.Distinct(StringComparer.Ordinal).Count() == values.Length &&
            values.All(permission => permission is IntegrationPermissions.SelfRead or IntegrationPermissions.CustomersRead or IntegrationPermissions.CustomersWrite or IntegrationPermissions.ContactsRead or IntegrationPermissions.ContactsWrite or IntegrationPermissions.ActivitiesRead or IntegrationPermissions.ActivitiesWrite or IntegrationPermissions.CommitmentsRead or IntegrationPermissions.CommitmentsWrite or IntegrationPermissions.PrivateNotesRead or IntegrationPermissions.PrivateNotesWrite);
    }

    private static bool TryGetIdempotencyKey(HttpContext context, out string key)
    {
        key = context.Request.Headers["Idempotency-Key"].ToString();
        return key.Length is >= 16 and <= 128;
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
    }

    private static bool TryValidate<T>(T? request) where T : class =>
        request is not null && Validator.TryValidateObject(request, new ValidationContext(request), [], true);

    private static async Task<IResult> ProblemAsync(HttpContext context, int status, string title, string code)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }

    private static Guid GetUserId(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string RemoteIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static IntegrationSummary ToResponse(Integration integration) =>
        new(integration.Id, integration.Identifier, integration.Name, integration.GetStatus(), integration.CreatedAtUtc, integration.DeactivatedAtUtc);

    private static IntegrationCredentialMetadata ToResponse(IntegrationCredential credential, DateTime nowUtc) =>
        new(credential.Id, credential.IntegrationId, credential.KeyId, credential.Name, credential.Permissions,
            credential.GetStatus(nowUtc), credential.CreatedAtUtc, credential.ExpiresAtUtc, credential.RevokedAtUtc);
}
