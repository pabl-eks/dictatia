using System.ComponentModel.DataAnnotations;

namespace Dictatia.Api.Identity.Application;

public sealed class InvitationOptions
{
    public const string SectionName = "Invitations";

    [Range(1, 365)]
    public int LifetimeDays { get; set; } = 30;
}

public sealed class EmailVerificationOptions
{
    public const string SectionName = "EmailVerification";

    [Range(1, 60)]
    public int CodeLifetimeMinutes { get; set; } = 15;

    [Range(1, 10)]
    public int MaxAttempts { get; set; } = 5;

    [Range(1, 3600)]
    public int MinimumRequestIntervalSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int RequestIpLimit { get; set; } = 60;

    [Range(1, 100)]
    public int RequestEmailLimit { get; set; } = 20;
}

public sealed class PasswordRecoveryOptions
{
    public const string SectionName = "PasswordRecovery";

    [Range(1, 60)]
    public int CodeLifetimeMinutes { get; set; } = 15;

    [Range(1, 10)]
    public int MaxAttempts { get; set; } = 5;

    [Range(1, 3600)]
    public int MinimumRequestIntervalSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int RequestIpLimit { get; set; } = 60;

    [Range(1, 100)]
    public int RequestEmailLimit { get; set; } = 20;

    [Range(1, 1000)]
    public int ConfirmationIpLimit { get; set; } = 60;

    [Range(1, 100)]
    public int ConfirmationEmailLimit { get; set; } = 20;
}

public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    public bool Enabled { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public string SecurityMode { get; set; } = "StartTls";
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public string FromAddress { get; set; } = string.Empty;
    public string FromName { get; set; } = "Dictatia";
}

public sealed class PublicAppOptions
{
    public string PublicAppUrl { get; set; } = "http://localhost:5173";
}
