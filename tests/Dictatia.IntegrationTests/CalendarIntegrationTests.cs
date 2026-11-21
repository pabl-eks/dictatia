using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CalendarIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Calendar_returns_due_commitments_in_date_only_pages_and_excludes_undated_and_upper_boundary_items()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf);
        var assignedUserId = await GetUserIdAsync(factory, "calendar-admin@example.com");
        var first = await CreateCommitmentAsync(client, csrf, customer.Id, assignedUserId, "First due item", new DateOnly(2026, 1, 1));
        var second = await CreateCommitmentAsync(client, csrf, customer.Id, assignedUserId, "Second due item", new DateOnly(2026, 1, 2));
        var third = await CreateCommitmentAsync(client, csrf, customer.Id, assignedUserId, "Third due item", new DateOnly(2026, 1, 3));
        await CreateCommitmentAsync(client, csrf, customer.Id, assignedUserId, "Upper boundary item", new DateOnly(2026, 1, 4));
        await CreateCommitmentAsync(client, csrf, customer.Id, assignedUserId, "Undated item", null);

        var path = CalendarCommitmentsPath(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 4), "limit=2");
        var firstResponse = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("no-store", firstResponse.Headers.CacheControl?.ToString());
        using var firstPage = JsonDocument.Parse(await firstResponse.Content.ReadAsStringAsync());
        var firstRoot = firstPage.RootElement;
        Assert.True(firstRoot.GetProperty("hasMore").GetBoolean());
        var cursor = firstRoot.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor));
        var firstItems = firstRoot.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { first, second }, firstItems.Select(item => item.GetProperty("id").GetGuid()).ToArray());
        Assert.Equal("2026-01-01", firstItems[0].GetProperty("dueDate").GetString());
        Assert.Equal("TASK", firstItems[0].GetProperty("category").GetString());
        Assert.Equal("OPEN", firstItems[0].GetProperty("status").GetString());
        Assert.DoesNotContain("privateNoteId", firstItems[0].ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("aiJobId", firstItems[0].ToString(), StringComparison.OrdinalIgnoreCase);

        var secondResponse = await client.GetAsync(CalendarCommitmentsPath(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 4), $"limit=2&cursor={Uri.EscapeDataString(cursor!)}"));
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        using var secondPage = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync());
        Assert.False(secondPage.RootElement.GetProperty("hasMore").GetBoolean());
        Assert.Equal(third, secondPage.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());

        var filteredResponse = await client.GetAsync(CalendarCommitmentsPath(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 4),
            $"customerId={customer.Id:D}&assignedUserId={assignedUserId:D}&status=OPEN"));
        Assert.Equal(HttpStatusCode.OK, filteredResponse.StatusCode);
        using var filteredPage = JsonDocument.Parse(await filteredResponse.Content.ReadAsStringAsync());
        Assert.Equal(3, filteredPage.RootElement.GetProperty("items").GetArrayLength());

        var tampered = cursor![..^1] + (cursor[^1] == 'A' ? 'B' : 'A');
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(CalendarCommitmentsPath(
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 4), $"limit=2&cursor={Uri.EscapeDataString(tampered)}"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(CalendarCommitmentsPath(
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 4), $"limit=2&status=OPEN&cursor={Uri.EscapeDataString(cursor!)}"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/v1/calendar/commitments?fromDate=2026-01-04&toDate=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/v1/calendar/commitments?fromDate=2026-01-01&toDate=2026-04-01")).StatusCode);
    }

    [Fact]
    public async Task Calendar_commitments_requires_active_membership_or_commitments_read_only()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var path = CalendarCommitmentsPath(new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1));

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);

        var memberId = await CreateMemberAsync(factory, "calendar-commitment-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "calendar-commitment-member@example.com"));
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(path)).StatusCode);
        var deactivation = await SendJsonAsync(admin, HttpMethod.Patch, $"/api/v1/admin/users/{memberId:D}",
            "{\"isActive\":false}", await GetCsrfAsync(admin));
        Assert.Equal(HttpStatusCode.OK, deactivation.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync(path)).StatusCode);

        var readCredential = await CreateIntegrationCredentialAsync(admin, "calendar-commitments-read", "commitments.read", 365, "calendar-commitments-read-0001");
        var activitiesCredential = await CreateIntegrationCredentialAsync(admin, "calendar-activities-only", "activities.read", 365, "calendar-activities-only-0001");
        var writeCredential = await CreateIntegrationCredentialAsync(admin, "calendar-commitments-write", "commitments.write", 365, "calendar-commitments-write-0001");

        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readCredential.Secret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync(path)).StatusCode);
        using var activitiesOnlyClient = factory.CreateClient();
        activitiesOnlyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", activitiesCredential.Secret);
        Assert.Equal(HttpStatusCode.Forbidden, (await activitiesOnlyClient.GetAsync(path)).StatusCode);
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeCredential.Secret);
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Calendar_returns_overlapping_points_and_durations_in_stable_pages_without_private_fields()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf);
        var from = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 1, 4, 0, 0, 0, DateTimeKind.Utc);

        await CreateActivityAsync(client, customer.Id, csrf, "Ends at lower boundary", ActivityType.VISIT, ActivityStatus.COMPLETED,
            from.AddHours(-1), from);
        var spanning = await CreateActivityAsync(client, customer.Id, csrf, "Overlaps lower boundary", ActivityType.VISIT, ActivityStatus.COMPLETED,
            from.AddHours(-1), from.AddSeconds(1), "private-note-sentinel", "private-summary-sentinel");
        var lowerPoint = await CreateActivityAsync(client, customer.Id, csrf, "Point at lower boundary", ActivityType.CALL, ActivityStatus.CANCELLED,
            from, null);
        var equalEndPoint = await CreateActivityAsync(client, customer.Id, csrf, "Equal end is a point", ActivityType.EMAIL, ActivityStatus.PLANNED,
            new DateTime(2026, 1, 3, 9, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 3, 9, 0, 0, DateTimeKind.Utc));
        var nullEndPoint = await CreateActivityAsync(client, customer.Id, csrf, "Null end is a point", ActivityType.MESSAGE, ActivityStatus.COMPLETED,
            new DateTime(2026, 1, 3, 9, 0, 0, DateTimeKind.Utc), null);
        await CreateActivityAsync(client, customer.Id, csrf, "Starts at upper boundary", ActivityType.MEETING, ActivityStatus.PLANNED,
            to, to.AddHours(1));

        var firstResponse = await client.GetAsync(CalendarPath(from, to, "limit=3"));
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("no-store", firstResponse.Headers.CacheControl?.ToString());
        using var first = JsonDocument.Parse(await firstResponse.Content.ReadAsStringAsync());
        var firstRoot = first.RootElement;
        Assert.True(firstRoot.GetProperty("hasMore").GetBoolean());
        var cursor = firstRoot.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor));
        var firstIds = firstRoot.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray();

        var secondResponse = await client.GetAsync(CalendarPath(from, to, $"limit=3&cursor={Uri.EscapeDataString(cursor!)}"));
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        using var second = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync());
        var secondRoot = second.RootElement;
        Assert.False(secondRoot.GetProperty("hasMore").GetBoolean());
        var secondItems = secondRoot.GetProperty("items").EnumerateArray().ToArray();
        var secondIds = secondItems.Select(item => item.GetProperty("id").GetGuid()).ToArray();

        var expectedOrder = new[]
            {
                (Id: spanning.Id, StartsAtUtc: from.AddHours(-1)),
                (Id: lowerPoint.Id, StartsAtUtc: from),
                (Id: equalEndPoint.Id, StartsAtUtc: new DateTime(2026, 1, 3, 9, 0, 0, DateTimeKind.Utc)),
                (Id: nullEndPoint.Id, StartsAtUtc: new DateTime(2026, 1, 3, 9, 0, 0, DateTimeKind.Utc)),
            }
            .OrderBy(item => item.StartsAtUtc)
            .ThenBy(item => item.Id.ToString("D"), StringComparer.Ordinal)
            .Select(item => item.Id)
            .ToArray();
        Assert.Equal(expectedOrder, firstIds.Concat(secondIds));
        Assert.Equal(4, firstIds.Length + secondIds.Length);
        Assert.Equal(new[] { "CANCELLED", "COMPLETED", "COMPLETED", "PLANNED" },
            firstRoot.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("status").GetString())
                .Concat(secondItems.Select(item => item.GetProperty("status").GetString()))
                .OrderBy(status => status, StringComparer.Ordinal));
        var projectedSpanning = firstRoot.GetProperty("items").EnumerateArray()
            .Concat(secondItems).Single(item => item.GetProperty("id").GetGuid() == spanning.Id);
        Assert.False(projectedSpanning.TryGetProperty("notes", out _));
        Assert.False(projectedSpanning.TryGetProperty("summary", out _));
        Assert.False(projectedSpanning.TryGetProperty("contactIds", out _));

        var changedFilters = new[]
        {
            "limit=2",
            "limit=3&status=PLANNED",
            "limit=3&type=CALL",
            $"limit=3&customerId={Guid.NewGuid():D}",
            $"limit=3&responsibleUserId={Guid.NewGuid():D}",
        };
        foreach (var changedFilter in changedFilters)
        {
            var filterMismatch = await client.GetAsync(CalendarPath(from, to, $"{changedFilter}&cursor={Uri.EscapeDataString(cursor!)}"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, filterMismatch.StatusCode);
        }
        var tamperIndex = cursor!.Length / 2;
        var replacement = cursor[tamperIndex] == 'A' ? 'B' : 'A';
        var tampered = cursor[..tamperIndex] + replacement + cursor[(tamperIndex + 1)..];
        var tamperedResponse = await client.GetAsync(CalendarPath(from, to, $"limit=3&cursor={Uri.EscapeDataString(tampered)}"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tamperedResponse.StatusCode);
    }

    [Fact]
    public async Task Calendar_requires_active_identity_or_activities_read_and_preserves_shared_member_visibility()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf);
        await CreateActivityAsync(admin, customer.Id, csrf, "Shared calendar activity", ActivityType.VISIT, ActivityStatus.PLANNED,
            new DateTime(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc), null);
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var path = CalendarPath(from, to);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);

        var memberId = await CreateMemberAsync(factory, "calendar-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "calendar-member@example.com"));
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(path)).StatusCode);
        var deactivation = await SendJsonAsync(admin, HttpMethod.Patch, $"/api/v1/admin/users/{memberId:D}",
            "{\"isActive\":false}", csrf);
        Assert.Equal(HttpStatusCode.OK, deactivation.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync(path)).StatusCode);

        var readCredential = await CreateIntegrationCredentialAsync(admin, "calendar-read", "activities.read", 365, "calendar-read-key-0001");
        var writeCredential = await CreateIntegrationCredentialAsync(admin, "calendar-write", "activities.write", 365, "calendar-write-key-0001");
        using var read = factory.CreateClient();
        read.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readCredential.Secret);
        var readResponse = await read.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        Assert.Equal("no-store", readResponse.Headers.CacheControl?.ToString());
        using var write = factory.CreateClient();
        write.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeCredential.Secret);
        Assert.Equal(HttpStatusCode.Forbidden, (await write.GetAsync(path)).StatusCode);

        var revocable = await CreateIntegrationCredentialAsync(admin, "calendar-revocable", "activities.read", 365, "calendar-revoke-key-0001");
        var revokeResponse = await SendJsonAsync(admin, HttpMethod.Post,
            $"/api/v1/admin/integrations/{revocable.IntegrationId:D}/credentials/{revocable.CredentialId:D}/revoke", "{}", csrf);
        Assert.Equal(HttpStatusCode.OK, revokeResponse.StatusCode);
        using var revoked = factory.CreateClient();
        revoked.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", revocable.Secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await revoked.GetAsync(path)).StatusCode);

        var expired = await CreateIntegrationCredentialAsync(admin, "calendar-expired", "activities.read", 1, "calendar-expired-key-0001");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dictatia.\"IntegrationCredentials\" SET \"ExpiresAtUtc\" = {DateTime.UtcNow.AddMinutes(-1)} WHERE \"Id\" = {expired.CredentialId}");
        }
        using var expiredClient = factory.CreateClient();
        expiredClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expired.Secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredClient.GetAsync(path)).StatusCode);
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
            "{\"email\":\"calendar-admin@example.com\",\"displayName\":\"Calendar Admin\",\"password\":\"Password123!\"}", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<CustomerBody> CreateCustomerAsync(HttpClient client, string csrf)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            "{\"legalName\":\"Fictional Calendar Customer\",\"taxCountryCode\":\"ES\"}", csrf,
            ("Idempotency-Key", "calendar-customer-0001"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomerBody>())!;
    }

    private static async Task<ActivityBody> CreateActivityAsync(HttpClient client, Guid customerId, string csrf,
        string title, ActivityType type, ActivityStatus status, DateTime startsAtUtc, DateTime? endsAtUtc,
        string? notes = null, string? summary = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            title,
            type = type.ToString(),
            status = status.ToString(),
            startsAtUtc,
            endsAtUtc,
            notes,
            summary
        });
        var response = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customerId:D}/activities", payload, csrf,
            ("Idempotency-Key", $"calendar-act-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ActivityBody>())!;
    }

    private static async Task<Guid> CreateCommitmentAsync(HttpClient client, string csrf, Guid customerId, Guid assignedUserId,
        string description, DateOnly? dueDate)
    {
        var payload = JsonSerializer.Serialize(new
        {
            description,
            category = CommitmentCategory.TASK.ToString(),
            assignedUserId,
            dueDate,
            customerId
        });
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/commitments", payload, csrf,
            ("Idempotency-Key", $"calendar-commitment-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Credential> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission,
        int expiresInDays, string key)
    {
        var payload = JsonSerializer.Serialize(new
        {
            identifier,
            name = identifier,
            credentialName = identifier,
            permissions = new[] { permission },
            expiresInDays
        });
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations", payload, await GetCsrfAsync(admin),
            ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!;
        return new Credential(result.Integration.Id, result.Credential.Id, result.Secret!);
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Calendar Member" };
        Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, member.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return member.Id;
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/login",
            JsonSerializer.Serialize(new { email, password = "Password123!" }), await GetCsrfAsync(client));
        return response.StatusCode;
    }

    private static string CalendarPath(DateTime from, DateTime to, string? filters = null) =>
        $"/api/v1/calendar/activities?fromUtc={Uri.EscapeDataString(from.ToString("O"))}&toUtc={Uri.EscapeDataString(to.ToString("O"))}{(filters is null ? string.Empty : "&" + filters)}";

    private static string CalendarCommitmentsPath(DateOnly from, DateOnly to, string? filters = null) =>
        $"/api/v1/calendar/commitments?fromDate={from:yyyy-MM-dd}&toDate={to:yyyy-MM-dd}{(filters is null ? string.Empty : "&" + filters)}";

    private static async Task<Guid> GetUserIdAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        return await db.Users.Where(user => user.Email == email).Select(user => user.Id).SingleAsync();
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfBody>())!.Token;

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path, string json,
        string? csrf, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (!string.IsNullOrWhiteSpace(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    private sealed record CsrfBody(string Token);
    private sealed record CustomerBody(Guid Id);
    private sealed record ActivityBody(Guid Id);
    private sealed record Credential(Guid IntegrationId, Guid CredentialId, string Secret);
    private sealed record IntegrationCredentialSecretResponse(IntegrationSummary Integration, IntegrationCredentialMetadata Credential, string Secret, bool Replayed);
}
