using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CustomerDeletionIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Admin_deletion_is_transactional_audited_and_does_not_replay_creation()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var key = "customer-delete-replay-001";
        var created = await CreateCustomerAsync(admin, "Customer to delete", key);
        var customer = await created.Content.ReadFromJsonAsync<CustomerBody>();
        Assert.NotNull(customer);
        var etag = created.Headers.GetValues("ETag").Single();

        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer!.Id}");
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        var deleted = await admin.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/customers/{customer.Id}")).StatusCode);

        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = "Customer to delete", addresses = Array.Empty<object>() })
        };
        replay.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        replay.Headers.Add("Idempotency-Key", key);
        var replayResponse = await admin.SendAsync(replay);
        Assert.Equal(HttpStatusCode.Conflict, replayResponse.StatusCode);
        Assert.Contains("customer_idempotency_conflict", await replayResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.False(await db.Customers.AnyAsync(item => item.Id == customer.Id));
        Assert.False(await db.CustomerAddresses.AnyAsync(item => item.CustomerId == customer.Id));
        var audit = await db.CustomerDeletionAudits.SingleAsync(item => item.CustomerId == customer.Id);
        Assert.Equal("Customer to delete", audit.LegalName);
        Assert.NotEqual(Guid.Empty, audit.DeletedByUserId);
        Assert.True(await db.CustomerCreationOperations.AnyAsync(item => item.IdempotencyKey == key));
    }

    [Fact]
    public async Task Deletion_requires_csrf_and_current_etag_and_rejects_members_and_bearer_credentials()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var created = await CreateCustomerAsync(admin, "Protected deletion", "customer-delete-auth-01");
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        using var missingCsrf = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
        missingCsrf.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync(missingCsrf)).StatusCode);

        using var missingEtag = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
        missingEtag.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await admin.SendAsync(missingEtag)).StatusCode);

        using var stale = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
        stale.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        stale.Headers.TryAddWithoutValidation("If-Match", "\"stale-etag\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await admin.SendAsync(stale)).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var member = new ApplicationUser { UserName = "member@example.com", Email = "member@example.com", DisplayName = "Member" };
            Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.Memberships.Add(new Membership(Instance.SingletonId, member.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        using var memberClient = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberClient, "member@example.com", "Password123!"));
        using var memberDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
        memberDelete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(memberClient));
        memberDelete.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.SendAsync(memberDelete)).StatusCode);

        var credential = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "customer-delete-bearer",
                name = "Customer delete bearer",
                credentialName = "Customer delete bearer key",
                permissions = new[] { "customers.write" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "customer-delete-bearer-01"));
        var secret = (await credential.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret;
        using var bearer = factory.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        using var bearerDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
        bearerDelete.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.Forbidden, (await bearer.SendAsync(bearerDelete)).StatusCode);
    }

    [Fact]
    public async Task Customer_authorization_enforces_scopes_shared_membership_and_deactivation_without_side_effects()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var created = await CreateCustomerAsync(admin, "Shared authorization customer", "customer-auth-matrix-01");
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;

        var readSecret = await CreateIntegrationCredentialAsync(admin, "customer-auth-read", "customers.read", "customer-auth-read-0001");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync($"/api/v1/customers/{customer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync("/api/v1/customers")).StatusCode);
        var beforeReadWrite = await CountCustomersAsync(factory);
        using (var deniedCreate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = "Should not be created", addresses = Array.Empty<object>() })
        })
        {
            deniedCreate.Headers.Add("Idempotency-Key", "customer-auth-read-write-01");
            Assert.Equal(HttpStatusCode.Forbidden, (await readClient.SendAsync(deniedCreate)).StatusCode);
        }
        Assert.Equal(beforeReadWrite, await CountCustomersAsync(factory));

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "customer-auth-write", "customers.write", "customer-auth-write-0001");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var writeResponse = await PostWithHeadersAsync(
            writeClient,
            "/api/v1/customers",
            string.Empty,
            new { legalName = "Created by write scope", addresses = Array.Empty<object>() },
            ("Idempotency-Key", "customer-auth-write-create-01"));
        Assert.Equal(HttpStatusCode.Created, writeResponse.StatusCode);
        var writeCustomer = (await writeResponse.Content.ReadFromJsonAsync<CustomerBody>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync($"/api/v1/customers/{writeCustomer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync("/api/v1/customers")).StatusCode);
        using (var deniedDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}"))
            Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.SendAsync(deniedDelete)).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.True(await db.Customers.AnyAsync(item => item.Id == customer.Id));
            Assert.True(await db.Customers.AnyAsync(item => item.Id == writeCustomer.Id));
        }

        var memberOneId = await CreateMemberAsync(factory, "shared-member-one@example.com", "Shared Member One");
        var memberTwoId = await CreateMemberAsync(factory, "shared-member-two@example.com", "Shared Member Two");
        using var memberOne = factory.CreateClient();
        using var memberTwo = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberOne, "shared-member-one@example.com", "Password123!"));
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberTwo, "shared-member-two@example.com", "Password123!"));
        Assert.Equal(HttpStatusCode.OK, (await memberOne.GetAsync($"/api/v1/customers/{customer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await memberTwo.GetAsync("/api/v1/customers")).StatusCode);

        await DeactivateMembershipAsync(factory, memberTwoId);
        var beforeInactiveWrite = await CountCustomersAsync(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await memberTwo.GetAsync("/api/v1/customers")).StatusCode);
        using (var deniedInactiveCreate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = "Inactive member customer", addresses = Array.Empty<object>() })
        })
        {
            deniedInactiveCreate.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(memberTwo));
            deniedInactiveCreate.Headers.Add("Idempotency-Key", "customer-auth-inactive-01");
            Assert.Equal(HttpStatusCode.Unauthorized, (await memberTwo.SendAsync(deniedInactiveCreate)).StatusCode);
        }
        Assert.Equal(beforeInactiveWrite, await CountCustomersAsync(factory));
        Assert.NotEqual(Guid.Empty, memberOneId);
    }

    [Fact]
    public async Task Address_creation_and_customer_deletion_race_leaves_no_orphan_addresses()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateCustomerAsync(client, "Concurrent address deletion", "customer-address-delete-race-01");
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();
        var csrf = await GetCsrfAsync(client);

        async Task<HttpResponseMessage> CreateAddressAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.Id}/addresses")
            {
                Content = JsonContent.Create(new { label = "Race office", addressLine1 = "Race street", countryCode = "ES", isPrimary = true })
            };
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            request.Headers.Add("Idempotency-Key", "customer-address-delete-race-02");
            return await client.SendAsync(request);
        }

        async Task<HttpResponseMessage> DeleteAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            return await client.SendAsync(request);
        }

        var responses = await Task.WhenAll(CreateAddressAsync(), DeleteAsync());
        Assert.Contains(responses.Select(response => response.StatusCode), status => status is HttpStatusCode.Created or HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed);
        Assert.Contains(responses.Select(response => response.StatusCode), status => status is HttpStatusCode.NoContent or HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"dictatia\".\"CustomerAddresses\" address LEFT JOIN \"dictatia\".\"Customers\" customer ON customer.\"Id\" = address.\"CustomerId\" WHERE customer.\"Id\" IS NULL";
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Concurrent_cleanup_instances_honor_the_advisory_lock_and_keep_records_consistent()
    {
        await postgres.ResetAsync();
        using var firstFactory = CreateFactory();
        using var secondFactory = CreateFactory();
        _ = firstFactory.CreateClient();
        _ = secondFactory.CreateClient();
        var ids = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray();
        await ExecuteSqlAsync(string.Join(" ", ids.Select((id, index) => $"INSERT INTO \"dictatia\".\"CustomerCreationOperations\" (\"Id\", \"ActorKind\", \"ActorId\", \"Operation\", \"IdempotencyKey\", \"RequestFingerprint\", \"CustomerId\", \"TargetCustomerId\", \"AddressId\", \"CreatedAtUtc\", \"ExpiresAtUtc\") VALUES ('{id}', 'user', '{Guid.NewGuid()}', 'customer.create', 'cleanup-concurrent-{index:000}', 'fingerprint', '{Guid.NewGuid()}', NULL, NULL, CURRENT_TIMESTAMP - INTERVAL '8 days', CURRENT_TIMESTAMP - INTERVAL '1 day');")));

        await using var lockConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await lockConnection.OpenAsync();
        await using var lockTransaction = await lockConnection.BeginTransactionAsync();
        await using (var lockCommand = lockConnection.CreateCommand())
        {
            lockCommand.Transaction = lockTransaction;
            lockCommand.CommandText = "SELECT pg_advisory_xact_lock(5831723)";
            await lockCommand.ExecuteNonQueryAsync();
        }

        var firstCleanup = firstFactory.Services.GetRequiredService<CustomerIdempotencyCleanupService>();
        var secondCleanup = secondFactory.Services.GetRequiredService<CustomerIdempotencyCleanupService>();
        var blocked = await Task.WhenAll(firstCleanup.RunCleanupOnceAsync(CancellationToken.None), secondCleanup.RunCleanupOnceAsync(CancellationToken.None));
        Assert.Equal([0, 0], blocked.OrderBy(value => value).ToArray());
        await lockTransaction.CommitAsync();

        var cleaned = await Task.WhenAll(firstCleanup.RunCleanupOnceAsync(CancellationToken.None), secondCleanup.RunCleanupOnceAsync(CancellationToken.None));
        Assert.Equal(100, cleaned.Sum());
        await using var verifyConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await verifyConnection.OpenAsync();
        await using var verify = verifyConnection.CreateCommand();
        verify.CommandText = "SELECT COUNT(*) FROM \"dictatia\".\"CustomerCreationOperations\" WHERE \"ExpiresAtUtc\" < CURRENT_TIMESTAMP";
        Assert.Equal(0L, (long)(await verify.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Protected_foreign_keys_rollback_customer_and_audit()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var created = await CreateCustomerAsync(admin, "Referenced customer", "customer-delete-fk-01");
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        await ExecuteSqlAsync($"CREATE TABLE \"dictatia\".\"CustomerDeletionProtectedFixture\" (\"CustomerId\" uuid NOT NULL REFERENCES \"dictatia\".\"Customers\"(\"Id\") ON DELETE RESTRICT); INSERT INTO \"dictatia\".\"CustomerDeletionProtectedFixture\" (\"CustomerId\") VALUES ('{customer.Id}');");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
            request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            var response = await admin.SendAsync(request);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.True(await db.Customers.AnyAsync(item => item.Id == customer.Id));
            Assert.False(await db.CustomerDeletionAudits.AnyAsync(item => item.CustomerId == customer.Id));
        }
        finally
        {
            await ExecuteSqlAsync("DROP TABLE IF EXISTS \"dictatia\".\"CustomerDeletionProtectedFixture\"");
        }
    }

    [Fact]
    public async Task Concurrent_deletes_are_serialized_by_the_customer_row_lock()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var created = await CreateCustomerAsync(admin, "Concurrent deletion", "customer-delete-concurrent-01");
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();
        var csrf = await GetCsrfAsync(admin);

        async Task<HttpStatusCode> DeleteAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            return (await admin.SendAsync(request)).StatusCode;
        }

        var responses = await Task.WhenAll(DeleteAsync(), DeleteAsync());
        Assert.Equal(1, responses.Count(status => status == HttpStatusCode.NoContent));
        Assert.Equal(1, responses.Count(status => status == HttpStatusCode.NotFound));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.CustomerDeletionAudits.CountAsync());
    }

    [Fact]
    public async Task Cleanup_removes_expired_idempotency_records_in_a_small_batch_and_keeps_valid_records()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        _ = await client.GetAsync("/health/ready");
        var expiredId = Guid.NewGuid();
        var validId = Guid.NewGuid();
        await ExecuteSqlAsync($"INSERT INTO \"dictatia\".\"CustomerCreationOperations\" (\"Id\", \"ActorKind\", \"ActorId\", \"Operation\", \"IdempotencyKey\", \"RequestFingerprint\", \"CustomerId\", \"TargetCustomerId\", \"AddressId\", \"CreatedAtUtc\", \"ExpiresAtUtc\") VALUES ('{expiredId}', 'user', '{Guid.NewGuid()}', 'customer.create', 'cleanup-expired-01', 'fingerprint', '{Guid.NewGuid()}', NULL, NULL, CURRENT_TIMESTAMP - INTERVAL '8 days', CURRENT_TIMESTAMP - INTERVAL '1 day'), ('{validId}', 'user', '{Guid.NewGuid()}', 'customer.create', 'cleanup-valid-01', 'fingerprint', '{Guid.NewGuid()}', NULL, NULL, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP + INTERVAL '1 day')");

        var cleanup = factory.Services.GetRequiredService<CustomerIdempotencyCleanupService>();
        var deleted = await cleanup.RunCleanupOnceAsync(CancellationToken.None);
        Assert.Equal(1, deleted);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.False(await db.CustomerCreationOperations.AnyAsync(item => item.Id == expiredId));
        Assert.True(await db.CustomerCreationOperations.AnyAsync(item => item.Id == validId));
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
        var response = await PostWithHeadersAsync(client, "/api/v1/auth/bootstrap", await GetCsrfAsync(client), new { email = "admin@example.com", displayName = "First Admin", password = "Password123!" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> CreateCustomerAsync(HttpClient client, string legalName, string key)
    {
        return await PostWithHeadersAsync(client, "/api/v1/customers", await GetCsrfAsync(client), new { legalName, addresses = Array.Empty<object>() }, ("Idempotency-Key", key));
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email, string password)
    {
        var response = await PostWithHeadersAsync(client, "/api/v1/auth/login", await GetCsrfAsync(client), new { email, password });
        return response.StatusCode;
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier,
                name = identifier,
                credentialName = identifier,
                permissions = new[] { permission },
                expiresInDays = 365
            },
            ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret!;
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email, string displayName)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = displayName };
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

    private static async Task<int> CountCustomersAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Customers.CountAsync();
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) => (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<HttpResponseMessage> PostWithHeadersAsync(HttpClient client, string path, string csrf, object body, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (!string.IsNullOrEmpty(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        return await client.SendAsync(request);
    }

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id);
}
