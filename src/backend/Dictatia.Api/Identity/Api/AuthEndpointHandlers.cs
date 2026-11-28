using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Dictatia.Api.Identity.Api;

public static class AuthEndpoints
{
    private const string BootstrapOperation = "bootstrapInstance";
    private const string BootstrapStatusOperation = "getBootstrapStatus";
    private static readonly object HideBootstrapStatus = new();

    public static void UseLoopbackBootstrap(this WebApplication app)
    {
        // Route matching identifies the endpoint before forwarded headers can change the peer.
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            var peer = context.Connection.RemoteIpAddress;
            if (peer is not null && IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer))
            {
                // The operator helper uses the API namespace's private loopback and Secure CSRF cookie.
                context.Request.Scheme = "https";
            }
            else
            {
                var operation = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
                if (operation == BootstrapOperation)
                {
                    await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status404NotFound, "Resource Not Found", "not_found");
                    return;
                }
                if (operation == BootstrapStatusOperation)
                    context.Items[HideBootstrapStatus] = true;
            }
            await next();
        });
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/auth").WithTags("Authentication");

        group.MapGet("/bootstrap/status", GetBootstrapStatus)
            .WithName(BootstrapStatusOperation)
            .AllowAnonymous()
            .Produces<BootstrapStatusResponse>();
        group.MapGet("/csrf", GetCsrfToken)
            .WithName("getCsrfToken")
            .AllowAnonymous()
            .Produces<CsrfTokenResponse>();
        group.MapPost("/bootstrap", Bootstrap)
            .WithName(BootstrapOperation)
            .AllowAnonymous()
            .Produces<AuthenticatedUserResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/login", Login)
            .WithName("login")
            .AllowAnonymous()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/logout", Logout)
            .WithName("logout")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapGet("/me", GetCurrentUser)
            .WithName("getCurrentUser")
            .RequireAuthorization()
            .Produces<AuthenticatedUserResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        group.MapPut("/preferred-language", UpdatePreferredLanguage)
            .WithName("updatePreferredLanguage")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/password-recovery/request", RequestPasswordRecovery)
            .WithName("requestPasswordRecovery")
            .AllowAnonymous()
            .Produces<PasswordRecoveryRequestedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/password-recovery/confirm", ConfirmPasswordRecovery)
            .WithName("confirmPasswordRecovery")
            .AllowAnonymous()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/password/change", ChangePassword)
            .WithName("changePassword")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return endpoints;
    }

    private static async Task<IResult> GetBootstrapStatus(HttpContext context, InstanceStateService instanceState, CancellationToken cancellationToken)
    {
        var available = await instanceState.IsBootstrapAvailableAsync(cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new BootstrapStatusResponse(available && !context.Items.ContainsKey(HideBootstrapStatus)));
    }

    private static Task<IResult> GetCsrfToken(HttpContext context, IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        context.Response.Headers.CacheControl = "no-store";
        return Task.FromResult<IResult>(Results.Ok(new CsrfTokenResponse(tokens.RequestToken!)));
    }

    private static async Task<IResult> Bootstrap(
        BootstrapRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        BootstrapService bootstrapService,
        SignInManager<ApplicationUser> signInManager,
        AuthRateLimiter rateLimiter,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery))
        {
            return Results.Empty;
        }

        if (request is null || !Validate(request))
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var decision = rateLimiter.TryConsume("bootstrap", RemoteIp(context), Normalize(request.Email));
        if (!decision.Allowed)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", decision.RetryAfterSeconds);
        }

        var result = await bootstrapService.BootstrapAsync(request.Email, request.DisplayName, request.Password, cancellationToken);
        if (result.Kind == BootstrapResultKind.AlreadyInitialized)
        {
            return await ProblemAsync(context, StatusCodes.Status409Conflict, "Instance Already Initialized", "instance_already_initialized");
        }

        if (result.Kind == BootstrapResultKind.Invalid || result.User is null)
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        await signInManager.SignInAsync(result.User, isPersistent: false);
        var response = ToResponse(result.User, WorkspaceRole.ADMIN);
        context.Response.Headers.Location = "/api/v1/auth/me";
        return Results.Created("/api/v1/auth/me", response);
    }

    private static async Task<IResult> Login(
        LoginRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery))
        {
            return Results.Empty;
        }

        if (request is null || !Validate(request))
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var decision = rateLimiter.TryConsume("login", RemoteIp(context), Normalize(request.Email));
        if (!decision.Allowed)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", decision.RetryAfterSeconds);
        }

        var result = await authenticationService.LoginAsync(request.Email, request.Password, cancellationToken);
        if (!result.Succeeded)
        {
            return await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Authentication Failed", "authentication_failed");
        }

        return Results.NoContent();
    }

    private static async Task<IResult> Logout(
        HttpContext context,
        IAntiforgery antiforgery,
        SignInManager<ApplicationUser> signInManager)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            return await ProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
        }

        if (!await ValidateCsrfAsync(context, antiforgery))
        {
            return Results.Empty;
        }

        await signInManager.SignOutAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> GetCurrentUser(
        ClaimsPrincipal principal,
        AuthenticationService authenticationService,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ActiveMembershipService.TryGetUserId(principal, out var userId))
        {
            return await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        }

        var identity = await authenticationService.GetActiveIdentityAsync(principal, cancellationToken);
        return identity is null
            ? await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized")
            : Results.Ok(ToResponse(identity.User, identity.Role));
    }

    private static async Task<IResult> UpdatePreferredLanguage(
        PreferredLanguageRequest? request,
        ClaimsPrincipal principal,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        AuthRateLimiter rateLimiter,
        CancellationToken cancellationToken)
    {
        if (principal.IsIntegrationPrincipal())
        {
            return await ProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
        }

        if (!await ValidateCsrfAsync(context, antiforgery))
        {
            return Results.Empty;
        }

        if (request is null || !Validate(request) || !SupportedLanguage.IsSupported(request.PreferredLanguage))
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var identity = await authenticationService.GetActiveIdentityAsync(principal, cancellationToken);
        if (identity is null)
        {
            return await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        }

        var rate = rateLimiter.TryConsume(
            "preferred-language",
            RemoteIp(context),
            identity.User.Id.ToString("N"),
            ipLimit: 60,
            identityLimit: 20);
        if (!rate.Allowed)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", rate.RetryAfterSeconds);
        }

        var updated = await authenticationService.UpdatePreferredLanguageAsync(identity.User, request.PreferredLanguage);
        return updated
            ? Results.NoContent()
            : await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
    }

    private static async Task<IResult> RequestPasswordRecovery(
        PasswordRecoveryRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        PasswordRecoveryService recovery,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (request is null || !Validate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");

        var result = await recovery.RequestAsync(request!.Email, RemoteIp(context), cancellationToken);
        if (result.Kind == PasswordRecoveryRequestResultKind.RateLimited)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds);
        }

        context.Response.Headers.CacheControl = "no-store";
        return Results.Accepted(value: new PasswordRecoveryRequestedResponse("If the address is eligible, recovery instructions have been sent."));
    }

    private static async Task<IResult> ConfirmPasswordRecovery(
        PasswordRecoveryConfirmationRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        PasswordRecoveryService recovery,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (request is null || !Validate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Password Recovery Unavailable", "password_recovery_unavailable");

        var result = await recovery.ConfirmAsync(request!.Email, request.Code, request.NewPassword, RemoteIp(context), cancellationToken);
        return result.Kind switch
        {
            PasswordRecoveryConfirmationResultKind.Success => Results.NoContent(),
            PasswordRecoveryConfirmationResultKind.RateLimited => await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds),
            _ => await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Password Recovery Unavailable", "password_recovery_unavailable")
        };
    }

    private static async Task<IResult> ChangePassword(
        ChangePasswordRequest? request,
        ClaimsPrincipal principal,
        HttpContext context,
        IAntiforgery antiforgery,
        PasswordRecoveryService recovery,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (request is null || !Validate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Password Change Failed", "password_change_failed");
        if (!ActiveMembershipService.TryGetUserId(principal, out var userId))
        {
            return await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        }

        var result = await recovery.ChangePasswordAsync(userId, request!.CurrentPassword, request.NewPassword, RemoteIp(context), cancellationToken);
        return result.Kind switch
        {
            PasswordChangeResultKind.Success => Results.NoContent(),
            PasswordChangeResultKind.RateLimited => await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds),
            _ => await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Password Change Failed", "password_change_failed")
        };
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

    private static async Task<IResult> ProblemAsync(HttpContext context, int status, string title, string code, int? retryAfter = null)
    {
        if (retryAfter is not null)
        {
            context.Response.Headers.RetryAfter = retryAfter.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }

    private static bool Validate<T>(T request)
    {
        return Validator.TryValidateObject(request!, new ValidationContext(request!), [], validateAllProperties: true);
    }

    private static string Normalize(string email) => email.Trim().ToUpperInvariant();

    private static string RemoteIp(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static AuthenticatedUserResponse ToResponse(ApplicationUser user, WorkspaceRole role) =>
        new(user.Id, user.Email!, user.DisplayName, role.ToString(), user.PreferredLanguage);
}
