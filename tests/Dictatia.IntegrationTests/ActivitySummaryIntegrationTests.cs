using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class ActivitySummaryIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Summary_generation_is_disabled_by_default()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSummaryAsync(anonymous, "anonymous notes", csrf: null)).StatusCode);

        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var response = await PostSummaryAsync(client, "unsaved Notes", csrf);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("activity_ai_unavailable", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cookie_summary_generation_uses_unsaved_notes_and_does_not_persist_an_activity()
    {
        await postgres.ResetAsync();
        var generator = new RecordingGenerator(_ => "Generated proposal");
        using var factory = CreateFactory(generator, enabled: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var response = await PostSummaryAsync(client, "Notes that have not been saved", csrf, "VISIT");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Generated proposal", (await response.Content.ReadFromJsonAsync<SummaryResponse>())!.Summary);
        Assert.Equal("Notes that have not been saved", generator.Input!.Notes);
        Assert.Equal(ActivityType.VISIT, generator.Input.ActivityType);

        var timeline = await client.GetFromJsonAsync<TimelineResponse>("/api/v1/activities?section=upcoming");
        Assert.NotNull(timeline);
        Assert.Empty(timeline!.Items);
    }

    [Fact]
    public async Task Cookie_summary_generation_requires_csrf_and_bearer_write_is_independent_from_read()
    {
        await postgres.ResetAsync();
        var generator = new RecordingGenerator(_ => "Generated proposal");
        using var factory = CreateFactory(generator, enabled: true);
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var missingCsrf = await PostSummaryAsync(admin, "Notes", csrf: null);
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "summary-write", "activities.write", "summary-write-0001");
        var readSecret = await CreateIntegrationCredentialAsync(admin, "summary-read", "activities.read", "summary-read-0001");
        using var write = factory.CreateClient();
        write.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        using var read = factory.CreateClient();
        read.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);

        Assert.Equal(HttpStatusCode.OK, (await PostSummaryAsync(write, "Bearer Notes", csrf: null)).StatusCode);
        var denied = await PostSummaryAsync(read, "Read-only Notes", csrf: null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Summary_generation_validates_input_and_provider_output_without_exposing_details()
    {
        await postgres.ResetAsync();
        var generator = new RecordingGenerator(_ => "Generated proposal");
        using var factory = CreateFactory(generator, enabled: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var blank = await PostSummaryAsync(client, "   ", csrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        Assert.Contains("notes", await blank.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(generator.Input);

        var invalidType = await PostSummaryAsync(client, "Notes", csrf, "UNKNOWN");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidType.StatusCode);
        Assert.Contains("activityType", await invalidType.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provider_failure_returns_sanitized_problem_details()
    {
        await postgres.ResetAsync();
        var generator = new RecordingGenerator(_ => throw new ActivitySummaryGeneratorException());
        using var factory = CreateFactory(generator, enabled: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var response = await PostSummaryAsync(client, "Provider failure notes", csrf);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("activity_ai_invalid_response", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Provider failure notes", body, StringComparison.Ordinal);
        Assert.DoesNotContain("ActivitySummaryGeneratorException", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Summary_generation_has_a_dedicated_identity_rate_limit()
    {
        await postgres.ResetAsync();
        var generator = new RecordingGenerator(_ => "Generated proposal");
        using var factory = CreateFactory(generator, enabled: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        HttpResponseMessage? limited = null;
        for (var attempt = 0; attempt < 6; attempt++)
            limited = await PostSummaryAsync(client, $"Notes {attempt}", csrf);

        Assert.NotNull(limited);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited!.StatusCode);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retryAfter));
        Assert.True(int.TryParse(retryAfter.Single(), out var seconds) && seconds > 0);
        Assert.Contains("rate_limited", await limited.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private WebApplicationFactory<Program> CreateFactory(IActivitySummaryGenerator? generator = null, bool enabled = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true",
                ["AI:ActivitySummaries:Enabled"] = enabled.ToString()
            }));
            if (generator is not null)
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IActivitySummaryGenerator>();
                    services.AddSingleton(generator);
                });
        });

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap",
            "{\"email\":\"admin@example.com\",\"displayName\":\"First Admin\",\"password\":\"Password123!\"}", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> PostSummaryAsync(HttpClient client, string notes, string? csrf, string? activityType = null)
    {
        var typeJson = activityType is null ? string.Empty : $",\"activityType\":{JsonSerializer.Serialize(activityType)}";
        return await SendJsonAsync(client, HttpMethod.Post, "/api/v1/ai/activity-summary",
            $"{{\"notes\":{JsonSerializer.Serialize(notes)}{typeJson}}}", csrf);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations",
            $$"""{"identifier":"{{identifier}}","name":"{{identifier}}","credentialName":"{{identifier}}","permissions":["{{permission}}"],"expiresInDays":365}""",
            await GetCsrfAsync(admin), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret!;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path, string json,
        string? csrf, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    private sealed class RecordingGenerator(Func<ActivitySummaryInput, string> callback) : IActivitySummaryGenerator
    {
        public ActivitySummaryInput? Input { get; private set; }

        public Task<string?> GenerateAsync(ActivitySummaryInput input, CancellationToken cancellationToken)
        {
            Input = input;
            return Task.FromResult<string?>(callback(input));
        }
    }

    private sealed record CsrfToken(string Token);
    private sealed record SummaryResponse(string Summary);
    private sealed record TimelineResponse(TimelineActivity[] Items);
    private sealed record TimelineActivity(Guid Id);
    private sealed record IntegrationCredentialSecretResponse(string Secret);
}
