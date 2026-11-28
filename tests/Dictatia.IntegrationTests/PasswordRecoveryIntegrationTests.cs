using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class PasswordRecoveryIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Recovery_email_uses_the_users_saved_language()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var csrf = await admin.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf");
        using var languageRequest = new HttpRequestMessage(HttpMethod.Put, "/api/v1/auth/preferred-language")
        {
            Content = JsonContent.Create(new { preferredLanguage = "es-ES" })
        };
        languageRequest.Headers.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(languageRequest)).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await RequestRecoveryAsync(admin, "admin@example.com")).StatusCode);
        var email = factory.Services.GetRequiredService<FakeEmailSender>().PasswordRecoveryMessages.Single();
        Assert.Contains("código de recuperación", email.TextBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Recovery_request_is_generic_for_active_inactive_and_unknown_addresses()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(requestEmailLimit: 1);
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        using (var dbScope = factory.Services.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var userManager = dbScope.ServiceProvider.GetRequiredService<UserManager<Dictatia.Api.Identity.Infrastructure.ApplicationUser>>();
            var inactiveUser = new Dictatia.Api.Identity.Infrastructure.ApplicationUser
            {
                UserName = "inactive@example.com",
                Email = "inactive@example.com",
                DisplayName = "Inactive User",
                EmailConfirmed = true,
                CreatedAtUtc = DateTime.UtcNow
            };
            Assert.True((await userManager.CreateAsync(inactiveUser, "Password123!")).Succeeded);
            var membership = new Dictatia.Api.Identity.Domain.Membership(
                Dictatia.Api.Identity.Domain.Instance.SingletonId,
                inactiveUser.Id,
                Dictatia.Api.Identity.Domain.WorkspaceRole.MEMBER,
                DateTime.UtcNow);
            membership.Deactivate(DateTime.UtcNow);
            db.Memberships.Add(membership);
            await db.SaveChangesAsync();
        }

        using var inactiveClient = factory.CreateClient();
        using var unknownClient = factory.CreateClient();

        var active = await RequestRecoveryAsync(admin, "admin@example.com");
        var inactiveResponse = await RequestRecoveryAsync(inactiveClient, "inactive@example.com");
        var unknown = await RequestRecoveryAsync(unknownClient, "unknown@example.com");

        Assert.Equal(HttpStatusCode.Accepted, active.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, inactiveResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(await active.Content.ReadAsStringAsync(), await inactiveResponse.Content.ReadAsStringAsync());
        Assert.Equal(await active.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var activeDb = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await activeDb.PasswordRecoveryChallenges.CountAsync());
        Assert.Equal(0, await activeDb.PasswordRecoveryChallenges.CountAsync(challenge =>
            challenge.NormalizedEmail == "INACTIVE@EXAMPLE.COM" || challenge.NormalizedEmail == "UNKNOWN@EXAMPLE.COM"));
    }

    [Fact]
    public async Task Recovery_rate_limit_has_the_same_generic_429_semantics()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(requestEmailLimit: 1);
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var firstActive = await RequestRecoveryAsync(admin, "admin@example.com");
        var secondActive = await RequestRecoveryAsync(admin, "admin@example.com");
        using var unknown = factory.CreateClient();
        var firstUnknown = await RequestRecoveryAsync(unknown, "unknown@example.com");
        var secondUnknown = await RequestRecoveryAsync(unknown, "unknown@example.com");

        Assert.Equal(HttpStatusCode.Accepted, firstActive.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, secondActive.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, firstUnknown.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, secondUnknown.StatusCode);
        using var activeProblem = JsonDocument.Parse(await secondActive.Content.ReadAsStringAsync());
        using var unknownProblem = JsonDocument.Parse(await secondUnknown.Content.ReadAsStringAsync());
        Assert.Equal(activeProblem.RootElement.GetProperty("status").GetInt32(), unknownProblem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(activeProblem.RootElement.GetProperty("code").GetString(), unknownProblem.RootElement.GetProperty("code").GetString());
        Assert.True(secondActive.Headers.TryGetValues("Retry-After", out var retryAfter));
        Assert.True(int.TryParse(retryAfter.Single(), out var seconds) && seconds > 0);
    }

    [Fact]
    public async Task Unknown_email_recovery_requests_allow_normal_retries_then_enforce_the_per_email_abuse_limit()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var publicClient = factory.CreateClient();

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var response = await RequestRecoveryAsync(publicClient, "unknown@example.com");
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        using var limited = await RequestRecoveryAsync(publicClient, "unknown@example.com");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retryAfter));
        Assert.True(int.TryParse(retryAfter.Single(), out var seconds) && seconds > 0);
        using var problem = JsonDocument.Parse(await limited.Content.ReadAsStringAsync());
        Assert.Equal("rate_limited", problem.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("unknown@example.com", problem.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Concurrent_recovery_requests_keep_one_active_challenge_per_email()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();

        var responses = await Task.WhenAll(
            RequestRecoveryAsync(first, "admin@example.com"),
            RequestRecoveryAsync(second, "admin@example.com"));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.TooManyRequests));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.PasswordRecoveryChallenges.CountAsync(challenge =>
            challenge.SupersededAtUtc == null && challenge.ConsumedAtUtc == null));
    }

    [Fact]
    public async Task Expired_recovery_challenge_is_replaced_without_reusing_the_old_code()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        using var publicClient = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Accepted, (await RequestRecoveryAsync(publicClient, "admin@example.com")).StatusCode);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var oldCode = ExtractCode(sender.PasswordRecoveryMessages.Single());

        Guid oldChallengeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            oldChallengeId = await db.PasswordRecoveryChallenges.Select(challenge => challenge.Id).SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dictatia.\"PasswordRecoveryChallenges\" SET \"ExpiresAtUtc\" = {DateTime.UtcNow.AddMinutes(-1)} WHERE \"Id\" = {oldChallengeId}");
        }

        await Task.Delay(TimeSpan.FromSeconds(1.1));
        Assert.Equal(HttpStatusCode.Accepted, (await RequestRecoveryAsync(publicClient, "admin@example.com")).StatusCode);
        var newCode = sender.PasswordRecoveryMessages.Skip(1).Single() is { } message ? ExtractCode(message) : string.Empty;
        Assert.NotEqual(oldCode, newCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var oldChallenge = await db.PasswordRecoveryChallenges.SingleAsync(challenge => challenge.Id == oldChallengeId);
            Assert.NotNull(oldChallenge.SupersededAtUtc);
            Assert.Null(oldChallenge.ConsumedAtUtc);
            Assert.Equal(1, await db.PasswordRecoveryChallenges.CountAsync(challenge =>
                challenge.SupersededAtUtc == null && challenge.ConsumedAtUtc == null));
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await ConfirmRecoveryAsync(publicClient, "admin@example.com", oldCode, "NewPassword123!")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await ConfirmRecoveryAsync(publicClient, "admin@example.com", newCode, "NewPassword123!")).StatusCode);
    }

    [Fact]
    public async Task Successful_recovery_is_single_use_and_invalidates_previous_sessions()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var firstSession = factory.CreateClient();
        using var secondSession = factory.CreateClient();
        await BootstrapAsync(firstSession);
        await LoginAsync(secondSession);
        using var publicClient = factory.CreateClient();

        var request = await RequestRecoveryAsync(publicClient, "admin@example.com");
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = ExtractCode(sender.PasswordRecoveryMessages.Single());

        var confirmed = await ConfirmRecoveryAsync(publicClient, "admin@example.com", code, "NewPassword123!");
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await firstSession.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await firstSession.GetAsync("/api/v1/admin/users")).StatusCode);

        var repeated = await ConfirmRecoveryAsync(publicClient, "admin@example.com", code, "AnotherPassword123!");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, repeated.StatusCode);

        using var login = factory.CreateClient();
        var loginResponse = await PostAsync(login, "/api/v1/auth/login", new LoginRequest("admin@example.com", "NewPassword123!"));
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
    }

    [Fact]
    public async Task Failed_recovery_attempts_are_counted_atomically_under_concurrency()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        using var publicClient = factory.CreateClient();
        await RequestRecoveryAsync(publicClient, "admin@example.com");

        var clients = Enumerable.Range(0, 5).Select(_ => factory.CreateClient()).ToArray();
        try
        {
            var responses = await Task.WhenAll(clients.Select(client => ConfirmRecoveryAsync(client, "admin@example.com", "000000", "NewPassword123!")));
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode));
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(5, await db.PasswordRecoveryChallenges.Select(challenge => challenge.FailedAttemptCount).SingleAsync());
    }

    [Fact]
    public async Task Concurrent_valid_recovery_confirmations_change_the_password_once()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        using var requester = factory.CreateClient();
        await RequestRecoveryAsync(requester, "admin@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = ExtractCode(sender.PasswordRecoveryMessages.Single());
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();

        var responses = await Task.WhenAll(
            ConfirmRecoveryAsync(first, "admin@example.com", code, "NewPassword123!"),
            ConfirmRecoveryAsync(second, "admin@example.com", code, "NewPassword123!"));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.UnprocessableEntity));
        using var login = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(login, "/api/v1/auth/login", new LoginRequest("admin@example.com", "NewPassword123!"))).StatusCode);
    }

    [Fact]
    public async Task Smtp_failure_keeps_the_public_response_generic_and_allows_later_recovery()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        sender.FailDelivery = true;
        using var publicClient = factory.CreateClient();

        var failed = await RequestRecoveryAsync(publicClient, "admin@example.com");
        Assert.Equal(HttpStatusCode.Accepted, failed.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.True(await db.PasswordRecoveryChallenges.AnyAsync(challenge => challenge.DeliveryFailedAtUtc != null));
        }

        await Task.Delay(TimeSpan.FromSeconds(1.1));
        sender.FailDelivery = false;
        var recovered = await RequestRecoveryAsync(publicClient, "admin@example.com");
        Assert.Equal(HttpStatusCode.Accepted, recovered.StatusCode);
        Assert.Single(sender.PasswordRecoveryMessages);
    }

    [Fact]
    public async Task Smtp_timeout_keeps_the_public_response_generic_and_records_a_safe_failure()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        sender.TimeoutDelivery = true;
        using var publicClient = factory.CreateClient();

        var response = await RequestRecoveryAsync(publicClient, "admin@example.com");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var challenge = await db.PasswordRecoveryChallenges.SingleAsync();
        Assert.Equal("smtp_timeout", challenge.DeliveryFailureCode);
        Assert.NotNull(challenge.DeliveryFailedAtUtc);
    }

    [Fact]
    public async Task Authenticated_password_change_requires_current_password_and_invalidates_the_session()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var firstSession = factory.CreateClient();
        using var secondSession = factory.CreateClient();
        await BootstrapAsync(firstSession);
        await LoginAsync(secondSession);

        var wrong = await ChangePasswordAsync(firstSession, "WrongPassword123!", "NewPassword123!");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);

        using var weakPassword = await ChangePasswordAsync(firstSession, "Password123!", "NewPassword1234");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weakPassword.StatusCode);
        var weakPasswordBody = await weakPassword.Content.ReadAsStringAsync();
        Assert.Contains("password_change_failed", weakPasswordBody, StringComparison.Ordinal);
        Assert.DoesNotContain("NewPassword1234", weakPasswordBody, StringComparison.Ordinal);

        var changed = await ChangePasswordAsync(firstSession, "Password123!", "NewPassword123!");
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await firstSession.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.GetAsync("/api/v1/auth/me")).StatusCode);

        using var login = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(login, "/api/v1/auth/login", new LoginRequest("admin@example.com", "NewPassword123!"))).StatusCode);
    }

    [Fact]
    public async Task Recovery_rolls_back_when_the_new_password_fails_identity_validation()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        using var publicClient = factory.CreateClient();
        await RequestRecoveryAsync(publicClient, "admin@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = ExtractCode(sender.PasswordRecoveryMessages.Single());

        var invalid = await ConfirmRecoveryAsync(publicClient, "admin@example.com", code, "lowercasepassword1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var problem = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("password_recovery_unavailable", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("lowercasepassword1", problem, StringComparison.Ordinal);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.False(await db.PasswordRecoveryChallenges.AnyAsync(challenge => challenge.ConsumedAtUtc != null));
        }

        var valid = await ConfirmRecoveryAsync(publicClient, "admin@example.com", code, "NewPassword123!");
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);
    }

    [Fact]
    public async Task Recovery_hmac_key_survives_application_restart()
    {
        await postgres.ResetAsync();
        var keyDirectory = Path.Combine(Path.GetTempPath(), "dictatia-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyDirectory);
        using var firstFactory = CreateFactory(keyDirectory: keyDirectory);
        using var admin = firstFactory.CreateClient();
        await BootstrapAsync(admin);
        using var requester = firstFactory.CreateClient();
        await RequestRecoveryAsync(requester, "admin@example.com");
        var code = ExtractCode(firstFactory.Services.GetRequiredService<FakeEmailSender>().PasswordRecoveryMessages.Single());

        using var secondFactory = CreateFactory(keyDirectory: keyDirectory);
        using var confirmer = secondFactory.CreateClient();
        var confirmed = await ConfirmRecoveryAsync(confirmer, "admin@example.com", code, "NewPassword123!");

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
    }

    private WebApplicationFactory<Program> CreateFactory(int requestEmailLimit = 20, string? keyDirectory = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true",
            ["EmailVerification:MinimumRequestIntervalSeconds"] = "1",
            ["PasswordRecovery:MinimumRequestIntervalSeconds"] = "1",
            ["PasswordRecovery:RequestEmailLimit"] = requestEmailLimit.ToString(),
            ["Smtp:Enabled"] = "false",
            ["Email:FromAddress"] = "noreply@example.test",
            ["PublicAppUrl"] = "http://localhost:5173",
            ["DataProtection:KeyDirectory"] = keyDirectory ?? Path.Combine(Path.GetTempPath(), "dictatia-tests", Guid.NewGuid().ToString("N"))
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<FakeEmailSender>();
            services.AddSingleton<IEmailSender>(provider => provider.GetRequiredService<FakeEmailSender>());
        });
    });

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await PostAsync(client, "/api/v1/auth/bootstrap", new BootstrapRequest("admin@example.com", "First Admin", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task LoginAsync(HttpClient client)
    {
        var response = await PostAsync(client, "/api/v1/auth/login", new LoginRequest("admin@example.com", "Password123!"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> RequestRecoveryAsync(HttpClient client, string email)
    {
        return await PostAsync(client, "/api/v1/auth/password-recovery/request", new PasswordRecoveryRequest(email));
    }

    private static async Task<HttpResponseMessage> ConfirmRecoveryAsync(HttpClient client, string email, string code, string newPassword)
    {
        return await PostAsync(client, "/api/v1/auth/password-recovery/confirm", new PasswordRecoveryConfirmationRequest(email, code, newPassword));
    }

    private static async Task<HttpResponseMessage> ChangePasswordAsync(HttpClient client, string currentPassword, string newPassword)
    {
        return await PostAsync(client, "/api/v1/auth/password/change", new ChangePasswordRequest(currentPassword, newPassword));
    }

    private static string ExtractCode(EmailMessage message) => Regex.Match(message.TextBody, "code (\\d{6})").Groups[1].Value;

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body)
    {
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf!.Token);
        return await client.SendAsync(request);
    }

    private sealed record BootstrapRequest(string Email, string DisplayName, string Password);
    private sealed record LoginRequest(string Email, string Password);
    private sealed record PasswordRecoveryRequest(string Email);
    private sealed record PasswordRecoveryConfirmationRequest(string Email, string Code, string NewPassword);
    private sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    private sealed record CsrfTokenResponse(string Token);
}
