using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class PrivateNoteIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Owner_can_create_list_update_and_delete_a_text_note_with_idempotency_and_etag()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf);
        var secondCustomer = await CreateCustomerAsync(client, csrf, "private-note-customer-02");

        var invalidCustomer = await CreateNoteAsync(client, csrf, "Invalid reference", Guid.NewGuid(), "private-note-create-invalid");
        Assert.Equal(HttpStatusCode.NotFound, invalidCustomer.StatusCode);

        var emptyText = await CreateNoteAsync(client, csrf, "   ", null, "private-note-create-empty");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, emptyText.StatusCode);
        Assert.Contains("validation_error", await emptyText.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var first = await CreateNoteAsync(client, csrf, "Keep private", customer.Id, "private-note-create-0001");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var note = (await first.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = first.Headers.GetValues("ETag").Single();
        Assert.Equal("Keep private", note.Text);
        Assert.Equal(customer.Id, note.CustomerId);

        var replay = await CreateNoteAsync(client, await GetCsrfAsync(client), "Keep private", customer.Id, "private-note-create-0001");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(note.Id, (await replay.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Id);

        var conflictingReplay = await CreateNoteAsync(client, await GetCsrfAsync(client), "Another private note", customer.Id, "private-note-create-0001");
        Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
        Assert.Contains("idempotency_conflict", await conflictingReplay.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var list = await client.GetFromJsonAsync<PrivateNoteListBody>("/api/v1/private-notes?page=1&pageSize=10");
        Assert.NotNull(list);
        Assert.Contains(list!.Items, item => item.Id == note.Id);

        using var stalePatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Stale update" })
        };
        stalePatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        stalePatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        stalePatch.Headers.Add("If-Match", "\"stale\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stalePatch)).StatusCode);

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Updated private note" })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", etag);
        var updated = await client.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedBody = (await updated.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Updated private note", updatedBody.Text);
        Assert.Equal(customer.Id, updatedBody.CustomerId);

        using var associationPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = secondCustomer.Id })
        };
        associationPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        associationPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        associationPatch.Headers.Add("If-Match", updated.Headers.GetValues("ETag").Single());
        var reassigned = await client.SendAsync(associationPatch);
        Assert.Equal(HttpStatusCode.OK, reassigned.StatusCode);
        var reassignedBody = (await reassigned.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal(secondCustomer.Id, reassignedBody.CustomerId);
        Assert.Equal("Updated private note", reassignedBody.Text);
        Assert.NotEqual(updated.Headers.GetValues("ETag").Single(), reassigned.Headers.GetValues("ETag").Single());

        using var invalidAssociationPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = Guid.NewGuid() })
        };
        invalidAssociationPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        invalidAssociationPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        invalidAssociationPatch.Headers.Add("If-Match", reassigned.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(invalidAssociationPatch)).StatusCode);

        using var malformedAssociationPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = 42 })
        };
        malformedAssociationPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        malformedAssociationPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        malformedAssociationPatch.Headers.Add("If-Match", reassigned.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.SendAsync(malformedAssociationPatch)).StatusCode);

        using var clearAssociationPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = (Guid?)null })
        };
        clearAssociationPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        clearAssociationPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        clearAssociationPatch.Headers.Add("If-Match", reassigned.Headers.GetValues("ETag").Single());
        var cleared = await client.SendAsync(clearAssociationPatch);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await cleared.Content.ReadFromJsonAsync<PrivateNoteBody>())!.CustomerId);

        using var restoredAssociationPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = customer.Id })
        };
        restoredAssociationPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        restoredAssociationPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        restoredAssociationPatch.Headers.Add("If-Match", cleared.Headers.GetValues("ETag").Single());
        var restored = await client.SendAsync(restoredAssociationPatch);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal(customer.Id, (await restored.Content.ReadFromJsonAsync<PrivateNoteBody>())!.CustomerId);

        using var omittedAssociationPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Association remains clear" })
        };
        omittedAssociationPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        omittedAssociationPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        omittedAssociationPatch.Headers.Add("If-Match", restored.Headers.GetValues("ETag").Single());
        var omitted = await client.SendAsync(omittedAssociationPatch);
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        Assert.Equal(customer.Id, (await omitted.Content.ReadFromJsonAsync<PrivateNoteBody>())!.CustomerId);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}");
        delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        delete.Headers.Add("If-Match", omitted.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(delete)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{note.Id}")).StatusCode);
    }

    [Fact]
    public async Task App_only_bearer_is_rejected_and_customer_delete_is_restricted()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf);
        var noteResponse = await CreateNoteAsync(client, csrf, "Owner only", customer.Id, "private-note-create-0002");
        var note = (await noteResponse.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        using var unauthenticated = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthenticated.GetAsync("/api/v1/private-notes")).StatusCode);

        var credentialResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/admin/integrations",
            "{\"identifier\":\"private-note-app\",\"name\":\"Private note app\",\"credentialName\":\"Private note app\",\"permissions\":[\"private-notes.read\"],\"expiresInDays\":365}",
            await GetCsrfAsync(client), ("Idempotency-Key", "private-note-app-key-01"));
        Assert.Equal(HttpStatusCode.Created, credentialResponse.StatusCode);
        var secret = (await credentialResponse.Content.ReadFromJsonAsync<IntegrationCredentialSecret>())!.Secret;
        using var appOnly = factory.CreateClient();
        appOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        Assert.Equal(HttpStatusCode.Forbidden, (await appOnly.GetAsync("/api/v1/private-notes")).StatusCode);

        using var deleteCustomer = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.Id}");
        deleteCustomer.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteCustomer.Headers.Add("If-Match", customer.Etag);
        var blocked = await client.SendAsync(deleteCustomer);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("customer_has_private_notes", await blocked.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/private-notes/{note.Id}")).StatusCode);
    }

    [Fact]
    public async Task Concurrent_identical_text_note_creates_converge_on_one_owner_private_note()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var responses = await Task.WhenAll(
            CreateNoteAsync(client, csrf, "Concurrent private note", null, "private-note-concurrent-01"),
            CreateNoteAsync(client, csrf, "Concurrent private note", null, "private-note-concurrent-01"));

        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<PrivateNoteBody>()));
        Assert.NotNull(bodies[0]);
        Assert.NotNull(bodies[1]);
        Assert.Equal(bodies[0]!.Id, bodies[1]!.Id);

        var list = await client.GetFromJsonAsync<PrivateNoteListBody>("/api/v1/private-notes?page=1&pageSize=10");
        Assert.NotNull(list);
        Assert.Equal(1, list!.Total);
    }

    [Fact]
    public async Task Private_notes_are_owner_scoped_and_inactive_members_are_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf);
        var created = await CreateNoteAsync(admin, csrf, "Admin private note", customer.Id, "private-note-create-0003");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        var memberId = await CreateMemberAsync(factory, "private-note-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "private-note-member@example.com"));

        var memberList = await member.GetFromJsonAsync<PrivateNoteListBody>("/api/v1/private-notes?page=1&pageSize=10");
        Assert.NotNull(memberList);
        Assert.Empty(memberList!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/private-notes/{note.Id}")).StatusCode);

        using var foreignPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = (Guid?)null })
        };
        foreignPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        foreignPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(member));
        foreignPatch.Headers.Add("If-Match", created.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await member.SendAsync(foreignPatch)).StatusCode);

        await DeactivateMembershipAsync(factory, memberId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/v1/private-notes")).StatusCode);
    }

    [Fact]
    public async Task Concurrent_owner_association_updates_allow_one_current_etag_writer()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        await BootstrapAsync(owner);
        var csrf = await GetCsrfAsync(owner);
        var firstCustomer = await CreateCustomerAsync(owner, csrf, "private-note-concurrent-customer-01");
        var secondCustomer = await CreateCustomerAsync(owner, csrf, "private-note-concurrent-customer-02");
        var created = await CreateNoteAsync(owner, csrf, "Concurrent association", null, "private-note-association-concurrent");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        using var firstWriter = factory.CreateClient();
        using var secondWriter = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(firstWriter, "admin@example.com"));
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(secondWriter, "admin@example.com"));

        var responses = await Task.WhenAll(
            PatchAssociationAsync(firstWriter, note.Id, firstCustomer.Id, etag),
            PatchAssociationAsync(secondWriter, note.Id, secondCustomer.Id, etag));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.PreconditionFailed));
        var final = (await (await owner.GetAsync($"/api/v1/private-notes/{note.Id}")).Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.True(final.CustomerId == firstCustomer.Id || final.CustomerId == secondCustomer.Id);
        Assert.Equal("Concurrent association", final.Text);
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
            "{\"email\":\"admin@example.com\",\"displayName\":\"First Admin\",\"password\":\"Password123!\"}",
            await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<CustomerCreated> CreateCustomerAsync(HttpClient client, string csrf, string key = "private-note-customer-01")
    {
        using var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            "{\"legalName\":\"Private note customer\",\"taxCountryCode\":\"ES\"}",
            csrf, ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return new CustomerCreated((await response.Content.ReadFromJsonAsync<CustomerBody>())!.Id,
            response.Headers.GetValues("ETag").Single());
    }

    private static async Task<HttpResponseMessage> CreateNoteAsync(HttpClient client, string csrf, string text, Guid? customerId, string key)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(text), "text");
        if (customerId is { } id) content.Add(new StringContent(id.ToString("D")), "customerId");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/private-notes") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PatchAssociationAsync(HttpClient client, Guid noteId, Guid? customerId, string etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{noteId}")
        {
            Content = JsonContent.Create(new { customerId })
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        request.Headers.Add("If-Match", etag);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path, string json, string? csrf, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        if (!string.IsNullOrWhiteSpace(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/login",
            $"{{\"email\":\"{email}\",\"password\":\"Password123!\"}}", await GetCsrfAsync(client));
        return response.StatusCode;
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Private Note Member" };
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

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id);
    private sealed record CustomerCreated(Guid Id, string Etag);
    private sealed record PrivateNoteBody(Guid Id, Guid? CustomerId, string? Text, object? Audio, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
    private sealed record PrivateNoteListBody(PrivateNoteBody[] Items, int Page, int PageSize, int Total);
    private sealed record IntegrationCredentialSecret(string Secret);
}
