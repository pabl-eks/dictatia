using System.Net;
using System.Net.Http.Json;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CustomerFoundationIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Customer_creation_is_atomic_idempotent_and_returns_a_strong_etag()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new
            {
                legalName = "Acme   Ltd",
                taxIdentifier = "12345678Z",
                addresses = new[] { new { label = "Main office", addressLine1 = "Main street", isPrimary = (bool?)null } }
            })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", "customer-key-000001");
        var created = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.TryGetValues("ETag", out var etags));
        var etag = etags.Single();
        Assert.StartsWith("\"", etag);
        var body = await created.Content.ReadFromJsonAsync<CustomerBody>();
        Assert.NotNull(body);
        Assert.Single(body!.Addresses);
        Assert.True(body.Addresses[0].IsPrimary);

        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new
            {
                addresses = new[] { new { label = "Main office", addressLine1 = "Main street", isPrimary = (bool?)null } },
                taxIdentifier = "12345678Z",
                legalName = "Acme   Ltd"
            })
        };
        replay.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        replay.Headers.Add("Idempotency-Key", "customer-key-000001");
        var replayResponse = await client.SendAsync(replay);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        Assert.Equal(body.Id, (await replayResponse.Content.ReadFromJsonAsync<CustomerBody>())!.Id);
        Assert.Equal(etag, replayResponse.Headers.GetValues("ETag").Single());

        var get = await client.GetAsync($"/api/v1/customers/{body.Id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(etag, get.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Countries_are_authenticated_and_support_private_conditional_cache()
    {
        await postgres.ResetAsync();

        using var factory = CreateFactory();

        using var anonymous = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/v1/reference/countries")).StatusCode);

        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var response = await client.GetAsync("/api/v1/reference/countries");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify Cache-Control directives regardless of their order.
        Assert.NotNull(response.Headers.CacheControl);
        Assert.True(response.Headers.CacheControl.Private);
        Assert.True(response.Headers.CacheControl.NoCache);

        var etag = response.Headers.GetValues("ETag").Single();

        using var conditional = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/v1/reference/countries");

        conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);

        var cached = await client.SendAsync(conditional);

        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Equal(etag, cached.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Concurrent_replay_with_one_actor_and_key_creates_one_customer()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var responses = await Task.WhenAll(
            SendCreateAsync(client, csrf, "concurrent-customer-key", "Acme Concurrent"),
            SendCreateAsync(client, csrf, "concurrent-customer-key", "Acme Concurrent"));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(responses.Select(async response => (await response.Content.ReadFromJsonAsync<CustomerBody>())!.Id));
        Assert.Equal(ids[0], ids[1]);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Customers.CountAsync());
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT idx.indisunique AND idx.indnullsnotdistinct AS "Value"
            FROM pg_index idx
            WHERE idx.indexrelid = 'dictatia."UX_CustomerCreationOperations_Scope"'::regclass
              AND idx.indrelid = 'dictatia."CustomerCreationOperations"'::regclass
            """).SingleAsync());

        // Seed the legacy row shape directly, without the shared application store.
        const string legacyKey = "legacy-customer-replay-key";
        var legacyId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "dictatia"."CustomerCreationOperations"
                ("Id", "ActorKind", "ActorId", "Operation", "IdempotencyKey", "RequestFingerprint",
                 "CustomerId", "TargetCustomerId", "AddressId", "CreatedAtUtc", "ExpiresAtUtc")
            SELECT {legacyId}, "ActorKind", "ActorId", "Operation", {legacyKey}, "RequestFingerprint",
                   "CustomerId", "TargetCustomerId", "AddressId", "CreatedAtUtc", "ExpiresAtUtc"
            FROM "dictatia"."CustomerCreationOperations" WHERE "IdempotencyKey" = 'concurrent-customer-key'
            """);
        using var legacyReplay = await SendCreateAsync(client, csrf, legacyKey, "Acme Concurrent");
        Assert.Equal(HttpStatusCode.OK, legacyReplay.StatusCode);
        Assert.Equal(ids[0], (await legacyReplay.Content.ReadFromJsonAsync<CustomerBody>())!.Id);
    }

    [Fact]
    public async Task Concurrent_distinct_keys_for_one_fiscal_identity_return_one_conflict()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var responses = await Task.WhenAll(
            SendCreateAsync(client, csrf, "fiscal-customer-key-1", "Acme Fiscal"),
            SendCreateAsync(client, csrf, "fiscal-customer-key-2", "Acme Fiscal"));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        Assert.Contains("customer_fiscal_identity_conflict", await responses.Single(response => response.StatusCode == HttpStatusCode.Conflict).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reusing_idempotency_key_with_different_payload_returns_conflict_without_mutating_original()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var key = "customer-payload-conflict-01";
        var first = await SendCreateAsync(client, await GetCsrfAsync(client), key, "Original Customer");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await SendCreateAsync(client, await GetCsrfAsync(client), key, "Changed Customer");
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("customer_idempotency_conflict", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Customers.CountAsync());
        Assert.Equal("Original Customer", (await db.Customers.SingleAsync()).LegalName);
        Assert.Equal(1, await db.CustomerCreationOperations.CountAsync(operation => operation.IdempotencyKey == key));
    }

    [Fact]
    public async Task Database_failure_rolls_back_customer_addresses_and_idempotency_operation()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        const string legalName = "Rollback Trigger";
        const string key = "customer-rollback-persistence-01";
        await ExecuteDatabaseCommandAsync(
            "ALTER TABLE \"dictatia\".\"Customers\" ADD CONSTRAINT \"CK_TestCustomerRollback\" CHECK (\"LegalName\" <> 'Rollback Trigger')");

        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
            {
                Content = JsonContent.Create(new
                {
                    legalName,
                    addresses = new[] { new { label = "Rollback office", addressLine1 = "Rollback street", isPrimary = true } }
                })
            };
            request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
            request.Headers.Add("Idempotency-Key", key);
            response = await client.SendAsync(request);
        }
        finally
        {
            await ExecuteDatabaseCommandAsync(
                "ALTER TABLE \"dictatia\".\"Customers\" DROP CONSTRAINT \"CK_TestCustomerRollback\"");
        }

        using (response)
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"code\":\"internal_error\"", problem, StringComparison.Ordinal);
            Assert.DoesNotContain("CK_TestCustomerRollback", problem, StringComparison.Ordinal);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(0, await db.Customers.CountAsync(customer => customer.LegalName == legalName));
        Assert.Equal(0, await db.CustomerAddresses.CountAsync(address => address.AddressLine1 == "Rollback street"));
        Assert.Equal(0, await db.CustomerCreationOperations.CountAsync(operation => operation.IdempotencyKey == key));
    }

    [Fact]
    public async Task Customer_schema_and_postgresql_extensions_are_installed_by_the_migration()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.True(await db.Database.CanConnectAsync());
        await using var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm') AND EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'unaccent')";
        Assert.True((bool)(await command.ExecuteScalarAsync())!);
        Assert.Contains(db.Model.FindEntityType(typeof(Dictatia.Api.Customers.Domain.Customer))!.GetIndexes(), index => index.IsUnique && index.GetDatabaseName() == "UX_Customers_FiscalIdentity");
    }

    [Fact]
    public async Task Customer_creation_accepts_100_initial_addresses_and_rejects_101_atomically()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        static object Address(int index) => new
        {
            label = $"Office {index}",
            addressLine1 = $"Street {index}",
            locality = "Madrid",
            countryCode = "ES",
            isPrimary = index == 1
        };

        var hundred = Enumerable.Range(1, 100).Select(Address).ToArray();
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = "One hundred address customer", addresses = hundred })
        })
        {
            request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
            request.Headers.Add("Idempotency-Key", "customer-address-limit-100");
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<CustomerBody>();
            Assert.NotNull(body);
            Assert.Equal(100, body!.Addresses.Length);
        }

        using var rejectedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = "One hundred one address customer", addresses = Enumerable.Range(1, 101).Select(Address).ToArray() })
        };
        rejectedRequest.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        rejectedRequest.Headers.Add("Idempotency-Key", "customer-address-limit-101");
        var rejected = await client.SendAsync(rejectedRequest);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Customers.CountAsync());
        Assert.Equal(100, await db.CustomerAddresses.CountAsync());
        Assert.False(await db.Customers.AnyAsync(customer => customer.LegalName == "One hundred one address customer"));
        Assert.False(await db.CustomerCreationOperations.AnyAsync(operation => operation.IdempotencyKey == "customer-address-limit-101"));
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
        var csrf = await GetCsrfAsync(client);
        var response = await PostAsync(client, "/api/v1/auth/bootstrap", csrf, new { email = "admin@example.com", displayName = "First Admin", password = "Password123!" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendCreateAsync(HttpClient client, string csrf, string key, string legalName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName, taxIdentifier = "12345678Z" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private async Task ExecuteDatabaseCommandAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id, CustomerAddressBody[] Addresses);
    private sealed record CustomerAddressBody(Guid Id, bool IsPrimary);
}
