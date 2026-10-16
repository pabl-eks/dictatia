using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.PostgreSql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class PostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("dictatia_test")
        .WithUsername("dictatia_test")
        .WithPassword("dictatia_test_password")
        .Build();

    public Task InitializeAsync() => Container.StartAsync();

    public async Task DisposeAsync() => await Container.DisposeAsync();
}

public sealed class HealthAndProblemDetailsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Liveness_is_healthy_without_database_access()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", (await response.Content.ReadFromJsonAsync<HealthPayload>())?.Status);
    }

    [Fact]
    public async Task Readiness_is_healthy_against_a_real_postgresql_container()
    {
        using var factory = CreateFactory(postgres.Container.GetConnectionString());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", (await response.Content.ReadFromJsonAsync<HealthPayload>())?.Status);
    }

    [Fact]
    public async Task Readiness_is_unhealthy_without_postgresql_and_does_not_leak_connection_details()
    {
        const string connectionString = "Host=127.0.0.1;Port=1;Database=private_db;Username=private_user;Password=private_password";
        using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Unhealthy", body, StringComparison.Ordinal);
        Assert.DoesNotContain("private_password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("connectionstring", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Missing_api_route_returns_rfc9457_problem_details()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/not-implemented");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("http_error", body, StringComparison.Ordinal);
        Assert.Contains("correlationId", body, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private_password", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Internal_error_returns_sanitized_rfc9457_problem_details()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/__test__/throw");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("internal_error", body, StringComparison.Ordinal);
        Assert.DoesNotContain("test-internal-detail", body, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Generated_openapi_document_is_available()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Dictatia API", body, StringComparison.Ordinal);
        Assert.Contains("/health/live", body, StringComparison.Ordinal);
        Assert.Contains("/health/ready", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/bootstrap", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/csrf", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/admin/invitations", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/invitations/otp/request", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/invitations/accept", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/customers", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/commercial-groups", body, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.StartsWith("3.1.", root.GetProperty("openapi").GetString());
        var paths = root.GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/api/v1/customers",
                     "/api/v1/customers/{customerId}",
                     "/api/v1/customers/{customerId}/addresses",
                     "/api/v1/customers/{customerId}/contacts",
                     "/api/v1/customers/{customerId}/contacts/{contactId}",
                     "/api/v1/commercial-groups",
                     "/api/v1/commercial-groups/{groupId}",
                     "/api/v1/admin/integrations",
                     "/api/v1/admin/integrations/{integrationId}/credentials"
                 })
        {
            Assert.True(paths.TryGetProperty(path, out _), $"Runtime OpenAPI is missing {path}.");
        }

        Assert.True(paths.GetProperty("/api/v1/customers").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/customers/{customerId}/addresses").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/admin/integrations").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/admin/integrations/{integrationId}/credentials").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/commercial-groups").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/commercial-groups/{groupId}").GetProperty("delete").GetProperty("responses").TryGetProperty("429", out _));

        var commercialGroupCollection = paths.GetProperty("/api/v1/commercial-groups");
        Assert.Equal("listCommercialGroups", commercialGroupCollection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createCommercialGroup", commercialGroupCollection.GetProperty("post").GetProperty("operationId").GetString());
        foreach (var status in new[] { "200", "401", "403", "422", "429" })
            Assert.True(commercialGroupCollection.GetProperty("get").GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing GET /api/v1/commercial-groups response {status}.");
        foreach (var status in new[] { "200", "201", "400", "401", "403", "409", "413", "422", "429" })
            Assert.True(commercialGroupCollection.GetProperty("post").GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing POST /api/v1/commercial-groups response {status}.");

        var commercialGroupDetail = paths.GetProperty("/api/v1/commercial-groups/{groupId}");
        Assert.Equal("getCommercialGroup", commercialGroupDetail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("updateCommercialGroup", commercialGroupDetail.GetProperty("patch").GetProperty("operationId").GetString());
        Assert.Equal("deleteCommercialGroup", commercialGroupDetail.GetProperty("delete").GetProperty("operationId").GetString());
        foreach (var status in new[] { "204", "401", "403", "404", "409", "412", "428", "429" })
            Assert.True(commercialGroupDetail.GetProperty("delete").GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing DELETE /api/v1/commercial-groups/{{groupId}} response {status}.");

        static void AssertHeader(JsonElement operation, string status, string name) =>
            Assert.True(operation.GetProperty("responses").GetProperty(status).GetProperty("headers").TryGetProperty(name, out _),
                $"Runtime OpenAPI is missing response header {name} for status {status}.");
        static void AssertParameter(JsonElement operation, string name) =>
            Assert.Contains(operation.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == name);
        static void AssertCookieAndBearerSecurity(JsonElement operation)
        {
            var alternatives = operation.GetProperty("security").EnumerateArray().ToArray();
            Assert.Contains(alternatives, alternative => alternative.TryGetProperty("cookieAuth", out _));
            Assert.Contains(alternatives, alternative => alternative.TryGetProperty("bearerAuth", out _));
        }

        var groupCreate = commercialGroupCollection.GetProperty("post");
        AssertParameter(groupCreate, "X-CSRF-TOKEN");
        AssertParameter(groupCreate, "Idempotency-Key");
        AssertHeader(groupCreate, "201", "Location");
        AssertHeader(groupCreate, "201", "ETag");
        AssertHeader(groupCreate, "200", "Location");
        AssertHeader(groupCreate, "200", "ETag");
        AssertCookieAndBearerSecurity(commercialGroupCollection.GetProperty("get"));
        AssertCookieAndBearerSecurity(groupCreate);

        var groupGet = commercialGroupDetail.GetProperty("get");
        var groupPatch = commercialGroupDetail.GetProperty("patch");
        AssertHeader(groupGet, "200", "ETag");
        AssertParameter(groupPatch, "X-CSRF-TOKEN");
        AssertParameter(groupPatch, "If-Match");
        Assert.True(groupPatch.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/merge-patch+json", out _));
        AssertHeader(groupPatch, "200", "ETag");
        AssertCookieAndBearerSecurity(groupPatch);
        var groupDelete = commercialGroupDetail.GetProperty("delete");
        AssertParameter(groupDelete, "X-CSRF-TOKEN");
        AssertParameter(groupDelete, "If-Match");
        AssertCookieAndBearerSecurity(groupDelete);

        var contactCollection = paths.GetProperty("/api/v1/customers/{customerId}/contacts");
        Assert.Equal("listCustomerContacts", contactCollection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createCustomerContact", contactCollection.GetProperty("post").GetProperty("operationId").GetString());
        AssertParameter(contactCollection.GetProperty("get"), "q");
        AssertParameter(contactCollection.GetProperty("get"), "page");
        AssertParameter(contactCollection.GetProperty("get"), "pageSize");
        AssertParameter(contactCollection.GetProperty("post"), "X-CSRF-TOKEN");
        AssertParameter(contactCollection.GetProperty("post"), "Idempotency-Key");
        AssertHeader(contactCollection.GetProperty("post"), "201", "Location");
        AssertHeader(contactCollection.GetProperty("post"), "201", "ETag");
        AssertCookieAndBearerSecurity(contactCollection.GetProperty("get"));
        AssertCookieAndBearerSecurity(contactCollection.GetProperty("post"));

        var contactDetail = paths.GetProperty("/api/v1/customers/{customerId}/contacts/{contactId}");
        Assert.Equal("getCustomerContact", contactDetail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("updateCustomerContact", contactDetail.GetProperty("patch").GetProperty("operationId").GetString());
        Assert.Equal("deleteCustomerContact", contactDetail.GetProperty("delete").GetProperty("operationId").GetString());
        AssertHeader(contactDetail.GetProperty("get"), "200", "ETag");
        AssertParameter(contactDetail.GetProperty("patch"), "X-CSRF-TOKEN");
        AssertParameter(contactDetail.GetProperty("patch"), "If-Match");
        AssertParameter(contactDetail.GetProperty("delete"), "X-CSRF-TOKEN");
        AssertParameter(contactDetail.GetProperty("delete"), "If-Match");
        AssertCookieAndBearerSecurity(contactDetail.GetProperty("patch"));
        AssertCookieAndBearerSecurity(contactDetail.GetProperty("delete"));

        var customers = paths.GetProperty("/api/v1/customers");
        var customerList = customers.GetProperty("get");
        AssertParameter(customerList, "groupId");
        AssertParameter(customerList, "withoutGroup");
        AssertCookieAndBearerSecurity(customerList);
        var customerPatch = paths.GetProperty("/api/v1/customers/{customerId}").GetProperty("patch");
        AssertParameter(customerPatch, "X-CSRF-TOKEN");
        AssertParameter(customerPatch, "If-Match");
        Assert.True(customerPatch.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/merge-patch+json", out _));
        AssertHeader(customerPatch, "200", "ETag");
        var customerSchemaReference = customerPatch.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.NotNull(customerSchemaReference);
        var customerSchema = root.GetProperty("components").GetProperty("schemas").GetProperty(customerSchemaReference!.Split('/').Last());
        Assert.True(customerSchema.GetProperty("properties").TryGetProperty("commercialGroupId", out _));
    }

    private static WebApplicationFactory<Program> CreateFactory(string connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Postgres"] = connectionString,
                    ["Database:ApplyMigrations"] = "false"
                }));
        });

    private sealed record HealthPayload(string Status);
}
