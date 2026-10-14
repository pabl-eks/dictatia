using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CommercialGroupIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Admin_can_create_list_patch_and_delete_an_empty_group()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var created = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Retail\",\"description\":\"Retail accounts\"}",
            await GetCsrfAsync(client), ("Idempotency-Key", "commercial-group-crud-01"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.TryGetValues("ETag", out var etags));
        var body = (await created.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal("Retail", body.Name);
        Assert.Equal("Retail accounts", body.Description);
        var etag = etags!.Single();

        var listed = await client.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=1&pageSize=10&query=retail");
        Assert.NotNull(listed);
        Assert.Single(listed!.Items);
        Assert.Equal(body.Id, listed.Items[0].Id);

        var fetched = await client.GetAsync($"/api/v1/commercial-groups/{body.Id}");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal(etag, fetched.Headers.GetValues("ETag").Single());

        var patched = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{body.Id}",
            "{\"description\":\"Updated accounts\"}", await GetCsrfAsync(client),
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var updated = (await patched.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal("Updated accounts", updated.Description);
        var updatedEtag = patched.Headers.GetValues("ETag").Single();
        Assert.NotEqual(etag, updatedEtag);

        var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/commercial-groups/{body.Id}",
            await GetCsrfAsync(client), ("If-Match", updatedEtag));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/commercial-groups/{body.Id}")).StatusCode);
    }

    [Fact]
    public async Task Creation_is_canonical_idempotent_and_enforces_normalized_name_uniqueness()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var first = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{ \"description\": \"Accounts\", \"name\": \"  Café   North  \" }", csrf,
            ("Idempotency-Key", "commercial-group-replay-01"));
        var firstBody = (await first.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var replay = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"  Café   North  \",\"description\":\"Accounts\"}", csrf,
            ("Idempotency-Key", "commercial-group-replay-01"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(firstBody.Id, (await replay.Content.ReadFromJsonAsync<CommercialGroupResponse>())!.Id);

        var conflict = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Another\",\"description\":\"Accounts\"}", csrf,
            ("Idempotency-Key", "commercial-group-replay-01"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("commercial_group_idempotency_conflict", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var duplicate = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\" café   north \",\"description\":null}", csrf,
            ("Idempotency-Key", "commercial-group-name-02"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var duplicateBody = await duplicate.Content.ReadAsStringAsync();
        Assert.True(duplicateBody.Contains("commercial_group_name_conflict", StringComparison.Ordinal), duplicateBody);

        var accentVariant = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Cafe North\"}", csrf,
            ("Idempotency-Key", "commercial-group-name-03"));
        Assert.Equal(HttpStatusCode.Created, accentVariant.StatusCode);
    }

    [Fact]
    public async Task Identical_concurrent_creates_converge_and_preconditions_are_enforced()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        async Task<HttpResponseMessage> CreateAsync() => await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Concurrent\",\"description\":\"Same\"}", csrf,
            ("Idempotency-Key", "commercial-group-concurrent-01"));

        var responses = await Task.WhenAll(CreateAsync(), CreateAsync());
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<CommercialGroupResponse>()));
        var ids = bodies.Select(body => body!.Id).ToArray();
        Assert.Single(ids.Distinct());

        var id = ids[0];
        var missing = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{id}", "{\"name\":\"Changed\"}", csrf,
            ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        var stale = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{id}", "{\"name\":\"Changed\"}", csrf,
            ("If-Match", "\"stale\""), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        var current = await client.GetAsync($"/api/v1/commercial-groups/{id}");
        var etag = current.Headers.GetValues("ETag").Single();
        var valid = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{id}", "{\"name\":\"Changed\"}", csrf,
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    [Fact]
    public async Task Cookie_members_and_bearer_permissions_are_independent_and_csrf_is_required()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var missingCsrf = await SendRawAsync(admin, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"No CSRF\"}", null,
            ("Idempotency-Key", "commercial-group-csrf-01"));
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var readSecret = await CreateIntegrationCredentialAsync(admin, "commercial-group-read", "customers.read", "commercial-group-read-01");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync("/api/v1/commercial-groups")).StatusCode);
        var deniedWrite = await SendRawAsync(readClient, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Read only\"}", null,
            ("Idempotency-Key", "commercial-group-read-write-01"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "commercial-group-write", "customers.write", "commercial-group-write-01");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var created = await SendRawAsync(writeClient, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Write only\"}", null,
            ("Idempotency-Key", "commercial-group-write-create-01"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = (await created.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync($"/api/v1/commercial-groups/{group.Id}")).StatusCode);
    }

    [Fact]
    public async Task Active_members_can_manage_groups_and_inactive_members_are_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var memberId = await CreateMemberAsync(factory, "group-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "group-member@example.com"));
        var sharedKey = "commercial-group-actor-scope-01";

        var adminGroup = await SendRawAsync(admin, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Admin group\"}", await GetCsrfAsync(admin),
            ("Idempotency-Key", sharedKey));
        Assert.Equal(HttpStatusCode.Created, adminGroup.StatusCode);
        var memberGroup = await SendRawAsync(member, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Member group\"}", await GetCsrfAsync(member),
            ("Idempotency-Key", sharedKey));
        Assert.Equal(HttpStatusCode.Created, memberGroup.StatusCode);
        var group = (await memberGroup.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var etag = memberGroup.Headers.GetValues("ETag").Single();
        var patch = await SendRawAsync(member, HttpMethod.Patch, $"/api/v1/commercial-groups/{group.Id}", "{\"description\":\"Edited by member\"}", await GetCsrfAsync(member),
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        await DeactivateMembershipAsync(factory, memberId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/v1/commercial-groups")).StatusCode);
        var before = await CountGroupsAsync(factory);
        var denied = await SendRawAsync(member, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Inactive\"}", await GetCsrfAsync(member),
            ("Idempotency-Key", "commercial-group-inactive-01"));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(before, await CountGroupsAsync(factory));
    }

    [Fact]
    public async Task Cleanup_removes_expired_group_operations_and_keeps_valid_records()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        _ = factory.CreateClient();
        var expired = Guid.NewGuid();
        var valid = Guid.NewGuid();
        await ExecuteSqlAsync($"INSERT INTO \"dictatia\".\"CommercialGroupCreationOperations\" (\"Id\",\"ActorKind\",\"ActorId\",\"Operation\",\"IdempotencyKey\",\"RequestFingerprint\",\"GroupId\",\"CreatedAtUtc\",\"ExpiresAtUtc\") VALUES ('{expired}','user','{Guid.NewGuid()}','commercial-group.create','commercial-group-cleanup-expired','fingerprint',NULL,CURRENT_TIMESTAMP - INTERVAL '8 days',CURRENT_TIMESTAMP - INTERVAL '1 day'), ('{valid}','user','{Guid.NewGuid()}','commercial-group.create','commercial-group-cleanup-valid','fingerprint',NULL,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP + INTERVAL '1 day')");

        var cleanup = factory.Services.GetRequiredService<CustomerIdempotencyCleanupService>();
        Assert.Equal(1, await cleanup.RunCleanupOnceAsync(CancellationToken.None));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.False(await db.CommercialGroupCreationOperations.AnyAsync(item => item.Id == expired));
        Assert.True(await db.CommercialGroupCreationOperations.AnyAsync(item => item.Id == valid));
    }

    private WebApplicationFactory<Program> CreateFactory() => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true"
        }));
    });

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap",
            "{\"email\":\"admin@example.com\",\"displayName\":\"First Admin\",\"password\":\"Password123!\"}",
            await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations",
            $"{{\"identifier\":\"{identifier}\",\"name\":\"{identifier}\",\"credentialName\":\"{identifier}\",\"permissions\":[\"{permission}\"],\"expiresInDays\":365}}",
            await GetCsrfAsync(admin), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret!;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/login",
            $"{{\"email\":\"{email}\",\"password\":\"Password123!\"}}", await GetCsrfAsync(client));
        return response.StatusCode;
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Group Member" };
        Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, member.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return member.Id;
    }

    private static async Task DeactivateMembershipAsync(WebApplicationFactory<Program> factory, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var membership = await db.Memberships.SingleAsync(item => item.UserId == userId && item.InstanceId == Instance.SingletonId);
        membership.Deactivate(DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    private static async Task<int> CountGroupsAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().CommercialGroups.CountAsync();
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path, string json, string? csrf, params (string Name, string Value)[] headers)
    {
        return await SendRawAsync(client, method, path, json, csrf, headers);
    }

    private static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, string json, string? csrf, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (!string.IsNullOrWhiteSpace(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var (name, value) in headers)
        {
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) request.Content.Headers.ContentType = new MediaTypeHeaderValue(value);
            else request.Headers.TryAddWithoutValidation(name, value);
        }
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? csrf, params (string Name, string Value)[] headers) =>
        await SendRawAsync(client, method, path, "{}", csrf, headers);

    private sealed record CsrfToken(string Token);
}
