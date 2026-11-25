using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.AssistantQueries.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class AssistantQueryIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Pending_commitment_query_uses_actor_and_timezone_for_overdue_filter()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var now = DateTime.UtcNow;
        await SeedCommitmentAsync(factory, userId, "Overdue fictional task", today.AddDays(-1), now);
        await SeedCommitmentAsync(factory, userId, "Future fictional task", today.AddDays(10), now);

        var response = await QueryAsync(client, "What are my overdue commitments?", csrf);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("ANSWER", result.Status);
        Assert.Equal("PENDING_COMMITMENTS", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(1, result.Total);
        Assert.Equal("Overdue fictional task", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Pending_commitments_filter_to_the_local_calendar_week()
    {
        await postgres.ResetAsync();
        var fixedNow = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter(), new FixedTimeProvider(fixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        await SeedCommitmentAsync(factory, userId, "Previous week task", new DateOnly(2026, 11, 22), fixedNow.UtcDateTime);
        await SeedCommitmentAsync(factory, userId, "This week Monday task", new DateOnly(2026, 11, 23), fixedNow.UtcDateTime);
        await SeedCommitmentAsync(factory, userId, "This week Sunday task", new DateOnly(2026, 11, 29), fixedNow.UtcDateTime);
        await SeedCommitmentAsync(factory, userId, "Next week task", new DateOnly(2026, 11, 30), fixedNow.UtcDateTime);

        var response = await QueryAsync(client, "qué compromisos tengo para esta semana", csrf, "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("PENDING_COMMITMENTS", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(2, result.Total);
        Assert.Equal(["This week Monday task", "This week Sunday task"], result.Items.Select(item => item.Title).Order().ToArray());
    }

    [Fact]
    public async Task Unresolved_temporal_phrases_ask_for_clarification_instead_of_returning_unfiltered_records()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        await SeedCommitmentAsync(factory, userId, "Fictional pending task", new DateOnly(2026, 12, 4), DateTime.UtcNow);

        var response = await QueryAsync(client, "mis compromisos para el próximo viernes", csrf, "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CLARIFICATION", result.Status);
        Assert.Equal("TEMPORAL_REFERENCE_UNRESOLVED", result.ClarificationCode);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task Upcoming_activity_query_filters_dates_and_authenticated_responsibility()
    {
        await postgres.ResetAsync();
        var fixedNow = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter(), new FixedTimeProvider(fixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var otherUserId = await CreateMemberAsync(factory, "assistant-upcoming-member@example.com");
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional Upcoming Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "This week scheduled visit",
            DateTime.Parse("2026-11-27T10:00:00Z").ToUniversalTime(), fixedNow.UtcDateTime, ActivityStatus.PLANNED);
        await SeedActivityAsync(factory, customerId, userId, userId, "Next week scheduled visit",
            DateTime.Parse("2026-11-30T10:00:00Z").ToUniversalTime(), fixedNow.UtcDateTime, ActivityStatus.PLANNED);
        await SeedActivityAsync(factory, customerId, otherUserId, userId, "Colleague scheduled visit",
            DateTime.Parse("2026-11-28T10:00:00Z").ToUniversalTime(), fixedNow.UtcDateTime, ActivityStatus.PLANNED);

        var response = await QueryAsync(client, "qué visitas tengo programadas esta semana", csrf, "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("UPCOMING_ACTIVITIES", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(1, result.Total);
        Assert.Equal("This week scheduled visit", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Recent_visit_query_filters_personal_activities_by_authenticated_responsible_user()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var otherUserId = await CreateMemberAsync(factory, "assistant-member@example.com");
        var now = DateTime.UtcNow;
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional Visit Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "My fictional visit", now.AddDays(-2), now);
        await SeedActivityAsync(factory, customerId, otherUserId, userId, "Team fictional visit", now.AddDays(-1), now);

        var response = await QueryAsync(client, "Show my recent visits", csrf, "UTC");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("RECENT_VISITS", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(1, result.Total);
        Assert.Equal("My fictional visit", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Customer_gaps_are_computed_from_completed_activity_and_named_customer_ambiguity_never_selects_one()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new GapAndAcmeInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var now = DateTime.UtcNow;
        var visited = await SeedCustomerAsync(factory, userId, "Fictional Visited Customer");
        var gap = await SeedCustomerAsync(factory, userId, "Fictional Customer Without Recent Activity");
        await SeedActivityAsync(factory, visited, userId, userId, "Completed fictional customer activity", now.AddDays(-5), now);

        var gapResponse = await QueryAsync(client, "Which customers have no activity in the last 90 days?", csrf, "UTC");
        Assert.Equal(HttpStatusCode.OK, gapResponse.StatusCode);
        var gapResult = (await gapResponse.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CUSTOMER_ACTIVITY_GAPS", gapResult.Intent);
        Assert.Equal(1, gapResult.Total);
        Assert.Equal(gap, Assert.Single(gapResult.Items).RecordId);

        await SeedCustomerAsync(factory, userId, "Ambiguous Acme");
        await SeedCustomerAsync(factory, userId, "Ambiguous Acme");
        var ambiguousResponse = await QueryAsync(client, "When was the last visit to Ambiguous Acme?", csrf);
        Assert.Equal(HttpStatusCode.OK, ambiguousResponse.StatusCode);
        var ambiguousResult = (await ambiguousResponse.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CLARIFICATION", ambiguousResult.Status);
        Assert.Equal("AMBIGUOUS_CUSTOMER", ambiguousResult.ClarificationCode);
        Assert.Equal(2, ambiguousResult.Items.Length);
        Assert.All(ambiguousResult.Items, item => Assert.Equal("CUSTOMER", item.RecordType));
    }

    [Fact]
    public async Task Record_instruction_does_not_create_crm_records_and_voice_transcription_is_transient()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var before = await CountSharedRecordsAsync(factory);

        var instruction = await QueryAsync(client, "Create a new customer called Fictional No Write", csrf);
        Assert.Equal(HttpStatusCode.OK, instruction.StatusCode);
        var proposalRequired = (await instruction.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("PROPOSAL_REQUIRED", proposalRequired.Status);
        Assert.Equal("RECORD_REVIEW_REQUIRED", proposalRequired.ClarificationCode);
        Assert.Contains("did not create", proposalRequired.AnswerText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await CountSharedRecordsAsync(factory));

        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "fictional-query.wav");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        var voice = await client.SendAsync(request);
        Assert.True(voice.StatusCode == HttpStatusCode.OK, await voice.Content.ReadAsStringAsync());
        var voiceResult = (await voice.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("Deterministic simulated voice query.", voiceResult.TranscribedQueryText);
        Assert.Equal(before, await CountSharedRecordsAsync(factory));
        Assert.Equal(0, await CountAiJobsAsync(factory));
    }
    [Fact]
    public async Task Bearer_query_requires_each_intent_read_scope_and_cookie_query_requires_csrf()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(
            new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS, AssistantQueryScope.TEAM)));
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var customerId = await SeedCustomerAsync(factory, await GetUserIdAsync(admin), "Fictional Protected Customer");
        var csrf = await GetCsrfAsync(admin);

        var missingCsrf = await QueryAsync(admin, "Which customers have a gap?", null);
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-read", "activities.read", "assistant-read-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var denied = await QueryAsync(integration, "Which customers have no recent activity?", csrf: null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain(customerId.ToString("D"), await denied.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Upcoming_activity_query_requires_activities_read_scope()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(
            new AssistantQueryInterpretation(AssistantQueryIntent.UPCOMING_ACTIVITIES, AssistantQueryScope.TEAM)));
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-customer-only", "customers.read", "assistant-upcoming-scope-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        var denied = await QueryAsync(integration, "Show scheduled activities this week", csrf: null, timeZoneId: "UTC");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Recent_visit_window_uses_local_calendar_dates_across_the_dst_fallback()
    {
        await postgres.ResetAsync();
        var now = DateTimeOffset.Parse("2026-11-15T23:30:00Z");
        using var factory = CreateFactory(
            new FixedInterpreter(new AssistantQueryInterpretation(AssistantQueryIntent.RECENT_VISITS, AssistantQueryScope.TEAM, 22)),
            new FixedTimeProvider(now));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var userId = await GetUserIdAsync(client);
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional DST Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "Inside Madrid local-day window",
            DateTimeOffset.Parse("2026-10-25T23:30:00Z").UtcDateTime, now.UtcDateTime);
        await SeedActivityAsync(factory, customerId, userId, userId, "Before Madrid local-day window",
            DateTimeOffset.Parse("2026-10-25T21:59:00Z").UtcDateTime, now.UtcDateTime);

        var response = await QueryAsync(client, "Recent visits in the last 22 days", await GetCsrfAsync(client), "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(1, result.Total);
        Assert.Equal(now.UtcDateTime, result.AsOfUtc);
        Assert.Equal("Inside Madrid local-day window", Assert.Single(result.Items).Title);
    }
    [Fact]
    public async Task Runtime_openapi_matches_assistant_query_operations_and_no_store_responses()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        var text = paths.GetProperty("/api/v1/assistant/queries").GetProperty("post");
        var voice = paths.GetProperty("/api/v1/assistant/queries/voice").GetProperty("post");
        Assert.Equal("queryAssistant", text.GetProperty("operationId").GetString());
        Assert.Equal("queryAssistantByVoice", voice.GetProperty("operationId").GetString());
        Assert.Equal(2, text.GetProperty("security").GetArrayLength());
        Assert.Contains(text.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "X-CSRF-TOKEN");
        Assert.Equal("no-store", text.GetProperty("responses").GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        Assert.True(voice.TryGetProperty("requestBody", out var voiceRequestBody), voice.GetRawText());
        var voiceContent = voiceRequestBody.GetProperty("content");
        Assert.True(voiceContent.TryGetProperty("multipart/form-data", out var multipart), voiceContent.GetRawText());
        var mediaSchema = multipart.GetProperty("schema");
        var componentName = mediaSchema.GetProperty("$ref").GetString()!.Split('/').Last();
        var components = document.RootElement.GetProperty("components").GetProperty("schemas");
        var voiceSchema = components.GetProperty(componentName);
        var audioSchema = voiceSchema.GetProperty("properties").GetProperty("audio");
        Assert.True(audioSchema.TryGetProperty("format", out var audioFormat), audioSchema.GetRawText());
        Assert.Equal("binary", audioFormat.GetString());
        Assert.Equal("no-store", voice.GetProperty("responses").GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
    }
    private WebApplicationFactory<Program> CreateFactory(IAssistantQueryIntentInterpreter? interpreter = null, TimeProvider? timeProvider = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true"
            }));
            if (interpreter is not null || timeProvider is not null)
                builder.ConfigureTestServices(services =>
                {
                    if (interpreter is not null)
                    {
                        services.RemoveAll<IAssistantQueryIntentInterpreter>();
                        services.AddSingleton(interpreter);
                    }
                    if (timeProvider is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton(timeProvider);
                    }
                });
        });

    private static async Task BootstrapAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/bootstrap")
        {
            Content = JsonContent.Create(new { email = "admin@example.com", displayName = "Query Test Admin", password = "Password123!" })
        };
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(request)).StatusCode);
    }

    private static async Task<Guid> GetUserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AuthenticatedUser>("/api/v1/auth/me"))!.Id;

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<HttpResponseMessage> QueryAsync(HttpClient client, string text, string? csrf, string? timeZoneId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries")
        {
            Content = JsonContent.Create(new { queryText = text, timeZoneId })
        };
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<Guid> SeedCustomerAsync(WebApplicationFactory<Program> factory, Guid userId, string legalName)
    {
        var customer = new Customer(legalName, null, null, "ES", null, null, null, null, null, null,
            DateTime.UtcNow, userId, null);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private static async Task SeedCommitmentAsync(WebApplicationFactory<Program> factory, Guid userId, string description, DateOnly dueDate, DateTime nowUtc)
    {
        var commitment = new Commitment(description, CommitmentCategory.TASK, userId, dueDate, null, null,
            DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), userId, null);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Commitments.Add(commitment);
        await db.SaveChangesAsync();
    }

    private static async Task SeedActivityAsync(WebApplicationFactory<Program> factory, Guid customerId,
        Guid responsibleUserId, Guid creatorUserId, string title, DateTime startsAtUtc, DateTime nowUtc,
        ActivityStatus status = ActivityStatus.COMPLETED)
    {
        var activity = new Activity(customerId, title, ActivityType.VISIT, status,
            DateTime.SpecifyKind(startsAtUtc, DateTimeKind.Utc), null, null, null, null,
            responsibleUserId, DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), creatorUserId, null);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Activities.Add(activity);
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = email, Email = email, DisplayName = "Query Member" };
        Assert.True((await users.CreateAsync(user, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, user.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static async Task<long> CountSharedRecordsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        return await db.Customers.LongCountAsync() + await db.Activities.LongCountAsync() + await db.Commitments.LongCountAsync();
    }

    private static async Task<int> CountAiJobsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs.CountAsync();
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/integrations")
        {
            Content = JsonContent.Create(new { identifier, name = identifier, credentialName = identifier, permissions = new[] { permission }, expiresInDays = 365 })
        };
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        var response = await admin.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CredentialSecret>())!.Secret;
    }

    private static byte[] CreateWaveAudio()
    {
        const int sampleRate = 8_000;
        const int seconds = 1;
        var dataLength = sampleRate * seconds * 2;
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        writer.Write(new byte[dataLength]);
        writer.Flush();
        return memory.ToArray();
    }

    private sealed class GapAndAcmeInterpreter : IAssistantQueryIntentInterpreter
    {
        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = queryText.Contains("no activity", StringComparison.OrdinalIgnoreCase)
                ? new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS, AssistantQueryScope.TEAM, 90)
                : new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_LAST_VISIT, AssistantQueryScope.TEAM, CustomerName: "Ambiguous Acme");
            return Task.FromResult(result);
        }
    }
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    private sealed class FixedInterpreter(AssistantQueryInterpretation interpretation) : IAssistantQueryIntentInterpreter
    {
        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(interpretation);
        }
    }

    private sealed record AuthenticatedUser(Guid Id);
    private sealed record CsrfToken(string Token);
    private sealed record CredentialSecret(string Secret);
    private sealed record QueryResponse(string Status, string Intent, string? Scope, string AnswerText, DateTime AsOfUtc,
        QueryItem[] Items, int Total, bool HasMore, string? ClarificationCode, string? TranscribedQueryText);
    private sealed record QueryItem(string RecordType, Guid RecordId, string Title, string? Detail,
        DateOnly? DueDate, DateTime? StartsAtUtc, string? Status, string Href);
}
