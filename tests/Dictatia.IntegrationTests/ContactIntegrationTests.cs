using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class ContactIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Contacts_support_shared_crud_retries_repeated_names_and_customer_delete_protection()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customerResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            "{\"legalName\":\"Contact customer\",\"taxCountryCode\":\"ES\"}", csrf, ("Idempotency-Key", "contact-customer-0001"));
        Assert.Equal(HttpStatusCode.Created, customerResponse.StatusCode);
        var customer = (await customerResponse.Content.ReadFromJsonAsync<CustomerBody>())!;

        var first = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
            "{\"name\":\"  Alex   Garcia  \",\"role\":\"Manager\",\"email\":\"alex@example.com\"}", csrf,
            ("Idempotency-Key", "contact-create-0001"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstBody = (await first.Content.ReadFromJsonAsync<ContactBody>())!;
        Assert.Equal("Alex Garcia", firstBody.Name);
        var firstEtag = first.Headers.GetValues("ETag").Single();

        var replay = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
            "{\"email\":\"alex@example.com\",\"name\":\"Alex Garcia\",\"role\":\"Manager\"}", csrf,
            ("Idempotency-Key", "contact-create-0001"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(firstBody.Id, (await replay.Content.ReadFromJsonAsync<ContactBody>())!.Id);

        var second = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
            "{\"name\":\"Alex Garcia\"}", csrf, ("Idempotency-Key", "contact-create-0002"));
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        var list = await client.GetFromJsonAsync<ContactListBody>($"/api/v1/customers/{customer.Id}/contacts?page=1&pageSize=1&q=alex");
        Assert.Equal(2, list!.Total);
        Assert.Single(list.Items);

        var get = await client.GetAsync($"/api/v1/customers/{customer.Id}/contacts/{firstBody.Id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(firstEtag, get.Headers.GetValues("ETag").Single());

        var missingIfMatch = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/contacts/{firstBody.Id}",
            "{\"role\":\"Director\"}", csrf, ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionRequired, missingIfMatch.StatusCode);

        var patched = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/contacts/{firstBody.Id}",
            "{\"role\":\"Director\"}", csrf, ("If-Match", firstEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal("Director", (await patched.Content.ReadFromJsonAsync<ContactBody>())!.Role);
        var patchedEtag = patched.Headers.GetValues("ETag").Single();

        var customerDelete = await SendAsync(client, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}", csrf, ("If-Match", customerResponse.Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.Conflict, customerDelete.StatusCode);
        Assert.Contains("customer_has_contacts", await customerDelete.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}/contacts/{firstBody.Id}", csrf, ("If-Match", patchedEtag));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task Contact_bearer_scopes_are_independent_and_cookie_mutations_require_csrf()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customerResponse = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/customers", "{\"legalName\":\"Permission customer\",\"taxCountryCode\":\"ES\"}", csrf, ("Idempotency-Key", "contact-customer-0002"));
        var customer = (await customerResponse.Content.ReadFromJsonAsync<CustomerBody>())!;
        var readSecret = await CreateIntegrationCredentialAsync(admin, "contacts-read", "contacts.read", "contacts-read-0001");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync($"/api/v1/customers/{customer.Id}/contacts")).StatusCode);
        var deniedWrite = await SendJsonAsync(readClient, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts", "{\"name\":\"Denied\"}", null, ("Idempotency-Key", "contacts-read-write-01"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "contacts-write", "contacts.write", "contacts-write-0001");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var created = await SendJsonAsync(writeClient, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts", "{\"name\":\"Write integration\"}", null, ("Idempotency-Key", "contacts-write-create-01"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var writeContact = (await created.Content.ReadFromJsonAsync<ContactBody>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync($"/api/v1/customers/{customer.Id}/contacts/{writeContact.Id}")).StatusCode);

        var missingCsrf = await SendJsonAsync(admin, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts", "{\"name\":\"Missing CSRF\"}", null, ("Idempotency-Key", "contacts-csrf-0001"));
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
    }

    [Fact]
    public async Task Concurrent_contact_replays_create_one_contact()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customerResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            "{\"legalName\":\"Concurrent contact customer\",\"taxCountryCode\":\"ES\"}", csrf,
            ("Idempotency-Key", "contact-concurrent-customer-01"));
        var customer = (await customerResponse.Content.ReadFromJsonAsync<CustomerBody>())!;

        var responses = await Task.WhenAll(
            SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
                "{\"name\":\"Concurrent Contact\"}", csrf, ("Idempotency-Key", "contact-concurrent-create-01")),
            SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
                "{\"name\":\"Concurrent Contact\"}", csrf, ("Idempotency-Key", "contact-concurrent-create-01")));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(responses.Select(async response => (await response.Content.ReadFromJsonAsync<ContactBody>())!.Id));
        Assert.Equal(ids[0], ids[1]);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Contacts.CountAsync(contact => contact.CustomerId == customer.Id));
    }

    [Fact]
    public async Task Concurrent_contact_create_and_customer_delete_leave_no_orphan()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customerResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            "{\"legalName\":\"Contact race customer\",\"taxCountryCode\":\"ES\"}", csrf,
            ("Idempotency-Key", "contact-race-customer-01"));
        var customer = (await customerResponse.Content.ReadFromJsonAsync<CustomerBody>())!;
        var customerEtag = customerResponse.Headers.GetValues("ETag").Single();

        var createTask = SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
            "{\"name\":\"Race Contact\"}", csrf, ("Idempotency-Key", "contact-race-create-01"));
        var deleteTask = SendAsync(client, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}", csrf,
            ("If-Match", customerEtag));
        var create = await createTask;
        var delete = await deleteTask;

        Assert.True((create.StatusCode, delete.StatusCode) is
            (HttpStatusCode.Created, HttpStatusCode.Conflict) or
            (HttpStatusCode.NotFound, HttpStatusCode.NoContent));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var customerExists = await db.Customers.AnyAsync(item => item.Id == customer.Id);
        var contactCount = await db.Contacts.CountAsync(item => item.CustomerId == customer.Id);
        Assert.True(customerExists || contactCount == 0);
    }

    [Fact]
    public async Task Contacts_migration_has_restrictive_customer_fk_and_no_name_unique_index()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        await db.Database.MigrateAsync();
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var table = connection.CreateCommand();
        table.CommandText = "SELECT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'dictatia' AND table_name = 'Contacts')";
        Assert.True((bool)(await table.ExecuteScalarAsync())!);
        await using var constraint = connection.CreateCommand();
        constraint.CommandText = "SELECT delete_rule FROM information_schema.referential_constraints WHERE constraint_schema = 'dictatia' AND constraint_name = 'FK_Contacts_Customers_CustomerId'";
        var deleteRule = (string)(await constraint.ExecuteScalarAsync())!;
        Assert.True(deleteRule is "NO ACTION" or "RESTRICT");
        await using var unique = connection.CreateCommand();
        unique.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname = 'dictatia' AND tablename = 'Contacts' AND indexdef ILIKE '%UNIQUE%' AND indexdef ILIKE '%\"Name\"%')";
        Assert.False((bool)(await unique.ExecuteScalarAsync())!);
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
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap", "{\"email\":\"admin@example.com\",\"displayName\":\"First Admin\",\"password\":\"Password123!\"}", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations",
            $"{{\"identifier\":\"{identifier}\",\"name\":\"{identifier}\",\"credentialName\":\"{identifier}\",\"permissions\":[\"{permission}\"],\"expiresInDays\":365}}",
            await GetCsrfAsync(admin), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret!;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path, string json, string? csrf, params (string Name, string Value)[] headers)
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
        await SendJsonAsync(client, method, path, "{}", csrf, headers);

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id);
    private sealed record ContactBody(Guid Id, Guid CustomerId, string Name, string? Role, string? Email, string? Phone);
    private sealed record ContactListBody(ContactBody[] Items, int Page, int PageSize, int Total);
    private sealed record IntegrationCredentialSecretResponse(string Secret);
}
