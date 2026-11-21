using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Infrastructure;

public static class IdentityModule
{
    public static IServiceCollection AddDictatiaIdentity(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        services.AddDbContext<DictatiaDbContext>((serviceProvider, options) =>
        {
            var connectionString = serviceProvider.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")
                ?? "Host=localhost;Port=5432;Database=dictatia;Username=dictatia;Password=dictatia-dev-password";
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"));
        });

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.AllowedForNewUsers = false;
            })
            .AddSignInManager()
            .AddEntityFrameworkStores<DictatiaDbContext>();

        services.AddOptions<InvitationOptions>()
            .Bind(configuration.GetSection(InvitationOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<EmailVerificationOptions>()
            .Bind(configuration.GetSection(EmailVerificationOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<PasswordRecoveryOptions>()
            .Bind(configuration.GetSection(PasswordRecoveryOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<SmtpOptions>()
            .Bind(configuration.GetSection(SmtpOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<PublicAppOptions>()
            .Configure(options => options.PublicAppUrl = configuration["PublicAppUrl"] ?? "http://localhost:5173")
            .Validate(options => Uri.TryCreate(options.PublicAppUrl, UriKind.Absolute, out _), "PublicAppUrl must be an absolute URL.")
            .ValidateOnStart();
        services.AddOptions<Dictatia.Api.Recordings.Application.PrivateNoteAudioOptions>()
            .Bind(configuration.GetSection(Dictatia.Api.Recordings.Application.PrivateNoteAudioOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SmtpOptions>, SmtpOptionsValidator>();
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();

        var cookieSecurePolicy = environment.IsDevelopment() || environment.IsEnvironment("Testing")
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;

        services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = IntegrationAuthenticationDefaults.PolicyScheme;
                options.DefaultChallengeScheme = IntegrationAuthenticationDefaults.PolicyScheme;
            })
            .AddPolicyScheme(IntegrationAuthenticationDefaults.PolicyScheme, "Dictatia cookie or integration bearer", options =>
            {
                options.ForwardDefaultSelector = IntegrationAuthenticationSchemeSelector.Select;
            })
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.Name = "dictatia.session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = cookieSecurePolicy;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = false;
                options.EventsType = typeof(SecurityStampCookieEvents);
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            })
            .AddScheme<AuthenticationSchemeOptions, IntegrationBearerAuthenticationHandler>(
                IntegrationAuthenticationDefaults.AuthenticationScheme,
                _ => { });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(IntegrationAuthorizationPolicies.SelfRead, policy =>
            {
                policy.AddAuthenticationSchemes(IntegrationAuthenticationDefaults.AuthenticationScheme);
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new IntegrationPermissionRequirement(IntegrationPermissions.SelfRead));
            });
        });
        services.AddSingleton<IAuthorizationHandler, IntegrationPermissionAuthorizationHandler>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "dictatia.csrf";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = cookieSecurePolicy;
        });

        services.AddMemoryCache(options => options.SizeLimit = 10_000);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<AuthRateLimiter>();
        services.AddScoped<InstanceStateService>();
        services.AddScoped<ActiveMembershipService>();
        services.AddScoped<BootstrapService>();
        services.AddScoped<Dictatia.Api.Identity.Application.AuthenticationService>();
        services.AddScoped<InvitationService>();
        services.AddScoped<InvitationEmailNotificationService>();
        services.AddScoped<InvitationCryptoService>();
        services.AddScoped<IntegrationService>();
        services.AddScoped<Dictatia.Api.Customers.Application.CustomerService>();
        services.AddScoped<Dictatia.Api.Customers.Application.CustomerQueryService>();
        services.AddOptions<Dictatia.Api.Customers.Infrastructure.GeoapifyOptions>()
            .Bind(configuration.GetSection(Dictatia.Api.Customers.Infrastructure.GeoapifyOptions.SectionName));
        services.AddHttpClient(Dictatia.Api.Customers.Infrastructure.GeoapifyAddressSuggestionProvider.HttpClientName,
                client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<Dictatia.Api.Customers.Application.IAddressSuggestionProvider,
            Dictatia.Api.Customers.Infrastructure.GeoapifyAddressSuggestionProvider>();
        services.AddScoped<Dictatia.Api.Customers.Application.CommercialGroupService>();
        services.AddScoped<Dictatia.Api.Customers.Application.ICustomerContactReferenceChecker, Dictatia.Api.Contacts.Application.ContactReferenceChecker>();
        services.AddScoped<Dictatia.Api.Contacts.Application.ContactService>();
        services.AddScoped<Dictatia.Api.Activities.Application.ActivityService>();
        services.AddScoped<Dictatia.Api.Commitments.Application.CommitmentService>();
        services.AddScoped<Dictatia.Api.Commitments.Application.CommitmentAssignedUserLookup>();
        services.AddScoped<Dictatia.Api.Customers.Application.ICustomerCommitmentReferenceChecker, Dictatia.Api.Commitments.Application.CommitmentReferenceChecker>();
        services.AddScoped<Dictatia.Api.Customers.Application.ICustomerPrivateNoteReferenceChecker, Dictatia.Api.Recordings.Application.PrivateNoteReferenceChecker>();
        services.AddScoped<Dictatia.Api.Recordings.Application.PrivateNoteService>();
        services.AddScoped<Dictatia.Api.Recordings.Application.IPrivateNoteJobSource>(serviceProvider =>
            serviceProvider.GetRequiredService<Dictatia.Api.Recordings.Application.PrivateNoteService>());
        services.AddScoped<Dictatia.Api.AIProcessing.Application.AiJobService>();
        services.AddScoped<Dictatia.Api.AIProcessing.Application.AiProposalService>();
        services.AddScoped<Dictatia.Api.AIProcessing.Application.AiJobProcessor>();
        services.AddScoped<Dictatia.Api.AIProcessing.Application.AiJobResultValidator>();
        services.AddOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptions>()
            .Bind(configuration.GetSection(Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptions>,
            Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptionsValidator>();
        services.AddHttpClient(Dictatia.Api.AIProcessing.Infrastructure.OpenAiAiJobProvider.HttpClientName,
                client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<Dictatia.Api.AIProcessing.Infrastructure.OpenAiAiJobProvider>();
        services.AddSingleton<Dictatia.Api.AIProcessing.Application.FakeAiTranscriptionProvider>();
        services.AddSingleton<Dictatia.Api.AIProcessing.Application.FakeAiExtractionProvider>();
        services.AddSingleton<Dictatia.Api.AIProcessing.Application.IAiTranscriptionProvider>(serviceProvider =>
        {
            var provider = serviceProvider.GetRequiredService<IOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptions>>().Value;
            return string.Equals(provider.Name, "OpenAI", StringComparison.OrdinalIgnoreCase)
                ? serviceProvider.GetRequiredService<Dictatia.Api.AIProcessing.Infrastructure.OpenAiAiJobProvider>()
                : serviceProvider.GetRequiredService<Dictatia.Api.AIProcessing.Application.FakeAiTranscriptionProvider>();
        });
        services.AddSingleton<Dictatia.Api.AIProcessing.Application.IAiExtractionProvider>(serviceProvider =>
        {
            var provider = serviceProvider.GetRequiredService<IOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptions>>().Value;
            return string.Equals(provider.Name, "OpenAI", StringComparison.OrdinalIgnoreCase)
                ? serviceProvider.GetRequiredService<Dictatia.Api.AIProcessing.Infrastructure.OpenAiAiJobProvider>()
                : serviceProvider.GetRequiredService<Dictatia.Api.AIProcessing.Application.FakeAiExtractionProvider>();
        });
        services.AddOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobWorkerOptions>()
            .Bind(configuration.GetSection(Dictatia.Api.AIProcessing.Infrastructure.AiJobWorkerOptions.SectionName))
            .Validate(options => options.PollIntervalMilliseconds is >= 10 and <= 60_000,
                "AI job worker polling must be between 10 and 60000 milliseconds.")
            .Validate(options => options.LeaseDurationSeconds is >= 1 and <= 86_400,
                "AI job worker leases must be between 1 and 86400 seconds.")
            .Validate(options => options.LeaseRenewalIntervalMilliseconds >= 10 &&
                                 options.LeaseRenewalIntervalMilliseconds * 2L < options.LeaseDurationSeconds * 1_000L,
                "AI job lease renewal must be at least 10 milliseconds and less than half the lease duration.")
            .ValidateOnStart();
        services.AddOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobResultLimitsOptions>()
            .Bind(configuration.GetSection(Dictatia.Api.AIProcessing.Infrastructure.AiJobResultLimitsOptions.SectionName))
            .Validate(options =>
                    options.MaxTranscriptBytesPerClip is >= 1 and <= 1_048_576 &&
                    options.MaxTotalTranscriptBytes >= options.MaxTranscriptBytesPerClip &&
                    options.MaxTotalTranscriptBytes <= 4_194_304 &&
                    options.MaxExtractionBytes is >= 1 and <= 1_048_576 &&
                    options.MaxPersistedResultBytes is >= 1 and <= 8_388_608 &&
                    options.MaxPersistedResultBytes >= options.MaxTotalTranscriptBytes + options.MaxExtractionBytes + 4_096 &&
                    double.IsFinite(options.MaxSourceDurationSeconds) &&
                    options.MaxSourceDurationSeconds is > 0 and <= 3_600,
                "AI job result byte and source-duration limits must be positive, bounded, and leave room for the configured transcript and extraction limits.")
            .ValidateOnStart();
        services.AddHostedService<Dictatia.Api.AIProcessing.Infrastructure.AiJobBackgroundService>();
        services.AddSingleton<Dictatia.Api.Recordings.Application.IPrivateNoteAudioStorage, Dictatia.Api.Recordings.Application.PrivateNoteAudioStorage>();
        services.Configure<Dictatia.Api.Recordings.Application.PrivateNoteAudioConversionOptions>(configuration.GetSection(Dictatia.Api.Recordings.Application.PrivateNoteAudioConversionOptions.SectionName));
        services.AddSingleton<Dictatia.Api.Recordings.Application.IPrivateNoteAudioConverter, Dictatia.Api.Recordings.Application.FfmpegPrivateNoteAudioConverter>();
        services.AddScoped<Dictatia.Api.AssistantQueries.Application.AssistantQueryService>();
        services.AddSingleton<Dictatia.Api.AssistantQueries.Application.FakeAssistantQueryIntentInterpreter>();
        services.AddSingleton<Dictatia.Api.AssistantQueries.Infrastructure.OpenAiAssistantQueryIntentInterpreter>();
        services.AddSingleton<Dictatia.Api.AssistantQueries.Application.IAssistantQueryIntentInterpreter>(serviceProvider =>
        {
            var provider = serviceProvider.GetRequiredService<IOptions<Dictatia.Api.AIProcessing.Infrastructure.AiJobProviderOptions>>().Value;
            return string.Equals(provider.Name, "OpenAI", StringComparison.OrdinalIgnoreCase)
                ? serviceProvider.GetRequiredService<Dictatia.Api.AssistantQueries.Infrastructure.OpenAiAssistantQueryIntentInterpreter>()
                : serviceProvider.GetRequiredService<Dictatia.Api.AssistantQueries.Application.FakeAssistantQueryIntentInterpreter>();
        });
        services.AddScoped<Dictatia.Api.Activities.Application.ActivityQueryService>();
        services.AddScoped<Dictatia.Api.Activities.Application.ActivityResponsibleUserLookup>();
        services.AddOptions<Dictatia.Api.Activities.Application.ActivitySummaryOptions>()
            .Bind(configuration.GetSection(Dictatia.Api.Activities.Application.ActivitySummaryOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<Dictatia.Api.Activities.Application.ActivitySummaryOptions>,
            Dictatia.Api.Activities.Application.ActivitySummaryOptionsValidator>();
        services.AddHttpClient(Dictatia.Api.Activities.Infrastructure.OpenAiActivitySummaryGenerator.HttpClientName,
            client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddScoped<Dictatia.Api.Activities.Application.ActivitySummaryService>();
        services.AddSingleton<Dictatia.Api.Activities.Application.UnavailableActivitySummaryGenerator>();
        services.AddSingleton<Dictatia.Api.Activities.Infrastructure.OpenAiActivitySummaryGenerator>();
        services.AddSingleton<Dictatia.Api.Activities.Application.IActivitySummaryGenerator>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Dictatia.Api.Activities.Application.ActivitySummaryOptions>>().Value;
            if (!options.Enabled)
                return serviceProvider.GetRequiredService<Dictatia.Api.Activities.Application.UnavailableActivitySummaryGenerator>();

            return serviceProvider.GetRequiredService<Dictatia.Api.Activities.Infrastructure.OpenAiActivitySummaryGenerator>();
        });
        services.AddScoped<Dictatia.Api.Activities.Application.ICustomerActivityReferenceChecker, Dictatia.Api.Activities.Application.ActivityReferenceChecker>();
        services.AddScoped<Dictatia.Api.Activities.Application.IContactActivityReferenceChecker, Dictatia.Api.Activities.Application.ActivityReferenceChecker>();
        services.AddScoped<Dictatia.Api.Activities.Application.IActivityCommitmentReferenceChecker, Dictatia.Api.Commitments.Application.CommitmentReferenceChecker>();
        services.AddScoped<Dictatia.Api.Activities.Application.IActivityCustomerReferenceChecker, Dictatia.Api.Activities.Application.ActivityReferenceChecker>();
        services.AddScoped<Dictatia.Api.Activities.Application.IActivityContactReferenceChecker, Dictatia.Api.Contacts.Application.ActivityContactReferenceChecker>();
        services.AddScoped<Dictatia.Api.Customers.Application.ICustomerActorDisplayResolver, CustomerActorDisplayResolver>();
        services.AddSingleton<Dictatia.Api.Customers.Application.CustomerIdempotencyCleanupService>();
        services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<Dictatia.Api.Customers.Application.CustomerIdempotencyCleanupService>());
        services.AddSingleton<IIntegrationCredentialSecretService, IntegrationCredentialSecretService>();
        services.AddScoped<IIntegrationCredentialResolver, IntegrationCredentialResolver>();
        services.AddScoped<OtpService>();
        services.AddScoped<PasswordRecoveryService>();
        services.AddScoped<UserAdministrationService>();
        services.AddScoped<SecurityStampCookieEvents>();
        services.AddScoped<IEmailSender, MailKitEmailSender>();
        services.AddScoped<DatabaseMigrationRunner>();

        var keyDirectory = configuration["DataProtection:KeyDirectory"];
        var dataProtection = services.AddDataProtection().SetApplicationName("Dictatia");
        if (!string.IsNullOrWhiteSpace(keyDirectory))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
        }

        return services;
    }
}
