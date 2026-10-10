using Dictatia.Api.Identity.Application;
using Microsoft.AspNetCore.Authentication.Cookies;
using IdentityAuthenticationService = Dictatia.Api.Identity.Application.AuthenticationService;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class SecurityStampCookieEvents : CookieAuthenticationEvents
{
    private readonly IdentityAuthenticationService authenticationService;

    public SecurityStampCookieEvents(IdentityAuthenticationService authenticationService)
    {
        this.authenticationService = authenticationService;
        OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        if (await authenticationService.GetActiveIdentityAsync(
                context.Principal,
                context.HttpContext.RequestAborted) is null)
        {
            context.RejectPrincipal();
        }
    }
}
