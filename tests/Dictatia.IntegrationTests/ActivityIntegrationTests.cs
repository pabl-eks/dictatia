using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class ActivityIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Activity_supports_create_detail_patch_delete_and_idempotent_replay()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Activity customer", "activity-customer-0001");
        var contactResponse = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
            "{\"name\":\"Activity contact\"}", csrf, ("Idempotency-Key", "activity-contact-0001"));
        var contact = (await contactResponse.Content.ReadFromJsonAsync<ContactBody>())!;
        var payload = $$"""{"type":"VISIT","startsAtUtc":"2026-10-17T10:00:00Z","summary":"Initial","contactIds":["{{contact.Id}}"]}""";

        var created = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", payload, csrf, ("Idempotency-Key", "activity-create-0001"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();
        Assert.Equal(customer.Id, body.CustomerId);
        Assert.Equal(new[] { contact.Id }, body.ContactIds);
        var contactDelete = await SendAsync(client, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}/contacts/{contact.Id}", csrf,
            ("If-Match", contactResponse.Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.Conflict, contactDelete.StatusCode);
        Assert.Contains("contact_has_activities", await contactDelete.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var replay = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", payload, csrf, ("Idempotency-Key", "activity-create-0001"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(body.Id, (await replay.Content.ReadFromJsonAsync<ActivityBody>())!.Id);
        var conflictingReplay = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            "{\"type\":\"VISIT\",\"startsAtUtc\":\"2026-10-17T10:00:00Z\",\"summary\":\"Different\"}", csrf,
            ("Idempotency-Key", "activity-create-0001"));
        Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
        Assert.Contains("idempotency_conflict", await conflictingReplay.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var fetched = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{body.Id}");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal(etag, fetched.Headers.GetValues("ETag").Single());

        var patched = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{body.Id}",
            "{\"status\":\"COMPLETED\",\"contactIds\":[]}", csrf, ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var patchedBody = (await patched.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal("COMPLETED", patchedBody.Status);
        Assert.Empty(patchedBody.ContactIds);

        var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}/activities/{body.Id}", csrf,
            ("If-Match", patched.Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{body.Id}")).StatusCode);

        var linked = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            payload, csrf, ("Idempotency-Key", "activity-create-0004"));
        var linkedBody = (await linked.Content.ReadFromJsonAsync<ActivityBody>())!;
        var linkedDeleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}/activities/{linkedBody.Id}", csrf,
            ("If-Match", linked.Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.NoContent, linkedDeleted.StatusCode);
    }

    [Fact]
    public async Task Concurrent_activity_replays_converge_on_one_row()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Concurrent activity customer", "activity-customer-0005");
        const string payload = "{\"type\":\"VISIT\",\"startsAtUtc\":\"2026-10-17T13:00:00Z\"}";
        var responses = await Task.WhenAll(
            SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", payload, csrf, ("Idempotency-Key", "activity-concurrent-0001")),
            SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", payload, csrf, ("Idempotency-Key", "activity-concurrent-0001")));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(responses.Select(async response => (await response.Content.ReadFromJsonAsync<ActivityBody>())!.Id));
        Assert.Equal(ids[0], ids[1]);
    }

    [Fact]
    public async Task Activity_rejects_stale_or_missing_etags_and_foreign_contacts_without_partial_write()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var first = await CreateCustomerAsync(client, csrf, "First activity customer", "activity-customer-0002");
        var second = await CreateCustomerAsync(client, csrf, "Second activity customer", "activity-customer-0003");
        var foreignResponse = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{second.Id}/contacts", "{\"name\":\"Foreign\"}", csrf, ("Idempotency-Key", "activity-contact-0002"));
        var foreign = (await foreignResponse.Content.ReadFromJsonAsync<ContactBody>())!;
        var create = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{first.Id}/activities",
            $$"""{"type":"CALL","startsAtUtc":"2026-10-17T11:00:00Z","contactIds":["{{foreign.Id}}"]}""", csrf, ("Idempotency-Key", "activity-create-0002"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, create.StatusCode);
        Assert.Contains("contactIds", await create.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var valid = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{first.Id}/activities",
            "{\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T11:00:00Z\"}", csrf, ("Idempotency-Key", "activity-create-0003"));
        var activity = (await valid.Content.ReadFromJsonAsync<ActivityBody>())!;
        var etag = valid.Headers.GetValues("ETag").Single();
        var missing = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{first.Id}/activities/{activity.Id}", "{\"summary\":\"x\"}", csrf, ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        var stale = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{first.Id}/activities/{activity.Id}", "{\"summary\":\"x\"}", csrf, ("If-Match", "\"stale\""), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(etag, (await client.GetAsync($"/api/v1/customers/{first.Id}/activities/{activity.Id}")).Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Activity_bearer_permissions_are_independent_and_references_block_deletion()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf, "Permission activity customer", "activity-customer-0004");
        var readSecret = await CreateIntegrationCredentialAsync(admin, "activities-read", "activities.read", "activities-read-0001");
        var writeSecret = await CreateIntegrationCredentialAsync(admin, "activities-write", "activities.write", "activities-write-0001");
        using var read = factory.CreateClient();
        read.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        using var write = factory.CreateClient();
        write.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var deniedCreate = await SendJsonAsync(read, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", "{\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T12:00:00Z\"}", null, ("Idempotency-Key", "activity-read-write-0001"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedCreate.StatusCode);
        var created = await SendJsonAsync(write, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", "{\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T12:00:00Z\"}", null, ("Idempotency-Key", "activity-write-create-0001"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await write.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await read.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}")).StatusCode);
        var customerDelete = await SendAsync(admin, HttpMethod.Delete, $"/api/v1/customers/{customer.Id}", csrf, ("If-Match", (await GetCustomerAsync(admin, customer.Id)).Headers.GetValues("ETag").Single()));
        Assert.Equal(HttpStatusCode.Conflict, customerDelete.StatusCode);
        Assert.Contains("customer_has_activities", await customerDelete.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_active_members_can_create_read_and_update_shared_activity()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var adminCsrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, adminCsrf, "Member activity customer", "activity-customer-0006");
        await CreateMemberAsync(factory, "activity-member-one@example.com");
        await CreateMemberAsync(factory, "activity-member-two@example.com");
        using var memberOne = factory.CreateClient();
        using var memberTwo = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberOne, "activity-member-one@example.com"));
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberTwo, "activity-member-two@example.com"));
        var memberOneCsrf = await GetCsrfAsync(memberOne);
        var memberTwoCsrf = await GetCsrfAsync(memberTwo);

        var created = await SendJsonAsync(memberOne, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            "{\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T14:00:00Z\"}", memberOneCsrf,
            ("Idempotency-Key", "activity-member-create-0001"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        var shared = await memberTwo.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}");
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        var patched = await SendJsonAsync(memberTwo, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            "{\"summary\":\"Updated by second member\"}", memberTwoCsrf, ("If-Match", etag),
            ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal("Updated by second member", (await patched.Content.ReadFromJsonAsync<ActivityBody>())!.Summary);
    }

    [Fact]
    public async Task Contact_only_activity_changes_rotate_etags_and_reject_stale_update_and_delete()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Contact-only activity customer", "activity-customer-0007");
        var firstContact = await CreateContactAsync(client, customer.Id, csrf, "Activity contact A", "activity-contact-0007");
        var secondContact = await CreateContactAsync(client, customer.Id, csrf, "Activity contact B", "activity-contact-0008");

        var created = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            $$"""{"type":"VISIT","startsAtUtc":"2026-10-17T15:00:00Z","summary":"Original","contactIds":["{{firstContact.Id}}"]}""",
            csrf, ("Idempotency-Key", "activity-create-0007"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var firstEtag = created.Headers.GetValues("ETag").Single();

        var replacement = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"contactIds":["{{secondContact.Id}}"]}""", csrf,
            ("If-Match", firstEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);
        var replacementBody = (await replacement.Content.ReadFromJsonAsync<ActivityBody>())!;
        var secondEtag = replacement.Headers.GetValues("ETag").Single();
        Assert.NotEqual(firstEtag, secondEtag);
        Assert.Equal(new[] { secondContact.Id }, replacementBody.ContactIds);

        var staleUpdate = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"contactIds":["{{firstContact.Id}}"]}""", csrf,
            ("If-Match", firstEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleUpdate.StatusCode);

        var staleDelete = await SendAsync(client, HttpMethod.Delete,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}", csrf,
            ("If-Match", firstEtag));
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleDelete.StatusCode);

        var current = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.Equal(secondEtag, current.Headers.GetValues("ETag").Single());
        var currentBody = (await current.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal(new[] { secondContact.Id }, currentBody.ContactIds);
        Assert.Equal("Original", currentBody.Summary);

        var noOp = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"summary":"Original","contactIds":["{{secondContact.Id}}"]}""", csrf,
            ("If-Match", secondEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, noOp.StatusCode);
        Assert.Equal(secondEtag, noOp.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Concurrent_members_replacing_activity_contacts_accept_one_writer_and_reject_the_other()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var adminCsrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, adminCsrf, "Concurrent contact activity customer", "activity-customer-0008");
        var firstContact = await CreateContactAsync(admin, customer.Id, adminCsrf, "Concurrent contact A", "activity-contact-0009");
        var secondContact = await CreateContactAsync(admin, customer.Id, adminCsrf, "Concurrent contact B", "activity-contact-0010");
        var thirdContact = await CreateContactAsync(admin, customer.Id, adminCsrf, "Concurrent contact C", "activity-contact-0011");
        await CreateMemberAsync(factory, "activity-member-three@example.com");
        await CreateMemberAsync(factory, "activity-member-four@example.com");
        using var memberOne = factory.CreateClient();
        using var memberTwo = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberOne, "activity-member-three@example.com"));
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(memberTwo, "activity-member-four@example.com"));
        var memberOneCsrf = await GetCsrfAsync(memberOne);
        var memberTwoCsrf = await GetCsrfAsync(memberTwo);

        var created = await SendJsonAsync(memberOne, HttpMethod.Post,
            $"/api/v1/customers/{customer.Id}/activities",
            $$"""{"type":"CALL","startsAtUtc":"2026-10-17T16:00:00Z","contactIds":["{{firstContact.Id}}"]}""",
            memberOneCsrf, ("Idempotency-Key", "activity-create-0008"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        var responses = await Task.WhenAll(
            SendJsonAsync(memberOne, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
                $$"""{"contactIds":["{{secondContact.Id}}"]}""", memberOneCsrf,
                ("If-Match", etag), ("Content-Type", "application/merge-patch+json")),
            SendJsonAsync(memberTwo, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
                $$"""{"contactIds":["{{thirdContact.Id}}"]}""", memberTwoCsrf,
                ("If-Match", etag), ("Content-Type", "application/merge-patch+json")));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.PreconditionFailed));
        var winner = responses.Single(response => response.StatusCode == HttpStatusCode.OK);
        var winnerBody = (await winner.Content.ReadFromJsonAsync<ActivityBody>())!;
        var final = await memberOne.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}");
        Assert.Equal(HttpStatusCode.OK, final.StatusCode);
        var finalBody = (await final.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal(winnerBody.ContactIds, finalBody.ContactIds);
        Assert.NotEqual(etag, final.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Scalar_and_contact_activity_changes_share_the_same_etag_and_stale_writes_do_not_overwrite()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Scalar contact activity customer", "activity-customer-0009");
        var firstContact = await CreateContactAsync(client, customer.Id, csrf, "Scalar contact A", "activity-contact-0012");
        var secondContact = await CreateContactAsync(client, customer.Id, csrf, "Scalar contact B", "activity-contact-0013");

        var created = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            $$"""{"type":"VISIT","startsAtUtc":"2026-10-17T17:00:00Z","summary":"Original","contactIds":["{{firstContact.Id}}"]}""",
            csrf, ("Idempotency-Key", "activity-create-0009"));
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var initialEtag = created.Headers.GetValues("ETag").Single();

        var contactFirst = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"contactIds":["{{secondContact.Id}}"]}""", csrf,
            ("If-Match", initialEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, contactFirst.StatusCode);
        var afterContactEtag = contactFirst.Headers.GetValues("ETag").Single();

        var staleScalar = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            "{\"summary\":\"Stale scalar\"}", csrf,
            ("If-Match", initialEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleScalar.StatusCode);
        var afterContact = (await (await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}")).Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal("Original", afterContact.Summary);
        Assert.Equal(new[] { secondContact.Id }, afterContact.ContactIds);

        var restoreContact = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"contactIds":["{{firstContact.Id}}"]}""", csrf,
            ("If-Match", afterContactEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, restoreContact.StatusCode);
        var beforeScalarEtag = restoreContact.Headers.GetValues("ETag").Single();

        var scalarFirst = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            "{\"summary\":\"Scalar first\"}", csrf,
            ("If-Match", beforeScalarEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, scalarFirst.StatusCode);
        var afterScalarEtag = scalarFirst.Headers.GetValues("ETag").Single();

        var staleContact = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"contactIds":["{{secondContact.Id}}"]}""", csrf,
            ("If-Match", beforeScalarEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleContact.StatusCode);
        var afterScalar = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}");
        Assert.Equal(afterScalarEtag, afterScalar.Headers.GetValues("ETag").Single());
        var afterScalarBody = (await afterScalar.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal("Scalar first", afterScalarBody.Summary);
        Assert.Equal(new[] { firstContact.Id }, afterScalarBody.ContactIds);
    }

    [Fact]
    public async Task Stale_mixed_activity_patch_is_atomic_after_a_contact_only_change()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Mixed activity customer", "activity-customer-0010");
        var firstContact = await CreateContactAsync(client, customer.Id, csrf, "Mixed contact A", "activity-contact-0014");
        var secondContact = await CreateContactAsync(client, customer.Id, csrf, "Mixed contact B", "activity-contact-0015");
        var thirdContact = await CreateContactAsync(client, customer.Id, csrf, "Mixed contact C", "activity-contact-0016");

        var created = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            $$"""{"type":"CALL","startsAtUtc":"2026-10-17T18:00:00Z","summary":"Original","contactIds":["{{firstContact.Id}}"]}""",
            csrf, ("Idempotency-Key", "activity-create-0010"));
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var initialEtag = created.Headers.GetValues("ETag").Single();

        var contactOnly = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"contactIds":["{{secondContact.Id}}"]}""", csrf,
            ("If-Match", initialEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, contactOnly.StatusCode);
        var currentEtag = contactOnly.Headers.GetValues("ETag").Single();

        var staleMixed = await SendJsonAsync(client, HttpMethod.Patch,
            $"/api/v1/customers/{customer.Id}/activities/{activity.Id}",
            $$"""{"summary":"Stale mixed","contactIds":["{{thirdContact.Id}}"]}""", csrf,
            ("If-Match", initialEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleMixed.StatusCode);

        var current = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{activity.Id}");
        Assert.Equal(currentEtag, current.Headers.GetValues("ETag").Single());
        var currentBody = (await current.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal("Original", currentBody.Summary);
        Assert.Equal(new[] { secondContact.Id }, currentBody.ContactIds);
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

    private static async Task BootstrapAsync(HttpClient client) =>
        Assert.Equal(HttpStatusCode.Created, (await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap", "{\"email\":\"admin@example.com\",\"displayName\":\"First Admin\",\"password\":\"Password123!\"}", await GetCsrfAsync(client))).StatusCode);

    private static async Task<CustomerBody> CreateCustomerAsync(HttpClient client, string csrf, string name, string key)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers", $$"""{"legalName":"{{name}}","taxCountryCode":"ES"}""", csrf, ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomerBody>())!;
    }

    private static async Task<ContactBody> CreateContactAsync(HttpClient client, Guid customerId, string csrf, string name, string key)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customerId}/contacts",
            $$"""{"name":"{{name}}"}""", csrf, ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ContactBody>())!;
    }

    private static Task<HttpResponseMessage> GetCustomerAsync(HttpClient client, Guid id) => client.GetAsync($"/api/v1/customers/{id}");
    private static async Task<string> GetCsrfAsync(HttpClient client) => (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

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
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Activity Member" };
        Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, member.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return member.Id;
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations", $$"""{"identifier":"{{identifier}}","name":"{{identifier}}","credentialName":"{{identifier}}","permissions":["{{permission}}"],"expiresInDays":365}""", await GetCsrfAsync(admin), ("Idempotency-Key", key));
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

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? csrf, params (string Name, string Value)[] headers) => SendJsonAsync(client, method, path, "{}", csrf, headers);

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id);
    private sealed record ContactBody(Guid Id, Guid CustomerId);
    private sealed record ActivityBody(Guid Id, Guid CustomerId, string Type, string Status, Guid[] ContactIds, string? Summary = null);
    private sealed record IntegrationCredentialSecretResponse(string Secret);
}
