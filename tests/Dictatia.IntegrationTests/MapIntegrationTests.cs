using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class MapIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Location_migration_preserves_existing_customer_address_and_activity_rows_without_backfill()
    {
        await postgres.ResetAsync();
        var options = new DbContextOptionsBuilder<DictatiaDbContext>().UseNpgsql(postgres.Container.GetConnectionString()).Options;
        await using var db = new DictatiaDbContext(options);
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261113160000_AiJobResultWarnings");

        var userId = Guid.NewGuid();
        db.Users.Add(new ApplicationUser
        {
            Id = userId,
            UserName = "legacy-map@example.com",
            NormalizedUserName = "LEGACY-MAP@EXAMPLE.COM",
            Email = "legacy-map@example.com",
            NormalizedEmail = "LEGACY-MAP@EXAMPLE.COM",
            DisplayName = "Legacy map actor",
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString()
        });
        await db.SaveChangesAsync();

        var customerId = Guid.NewGuid();
        var addressId = Guid.NewGuid();
        var activityId = Guid.NewGuid();
        var startsAtUtc = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "dictatia"."Customers"
                ("Id","LegalName","TradeName","TaxIdentifier","TaxCountryCode","NormalizedLegalName","NormalizedTaxIdentifier","Email","Phone","Website","Notes","IsActive","CreatedAtUtc","UpdatedAtUtc","CreatedByUserId","CreatedByIntegrationId","UpdatedByUserId","UpdatedByIntegrationId","ConcurrencyToken","SearchLegalName","SearchTradeName")
            VALUES ({customerId},{"Legacy map customer"},NULL,NULL,{"ES"},{"LEGACY MAP CUSTOMER"},NULL,NULL,NULL,NULL,NULL,TRUE,{startsAtUtc},{startsAtUtc},{userId},NULL,{userId},NULL,{Guid.NewGuid()},{"LEGACY MAP CUSTOMER"},NULL)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "dictatia"."CustomerAddresses"
                ("Id","CustomerId","Label","AddressLine1","AddressLine2","AddressLine3","PostalCode","Locality","Province","CountryCode","IsPrimary","CreatedAtUtc","UpdatedAtUtc","CreatedByUserId","CreatedByIntegrationId","UpdatedByUserId","UpdatedByIntegrationId")
            VALUES ({addressId},{customerId},{"Legacy office"},{"1 Legacy Street"},NULL,NULL,NULL,{"Madrid"},NULL,{"ES"},TRUE,{startsAtUtc},{startsAtUtc},{userId},NULL,{userId},NULL)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "dictatia"."Activities"
                ("Id","CustomerId","Title","Type","Status","CreationOrigin","StartsAtUtc","EndsAtUtc","Notes","Summary","Location","ResponsibleUserId","CreatedAtUtc","UpdatedAtUtc","CreatedByUserId","CreatedByIntegrationId","UpdatedByUserId","UpdatedByIntegrationId","ConcurrencyToken")
            VALUES ({activityId},{customerId},{"Legacy completed visit"},{"VISIT"},{"COMPLETED"},{"STANDARD"},{startsAtUtc},NULL,NULL,{"Legacy summary"},NULL,NULL,{startsAtUtc},{startsAtUtc},{userId},NULL,{userId},NULL,{Guid.NewGuid()})
            """);

        await migrator.MigrateAsync();

        var savedCustomer = await db.Customers.SingleAsync(customer => customer.Id == customerId);
        var savedAddress = await db.CustomerAddresses.SingleAsync(address => address.Id == addressId);
        var savedActivity = await db.Activities.SingleAsync(activity => activity.Id == activityId);
        Assert.Equal("Legacy map customer", savedCustomer.LegalName);
        Assert.Equal("1 Legacy Street", savedAddress.AddressLine1);
        Assert.Null(savedAddress.Latitude);
        Assert.Null(savedAddress.Longitude);
        Assert.Equal("Legacy completed visit", savedActivity.Title);
        Assert.Equal("Legacy summary", savedActivity.Summary);
        Assert.Null(savedActivity.Latitude);
        Assert.Null(savedActivity.Longitude);
    }

    [Fact]
    public async Task Coordinates_persist_round_and_drive_bounded_customer_and_visit_map_reads()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var partialCoordinates = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Invalid partial coordinate customer","addresses":[{"label":"Office","addressLine1":"1 Example Road","coordinates":{"latitude":40}}]}""",
            csrf, ("Idempotency-Key", "map-customer-invalid-0001"));
        Assert.Equal(HttpStatusCode.BadRequest, partialCoordinates.StatusCode);
        var outOfRangeCustomerCoordinates = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Invalid range coordinate customer","addresses":[{"label":"Office","addressLine1":"1 Example Road","coordinates":{"latitude":90.000001,"longitude":0}}]}""",
            csrf, ("Idempotency-Key", "map-customer-invalid-0002"));
        Assert.True(outOfRangeCustomerCoordinates.StatusCode == HttpStatusCode.UnprocessableEntity,
            $"Out-of-range Customer coordinates were not reported as validation errors: {(int)outOfRangeCustomerCoordinates.StatusCode} {await outOfRangeCustomerCoordinates.Content.ReadAsStringAsync()}");

        var customerResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Fictional Map Customer","addresses":[{"label":"Office","addressLine1":"1 Example Road","isPrimary":true,"coordinates":{"latitude":40.4168005,"longitude":-3.7037995}}]}""",
            csrf, ("Idempotency-Key", "map-customer-create-0001"));
        Assert.True(customerResponse.StatusCode == HttpStatusCode.Created,
            $"Customer creation failed: {(int)customerResponse.StatusCode} {await customerResponse.Content.ReadAsStringAsync()}");
        var customer = await customerResponse.Content.ReadFromJsonAsync<CustomerResponse>();
        Assert.NotNull(customer);
        var address = Assert.Single(customer!.Addresses);
        Assert.Equal(40.416801m, address.Coordinates!.Latitude);
        Assert.Equal(-3.703800m, address.Coordinates.Longitude);
        await AssertAddressCoordinatePairCheckAsync(address.Id);
        var customerEtag = customerResponse.Headers.GetValues("ETag").Single();

        var preserved = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/addresses/{address.Id}", "{\"locality\":\"Madrid\"}", csrf,
            ("Content-Type", "application/merge-patch+json"), ("If-Match", customerEtag));
        Assert.Equal(HttpStatusCode.OK, preserved.StatusCode);
        var preservedAddress = await preserved.Content.ReadFromJsonAsync<CustomerAddressResponse>();
        Assert.Equal(address.Coordinates, preservedAddress!.Coordinates);

        var invalidActivityCoordinates = await SendJsonAsync(client, HttpMethod.Post,
            $"/api/v1/customers/{customer.Id}/activities",
            """{"title":"Invalid partial coordinate activity","type":"VISIT","startsAtUtc":"2026-11-17T10:00:00Z","coordinates":{"latitude":40}}""",
            csrf, ("Idempotency-Key", "map-activity-invalid-0001"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidActivityCoordinates.StatusCode);
        var outOfRangeActivityCoordinates = await SendJsonAsync(client, HttpMethod.Post,
            $"/api/v1/customers/{customer.Id}/activities",
            """{"title":"Invalid range coordinate activity","type":"VISIT","startsAtUtc":"2026-11-17T10:00:00Z","coordinates":{"latitude":91,"longitude":0}}""",
            csrf, ("Idempotency-Key", "map-activity-invalid-0002"));
        Assert.True(outOfRangeActivityCoordinates.StatusCode == HttpStatusCode.UnprocessableEntity,
            $"Out-of-range Activity coordinates were not reported as validation errors: {(int)outOfRangeActivityCoordinates.StatusCode} {await outOfRangeActivityCoordinates.Content.ReadAsStringAsync()}");

        var activityResponse = await SendJsonAsync(client, HttpMethod.Post,
            $"/api/v1/customers/{customer.Id}/activities",
            """{"title":"Fictional onsite visit","type":"VISIT","status":"COMPLETED","startsAtUtc":"2026-11-17T10:00:00Z","summary":"Private summary must not be projected","notes":"Private notes must not be projected","coordinates":{"latitude":40.417,"longitude":-3.704}}""",
            csrf, ("Idempotency-Key", "map-activity-create-0001"));
        Assert.Equal(HttpStatusCode.Created, activityResponse.StatusCode);
        var activity = await activityResponse.Content.ReadFromJsonAsync<ActivityResponse>();
        Assert.NotNull(activity);
        Assert.Equal(new CoordinatesResponse(40.417000m, -3.704000m), activity!.Coordinates);
        await AssertActivityCoordinatePairCheckAsync(activity.Id);

        var customerMap = await client.GetAsync("/api/v1/maps/customers?west=-4&south=40&east=-3&north=41&limit=10");
        Assert.Equal(HttpStatusCode.OK, customerMap.StatusCode);
        Assert.Equal("no-store", customerMap.Headers.CacheControl?.ToString());
        using var customerMapJson = JsonDocument.Parse(await customerMap.Content.ReadAsStringAsync());
        var addressMarker = Assert.Single(customerMapJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(customer.Id, addressMarker.GetProperty("customerId").GetGuid());
        Assert.Equal(40.416801m, addressMarker.GetProperty("coordinates").GetProperty("latitude").GetDecimal());

        var visits = await client.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-11-17T00%3A00%3A00Z&toUtc=2026-11-18T00%3A00%3A00Z&limit=10");
        Assert.Equal(HttpStatusCode.OK, visits.StatusCode);
        var visitsText = await visits.Content.ReadAsStringAsync();
        Assert.Contains(activity.Id.ToString(), visitsText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(customer.LegalName, visitsText, StringComparison.Ordinal);
        Assert.DoesNotContain("Private summary", visitsText, StringComparison.Ordinal);
        Assert.DoesNotContain("Private notes", visitsText, StringComparison.Ordinal);

        var activityEtag = activityResponse.Headers.GetValues("ETag").Single();
        var preserveActivityCoordinates = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}", "{\"summary\":\"Edited summary\"}", csrf,
            ("Content-Type", "application/merge-patch+json"), ("If-Match", activityEtag));
        Assert.Equal(HttpStatusCode.OK, preserveActivityCoordinates.StatusCode);
        Assert.Equal(activity.Coordinates, (await preserveActivityCoordinates.Content.ReadFromJsonAsync<ActivityResponse>())!.Coordinates);
        var stalePatch = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/addresses/{address.Id}", "{\"coordinates\":null}", csrf,
            ("Content-Type", "application/merge-patch+json"), ("If-Match", customerEtag));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stalePatch.StatusCode);
        var clearPatch = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/addresses/{address.Id}", "{\"coordinates\":null}", csrf,
            ("Content-Type", "application/merge-patch+json"), ("If-Match", preserved.Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.OK, clearPatch.StatusCode);
        Assert.Null((await clearPatch.Content.ReadFromJsonAsync<CustomerAddressResponse>())!.Coordinates);
        var customersWithoutCoordinates = await client.GetAsync("/api/v1/maps/customers?west=-4&south=40&east=-3&north=41&limit=10");
        using var customersWithoutCoordinatesJson = JsonDocument.Parse(await customersWithoutCoordinates.Content.ReadAsStringAsync());
        Assert.Empty(customersWithoutCoordinatesJson.RootElement.GetProperty("items").EnumerateArray());
        var visitsAfterAddressClear = await client.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-11-17T00%3A00%3A00Z&toUtc=2026-11-18T00%3A00%3A00Z&limit=10");
        using var visitsAfterAddressClearJson = JsonDocument.Parse(await visitsAfterAddressClear.Content.ReadAsStringAsync());
        Assert.Single(visitsAfterAddressClearJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(activity.Id, visitsAfterAddressClearJson.RootElement.GetProperty("items")[0].GetProperty("activityId").GetGuid());

        var clearActivityCoordinates = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}", "{\"coordinates\":null}", csrf,
            ("Content-Type", "application/merge-patch+json"), ("If-Match", preserveActivityCoordinates.Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.OK, clearActivityCoordinates.StatusCode);
        Assert.Null((await clearActivityCoordinates.Content.ReadFromJsonAsync<ActivityResponse>())!.Coordinates);
    }

    [Fact]
    public async Task Customer_map_and_extent_use_only_the_primary_address()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var create = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Primary Address Map Customer","addresses":[{"label":"Main office","addressLine1":"1 Primary Street","isPrimary":true,"coordinates":{"latitude":40.4,"longitude":-3.7}},{"label":"Warehouse","addressLine1":"2 Secondary Street","isPrimary":false,"coordinates":{"latitude":41.1,"longitude":-4.2}}]}""",
            csrf, ("Idempotency-Key", "map-primary-address-create-0001"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var customerJson = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var customerId = customerJson.RootElement.GetProperty("id").GetGuid();
        var primaryAddress = Assert.Single(customerJson.RootElement.GetProperty("addresses").EnumerateArray(),
            address => address.GetProperty("isPrimary").GetBoolean());
        var primaryAddressId = primaryAddress.GetProperty("id").GetGuid();

        var mapResponse = await client.GetAsync("/api/v1/maps/customers?west=-5&south=39&east=-3&north=42");
        Assert.Equal(HttpStatusCode.OK, mapResponse.StatusCode);
        using var mapJson = JsonDocument.Parse(await mapResponse.Content.ReadAsStringAsync());
        var marker = Assert.Single(mapJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(customerId, marker.GetProperty("customerId").GetGuid());
        Assert.Equal(primaryAddressId, marker.GetProperty("addressId").GetGuid());
        Assert.Equal(40.4m, marker.GetProperty("coordinates").GetProperty("latitude").GetDecimal());

        var extentResponse = await client.GetAsync($"/api/v1/maps/customers/extent?customerId={customerId:D}&isActive=true");
        Assert.Equal(HttpStatusCode.OK, extentResponse.StatusCode);
        Assert.Equal("no-store", extentResponse.Headers.CacheControl?.ToString());
        using var extentJson = JsonDocument.Parse(await extentResponse.Content.ReadAsStringAsync());
        var bounds = extentJson.RootElement.GetProperty("bounds");
        Assert.Equal(40.4m, bounds.GetProperty("southWest").GetProperty("latitude").GetDecimal());
        Assert.Equal(-3.7m, bounds.GetProperty("southWest").GetProperty("longitude").GetDecimal());
        Assert.Equal(40.4m, bounds.GetProperty("northEast").GetProperty("latitude").GetDecimal());
        Assert.Equal(-3.7m, bounds.GetProperty("northEast").GetProperty("longitude").GetDecimal());
    }

    [Fact]
    public async Task Map_reads_require_independent_scopes_and_cursors_are_bound_to_viewport()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Cursor Map Customer","addresses":[{"label":"Office One","addressLine1":"1 Example Road","isPrimary":true,"coordinates":{"latitude":40.4,"longitude":-3.7}},{"label":"Office Two","addressLine1":"2 Example Road","coordinates":{"latitude":40.5,"longitude":-3.8}},{"label":"Dateline office","addressLine1":"3 Example Road","coordinates":{"latitude":40,"longitude":179.5}}]}""",
            csrf, ("Idempotency-Key", "map-customer-create-0002"));
        Assert.True(customer.StatusCode == HttpStatusCode.Created,
            $"Customer creation failed: {(int)customer.StatusCode} {await customer.Content.ReadAsStringAsync()}");
        var secondCustomer = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Second Cursor Map Customer","addresses":[{"label":"Primary office","addressLine1":"4 Example Road","isPrimary":true,"coordinates":{"latitude":40.5,"longitude":-3.8}}]}""",
            csrf, ("Idempotency-Key", "map-customer-create-0003"));
        Assert.Equal(HttpStatusCode.Created, secondCustomer.StatusCode);
        var datelineCustomer = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/customers",
            """{"legalName":"Dateline Map Customer","addresses":[{"label":"Primary office","addressLine1":"5 Example Road","isPrimary":true,"coordinates":{"latitude":40,"longitude":179.5}}]}""",
            csrf, ("Idempotency-Key", "map-customer-create-0004"));
        Assert.Equal(HttpStatusCode.Created, datelineCustomer.StatusCode);

        var antimeridian = await admin.GetAsync("/api/v1/maps/customers?west=170&south=30&east=-170&north=50&limit=10");
        Assert.Equal(HttpStatusCode.OK, antimeridian.StatusCode);
        using var antimeridianJson = JsonDocument.Parse(await antimeridian.Content.ReadAsStringAsync());
        Assert.Contains(antimeridianJson.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("coordinates").GetProperty("longitude").GetDecimal() == 179.5m);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/v1/maps/customers?west=-4&south=40&east=-3&north=41")).StatusCode);

        var firstPage = await admin.GetAsync("/api/v1/maps/customers?west=-4&south=40&east=-3&north=41&limit=1");
        Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
        using var firstJson = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync());
        Assert.True(firstJson.RootElement.GetProperty("hasMore").GetBoolean());
        var firstId = firstJson.RootElement.GetProperty("items")[0].GetProperty("addressId").GetGuid();
        var cursor = firstJson.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor));

        var secondPage = await admin.GetAsync($"/api/v1/maps/customers?west=-4&south=40&east=-3&north=41&limit=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
        using var secondJson = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
        Assert.NotEqual(firstId, secondJson.RootElement.GetProperty("items")[0].GetProperty("addressId").GetGuid());

        var mismatched = await admin.GetAsync($"/api/v1/maps/customers?west=-5&south=40&east=-3&north=41&limit=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatched.StatusCode);

        var customerReadSecret = await CreateIntegrationCredentialAsync(admin, "map-customer-read", ["customers.read"], "map-credential-customer-001");
        var activityReadOnlySecret = await CreateIntegrationCredentialAsync(admin, "map-activity-read", ["activities.read"], "map-credential-activity-001");
        var combinedReadSecret = await CreateIntegrationCredentialAsync(admin, "map-combined-read", ["activities.read", "customers.read"], "map-credential-combined-001");
        using var customerRead = CreateBearerClient(factory, customerReadSecret);
        using var activityReadOnly = CreateBearerClient(factory, activityReadOnlySecret);
        using var combinedRead = CreateBearerClient(factory, combinedReadSecret);

        Assert.Equal(HttpStatusCode.OK,
            (await customerRead.GetAsync("/api/v1/maps/customers?west=-4&south=40&east=-3&north=41")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await customerRead.GetAsync("/api/v1/maps/customers/extent")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await activityReadOnly.GetAsync("/api/v1/maps/customers/extent")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await customerRead.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-11-17T00%3A00%3A00Z&toUtc=2026-11-18T00%3A00%3A00Z")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await activityReadOnly.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-11-17T00%3A00%3A00Z&toUtc=2026-11-18T00%3A00%3A00Z")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await combinedRead.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-11-17T00%3A00%3A00Z&toUtc=2026-11-18T00%3A00%3A00Z")).StatusCode);
    }

    [Fact]
    public async Task Map_validation_accepts_antimeridian_but_rejects_bad_bounds_and_oversized_visit_ranges()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        Assert.Equal(HttpStatusCode.OK,
            (await client.GetAsync("/api/v1/maps/customers?west=170&south=-20&east=-170&north=20")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.GetAsync("/api/v1/maps/customers?west=10&south=-20&east=10&north=20")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-01-01T00%3A00%3A00Z&toUtc=2026-04-10T00%3A00%3A00Z")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.GetAsync("/api/v1/maps/visits?west=-4&south=40&east=-3&north=41&fromUtc=2026-01-01T00%3A00%3A00&toUtc=2026-01-02T00%3A00%3A00Z")).StatusCode);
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

    private static HttpClient CreateBearerClient(WebApplicationFactory<Program> factory, string secret)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap",
            "{\"email\":\"admin@example.com\",\"displayName\":\"First Admin\",\"password\":\"Password123!\"}", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier,
        IReadOnlyList<string> permissions, string key)
    {
        var json = JsonSerializer.Serialize(new
        {
            identifier,
            name = identifier,
            credentialName = identifier,
            permissions,
            expiresInDays = 365
        });
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations", json,
            await GetCsrfAsync(admin), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret!;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path,
        string json, string? csrf, params (string Name, string Value)[] headers)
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

    private async Task AssertAddressCoordinatePairCheckAsync(Guid addressId)
    {
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE \"dictatia\".\"CustomerAddresses\" SET \"Longitude\" = NULL WHERE \"Id\" = @addressId";
        command.Parameters.AddWithValue("addressId", addressId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        await transaction.RollbackAsync();
    }

    private async Task AssertActivityCoordinatePairCheckAsync(Guid activityId)
    {
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE \"dictatia\".\"Activities\" SET \"Longitude\" = NULL WHERE \"Id\" = @activityId";
        command.Parameters.AddWithValue("activityId", activityId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        await transaction.RollbackAsync();
    }

    private sealed record CsrfTokenResponse(string Token);
    private sealed record CoordinatesResponse(decimal Latitude, decimal Longitude);
    private sealed record CustomerAddressResponse(Guid Id, CoordinatesResponse? Coordinates);
    private sealed record CustomerResponse(Guid Id, string LegalName, CustomerAddressResponse[] Addresses);
    private sealed record ActivityResponse(Guid Id, CoordinatesResponse? Coordinates);
    private sealed record IntegrationCredentialSecretResponse(string? Secret);
}
