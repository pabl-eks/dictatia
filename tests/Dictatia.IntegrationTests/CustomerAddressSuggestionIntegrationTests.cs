using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Customers.Infrastructure;
using Dictatia.Api.Identity.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CustomerAddressSuggestionIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Suggestions_require_active_cookie_csrf_or_customers_write_and_return_normalized_provider_data()
    {
        await postgres.ResetAsync();
        using var handler = new RecordingGeoapifyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"results":[{"formatted":"Calle de Alcala 1, 28014 Getafe, Community of Madrid, Spain","address_line1":"Calle de Alcala 1","address_line2":"28014 Getafe, Community of Madrid, Spain","postcode":"28014","city":"Getafe","state":"Community of Madrid","country":"Spain","country_code":"es","lat":40.4168005,"lon":-3.7037995},{"formatted":"Calle de Alcala 1, Floor 2, 28014 Getafe, Community of Madrid, Spain","address_line1":"Calle de Alcala 1","address_line2":"Floor 2, 28014 Getafe, Community of Madrid, Spain","postcode":"28014","city":"Getafe","state":"Community of Madrid","country":"Spain","country_code":"es","lat":40.417,"lon":-3.704}]}""", Encoding.UTF8, "application/json")
        });
        using var factory = CreateFactory(handler);
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await SendSuggestionAsync(admin, "Calle de Alcalá", "ES", csrf: null)).StatusCode);

        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendSuggestionAsync(admin, "Calle de Alcalá", "ES", csrf: null)).StatusCode);
        Assert.Empty(handler.Requests);

        using var readOnly = CreateBearerClient(factory, await CreateIntegrationCredentialAsync(admin,
            "address-suggestion-read-only", "customers.read", "address-suggestion-read-key-01"));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendSuggestionAsync(readOnly, "Calle de Alcalá", "ES", csrf: null)).StatusCode);
        Assert.Empty(handler.Requests);

        using var writer = CreateBearerClient(factory, await CreateIntegrationCredentialAsync(admin,
            "address-suggestion-writer", "customers.write", "address-suggestion-write-key-01"));
        using var response = await SendSuggestionAsync(writer, "Calle de Alcalá, Madrid", "ES", csrf: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var candidates = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, candidates.Length);
        var candidate = candidates[0];
        Assert.Equal("Calle de Alcala 1", candidate.GetProperty("addressLine1").GetString());
        Assert.Null(candidate.GetProperty("addressLine2").GetString());
        Assert.Equal("Getafe", candidate.GetProperty("locality").GetString());
        Assert.Equal("ES", candidate.GetProperty("countryCode").GetString());
        Assert.Equal(40.416801m, candidate.GetProperty("coordinates").GetProperty("latitude").GetDecimal());
        Assert.Equal("Floor 2", candidates[1].GetProperty("addressLine2").GetString());
        var responseText = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("fictional-geoapify-key", responseText, StringComparison.Ordinal);

        var outbound = Assert.Single(handler.Requests);
        Assert.Equal("GET", outbound.Method);
        Assert.Contains("text=Calle%20de%20Alcal%C3%A1%2C%20Madrid", outbound.Query, StringComparison.Ordinal);
        Assert.Contains("filter=countrycode%3Aes", outbound.Query, StringComparison.Ordinal);
        Assert.Contains("apiKey=fictional-geoapify-key", outbound.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("customer", outbound.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("notes", outbound.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Suggestions_bound_invalid_input_and_return_generic_provider_failure_without_leaking_details()
    {
        await postgres.ResetAsync();
        using var handler = new RecordingGeoapifyHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("upstream error body containing fictional-geoapify-key")
        });
        using var factory = CreateFactory(handler);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        using var invalid = await SendSuggestionAsync(client, "A", "ES", csrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Empty(handler.Requests);

        using var response = await SendSuggestionAsync(client, "Fictional Business Street", "ES", csrf);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadAsStringAsync();
        Assert.Contains("address_suggestions_unavailable", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("fictional-geoapify-key", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("upstream error body", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_provider_key_returns_a_safe_manual_fallback_without_network_access()
    {
        await postgres.ResetAsync();
        using var handler = new RecordingGeoapifyHandler(_ => throw new InvalidOperationException("Provider must not be called without a key."));
        using var factory = CreateFactory(handler, apiKey: string.Empty);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        using var response = await SendSuggestionAsync(client, "Fictional Road, Madrid", "ES", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("address_suggestions_unavailable", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    private WebApplicationFactory<Program> CreateFactory(RecordingGeoapifyHandler handler, string apiKey = "fictional-geoapify-key") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true",
                ["Geoapify:ApiKey"] = apiKey
            }));
            builder.ConfigureTestServices(services => services.AddHttpClient(GeoapifyAddressSuggestionProvider.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => handler));
        });

    private static async Task BootstrapAsync(HttpClient client)
    {
        using var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap",
            """{"email":"admin@example.com","displayName":"First Admin","password":"Password123!"}""",
            await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;

    private static async Task<string> CreateIntegrationCredentialAsync(
        HttpClient admin, string identifier, string permission, string key)
    {
        var body = JsonSerializer.Serialize(new
        {
            identifier,
            name = identifier,
            credentialName = identifier,
            permissions = new[] { permission },
            expiresInDays = 365
        });
        using var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations", body,
            await GetCsrfAsync(admin), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("secret").GetString()!;
    }

    private static HttpClient CreateBearerClient(WebApplicationFactory<Program> factory, string secret)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }

    private static Task<HttpResponseMessage> SendSuggestionAsync(HttpClient client, string text, string countryCode, string? csrf) =>
        SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers/address-suggestions",
            JsonSerializer.Serialize(new { text, countryCode }), csrf);

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client, HttpMethod method, string path, string json, string? csrf,
        params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    private sealed record CsrfTokenResponse(string Token);
    private sealed record OutboundRequest(string Method, string Query);

    private sealed class RecordingGeoapifyHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public List<OutboundRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new OutboundRequest(request.Method.Method, request.RequestUri?.Query ?? string.Empty));
            return Task.FromResult(responseFactory(request));
        }
    }
}
