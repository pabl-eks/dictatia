using System.Collections.Concurrent;
using System.Data.Common;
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
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class ActivityIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Active_user_catalogue_requires_activity_read_and_returns_bounded_active_members()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var cookieResponse = await admin.GetAsync("/api/v1/users/active?page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, cookieResponse.StatusCode);
        using var cookieDocument = JsonDocument.Parse(await cookieResponse.Content.ReadAsStringAsync());
        Assert.True(cookieDocument.RootElement.GetProperty("items").GetArrayLength() >= 1);
        Assert.Equal(1, cookieDocument.RootElement.GetProperty("page").GetInt32());

        await CreateMemberAsync(factory, "active-users-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "active-users-member@example.com"));
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/v1/users/active?page=1&pageSize=100")).StatusCode);

        var readSecret = await CreateIntegrationCredentialAsync(admin, "active-users-read", "activities.read", "active-users-read-0001");
        var writeSecret = await CreateIntegrationCredentialAsync(admin, "active-users-write", "activities.write", "active-users-write-0001");
        using var read = factory.CreateClient();
        read.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        using var write = factory.CreateClient();
        write.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);

        Assert.Equal(HttpStatusCode.OK, (await read.GetAsync("/api/v1/users/active?page=1&pageSize=100")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await write.GetAsync("/api/v1/users/active")).StatusCode);
    }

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
        var payload = $$"""{"title":"Initial visit","type":"VISIT","startsAtUtc":"2026-10-17T10:00:00Z","summary":"Initial","contactIds":["{{contact.Id}}"]}""";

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
            "{\"title\":\"Different visit\",\"type\":\"VISIT\",\"startsAtUtc\":\"2026-10-17T10:00:00Z\",\"summary\":\"Different\"}", csrf,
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
    public async Task Editing_a_visit_with_the_full_form_payload_can_add_a_contact()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Visit edit customer", "activity-customer-edit-contact");
        var contactResponse = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/contacts",
            "{\"name\":\"Visit edit contact\"}", csrf, ("Idempotency-Key", "activity-contact-edit-0001"));
        var contact = (await contactResponse.Content.ReadFromJsonAsync<ContactBody>())!;
        var created = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities",
            "{\"title\":\"Visit to edit\",\"type\":\"VISIT\",\"status\":\"PLANNED\",\"startsAtUtc\":\"2026-10-17T10:00:00Z\"}",
            csrf, ("Idempotency-Key", "activity-create-edit-contact-0001"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var activity = (await created.Content.ReadFromJsonAsync<ActivityBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        var patch = $$"""{"title":"Visit to edit","type":"VISIT","status":"PLANNED","startsAtUtc":"2026-10-17T10:00:00.0000000Z","endsAtUtc":null,"location":null,"notes":null,"summary":null,"responsibleUserId":null,"contactIds":["{{contact.Id}}"]}""";
        var response = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{activity.Id}", patch, csrf,
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));

        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, responseBody);
        var updated = JsonSerializer.Deserialize<ActivityBody>(responseBody, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(new[] { contact.Id }, updated.ContactIds);
    }

    [Fact]
    public async Task Activity_accepts_all_approved_types_and_statuses_without_duration_field()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Activity types customer", "activity-customer-types");
        var cases = new[]
        {
            (Type: "VISIT", Status: "PLANNED"),
            (Type: "CALL", Status: "COMPLETED"),
            (Type: "EMAIL", Status: "COMPLETED"),
            (Type: "MEETING", Status: "CANCELLED"),
            (Type: "MESSAGE", Status: "PLANNED")
        };

        for (var index = 0; index < cases.Length; index++)
        {
            var testCase = cases[index];
            var payload = $$"""{"title":"{{testCase.Type}} activity","type":"{{testCase.Type}}","status":"{{testCase.Status}}","startsAtUtc":"2026-10-17T{{10 + index:D2}}:00:00Z"}""";
            var response = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", payload, csrf,
                ("Idempotency-Key", $"activity-type-{index:0001}"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = (await response.Content.ReadFromJsonAsync<ActivityBody>())!;
            Assert.Equal(testCase.Type, body.Type);
            Assert.Equal(testCase.Status, body.Status);
            Assert.DoesNotContain("durationMinutes", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }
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
        const string payload = "{\"title\":\"Concurrent visit\",\"type\":\"VISIT\",\"startsAtUtc\":\"2026-10-17T13:00:00Z\"}";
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
            $$"""{"title":"Foreign contact call","type":"CALL","startsAtUtc":"2026-10-17T11:00:00Z","contactIds":["{{foreign.Id}}"]}""", csrf, ("Idempotency-Key", "activity-create-0002"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, create.StatusCode);
        Assert.Contains("contactIds", await create.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var valid = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{first.Id}/activities",
            "{\"title\":\"Valid call\",\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T11:00:00Z\"}", csrf, ("Idempotency-Key", "activity-create-0003"));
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
        var deniedCreate = await SendJsonAsync(read, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", "{\"title\":\"Read denied call\",\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T12:00:00Z\"}", null, ("Idempotency-Key", "activity-read-write-0001"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedCreate.StatusCode);
        var created = await SendJsonAsync(write, HttpMethod.Post, $"/api/v1/customers/{customer.Id}/activities", "{\"title\":\"Write call\",\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T12:00:00Z\"}", null, ("Idempotency-Key", "activity-write-create-0001"));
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
            "{\"title\":\"Member call\",\"type\":\"CALL\",\"startsAtUtc\":\"2026-10-17T14:00:00Z\"}", memberOneCsrf,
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
            $$"""{"title":"Original visit","type":"VISIT","startsAtUtc":"2026-10-17T15:00:00Z","summary":"Original","contactIds":["{{firstContact.Id}}"]}""",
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
            $$"""{"title":"Contact call","type":"CALL","startsAtUtc":"2026-10-17T16:00:00Z","contactIds":["{{firstContact.Id}}"]}""",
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
            $$"""{"title":"Original visit","type":"VISIT","startsAtUtc":"2026-10-17T17:00:00Z","summary":"Original","contactIds":["{{firstContact.Id}}"]}""",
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
            $$"""{"title":"Original call","type":"CALL","startsAtUtc":"2026-10-17T18:00:00Z","summary":"Original","contactIds":["{{firstContact.Id}}"]}""",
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

    [Fact]
    public async Task Activity_timelines_classify_order_and_page_with_stable_as_of_reference()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Timeline customer", "activity-customer-0011");
        var now = DateTime.UtcNow;
        var starts = new[]
        {
            now.AddMinutes(10), now.AddMinutes(20), now.AddMinutes(30),
            now.AddMinutes(-10), now.AddMinutes(40), now.AddMinutes(50)
        };
        await CreateActivityAsync(client, customer.Id, csrf, starts[0], "activity-create-0011", "PLANNED");
        await CreateActivityAsync(client, customer.Id, csrf, starts[1], "activity-create-0012", "PLANNED");
        await CreateActivityAsync(client, customer.Id, csrf, starts[1], "activity-create-0020", "PLANNED");
        await CreateActivityAsync(client, customer.Id, csrf, starts[2], "activity-create-0013", "PLANNED");
        var overdue = await CreateActivityAsync(client, customer.Id, csrf, starts[3], "activity-create-0014", "PLANNED");
        await CreateActivityAsync(client, customer.Id, csrf, starts[4], "activity-create-0015", "COMPLETED");
        await CreateActivityAsync(client, customer.Id, csrf, starts[5], "activity-create-0016", "CANCELLED");

        var upcoming = await GetTimelineAsync(client, "/api/v1/activities?section=upcoming&limit=2");
        Assert.Equal("upcoming", upcoming.Section);
        Assert.True(upcoming.HasMore);
        var upcomingItems = upcoming.Items.ToList();
        var asOf = upcoming.AsOfUtc;
        var cursor = upcoming.NextCursor;
        while (cursor is not null)
        {
            var next = await GetTimelineAsync(client, $"/api/v1/activities?section=upcoming&limit=2&cursor={Uri.EscapeDataString(cursor)}");
            Assert.Equal(asOf, next.AsOfUtc);
            Assert.Equal(upcoming.TimelineReference, next.TimelineReference);
            upcomingItems.AddRange(next.Items);
            cursor = next.NextCursor;
        }
        Assert.Equal(upcomingItems.Count, upcomingItems.Select(item => item.Id).Distinct().Count());
        Assert.All(upcomingItems, item =>
        {
            Assert.Equal("PLANNED", item.Status);
            Assert.True(item.StartsAtUtc >= asOf);
        });
        Assert.True(upcomingItems.Zip(upcomingItems.Skip(1)).All(pair =>
            pair.First.StartsAtUtc < pair.Second.StartsAtUtc ||
            (pair.First.StartsAtUtc == pair.Second.StartsAtUtc && pair.First.Id.CompareTo(pair.Second.Id) < 0)));

        var history = await GetTimelineAsync(client, "/api/v1/activities?section=history&limit=2");
        Assert.Equal("history", history.Section);
        Assert.True(history.HasMore);
        var historyItems = history.Items.ToList();
        var historyAsOf = history.AsOfUtc;
        cursor = history.NextCursor;
        while (cursor is not null)
        {
            var next = await GetTimelineAsync(client, $"/api/v1/activities?section=history&limit=2&cursor={Uri.EscapeDataString(cursor)}");
            Assert.Equal(historyAsOf, next.AsOfUtc);
            Assert.Equal(history.TimelineReference, next.TimelineReference);
            historyItems.AddRange(next.Items);
            cursor = next.NextCursor;
        }
        Assert.Equal(historyItems.Count, historyItems.Select(item => item.Id).Distinct().Count());
        Assert.Contains(historyItems, item => item.Id == overdue.Id && item.Status == "PLANNED");
        Assert.Contains(historyItems, item => item.Status == "COMPLETED");
        Assert.Contains(historyItems, item => item.Status == "CANCELLED");
        Assert.True(historyItems.Zip(historyItems.Skip(1)).All(pair =>
            pair.First.StartsAtUtc > pair.Second.StartsAtUtc ||
            (pair.First.StartsAtUtc == pair.Second.StartsAtUtc && pair.First.Id.CompareTo(pair.Second.Id) > 0)));

        var overdueDetail = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{overdue.Id}");
        var overdueBody = (await overdueDetail.Content.ReadFromJsonAsync<ActivityBody>())!;
        Assert.Equal("PLANNED", overdueBody.Status);
    }

    [Fact]
    public async Task Activity_timeline_cursor_keeps_reference_when_rows_change_between_pages()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Changing timeline customer", "activity-customer-0020");
        var now = DateTime.UtcNow;
        var first = await CreateActivityAsync(client, customer.Id, csrf, now.AddMinutes(10), "activity-create-0021", "PLANNED");
        var second = await CreateActivityAsync(client, customer.Id, csrf, now.AddMinutes(20), "activity-create-0022", "PLANNED");
        var third = await CreateActivityAsync(client, customer.Id, csrf, now.AddMinutes(30), "activity-create-0023", "PLANNED");
        var completedInitially = await CreateActivityAsync(client, customer.Id, csrf, now.AddMinutes(40), "activity-create-0025", "COMPLETED");

        var firstPage = await GetTimelineAsync(client, $"/api/v1/customers/{customer.Id}/activities?section=upcoming&limit=1");
        Assert.Equal(first.Id, firstPage.Items.Single().Id);
        Assert.NotNull(firstPage.NextCursor);

        var inserted = await CreateActivityAsync(client, customer.Id, csrf, now.AddMinutes(15), "activity-create-0024", "PLANNED");
        var thirdDetail = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{third.Id}");
        var thirdEtag = thirdDetail.Headers.GetValues("ETag").Single();
        var completed = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{third.Id}",
            $$"""{"status":"COMPLETED","startsAtUtc":"{{now.AddMinutes(5).ToUniversalTime():O}}"}""", csrf,
            ("If-Match", thirdEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var completedDetail = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{completedInitially.Id}");
        var completedEtag = completedDetail.Headers.GetValues("ETag").Single();
        var restored = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}/activities/{completedInitially.Id}",
            "{\"status\":\"PLANNED\"}", csrf, ("If-Match", completedEtag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var secondDetail = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities/{second.Id}");
        var secondEtag = secondDetail.Headers.GetValues("ETag").Single();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Delete,
            $"/api/v1/customers/{customer.Id}/activities/{second.Id}", csrf, ("If-Match", secondEtag))).StatusCode);

        var nextPage = await GetTimelineAsync(client, $"/api/v1/customers/{customer.Id}/activities?section=upcoming&limit=100&cursor={Uri.EscapeDataString(firstPage.NextCursor!)}");
        Assert.Equal(firstPage.AsOfUtc, nextPage.AsOfUtc);
        Assert.DoesNotContain(nextPage.Items, item => item.Id == first.Id || item.Id == second.Id || item.Id == third.Id);
        Assert.Contains(nextPage.Items, item => item.Id == inserted.Id);
        Assert.Contains(nextPage.Items, item => item.Id == completedInitially.Id);
    }

    [Fact]
    public async Task Activity_timelines_apply_customer_group_filters_and_reject_conflicting_scope()
    {
        await postgres.ResetAsync();
        var commands = new TimelineCommandRecorder();
        using var factory = CreateFactory(timelineCommands: commands);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var groupResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Timeline group\"}", csrf, ("Idempotency-Key", "activity-group-0011"));
        Assert.Equal(HttpStatusCode.Created, groupResponse.StatusCode);
        var group = (await groupResponse.Content.ReadFromJsonAsync<GroupBody>())!;
        var groupedCustomerResponse = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/customers",
            $$"""{"legalName":"Grouped timeline customer","taxCountryCode":"ES","commercialGroupId":"{{group.Id}}"}""",
            csrf, ("Idempotency-Key", "activity-customer-0012"));
        Assert.Equal(HttpStatusCode.Created, groupedCustomerResponse.StatusCode);
        var groupedCustomer = (await groupedCustomerResponse.Content.ReadFromJsonAsync<CustomerBody>())!;
        var otherCustomer = await CreateCustomerAsync(client, csrf, "Other timeline customer", "activity-customer-0013");
        var start = DateTime.UtcNow.AddMinutes(15);
        await CreateActivityAsync(client, otherCustomer.Id, csrf, start, "activity-create-0018", "PLANNED", title: "Matching outside group");
        await CreateActivityAsync(client, groupedCustomer.Id, csrf, start, "activity-group-excluded", "PLANNED", title: "Other subject");
        var first = await CreateActivityAsync(client, groupedCustomer.Id, csrf, start.AddMinutes(1), "activity-create-0017", "PLANNED", title: "Matching one");
        var second = await CreateActivityAsync(client, groupedCustomer.Id, csrf, start.AddMinutes(1), "activity-group-second", "PLANNED", title: "Matching two");
        var path = $"/api/v1/activities?commercialGroupId={group.Id:D}&section=upcoming&q=matching&limit=1";

        commands.Queries.Clear();
        var groupTimeline = await GetTimelineAsync(client, path);
        Assert.True(groupTimeline.HasMore);
        Assert.NotNull(groupTimeline.NextCursor);
        var sql = Assert.Single(commands.Queries);
        Assert.Contains("\"Activities\"", sql, StringComparison.Ordinal);
        Assert.Contains("\"Customers\"", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT", sql, StringComparison.Ordinal);

        commands.Queries.Clear();
        var nextGroupPage = await GetTimelineAsync(client, path + "&cursor=" + Uri.EscapeDataString(groupTimeline.NextCursor!));
        Assert.False(nextGroupPage.HasMore);
        Assert.Null(nextGroupPage.NextCursor);
        Assert.Single(commands.Queries);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), groupTimeline.Items.Concat(nextGroupPage.Items).Select(item => item.Id));
        var customerTimeline = await GetTimelineAsync(client, $"/api/v1/customers/{groupedCustomer.Id}/activities?section=upcoming");
        Assert.Equal(3, customerTimeline.Items.Length);
        Assert.All(customerTimeline.Items, item => Assert.Equal(groupedCustomer.Id, item.CustomerId));

        var noMatches = await GetTimelineAsync(client, $"/api/v1/activities?commercialGroupId={group.Id:D}&section=history");
        Assert.Empty(noMatches.Items);
        Assert.False(noMatches.HasMore);

        using var missing = await client.GetAsync($"/api/v1/customers/{Guid.NewGuid():D}/activities?section=upcoming");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var conflict = await client.GetAsync($"/api/v1/activities?customerId={groupedCustomer.Id}&commercialGroupId={group.Id}");
        Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
        Assert.Contains("activity_scope_conflict", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var firstPage = await GetTimelineAsync(client, "/api/v1/activities?section=upcoming&limit=1");
        Assert.NotNull(firstPage.NextCursor);
        var tampered = TamperBase64UrlToken(firstPage.NextCursor!);
        var invalid = await client.GetAsync($"/api/v1/activities?section=upcoming&cursor={Uri.EscapeDataString(tampered)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var malformed = await client.GetAsync($"/api/v1/activities?section=upcoming&cursor={Uri.EscapeDataString("not-base64!")}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, malformed.StatusCode);
        var incompatible = await client.GetAsync($"/api/v1/activities?section=history&cursor={Uri.EscapeDataString(firstPage.NextCursor)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, incompatible.StatusCode);

        var cursorAndReference = await client.GetAsync($"/api/v1/activities?section=upcoming&cursor={Uri.EscapeDataString(firstPage.NextCursor)}&timelineReference={Uri.EscapeDataString(firstPage.TimelineReference)}");
        Assert.Equal(HttpStatusCode.BadRequest, cursorAndReference.StatusCode);
        Assert.Contains("activity_cursor_reference_conflict", await cursorAndReference.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Activity_timeline_reference_is_shared_across_sections_and_expires()
    {
        await postgres.ResetAsync();
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Shared timeline reference customer", "activity-customer-0027");
        var exactBoundary = await CreateActivityAsync(client, customer.Id, csrf, clock.GetUtcNow().UtcDateTime, "activity-create-0027", "PLANNED");
        await CreateActivityAsync(client, customer.Id, csrf, clock.GetUtcNow().UtcDateTime.AddMinutes(-1), "activity-create-0028", "PLANNED");

        var upcoming = await GetTimelineAsync(client, $"/api/v1/activities?customerId={customer.Id}&section=upcoming&limit=100");
        Assert.Contains(upcoming.Items, item => item.Id == exactBoundary.Id);
        Assert.NotNull(upcoming.TimelineReference);
        var history = await GetTimelineAsync(client, $"/api/v1/activities?customerId={customer.Id}&section=history&timelineReference={Uri.EscapeDataString(upcoming.TimelineReference)}&limit=100");
        Assert.Equal(upcoming.AsOfUtc, history.AsOfUtc);
        Assert.Equal(upcoming.TimelineReference, history.TimelineReference);
        Assert.DoesNotContain(history.Items, item => item.Id == exactBoundary.Id);

        var tampered = TamperBase64UrlToken(upcoming.TimelineReference);
        var invalid = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities?section=history&timelineReference={Uri.EscapeDataString(tampered)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var otherCustomer = await CreateCustomerAsync(client, csrf, "Other shared timeline reference customer", "activity-customer-0029");
        var mismatched = await client.GetAsync($"/api/v1/customers/{otherCustomer.Id}/activities?section=history&timelineReference={Uri.EscapeDataString(upcoming.TimelineReference)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatched.StatusCode);
        var oversized = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities?section=history&timelineReference={Uri.EscapeDataString(new string('x', 2049))}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, oversized.StatusCode);

        clock.Advance(TimeSpan.FromMinutes(31));
        var expired = await client.GetAsync($"/api/v1/customers/{customer.Id}/activities?section=history&timelineReference={Uri.EscapeDataString(upcoming.TimelineReference)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, expired.StatusCode);
        Assert.Contains("timelineReference", await expired.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Activity_timeline_q_search_is_customer_scoped_and_cursor_bound()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "Activity search customer", "activity-customer-search-01");
        var otherCustomer = await CreateCustomerAsync(client, csrf, "Other activity search customer", "activity-customer-search-02");
        await CreateActivityAsync(client, customer.Id, csrf, DateTime.UtcNow.AddMinutes(10), "activity-search-match-01", "PLANNED", title: "Match one");
        await CreateActivityAsync(client, customer.Id, csrf, DateTime.UtcNow.AddMinutes(20), "activity-search-match-02", "PLANNED", title: "Match two");
        await CreateActivityAsync(client, otherCustomer.Id, csrf, DateTime.UtcNow.AddMinutes(30), "activity-search-match-03", "PLANNED", title: "Match three");

        var scoped = await GetTimelineAsync(client, $"/api/v1/activities?customerId={customer.Id}&section=upcoming&q=match&limit=1");
        Assert.Single(scoped.Items);
        Assert.Equal(customer.Id, scoped.Items[0].CustomerId);
        Assert.True(scoped.HasMore);

        var next = await GetTimelineAsync(client, $"/api/v1/activities?customerId={customer.Id}&section=upcoming&q=match&limit=1&cursor={Uri.EscapeDataString(scoped.NextCursor!)}");
        Assert.Single(next.Items);
        Assert.Equal(customer.Id, next.Items[0].CustomerId);
        Assert.NotEqual(scoped.Items[0].Id, next.Items[0].Id);

        var mismatchedQuery = await client.GetAsync($"/api/v1/activities?customerId={customer.Id}&section=upcoming&q=other&limit=1&cursor={Uri.EscapeDataString(scoped.NextCursor!)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatchedQuery.StatusCode);
        Assert.Contains("cursor", await mismatchedQuery.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Activity_timeline_requires_read_scope_and_does_not_upgrade_write_only_bearer()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf, "Timeline permission customer", "activity-customer-0014");
        await CreateActivityAsync(admin, customer.Id, csrf, DateTime.UtcNow.AddMinutes(20), "activity-create-0019", "PLANNED");
        var readSecret = await CreateIntegrationCredentialAsync(admin, "timeline-read", "activities.read", "activity-read-0011");
        var writeSecret = await CreateIntegrationCredentialAsync(admin, "timeline-write", "activities.write", "activity-write-0011");
        using var read = factory.CreateClient();
        read.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        using var write = factory.CreateClient();
        write.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);

        Assert.Equal(HttpStatusCode.OK, (await read.GetAsync("/api/v1/activities?section=upcoming")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await write.GetAsync("/api/v1/activities?section=upcoming")).StatusCode);
    }

    private WebApplicationFactory<Program> CreateFactory(TimeProvider? timeProvider = null, TimelineCommandRecorder? timelineCommands = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true"
        }));
        if (timeProvider is not null)
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(timeProvider));
        if (timelineCommands is not null)
            builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<DictatiaDbContext>(options => options.AddInterceptors(timelineCommands)));
    });

    private sealed class TimelineCommandRecorder : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Queries { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"Activities\"", StringComparison.Ordinal) ||
                command.CommandText.Contains("\"Customers\"", StringComparison.Ordinal))
                Queries.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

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

    private static async Task<ActivityBody> CreateActivityAsync(HttpClient client, Guid customerId, string csrf,
        DateTime startsAtUtc, string key, string status, string? summary = null, string? title = null)
    {
        var summaryJson = summary is null ? string.Empty : $",\"summary\":{JsonSerializer.Serialize(summary)}";
        var payload = $$"""{"title":{{JsonSerializer.Serialize(title ?? "Test activity")}},"type":"VISIT","status":"{{status}}","startsAtUtc":"{{startsAtUtc.ToUniversalTime():O}}"{{summaryJson}}}""";
        var response = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/customers/{customerId}/activities", payload, csrf, ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ActivityBody>())!;
    }

    private static async Task<TimelineResponse> GetTimelineAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TimelineResponse>())!;
    }

    private static string TamperBase64UrlToken(string token)
    {
        var originalBytes = DecodeBase64UrlToken(token);
        Assert.NotEmpty(originalBytes);
        Assert.Equal(token, EncodeBase64UrlToken(originalBytes));

        var tamperedBytes = originalBytes.ToArray();
        var index = tamperedBytes.Length / 2;
        tamperedBytes[index] = tamperedBytes[index] == (byte)'A' ? (byte)'B' : (byte)'A';
        Assert.False(originalBytes.SequenceEqual(tamperedBytes));

        var tampered = EncodeBase64UrlToken(tamperedBytes);
        Assert.NotEqual(token, tampered);
        Assert.False(originalBytes.SequenceEqual(DecodeBase64UrlToken(tampered)));
        return tampered;
    }

    private static byte[] DecodeBase64UrlToken(string token)
    {
        var base64 = token.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        return Convert.FromBase64String(base64);
    }

    private static string EncodeBase64UrlToken(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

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
    private sealed record GroupBody(Guid Id);
    private sealed record ActivityBody(Guid Id, Guid CustomerId, string Type, string Status, Guid[] ContactIds, string? Summary = null);
    private sealed record TimelineActivityBody(Guid Id, Guid CustomerId, string Type, string Status, DateTime StartsAtUtc);
    private sealed record TimelineResponse(TimelineActivityBody[] Items, string? NextCursor, string TimelineReference, bool HasMore, DateTime AsOfUtc, string Section);
    private sealed record IntegrationCredentialSecretResponse(string Secret);

    private sealed class AdjustableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset currentUtc = initialUtc;

        public override DateTimeOffset GetUtcNow() => currentUtc;

        public void Advance(TimeSpan amount) => currentUtc = currentUtc.Add(amount);
    }
}
