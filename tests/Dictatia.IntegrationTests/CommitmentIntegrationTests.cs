using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CommitmentIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Commitments_support_create_list_patch_terminal_state_and_idempotent_replay()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-customer-0001");

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { description = "  Call customer  ", category = "TASK", assignedUserId = customer.UserId, customerId = customer.CustomerId, dueDate = "2026-10-20" })
        };
        create.Headers.Add("X-CSRF-TOKEN", csrf);
        create.Headers.Add("Idempotency-Key", "commitment-create-0001");
        var created = await client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await ReadCommitmentBodyAsync(created.Content);
        Assert.Equal("Call customer", body.Description);
        Assert.Equal("OPEN", body.Status);
        var etag = created.Headers.GetValues("ETag").Single();

        var detail = await client.GetAsync($"/api/v1/commitments/{body.Id}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(etag, detail.Headers.GetValues("ETag").Single());
        Assert.Equal(body.Id, (await ReadCommitmentBodyAsync(detail.Content)).Id);

        using var missingIfMatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { description = "Missing precondition" })
        };
        missingIfMatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        missingIfMatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(missingIfMatch)).StatusCode);

        using var stale = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { description = "Stale precondition" })
        };
        stale.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        stale.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        stale.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stale)).StatusCode);

        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { customerId = customer.CustomerId, assignedUserId = customer.UserId, dueDate = "2026-10-20", category = "TASK", description = "Call customer" })
        };
        replay.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        replay.Headers.Add("Idempotency-Key", "commitment-create-0001");
        var replayResponse = await client.SendAsync(replay);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        Assert.Equal(body.Id, (await ReadCommitmentBodyAsync(replayResponse.Content)).Id);

        var listResponse = await client.GetAsync("/api/v1/commitments?status=OPEN&page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var list = await ReadCommitmentListBodyAsync(listResponse.Content);
        Assert.Equal(1, list!.Total);
        Assert.Equal(body.Id, list.Items.Single().Id);

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { status = "COMPLETED" })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.TryAddWithoutValidation("If-Match", etag);
        var patched = await client.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal("COMPLETED", (await ReadCommitmentBodyAsync(patched.Content, expectedStatus: "COMPLETED")).Status);

        using var terminalPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { description = "Must not change" })
        };
        terminalPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        terminalPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        terminalPatch.Headers.TryAddWithoutValidation("If-Match", patched.Headers.GetValues("ETag").Single());
        var terminalResponse = await client.SendAsync(terminalPatch);
        Assert.Equal(HttpStatusCode.Conflict, terminalResponse.StatusCode);
        Assert.Contains("commitment_terminal", await terminalResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var customerResponse = await client.GetAsync($"/api/v1/customers/{customer.CustomerId}");
        var customerEtag = customerResponse.Headers.GetValues("ETag").Single();
        using var deleteCustomer = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.CustomerId}");
        deleteCustomer.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteCustomer.Headers.TryAddWithoutValidation("If-Match", customerEtag);
        var deleteCustomerResponse = await client.SendAsync(deleteCustomer);
        Assert.Equal(HttpStatusCode.Conflict, deleteCustomerResponse.StatusCode);
        Assert.Contains("customer_has_commitments", await deleteCustomerResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commitment_permissions_are_independent_and_missing_csrf_is_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf, "commitment-customer-0002");
        var readSecret = await CreateIntegrationCredentialAsync(admin, "commitments-read", "commitments.read", "commitment-perm-001");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync("/api/v1/commitments")).StatusCode);
        var deniedWrite = await SendCreateAsync(readClient, customer, "commitment-read-write-01", null);
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "commitments-write", "commitments.write", "commitment-perm-002");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var created = await SendCreateAsync(writeClient, customer, "commitment-write-create-01", null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync("/api/v1/commitments")).StatusCode);

        var missingCsrf = await SendCreateAsync(admin, customer, "commitment-csrf-0001", null);
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
    }

    [Fact]
    public async Task Concurrent_commitment_retries_converge_and_conflicting_payload_is_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-customer-0005");
        var responses = await Task.WhenAll(
            SendCreateAsync(client, customer, "commitment-concurrent-01", csrf),
            SendCreateAsync(client, customer, "commitment-concurrent-01", csrf));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(responses.Select(async response => (await ReadCommitmentBodyAsync(response.Content)).Id));
        Assert.Equal(ids[0], ids[1]);

        var conflict = await SendCreateAsync(client, customer, "commitment-concurrent-01", csrf, "Different payload");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("idempotency_conflict", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commitment_activity_and_customer_references_must_match()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var first = await CreateCustomerAsync(client, csrf, "commitment-customer-0003");
        var second = await CreateCustomerAsync(client, csrf, "commitment-customer-0004");
        var activity = await CreateActivityAsync(client, first, csrf);

        using var mismatch = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { description = "Mismatch", category = "TASK", assignedUserId = first.UserId, activityId = activity.Id, customerId = second.CustomerId })
        };
        mismatch.Headers.Add("X-CSRF-TOKEN", csrf);
        mismatch.Headers.Add("Idempotency-Key", "commitment-mismatch-01");
        var response = await client.SendAsync(mismatch);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("commitment_customer_mismatch", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commitment_foreign_keys_reject_missing_references_and_protect_referenced_rows()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-customer-0006");
        var created = await SendCreateAsync(client, customer, "commitment-fk-valid-01", csrf);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var commitment = await ReadCommitmentBodyAsync(created.Content);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        Assert.Equal(1, await CountCommitmentsAsync(connection));

        var missingCustomer = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, customer.UserId, null, Guid.NewGuid()));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingCustomer.SqlState);
        Assert.Equal("FK_Commitments_Customers_CustomerId", missingCustomer.ConstraintName);

        var missingActivity = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, customer.UserId, Guid.NewGuid(), customer.CustomerId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingActivity.SqlState);
        Assert.Equal("FK_Commitments_Activities_ActivityId", missingActivity.ConstraintName);
        Assert.Equal(1, await CountCommitmentsAsync(connection));

        var customerDelete = await Assert.ThrowsAsync<PostgresException>(() =>
            DeleteCustomerDirectlyAsync(connection, customer.CustomerId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, customerDelete.SqlState);
        Assert.Equal("FK_Commitments_Customers_CustomerId", customerDelete.ConstraintName);
        Assert.True(await CommitmentExistsAsync(connection, commitment.Id));

        var activityCustomer = await CreateCustomerAsync(client, csrf, "commitment-customer-0007");
        var activity = await CreateActivityAsync(client, activityCustomer, csrf);
        var activityCommitmentResponse = await SendCreateAsync(client, activityCustomer, "commitment-fk-activity-01", csrf, "Activity reference", activity.Id);
        Assert.Equal(HttpStatusCode.Created, activityCommitmentResponse.StatusCode);
        await ReadCommitmentBodyAsync(activityCommitmentResponse.Content);

        var activityDelete = await Assert.ThrowsAsync<PostgresException>(() =>
            DeleteActivityDirectlyAsync(connection, activity.Id));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, activityDelete.SqlState);
        Assert.Equal("FK_Commitments_Activities_ActivityId", activityDelete.ConstraintName);
        Assert.Equal(2, await CountCommitmentsAsync(connection));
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
        var response = await PostAsync(client, "/api/v1/auth/bootstrap", await GetCsrfAsync(client), new { email = "admin@example.com", displayName = "First Admin", password = "Password123!" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<(Guid CustomerId, Guid UserId)> CreateCustomerAsync(HttpClient client, string csrf, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = key, taxCountryCode = "ES" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<CustomerBody>())!;
        return (body.Id, body.CreatedByUserId!.Value);
    }

    private static async Task<ActivityBody> CreateActivityAsync(HttpClient client, (Guid CustomerId, Guid UserId) customer, string csrf)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.CustomerId}/activities")
        {
            Content = JsonContent.Create(new { title = "Activity", type = "VISIT", startsAtUtc = "2026-10-18T10:00:00Z", responsibleUserId = customer.UserId })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", "commitment-activity-0001");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<ActivityBody>())!;
        return body;
    }

    private static async Task<HttpResponseMessage> SendCreateAsync(HttpClient client, (Guid CustomerId, Guid UserId) customer, string key, string? csrf, string description = "Write commitment", Guid? activityId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { description, category = "TASK", assignedUserId = customer.UserId, customerId = customer.CustomerId, activityId })
        };
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await PostAsync(admin, "/api/v1/admin/integrations", await GetCsrfAsync(admin), new { identifier, name = identifier, credentialName = identifier, permissions = new[] { permission }, expiresInDays = 365 }, ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("secret").GetString()!;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) => (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<CommitmentBody> ReadCommitmentBodyAsync(HttpContent content, string expectedCategory = "TASK", string expectedStatus = "OPEN")
    {
        using var document = JsonDocument.Parse(await content.ReadAsStringAsync());
        var root = document.RootElement;
        var category = root.GetProperty("category");
        var status = root.GetProperty("status");
        Assert.Equal(JsonValueKind.String, category.ValueKind);
        Assert.Equal(JsonValueKind.String, status.ValueKind);
        Assert.Equal(expectedCategory, category.GetString());
        Assert.Equal(expectedStatus, status.GetString());
        return root.Deserialize<CommitmentBody>(WebJsonOptions)!;
    }

    private static async Task<CommitmentListBody> ReadCommitmentListBodyAsync(HttpContent content)
    {
        using var document = JsonDocument.Parse(await content.ReadAsStringAsync());
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            Assert.Equal(JsonValueKind.String, item.GetProperty("category").ValueKind);
            Assert.Equal(JsonValueKind.String, item.GetProperty("status").ValueKind);
            Assert.Equal("TASK", item.GetProperty("category").GetString());
            Assert.Equal("OPEN", item.GetProperty("status").GetString());
        }
        return document.RootElement.Deserialize<CommitmentListBody>(WebJsonOptions)!;
    }

    private static async Task InsertCommitmentDirectlyAsync(NpgsqlConnection connection, Guid assignedUserId, Guid? activityId, Guid? customerId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "dictatia"."Commitments"
                ("Id", "Description", "Category", "Status", "AssignedUserId", "DueDate", "ActivityId", "CustomerId",
                 "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId", "UpdatedByUserId",
                 "UpdatedByIntegrationId", "ConcurrencyToken")
            VALUES (@id, 'Direct FK probe', 'TASK', 'OPEN', @assignedUserId, NULL, @activityId, @customerId,
                    @now, @now, @actorUserId, NULL, @actorUserId, NULL, @token);
            """;
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("assignedUserId", assignedUserId);
        command.Parameters.AddWithValue("activityId", (object?)activityId ?? DBNull.Value);
        command.Parameters.AddWithValue("customerId", (object?)customerId ?? DBNull.Value);
        command.Parameters.AddWithValue("now", DateTime.UtcNow);
        command.Parameters.AddWithValue("actorUserId", assignedUserId);
        command.Parameters.AddWithValue("token", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteCustomerDirectlyAsync(NpgsqlConnection connection, Guid customerId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM \"dictatia\".\"Customers\" WHERE \"Id\" = @id";
        command.Parameters.AddWithValue("id", customerId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteActivityDirectlyAsync(NpgsqlConnection connection, Guid activityId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM \"dictatia\".\"Activities\" WHERE \"Id\" = @id";
        command.Parameters.AddWithValue("id", activityId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> CountCommitmentsAsync(NpgsqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"dictatia\".\"Commitments\"";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<bool> CommitmentExistsAsync(NpgsqlConnection connection, Guid commitmentId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM \"dictatia\".\"Commitments\" WHERE \"Id\" = @id)";
        command.Parameters.AddWithValue("id", commitmentId);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body, (string Name, string Value)? extra = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (extra is { } header) request.Headers.Add(header.Name, header.Value);
        return await client.SendAsync(request);
    }

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id, Guid? CreatedByUserId);
    private sealed record ActivityBody(Guid Id);
    private sealed record CommitmentBody(Guid Id, string Description, string Category, string Status, Guid AssignedUserId, string? AssignedUserDisplayName, DateOnly? DueDate, Guid? CustomerId);
    private sealed record CommitmentListBody(CommitmentBody[] Items, int Page, int PageSize, int Total);
}
