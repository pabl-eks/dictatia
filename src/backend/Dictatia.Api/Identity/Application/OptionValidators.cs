using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Application;

public sealed class SmtpOptionsValidator(IHostEnvironment environment) : IValidateOptions<SmtpOptions>
{
    public ValidateOptionsResult Validate(string? name, SmtpOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Host)) failures.Add("Smtp:Host is required when SMTP is enabled.");
        if (options.Port is < 1 or > 65535) failures.Add("Smtp:Port must be between 1 and 65535.");
        if (!string.Equals(options.SecurityMode, "StartTls", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(options.SecurityMode, "SslOnConnect", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(options.SecurityMode, "None", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Smtp:SecurityMode must be StartTls, SslOnConnect or None.");
        }

        if (string.Equals(options.SecurityMode, "None", StringComparison.OrdinalIgnoreCase) && !environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            failures.Add("Smtp:SecurityMode None is only allowed in Development or Testing.");
        }

        if (string.IsNullOrWhiteSpace(options.Username) != string.IsNullOrWhiteSpace(options.Password))
        {
            failures.Add("Smtp:Username and Smtp:Password must be supplied together.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}

public sealed class EmailOptionsValidator(IConfiguration configuration, IHostEnvironment environment) : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        if (!configuration.GetValue<bool>("Smtp:Enabled"))
        {
            return ValidateOptionsResult.Success;
        }

        if (string.IsNullOrWhiteSpace(options.FromAddress))
        {
            return ValidateOptionsResult.Fail("Email:FromAddress is required when email delivery is enabled.");
        }

        try
        {
            _ = new MailAddress(options.FromAddress);
        }
        catch (FormatException)
        {
            return ValidateOptionsResult.Fail("Email:FromAddress must be a valid email address.");
        }

        var publicAppUrl = configuration["PublicAppUrl"];
        if (!Uri.TryCreate(publicAppUrl, UriKind.Absolute, out var uri) ||
            (!environment.IsDevelopment() && !environment.IsEnvironment("Testing") && uri.Scheme != Uri.UriSchemeHttps))
        {
            return ValidateOptionsResult.Fail("PublicAppUrl must be an absolute URL and use HTTPS outside Development or Testing.");
        }

        return ValidateOptionsResult.Success;
    }
}
