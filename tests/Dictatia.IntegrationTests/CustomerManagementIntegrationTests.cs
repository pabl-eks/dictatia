using System.Net;
using System.Net.Http.Json;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CustomerManagementIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task List_search_is_accent_insensitive_and_stably_paginated()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        await CreateAsync(client, "Málaga Servicios", "12345678Z", "customer-list-key-0001");
        await CreateAsync(client, "Madrid Servicios", "12345679S", "customer-list-key-0002");

        var response = await client.GetAsync("/api/v1/customers?q=malaga&page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<CustomerListResponse>();
        Assert.NotNull(page);
        Assert.Equal(1, page!.Total);
        Assert.Single(page.Items);
        Assert.Equal("Málaga Servicios", page.Items[0].LegalName);
    }

    [Fact]
    public async Task Geographic_filters_apply_to_the_same_address()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateAsync(client, "Address Filter Customer", null, "customer-filter-key-0001", new { addressLine1 = "First street", locality = "Madrid", province = "Madrid", countryCode = "ES", isPrimary = true });
        var id = (await created.Content.ReadFromJsonAsync<CustomerBody>())!.Id;
        var etag = created.Headers.GetValues("ETag").Single();
        using var second = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{id}/addresses") { Content = JsonContent.Create(new { addressLine1 = "Second street", locality = "Barcelona", province = "Barcelona", countryCode = "ES", isPrimary = false }) };
        second.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        second.Headers.TryAddWithoutValidation("If-Match", etag);
        second.Headers.Add("Idempotency-Key", "address-filter-key-0001");
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(second)).StatusCode);

        var response = await client.GetAsync("/api/v1/customers?locality=Madrid&province=Barcelona&page=1&pageSize=25");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<CustomerListResponse>();
        Assert.NotNull(page);
        Assert.Equal(0, page!.Total);
    }

    [Fact]
    public async Task Patch_requires_parent_etag_and_address_mutations_invalidate_it()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateAsync(client, "Editable Customer", null, "customer-edit-key-0001", new { addressLine1 = "First street", isPrimary = true });
        var etag = created.Headers.GetValues("ETag").Single();
        var id = (await created.Content.ReadFromJsonAsync<CustomerBody>())!.Id;

        using var missing = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{id}") { Content = JsonContent.Create(new { tradeName = "Edited" }) };
        missing.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        missing.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(missing)).StatusCode);

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{id}") { Content = JsonContent.Create(new { tradeName = "Edited" }) };
        patch.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.TryAddWithoutValidation("If-Match", etag);
        var updated = await client.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedBody = await updated.Content.ReadFromJsonAsync<CustomerBody>();
        var updatedAddresses = updatedBody?.Addresses ?? throw new Xunit.Sdk.XunitException("The customer PATCH response did not include addresses.");
        Assert.Single(updatedAddresses);
        Assert.Equal("First Admin", updatedBody.CreatedByUserDisplayName);
        var newEtag = updated.Headers.GetValues("ETag").Single();
        Assert.NotEqual(etag, newEtag);

        using var stale = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{id}") { Content = JsonContent.Create(new { notes = "stale" }) };
        stale.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        stale.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        stale.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stale)).StatusCode);

        using var address = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{id}/addresses") { Content = JsonContent.Create(new { addressLine1 = "Second street", isPrimary = true }) };
        address.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        address.Headers.TryAddWithoutValidation("If-Match", newEtag);
        address.Headers.Add("Idempotency-Key", "address-edit-key-0001");
        var addressResponse = await client.SendAsync(address);
        Assert.Equal(HttpStatusCode.Created, addressResponse.StatusCode);
        Assert.NotEqual(newEtag, addressResponse.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Duplicate_check_is_advisory_and_excludes_requested_customer()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateAsync(client, "Acme North", null, "customer-duplicate-key-01");
        var id = (await created.Content.ReadFromJsonAsync<CustomerBody>())!.Id;
        var response = await client.GetAsync("/api/v1/customers/duplicate-check?legalName=Acme%20North");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(id.ToString(), await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var excluded = await client.GetAsync($"/api/v1/customers/duplicate-check?legalName=Acme%20North&excludeCustomerId={id}");
        Assert.DoesNotContain(id.ToString(), await excluded.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Concurrent_address_replay_with_one_actor_key_creates_one_address()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateAsync(client, "Address Replay Customer", null, "customer-address-key-01");
        var body = await created.Content.ReadFromJsonAsync<CustomerBody>();
        var csrf = await GetCsrfAsync(client);
        var key = "address-replay-key-0001";
        var responses = await Task.WhenAll(
            SendAddressCreateAsync(client, body!.Id, created.Headers.GetValues("ETag").Single(), csrf, key),
            SendAddressCreateAsync(client, body.Id, created.Headers.GetValues("ETag").Single(), csrf, key));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(responses.Select(async response => (await response.Content.ReadFromJsonAsync<CustomerAddressBody>())!.Id));
        Assert.Single(ids.Distinct());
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

    private static async Task<HttpResponseMessage> CreateAsync(HttpClient client, string legalName, string? taxIdentifier, string key, object? address = null)
    {
        var csrf = await GetCsrfAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers") { Content = JsonContent.Create(new { legalName, taxIdentifier, addresses = address is null ? Array.Empty<object>() : new[] { address } }) };
        request.Headers.Add("X-CSRF-TOKEN", csrf); request.Headers.Add("Idempotency-Key", key);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) => (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;
    private static async Task<HttpResponseMessage> SendAddressCreateAsync(HttpClient client, Guid customerId, string etag, string csrf, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customerId}/addresses") { Content = JsonContent.Create(new { addressLine1 = "Replay street", countryCode = "ES", isPrimary = true }) };
        request.Headers.Add("X-CSRF-TOKEN", csrf); request.Headers.TryAddWithoutValidation("If-Match", etag); request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) }; request.Headers.Add("X-CSRF-TOKEN", csrf); return await client.SendAsync(request);
    }

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id, CustomerAddressBody[]? Addresses = null, string? CreatedByUserDisplayName = null);
    private sealed record CustomerAddressBody(Guid Id);
    private sealed record CustomerListResponse(CustomerListItem[] Items, int Page, int PageSize, int Total);
    private sealed record CustomerListItem(Guid Id, string LegalName);
}
