using System.Net;
using System.Net.Http.Json;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class IdentityPostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("dictatia_identity_test")
        .WithUsername("dictatia_identity_test")
        .WithPassword("dictatia_identity_test_password")
        .Build();

    public Task InitializeAsync() => Container.StartAsync();

    public async Task DisposeAsync() => await Container.DisposeAsync();

    public async Task ResetAsync()
    {
        await using var connection = new NpgsqlConnection(Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP SCHEMA IF EXISTS dictatia CASCADE; CREATE SCHEMA dictatia;";
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class IdentityAuthenticationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Theory]
    [InlineData(12)]
    [InlineData(128)]
    public async Task Bootstrap_applies_password_complexity_and_inclusive_length_limits(int validLength)
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var csrf = await GetCsrfAsync(client);
        var invalidPasswords = new[]
        {
            "Ab1!" + new string('a', 7),
            "password123!",
            "PASSWORD123!",
            "Passwordword!",
            "Password1234",
            "Ab1!" + new string('a', 125)
        };
        for (var index = 0; index < invalidPasswords.Length; index++)
        {
            var password = invalidPasswords[index];
            using var invalid = await PostAsync(client, "/api/v1/auth/bootstrap", csrf,
                new BootstrapRequest($"candidate-{index}@example.test", "First Admin", password));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            var body = await invalid.Content.ReadAsStringAsync();
            Assert.Contains("validation_error", body, StringComparison.Ordinal);
            Assert.DoesNotContain(password, body, StringComparison.Ordinal);
        }

        using var valid = await PostAsync(client, "/api/v1/auth/bootstrap", csrf,
            new BootstrapRequest("owner@example.test", "First Admin", "Ab1!" + new string('a', validLength - 4)));
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [Fact]
    public async Task Bootstrap_is_atomic_and_remains_closed_after_identity_rows_are_deleted()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var firstClient = factory.CreateClient();
        using var secondClient = factory.CreateClient();
        var firstCsrf = await GetCsrfAsync(firstClient);
        var secondCsrf = await GetCsrfAsync(secondClient);
        var request = new BootstrapRequest("admin@example.com", "First Admin", "Password123!");
        var invalid = await PostAsync(firstClient, "/api/v1/auth/bootstrap", firstCsrf,
            new BootstrapRequest("not-an-email", "", "short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Contains("validation_error", await invalid.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var responses = await Task.WhenAll(
            PostAsync(firstClient, "/api/v1/auth/bootstrap", firstCsrf, request),
            PostAsync(secondClient, "/api/v1/auth/bootstrap", secondCsrf, request));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));

        using (var secondFactory = CreateFactory())
        using (var secondHostClient = secondFactory.CreateClient())
        {
            var status = await secondHostClient.GetFromJsonAsync<BootstrapStatusResponse>("/api/v1/auth/bootstrap/status");
            Assert.False(status!.Available);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Equal(1, await db.Instances.CountAsync());
            Assert.True(await db.Instances.AnyAsync(instance => instance.InitializedAtUtc != null));
            Assert.Equal(1, await db.Users.CountAsync());
            Assert.Equal(1, await db.Memberships.CountAsync(membership => membership.Role == WorkspaceRole.ADMIN));
            await db.Memberships.ExecuteDeleteAsync();
            await db.Users.ExecuteDeleteAsync();
        }

        var retryCsrf = await GetCsrfAsync(firstClient);
        var retry = await PostAsync(firstClient, "/api/v1/auth/bootstrap", retryCsrf, request);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Contains("instance_already_initialized", await retry.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csrf_login_logout_and_active_membership_revalidation_are_enforced()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var bootstrapToken = await GetCsrfAsync(client);
        var bootstrap = await PostAsync(client, "/api/v1/auth/bootstrap", bootstrapToken,
            new BootstrapRequest("admin@example.com", "First Admin", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, bootstrap.StatusCode);
        var sessionCookie = bootstrap.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("dictatia.session=", StringComparison.Ordinal));
        Assert.Contains("httponly", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age=", sessionCookie, StringComparison.OrdinalIgnoreCase);

        var missingCsrf = await client.PostAsJsonAsync("/api/v1/auth/logout", new { });
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
        Assert.Contains("csrf_validation_failed", await missingCsrf.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var invalidCsrf = await PostAsync(client, "/api/v1/auth/logout", "invalid-token", new { });
        Assert.Equal(HttpStatusCode.Forbidden, invalidCsrf.StatusCode);

        var me = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("ADMIN", (await me.Content.ReadFromJsonAsync<AuthenticatedUserResponse>())?.Role);

        using var logoutClient = factory.CreateClient();
        var loginToken = await GetCsrfAsync(logoutClient);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(logoutClient, "/api/v1/auth/login", loginToken,
            new LoginRequest("admin@example.com", "Password123!"))).StatusCode);
        var logoutToken = await GetCsrfAsync(logoutClient);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(logoutClient, "/api/v1/auth/logout", logoutToken, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await logoutClient.GetAsync("/api/v1/auth/me")).StatusCode);

        var invalidLoginClient = factory.CreateClient();
        var invalidLoginToken = await GetCsrfAsync(invalidLoginClient);
        var invalidLogin = await PostAsync(invalidLoginClient, "/api/v1/auth/login", invalidLoginToken,
            new LoginRequest("admin@example.com", "WrongPassword123!"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.StatusCode);
        Assert.Contains("authentication_failed", await invalidLogin.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var membership = await db.Memberships.SingleAsync();
            var userId = membership.UserId;
            membership.Deactivate(DateTime.UtcNow);
            await db.SaveChangesAsync();
            Assert.NotEqual(Guid.Empty, userId);
        }

        var inactiveMe = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveMe.StatusCode);
        var inactivePreference = await PutAsync(client, "/api/v1/auth/preferred-language", await GetCsrfAsync(client), new PreferredLanguageRequest("en"));
        Assert.Equal(HttpStatusCode.Unauthorized, inactivePreference.StatusCode);
    }

    [Fact]
    public async Task Login_rate_limit_is_bounded_and_returns_retry_after_without_account_enumeration()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var bootstrapToken = await GetCsrfAsync(client);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, "/api/v1/auth/bootstrap", bootstrapToken,
            new BootstrapRequest("admin@example.com", "First Admin", "Password123!"))).StatusCode);

        HttpResponseMessage? limited = null;
        for (var attempt = 0; attempt < 7; attempt++)
        {
            var csrf = await GetCsrfAsync(client);
            limited = await PostAsync(client, "/api/v1/auth/login", csrf,
                new LoginRequest("admin@example.com", "WrongPassword123!"));
        }

        Assert.NotNull(limited);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited!.StatusCode);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var values));
        Assert.True(int.TryParse(values.Single(), out var retryAfter) && retryAfter > 0);
        var body = await limited.Content.ReadAsStringAsync();
        Assert.Contains("rate_limited", body, StringComparison.Ordinal);
        Assert.DoesNotContain("admin@example.com", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Session_cookie_is_secure_outside_local_development()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory("Production");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        var csrf = await GetCsrfAsync(client);
        var response = await PostAsync(client, "/api/v1/auth/bootstrap", csrf,
            new BootstrapRequest("admin@example.com", "First Admin", "Password123!"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("dictatia.session=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        var cookieOptions = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        Assert.Equal(TimeSpan.FromHours(8), cookieOptions.ExpireTimeSpan);
        Assert.False(cookieOptions.SlidingExpiration);
    }

    [Fact]
    public async Task Preferred_language_is_cookie_authenticated_csrf_protected_and_persisted()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, "/api/v1/auth/bootstrap", await GetCsrfAsync(client),
            new BootstrapRequest("admin@example.com", "First Admin", "Password123!"))).StatusCode);

        var initial = await client.GetFromJsonAsync<AuthenticatedUserResponse>("/api/v1/auth/me");
        Assert.Null(initial!.PreferredLanguage);

        var missingCsrf = await PutAsync(client, "/api/v1/auth/preferred-language", null, new PreferredLanguageRequest("es-ES"));
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var invalid = await PutAsync(client, "/api/v1/auth/preferred-language", await GetCsrfAsync(client), new PreferredLanguageRequest("fr-FR"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

        var updated = await PutAsync(client, "/api/v1/auth/preferred-language", await GetCsrfAsync(client), new PreferredLanguageRequest("es-ES"));
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        Assert.Equal("es-ES", (await client.GetFromJsonAsync<AuthenticatedUserResponse>("/api/v1/auth/me"))?.PreferredLanguage);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal("es-ES", (await db.Users.SingleAsync()).PreferredLanguage);
    }

    private WebApplicationFactory<Program> CreateFactory(string environment = "Testing") => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true"
        }));
    });

    private static async Task<string> GetCsrfAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string path, string? csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) };
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private sealed record BootstrapRequest(string Email, string DisplayName, string Password);
    private sealed record LoginRequest(string Email, string Password);
    private sealed record PreferredLanguageRequest(string PreferredLanguage);
    private sealed record CsrfTokenResponse(string Token);
    private sealed record AuthenticatedUserResponse(Guid Id, string Email, string DisplayName, string Role, string? PreferredLanguage = null);
}
