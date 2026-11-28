using Dictatia.Api.Identity.Infrastructure;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Dictatia.Api.Identity.Api;

public static class InvitationEndpoints
{
    public static IEndpointRouteBuilder MapInvitationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/v1/admin").RequireAuthorization();
        admin.MapPost("/invitations", CreateInvitation)
            .WithName("createInvitation")
            .WithTags("Invitations")
            .Produces<InvitationSummaryResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapGet("/invitations", ListInvitations)
            .WithName("listInvitations")
            .WithTags("Invitations")
            .Produces<InvitationListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        admin.MapPost("/invitations/{invitationId:guid}/resend", ResendInvitationEmail)
            .WithName("resendInvitationEmail")
            .WithTags("Invitations")
            .Produces<InvitationEmailDeliveryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        admin.MapPost("/invitations/{invitationId:guid}/revoke", RevokeInvitation)
            .WithName("revokeInvitation")
            .WithTags("Invitations")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        admin.MapGet("/users", ListUsers)
            .WithName("listUsers")
            .WithTags("Users")
            .Produces<UserListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        admin.MapPatch("/users/{userId:guid}", UpdateUserStatus)
            .WithName("updateUserStatus")
            .WithTags("Users")
            .Produces<AdminUserResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        var auth = endpoints.MapGroup("/api/v1/auth/invitations").WithTags("Invitations", "Authentication");
        auth.MapPost("/otp/request", RequestOtp)
            .WithName("requestInvitationOtp")
            .AllowAnonymous()
            .Produces<OtpRequestAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapPost("/accept", AcceptInvitation)
            .WithName("acceptInvitationWithOtp")
            .AllowAnonymous()
            .Produces<AuthenticatedUserResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return endpoints;
    }

    private static async Task<IResult> CreateInvitation(
        CreateInvitationRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        InvitationService invitations,
        InvitationEmailNotificationService notifications,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!TryValidate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (!await TryRequireAdminAsync(context, authenticationService, cancellationToken)) return Results.Empty;

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();
        if (idempotencyKey.Length is < 16 or > 128) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var userId = GetUserId(context.User);
        var result = await invitations.CreateAsync(userId, request!.Email, request.PreferredLanguage, idempotencyKey, RemoteIp(context), cancellationToken);
        if (result.Kind == InvitationCommandKind.RateLimited)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds);
        }

        if (result.Kind is InvitationCommandKind.Conflict or InvitationCommandKind.ExistingUser)
        {
            return await ProblemAsync(context, StatusCodes.Status409Conflict, "Invitation Conflict", "invitation_conflict");
        }

        InvitationEmailDeliveryModel? delivery = null;
        if (result.IsNew)
        {
            delivery = await notifications.SendInitialAsync(result.Invitation!.Id, cancellationToken);
        }

        var response = ToResponse(result.Invitation!, DateTime.UtcNow, delivery);
        context.Response.Headers.Location = $"/api/v1/admin/invitations/{response.Id}";
        return Results.Created(context.Response.Headers.Location.ToString(), response);
    }

    private static async Task<IResult> ListInvitations(
        HttpContext context,
        AuthenticationService authenticationService,
        InvitationService invitations,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (!await TryRequireAdminAsync(context, authenticationService, cancellationToken)) return Results.Empty;
        if (page < 1 || pageSize is < 1 or > 100) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await invitations.ListAsync(page, pageSize, cancellationToken);
        return Results.Ok(new InvitationListResponse(
            result.Items.Select(item => new InvitationSummaryResponse(item.Id, item.Email, item.PreferredLanguage, item.Status, item.CreatedAtUtc, item.ExpiresAtUtc, item.LastOtpAttemptAtUtc, item.LastOtpDeliveryStatus, item.LastInvitationEmailAttemptAtUtc, item.LastInvitationEmailDeliveryStatus)).ToArray(),
            result.Page,
            result.PageSize,
            result.TotalCount));
    }

    private static async Task<IResult> ResendInvitationEmail(
        Guid invitationId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        InvitationEmailNotificationService notifications,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!await TryRequireAdminAsync(context, authenticationService, cancellationToken)) return Results.Empty;

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();
        if (idempotencyKey.Length is < 16 or > 128)
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var result = await notifications.ResendAsync(
            invitationId,
            GetUserId(context.User),
            idempotencyKey,
            RemoteIp(context),
            cancellationToken);
        return result.Kind switch
        {
            InvitationEmailResendKind.NotFound => await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found"),
            InvitationEmailResendKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "Invitation Conflict", "invitation_conflict"),
            InvitationEmailResendKind.Unavailable => await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Invitation Unavailable", "invitation_unavailable"),
            InvitationEmailResendKind.RateLimited => await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds),
            _ => Results.Ok(ToResponse(result.Delivery!))
        };
    }

    private static async Task<IResult> RevokeInvitation(
        Guid invitationId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        InvitationService invitations,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!await TryRequireAdminAsync(context, authenticationService, cancellationToken)) return Results.Empty;
        var result = await invitations.RevokeAsync(invitationId, cancellationToken);
        return result.Kind switch
        {
            InvitationCommandKind.NotFound => await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found"),
            InvitationCommandKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "Invitation Conflict", "invitation_conflict"),
            _ => Results.NoContent()
        };
    }

    private static async Task<IResult> ListUsers(
        HttpContext context,
        AuthenticationService authenticationService,
        UserAdministrationService users,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (!await TryRequireAdminAsync(context, authenticationService, cancellationToken)) return Results.Empty;
        if (page < 1 || pageSize is < 1 or > 100) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await users.ListAsync(page, pageSize, cancellationToken);
        return Results.Ok(new UserListResponse(
            result.Items.Select(item => new AdminUserResponse(item.Id, item.Email, item.DisplayName, item.Role.ToString(), item.IsActive)).ToArray(),
            result.Page,
            result.PageSize,
            result.TotalCount));
    }

    private static async Task<IResult> UpdateUserStatus(
        Guid userId,
        UpdateUserStatusRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authenticationService,
        UserAdministrationService users,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!TryValidate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (!await TryRequireAdminAsync(context, authenticationService, cancellationToken)) return Results.Empty;
        var result = await users.UpdateStatusAsync(userId, request!.IsActive, cancellationToken);
        return result.Kind switch
        {
            UserStatusCommandKind.NotFound => await ProblemAsync(context, StatusCodes.Status404NotFound, "Not Found", "not_found"),
            UserStatusCommandKind.Conflict => await ProblemAsync(context, StatusCodes.Status409Conflict, "User State Conflict", "user_state_conflict"),
            _ => Results.Ok(new AdminUserResponse(result.User!.Id, result.User.Email, result.User.DisplayName, result.User.Role.ToString(), result.User.IsActive))
        };
    }

    private static async Task<IResult> RequestOtp(
        InvitationOtpRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        OtpService otpService,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!TryValidate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await otpService.RequestAsync(request!.Email, RemoteIp(context), cancellationToken);
        if (result.Kind == OtpRequestResultKind.RateLimited)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds);
        }

        context.Response.Headers.CacheControl = "no-store";
        return Results.Accepted(value: new OtpRequestAcceptedResponse("If the address has a valid invitation, a verification code has been sent."));
    }

    private static async Task<IResult> AcceptInvitation(
        InvitationRegistrationRequest? request,
        HttpContext context,
        IAntiforgery antiforgery,
        OtpService otpService,
        SignInManager<ApplicationUser> signInManager,
        CancellationToken cancellationToken)
    {
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!TryValidate(request)) return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Invitation Unavailable", "invitation_unavailable");
        var result = await otpService.RegisterAsync(request!.Email, request.Code, request.DisplayName, request.Password, RemoteIp(context), cancellationToken);
        if (result.Kind == RegistrationResultKind.RateLimited)
        {
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited", result.RetryAfterSeconds);
        }

        if (result.Kind != RegistrationResultKind.Created || result.User is null)
        {
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Invitation Unavailable", "invitation_unavailable");
        }

        await signInManager.SignInAsync(result.User, isPersistent: false);
        var response = new AuthenticatedUserResponse(result.User.Id, result.User.Email!, result.User.DisplayName, WorkspaceRole.MEMBER.ToString(), result.User.PreferredLanguage);
        context.Response.Headers.Location = "/api/v1/auth/me";
        return Results.Created("/api/v1/auth/me", response);
    }

    private static async Task<bool> TryRequireAdminAsync(HttpContext context, AuthenticationService authenticationService, CancellationToken cancellationToken)
    {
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

        return true;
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

    private static bool TryValidate<T>(T? request) where T : class
    {
        return request is not null && Validator.TryValidateObject(request, new ValidationContext(request), [], true);
    }

    private static async Task<IResult> ProblemAsync(HttpContext context, int status, string title, string code, int? retryAfter = null)
    {
        if (retryAfter is not null) context.Response.Headers.RetryAfter = retryAfter.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }

    private static Guid GetUserId(ClaimsPrincipal principal) => Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string RemoteIp(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static InvitationSummaryResponse ToResponse(
        Invitation invitation,
        DateTime nowUtc,
        InvitationEmailDeliveryModel? delivery = null) =>
        new(
            invitation.Id,
            invitation.EmailAddress,
            SupportedLanguage.OrEnglish(invitation.PreferredLanguage),
            invitation.ConsumedAtUtc is not null
                ? "CONSUMED"
                : invitation.RevokedAtUtc is not null
                    ? "REVOKED"
                    : invitation.IsExpired(nowUtc) || invitation.ClosedAtUtc is not null
                        ? "EXPIRED"
                        : "PENDING",
            invitation.CreatedAtUtc,
            invitation.ExpiresAtUtc,
            null,
            null,
            delivery?.LastAttemptAtUtc ?? invitation.InvitationEmailLastAttemptAtUtc,
            delivery?.Status ?? invitation.GetInvitationEmailDeliveryStatus());

    private static InvitationEmailDeliveryResponse ToResponse(InvitationEmailDeliveryModel delivery) =>
        new(
            delivery.InvitationId,
            delivery.Status ?? "PENDING",
            delivery.LastAttemptAtUtc ?? DateTime.UtcNow);
}
