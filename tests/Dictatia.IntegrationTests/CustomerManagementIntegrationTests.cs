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
        var created = await CreateAsync(client, "Address Filter Customer", null, "customer-filter-key-0001", new { label = "Madrid office", addressLine1 = "First street", locality = "Madrid", province = "Madrid", countryCode = "ES", isPrimary = true });
        var id = (await created.Content.ReadFromJsonAsync<CustomerBody>())!.Id;
        var etag = created.Headers.GetValues("ETag").Single();
        using var second = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{id}/addresses") { Content = JsonContent.Create(new { label = "Barcelona office", addressLine1 = "Second street", locality = "Barcelona", province = "Barcelona", countryCode = "ES", isPrimary = false }) };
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
        var created = await CreateAsync(client, "Editable Customer", null, "customer-edit-key-0001", new { label = "Main office", addressLine1 = "First street", isPrimary = true });
        var etag = created.Headers.GetValues("ETag").Single();
        var id = (await created.Content.ReadFromJsonAsync<CustomerBody>())!.Id;

        using var missing = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{id}") { Content = JsonContent.Create(new { tradeName = "Edited" }) };
        missing.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        missing.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(missing)).StatusCode);

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{id}") { Content = JsonContent.Create(new { tradeName = "Edited", taxIdentifier = "12345678Z" }) };
        patch.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.TryAddWithoutValidation("If-Match", etag);
        var updated = await client.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedBody = await updated.Content.ReadFromJsonAsync<CustomerBody>();
        var updatedAddresses = updatedBody?.Addresses ?? throw new Xunit.Sdk.XunitException("The customer PATCH response did not include addresses.");
        Assert.Single(updatedAddresses);
        Assert.Equal("12345678Z", updatedBody.TaxIdentifier);
        Assert.Equal("First Admin", updatedBody.CreatedByUserDisplayName);
        var newEtag = updated.Headers.GetValues("ETag").Single();
        Assert.NotEqual(etag, newEtag);

        using var stale = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{id}") { Content = JsonContent.Create(new { notes = "stale" }) };
        stale.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        stale.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        stale.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stale)).StatusCode);

        using var address = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{id}/addresses") { Content = JsonContent.Create(new { label = "Second office", addressLine1 = "Second street", isPrimary = true }) };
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

    [Fact]
    public async Task Address_mutations_preserve_multiple_addresses_and_primary_invariant()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var created = await CreateAsync(client, "Multiple Address Customer", null, "customer-addresses-key-01", new { label = "Head office", addressLine1 = "Initial street", locality = "Madrid", countryCode = "ES", isPrimary = true });
        var customer = (await created.Content.ReadFromJsonAsync<DetailedCustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();
        Assert.Single(customer.Addresses);
        Assert.True(customer.Addresses[0].IsPrimary);

        async Task<HttpResponseMessage> AddAddressAsync(string key, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.Id}/addresses") { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            request.Headers.Add("Idempotency-Key", key);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            etag = response.Headers.GetValues("ETag").Single();
            return response;
        }

        var secondResponse = await AddAddressAsync("address-multiple-key-01", new { label = "Warehouse", addressLine1 = "Second street", locality = "Barcelona", countryCode = "ES", isPrimary = false });
        var second = (await secondResponse.Content.ReadFromJsonAsync<DetailedAddressBody>())!;
        var thirdResponse = await AddAddressAsync("address-multiple-key-02", new { label = "Branch", addressLine1 = "Third street", locality = "Valencia", countryCode = "ES", isPrimary = false });
        var third = (await thirdResponse.Content.ReadFromJsonAsync<DetailedAddressBody>())!;

        using var promote = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/addresses/{third.Id}")
        {
            Content = JsonContent.Create(new { isPrimary = true })
        };
        promote.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        promote.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        promote.Headers.TryAddWithoutValidation("If-Match", etag);
        var promoted = await client.SendAsync(promote);
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        etag = promoted.Headers.GetValues("ETag").Single();

        var afterPromotion = await client.GetAsync($"/api/v1/customers/{customer.Id}");
        Assert.Equal(HttpStatusCode.OK, afterPromotion.StatusCode);
        var promotedCustomer = (await afterPromotion.Content.ReadFromJsonAsync<DetailedCustomerBody>())!;
        Assert.Equal(3, promotedCustomer.Addresses.Length);
        Assert.Single(promotedCustomer.Addresses, address => address.IsPrimary);
        Assert.Equal(third.Id, promotedCustomer.Addresses.Single(address => address.IsPrimary).Id);
        Assert.Contains(promotedCustomer.Addresses, address => address.Id == customer.Addresses[0].Id && address.AddressLine1 == "Initial street" && !address.IsPrimary);
        Assert.Contains(promotedCustomer.Addresses, address => address.Id == second.Id && address.AddressLine1 == "Second street" && !address.IsPrimary);

        using var deletePrimary = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}/addresses/{third.Id}");
        deletePrimary.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deletePrimary.Headers.TryAddWithoutValidation("If-Match", etag);
        var deleted = await client.SendAsync(deletePrimary);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        etag = deleted.Headers.GetValues("ETag").Single();

        var afterDelete = await client.GetAsync($"/api/v1/customers/{customer.Id}");
        Assert.Equal(HttpStatusCode.OK, afterDelete.StatusCode);
        var remaining = (await afterDelete.Content.ReadFromJsonAsync<DetailedCustomerBody>())!;
        Assert.Equal(2, remaining.Addresses.Length);
        Assert.DoesNotContain(remaining.Addresses, address => address.Id == third.Id);
        Assert.DoesNotContain(remaining.Addresses, address => address.IsPrimary);

        using var repeatedDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}/addresses/{third.Id}");
        repeatedDelete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        repeatedDelete.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(repeatedDelete)).StatusCode);
    }

    [Fact]
    public async Task Address_descriptive_fields_are_optional_and_whitespace_is_normalized()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var created = await CreateAsync(client, "Optional Address Customer", null, "customer-addresses-key-03");
        var customer = (await created.Content.ReadFromJsonAsync<DetailedCustomerBody>())!;
        var csrf = await GetCsrfAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.Id}/addresses")
        {
            Content = JsonContent.Create(new { label = "   ", addressLine1 = "   ", locality = "   ", countryCode = "ES", isPrimary = false })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.TryAddWithoutValidation("If-Match", created.Headers.GetValues("ETag").Single());
        request.Headers.Add("Idempotency-Key", "address-optional-key-01");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadAsStringAsync();
        Assert.Contains("label", problem, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("addressLine1", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Address_validation_persists_all_fields_and_only_optional_fields_can_be_cleared()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateAsync(client, "Address Validation Customer", null, "customer-address-validation-01");
        var customer = (await created.Content.ReadFromJsonAsync<DetailedCustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        var invalidBodies = new object?[]
        {
            new { addressLine1 = "Missing label" },
            new { label = "Missing line" },
            new { label = (string?)null, addressLine1 = "Null label" },
            new { label = "", addressLine1 = "Empty label" },
            new { label = "   ", addressLine1 = "Whitespace label" },
            new { label = "Too long label", addressLine1 = new string('x', 201) },
            new { label = new string('x', 81), addressLine1 = "Valid line" },
            new { label = "Valid label", addressLine1 = "Valid line", postalCode = new string('1', 33) }
        };
        for (var index = 0; index < invalidBodies.Length; index++)
        {
            using var invalid = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.Id}/addresses") { Content = JsonContent.Create(invalidBodies[index]) };
            invalid.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
            invalid.Headers.TryAddWithoutValidation("If-Match", etag);
            invalid.Headers.Add("Idempotency-Key", $"address-validation-invalid-{index:00}");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(invalid)).StatusCode);
        }

        using var createAddress = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.Id}/addresses")
        {
            Content = JsonContent.Create(new { label = "Main office", addressLine1 = "Main street" })
        };
        createAddress.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        createAddress.Headers.TryAddWithoutValidation("If-Match", etag);
        createAddress.Headers.Add("Idempotency-Key", "address-validation-valid-01");
        var createdAddress = await client.SendAsync(createAddress);
        Assert.Equal(HttpStatusCode.Created, createdAddress.StatusCode);
        var address = (await createdAddress.Content.ReadFromJsonAsync<DetailedAddressBody>())!;
        Assert.Equal("Main office", address.Label);
        Assert.Equal("Main street", address.AddressLine1);
        Assert.Equal("ES", address.CountryCode);
        etag = createdAddress.Headers.GetValues("ETag").Single();

        using var update = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/addresses/{address.Id}")
        {
            Content = JsonContent.Create(new { label = "Main office updated", addressLine1 = "Main street 2", addressLine2 = "Suite 4", addressLine3 = "Building B", locality = "Madrid", province = "Madrid", postalCode = "28001", countryCode = "FR", isPrimary = true })
        };
        update.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        update.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        update.Headers.TryAddWithoutValidation("If-Match", etag);
        var updated = await client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedAddress = (await updated.Content.ReadFromJsonAsync<DetailedAddressBody>())!;
        Assert.Equal("Building B", updatedAddress.AddressLine3);
        Assert.Equal("Madrid", updatedAddress.Locality);
        Assert.Equal("Madrid", updatedAddress.Province);
        Assert.Equal("28001", updatedAddress.PostalCode);
        Assert.Equal("FR", updatedAddress.CountryCode);
        etag = updated.Headers.GetValues("ETag").Single();

        using var clear = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/addresses/{address.Id}")
        {
            Content = JsonContent.Create(new { addressLine2 = (string?)null, addressLine3 = (string?)null, locality = (string?)null, province = (string?)null, postalCode = (string?)null, countryCode = (string?)null })
        };
        clear.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        clear.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        clear.Headers.TryAddWithoutValidation("If-Match", etag);
        var cleared = await client.SendAsync(clear);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var clearedAddress = (await cleared.Content.ReadFromJsonAsync<DetailedAddressBody>())!;
        Assert.Equal("Main office updated", clearedAddress.Label);
        Assert.Equal("Main street 2", clearedAddress.AddressLine1);
        Assert.Null(clearedAddress.AddressLine3);
        Assert.Null(clearedAddress.Locality);
        Assert.Equal("ES", clearedAddress.CountryCode);

        foreach (var patchBody in new object[] { new { label = (string?)null }, new { addressLine1 = "   " } })
        {
            using var invalidPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/addresses/{address.Id}") { Content = JsonContent.Create(patchBody) };
            invalidPatch.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
            invalidPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
            invalidPatch.Headers.TryAddWithoutValidation("If-Match", cleared.Headers.GetValues("ETag").Single());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(invalidPatch)).StatusCode);
        }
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
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customerId}/addresses") { Content = JsonContent.Create(new { label = "Replay office", addressLine1 = "Replay street", countryCode = "ES", isPrimary = true }) };
        request.Headers.Add("X-CSRF-TOKEN", csrf); request.Headers.TryAddWithoutValidation("If-Match", etag); request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) }; request.Headers.Add("X-CSRF-TOKEN", csrf); return await client.SendAsync(request);
    }

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id, CustomerAddressBody[]? Addresses = null, string? CreatedByUserDisplayName = null, string? TaxIdentifier = null);
    private sealed record CustomerAddressBody(Guid Id);
    private sealed record DetailedCustomerBody(Guid Id, DetailedAddressBody[] Addresses);
    private sealed record DetailedAddressBody(Guid Id, bool IsPrimary, string? Label, string? AddressLine1, string? AddressLine2, string? AddressLine3, string? PostalCode, string? Locality, string? Province, string? CountryCode);
    private sealed record CustomerListResponse(CustomerListItem[] Items, int Page, int PageSize, int Total);
    private sealed record CustomerListItem(Guid Id, string LegalName);
}
