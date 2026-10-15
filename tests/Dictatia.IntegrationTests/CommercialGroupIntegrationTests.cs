using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CommercialGroupIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Mvp0051_customer_and_address_data_survive_the_commercial_group_migrations()
    {
        await postgres.ResetAsync();
        var options = new DbContextOptionsBuilder<DictatiaDbContext>().UseNpgsql(postgres.Container.GetConnectionString()).Options;
        await using var db = new DictatiaDbContext(options);
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261014125555_CustomerAddressFieldLengths");

        var userId = Guid.NewGuid();
        db.Users.Add(new ApplicationUser
        {
            Id = userId,
            UserName = "legacy@example.com",
            NormalizedUserName = "LEGACY@EXAMPLE.COM",
            Email = "legacy@example.com",
            NormalizedEmail = "LEGACY@EXAMPLE.COM",
            DisplayName = "Legacy user",
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString()
        });
        await db.SaveChangesAsync();

        var customerId = Guid.NewGuid();
        var addressId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "dictatia"."Customers" ("Id","LegalName","TradeName","TaxIdentifier","TaxCountryCode","NormalizedLegalName","NormalizedTaxIdentifier","Email","Phone","Website","Notes","IsActive","CreatedAtUtc","UpdatedAtUtc","CreatedByUserId","CreatedByIntegrationId","UpdatedByUserId","UpdatedByIntegrationId","ConcurrencyToken","SearchLegalName","SearchTradeName") VALUES ({customerId}, {"Legacy customer"}, NULL, NULL, {"ES"}, {"LEGACY CUSTOMER"}, NULL, NULL, NULL, NULL, NULL, TRUE, {now}, {now}, {userId}, NULL, {userId}, NULL, {Guid.NewGuid()}, {"LEGACY CUSTOMER"}, NULL);
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "dictatia"."CustomerAddresses" ("Id","CustomerId","Label","AddressLine1","AddressLine2","AddressLine3","PostalCode","Locality","Province","CountryCode","IsPrimary","CreatedAtUtc","UpdatedAtUtc","CreatedByUserId","CreatedByIntegrationId","UpdatedByUserId","UpdatedByIntegrationId") VALUES ({addressId}, {customerId}, {"Legacy address"}, {"One legacy street"}, NULL, NULL, {"28001"}, {"Madrid"}, NULL, {"ES"}, TRUE, {now}, {now}, {userId}, NULL, {userId}, NULL);
            """);

        await migrator.MigrateAsync();

        var restored = await db.Customers.Include(customer => customer.Addresses).SingleAsync(customer => customer.Id == customerId);
        Assert.Equal("Legacy customer", restored.LegalName);
        Assert.Null(restored.CommercialGroupId);
        Assert.Single(restored.Addresses);
        Assert.Equal("One legacy street", restored.Addresses.Single().AddressLine1);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var indexCommand = connection.CreateCommand();
        indexCommand.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname = 'dictatia' AND tablename = 'Customers' AND indexname = 'IX_Customers_CommercialGroupId')";
        Assert.True((bool)(await indexCommand.ExecuteScalarAsync())!);

        await using var foreignKeyCommand = connection.CreateCommand();
        foreignKeyCommand.CommandText = "UPDATE \"dictatia\".\"Customers\" SET \"CommercialGroupId\" = @groupId WHERE \"Id\" = @customerId";
        foreignKeyCommand.Parameters.AddWithValue("groupId", Guid.NewGuid());
        foreignKeyCommand.Parameters.AddWithValue("customerId", customerId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => foreignKeyCommand.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
    }

    [Fact]
    public async Task Admin_can_create_list_patch_and_delete_an_empty_group()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var created = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Retail\",\"description\":\"Retail accounts\"}",
            await GetCsrfAsync(client), ("Idempotency-Key", "commercial-group-crud-01"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.TryGetValues("ETag", out var etags));
        var body = (await created.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal("Retail", body.Name);
        Assert.Equal("Retail accounts", body.Description);
        var etag = etags!.Single();

        var listed = await client.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=1&pageSize=10&query=retail");
        Assert.NotNull(listed);
        Assert.Single(listed!.Items);
        Assert.Equal(body.Id, listed.Items[0].Id);

        var fetched = await client.GetAsync($"/api/v1/commercial-groups/{body.Id}");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal(etag, fetched.Headers.GetValues("ETag").Single());

        var patched = await SendJsonAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{body.Id}",
            "{\"description\":\"Updated accounts\"}", await GetCsrfAsync(client),
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var updated = (await patched.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal("Updated accounts", updated.Description);
        var updatedEtag = patched.Headers.GetValues("ETag").Single();
        Assert.NotEqual(etag, updatedEtag);

        var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/commercial-groups/{body.Id}",
            await GetCsrfAsync(client), ("If-Match", updatedEtag));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/commercial-groups/{body.Id}")).StatusCode);
    }

    [Fact]
    public async Task Group_pagination_is_stable_across_pages_without_duplicates_or_omissions()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = new List<CommercialGroupResponse>();
        foreach (var name in new[] { "Delta", "Alpha", "Charlie", "Bravo", "Echo" })
        {
            var response = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", $"{{\"name\":\"{name}\"}}", csrf,
                ("Idempotency-Key", "commercial-group-page-" + name.ToLowerInvariant()));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            created.Add((await response.Content.ReadFromJsonAsync<CommercialGroupResponse>())!);
        }

        var first = (await client.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=1&pageSize=2"))!;
        var second = (await client.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=2&pageSize=2"))!;
        var third = (await client.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=3&pageSize=2"))!;
        var expectedIds = created.OrderBy(group => group.Name, StringComparer.Ordinal).Select(group => group.Id).ToArray();
        var actualIds = first.Items.Concat(second.Items).Concat(third.Items).Select(group => group.Id).ToArray();

        Assert.Equal(5, first.Total);
        Assert.Equal(new[] { 2, 2, 1 }, new[] { first.Items.Count, second.Items.Count, third.Items.Count });
        Assert.Equal(expectedIds, actualIds);
        Assert.Equal(actualIds.Length, actualIds.Distinct().Count());
        var query = (await client.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=1&pageSize=2&query=bravo"))!;
        Assert.Single(query.Items);
        Assert.Equal("Bravo", query.Items[0].Name);
    }

    [Fact]
    public async Task Creation_is_canonical_idempotent_and_enforces_normalized_name_uniqueness()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var first = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{ \"description\": \"Accounts\", \"name\": \"  Café   North  \" }", csrf,
            ("Idempotency-Key", "commercial-group-replay-01"));
        var firstBody = (await first.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var replay = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"  Café   North  \",\"description\":\"Accounts\"}", csrf,
            ("Idempotency-Key", "commercial-group-replay-01"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(firstBody.Id, (await replay.Content.ReadFromJsonAsync<CommercialGroupResponse>())!.Id);

        var conflict = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Another\",\"description\":\"Accounts\"}", csrf,
            ("Idempotency-Key", "commercial-group-replay-01"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("commercial_group_idempotency_conflict", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var duplicate = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\" café   north \",\"description\":null}", csrf,
            ("Idempotency-Key", "commercial-group-name-02"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var duplicateBody = await duplicate.Content.ReadAsStringAsync();
        Assert.True(duplicateBody.Contains("commercial_group_name_conflict", StringComparison.Ordinal), duplicateBody);

        var accentVariant = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Cafe North\"}", csrf,
            ("Idempotency-Key", "commercial-group-name-03"));
        Assert.Equal(HttpStatusCode.Created, accentVariant.StatusCode);
    }

    [Fact]
    public async Task Identical_concurrent_creates_converge_and_preconditions_are_enforced()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        async Task<HttpResponseMessage> CreateAsync() => await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups",
            "{\"name\":\"Concurrent\",\"description\":\"Same\"}", csrf,
            ("Idempotency-Key", "commercial-group-concurrent-01"));

        var responses = await Task.WhenAll(CreateAsync(), CreateAsync());
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<CommercialGroupResponse>()));
        var ids = bodies.Select(body => body!.Id).ToArray();
        Assert.Single(ids.Distinct());

        var id = ids[0];
        var missing = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{id}", "{\"name\":\"Changed\"}", csrf,
            ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        var stale = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{id}", "{\"name\":\"Changed\"}", csrf,
            ("If-Match", "\"stale\""), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        var current = await client.GetAsync($"/api/v1/commercial-groups/{id}");
        var etag = current.Headers.GetValues("ETag").Single();
        var valid = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/commercial-groups/{id}", "{\"name\":\"Changed\"}", csrf,
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    [Fact]
    public async Task Cookie_members_and_bearer_permissions_are_independent_and_csrf_is_required()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var missingCsrf = await SendRawAsync(admin, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"No CSRF\"}", null,
            ("Idempotency-Key", "commercial-group-csrf-01"));
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var readSecret = await CreateIntegrationCredentialAsync(admin, "commercial-group-read", "customers.read", "commercial-group-read-01");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync("/api/v1/commercial-groups")).StatusCode);
        var deniedWrite = await SendRawAsync(readClient, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Read only\"}", null,
            ("Idempotency-Key", "commercial-group-read-write-01"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "commercial-group-write", "customers.write", "commercial-group-write-01");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var created = await SendRawAsync(writeClient, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Write only\"}", null,
            ("Idempotency-Key", "commercial-group-write-create-01"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = (await created.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync($"/api/v1/commercial-groups/{group.Id}")).StatusCode);
    }

    [Fact]
    public async Task Active_members_can_manage_groups_and_inactive_members_are_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var memberId = await CreateMemberAsync(factory, "group-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "group-member@example.com"));
        var sharedKey = "commercial-group-actor-scope-01";

        var adminGroup = await SendRawAsync(admin, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Admin group\"}", await GetCsrfAsync(admin),
            ("Idempotency-Key", sharedKey));
        Assert.Equal(HttpStatusCode.Created, adminGroup.StatusCode);
        var memberGroup = await SendRawAsync(member, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Member group\"}", await GetCsrfAsync(member),
            ("Idempotency-Key", sharedKey));
        Assert.Equal(HttpStatusCode.Created, memberGroup.StatusCode);
        var group = (await memberGroup.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var etag = memberGroup.Headers.GetValues("ETag").Single();
        var patch = await SendRawAsync(member, HttpMethod.Patch, $"/api/v1/commercial-groups/{group.Id}", "{\"description\":\"Edited by member\"}", await GetCsrfAsync(member),
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        await DeactivateMembershipAsync(factory, memberId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/v1/commercial-groups")).StatusCode);
        var before = await CountGroupsAsync(factory);
        var denied = await SendRawAsync(member, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Inactive\"}", await GetCsrfAsync(member),
            ("Idempotency-Key", "commercial-group-inactive-01"));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(before, await CountGroupsAsync(factory));
    }

    [Fact]
    public async Task Customers_can_be_created_assigned_changed_cleared_and_filtered_by_group()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var groupResponse = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Assigned customers\"}", csrf,
            ("Idempotency-Key", "customer-group-test-01"));
        Assert.Equal(HttpStatusCode.Created, groupResponse.StatusCode);
        var group = (await groupResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;

        var ungroupedResponse = await CreateCustomerAsync(client, csrf, "customer-group-test-02", "Ungrouped customer", null);
        Assert.Equal(HttpStatusCode.Created, ungroupedResponse.StatusCode);
        var ungrouped = (await ungroupedResponse.Content.ReadFromJsonAsync<CustomerBody>())!;
        Assert.Null(ungrouped.CommercialGroupId);

        var assignedResponse = await CreateCustomerAsync(client, csrf, "customer-group-test-03", "Assigned customer", group.Id);
        Assert.Equal(HttpStatusCode.Created, assignedResponse.StatusCode);
        var assigned = (await assignedResponse.Content.ReadFromJsonAsync<CustomerBody>())!;
        Assert.Equal(group.Id, assigned.CommercialGroupId);
        var replay = await CreateCustomerAsync(client, csrf, "customer-group-test-03", "Assigned customer", group.Id);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(assigned.Id, (await replay.Content.ReadFromJsonAsync<CustomerBody>())!.Id);
        var etag = assignedResponse.Headers.GetValues("ETag").Single();

        var preserved = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/customers/{assigned.Id}", "{\"notes\":\"kept\"}", csrf,
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, preserved.StatusCode);
        Assert.Equal(group.Id, (await preserved.Content.ReadFromJsonAsync<CustomerBody>())!.CommercialGroupId);
        etag = preserved.Headers.GetValues("ETag").Single();

        var cleared = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/customers/{assigned.Id}", "{\"commercialGroupId\":null}", csrf,
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await cleared.Content.ReadFromJsonAsync<CustomerBody>())!.CommercialGroupId);

        etag = cleared.Headers.GetValues("ETag").Single();
        var reassigned = await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/customers/{assigned.Id}", $"{{\"commercialGroupId\":\"{group.Id:D}\"}}", csrf,
            ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, reassigned.StatusCode);
        Assert.Equal(group.Id, (await reassigned.Content.ReadFromJsonAsync<CustomerBody>())!.CommercialGroupId);

        var groupPage = await client.GetFromJsonAsync<CustomerListResponse>("/api/v1/customers?groupId=" + group.Id);
        Assert.NotNull(groupPage);
        Assert.Single(groupPage!.Items);
        Assert.Equal(assigned.Id, groupPage.Items[0].Id);

        var composedGroupPage = await client.GetFromJsonAsync<CustomerListResponse>($"/api/v1/customers?groupId={group.Id:D}&q=Assigned&isActive=true&sort=legalName&direction=asc&page=1&pageSize=1");
        Assert.NotNull(composedGroupPage);
        Assert.Equal(1, composedGroupPage!.Total);
        Assert.Single(composedGroupPage.Items);
        Assert.Equal(assigned.Id, composedGroupPage.Items[0].Id);

        var withoutGroup = await client.GetFromJsonAsync<CustomerListResponse>("/api/v1/customers?withoutGroup=true");
        Assert.NotNull(withoutGroup);
        Assert.Single(withoutGroup!.Items);
        Assert.Equal(ungrouped.Id, withoutGroup.Items[0].Id);

        var mutuallyExclusive = await client.GetAsync($"/api/v1/customers?groupId={group.Id}&withoutGroup=true");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mutuallyExclusive.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/v1/customers?groupId=not-a-uuid")).StatusCode);
    }

    [Fact]
    public async Task Active_admin_and_member_see_the_same_shared_groups_assignments_and_filtered_customers()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        _ = await CreateMemberAsync(factory, "shared-visibility-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "shared-visibility-member@example.com"));

        var groupResponse = await SendRawAsync(admin, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Shared visibility\"}", await GetCsrfAsync(admin),
            ("Idempotency-Key", "commercial-group-shared-visibility-01"));
        Assert.Equal(HttpStatusCode.Created, groupResponse.StatusCode);
        var group = (await groupResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var customerResponse = await CreateCustomerAsync(admin, await GetCsrfAsync(admin), "commercial-group-shared-visibility-02", "Shared assigned customer", group.Id);
        Assert.Equal(HttpStatusCode.Created, customerResponse.StatusCode);
        var customer = (await customerResponse.Content.ReadFromJsonAsync<CustomerBody>())!;

        var adminGroups = (await admin.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=1&pageSize=25"))!;
        var memberGroups = (await member.GetFromJsonAsync<CommercialGroupListResponse>("/api/v1/commercial-groups?page=1&pageSize=25"))!;
        Assert.Equal(adminGroups.Total, memberGroups.Total);
        Assert.Equal(adminGroups.Items.Select(item => item.Id), memberGroups.Items.Select(item => item.Id));

        var adminFiltered = (await admin.GetFromJsonAsync<CustomerListResponse>("/api/v1/customers?groupId=" + group.Id))!;
        var memberFiltered = (await member.GetFromJsonAsync<CustomerListResponse>("/api/v1/customers?groupId=" + group.Id))!;
        Assert.Equal(adminFiltered.Items.Select(item => item.Id), memberFiltered.Items.Select(item => item.Id));
        Assert.Equal(customer.Id, Assert.Single(memberFiltered.Items).Id);
        Assert.Equal(group.Id, Assert.Single(memberFiltered.Items).CommercialGroupId);

        var adminDetail = (await admin.GetFromJsonAsync<CustomerBody>($"/api/v1/customers/{customer.Id:D}"))!;
        var memberDetail = (await member.GetFromJsonAsync<CustomerBody>($"/api/v1/customers/{customer.Id:D}"))!;
        Assert.Equal(adminDetail.CommercialGroupId, memberDetail.CommercialGroupId);
        Assert.Equal(group.Id, memberDetail.CommercialGroupId);
    }

    [Fact]
    public async Task Customer_group_assignment_respects_member_and_write_bearer_permissions()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var groupResponse = await SendRawAsync(admin, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Permission group\"}", await GetCsrfAsync(admin),
            ("Idempotency-Key", "customer-group-permissions-01"));
        var group = (await groupResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;

        _ = await CreateMemberAsync(factory, "group-assignment-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "group-assignment-member@example.com"));
        var memberCreated = await CreateCustomerAsync(member, await GetCsrfAsync(member), "customer-group-permissions-02", "Member assigned", group.Id);
        Assert.Equal(HttpStatusCode.Created, memberCreated.StatusCode);
        Assert.Equal(group.Id, (await memberCreated.Content.ReadFromJsonAsync<CustomerBody>())!.CommercialGroupId);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "customer-group-assignment-write", "customers.write", "customer-group-permissions-03");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var bearerCreated = await CreateCustomerAsync(writeClient, "", "customer-group-permissions-04", "Bearer assigned", group.Id);
        Assert.Equal(HttpStatusCode.Created, bearerCreated.StatusCode);
        var bearerCustomer = (await bearerCreated.Content.ReadFromJsonAsync<CustomerBody>())!;
        Assert.Equal(group.Id, bearerCustomer.CommercialGroupId);
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync($"/api/v1/customers/{bearerCustomer.Id}")).StatusCode);

        var readSecret = await CreateIntegrationCredentialAsync(admin, "customer-group-assignment-read", "customers.read", "customer-group-permissions-05");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        var readResponse = await readClient.GetAsync($"/api/v1/customers/{bearerCustomer.Id}");
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        Assert.Equal(group.Id, (await readResponse.Content.ReadFromJsonAsync<CustomerBody>())!.CommercialGroupId);
        var deniedAssignment = await CreateCustomerAsync(readClient, "", "customer-group-permissions-06", "Read cannot assign", group.Id);
        Assert.Equal(HttpStatusCode.Forbidden, deniedAssignment.StatusCode);
    }

    [Fact]
    public async Task Concurrent_customer_group_updates_use_etags_and_only_one_assignment_wins()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var firstResponse = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Update one\"}", csrf,
            ("Idempotency-Key", "customer-group-test-10"));
        var first = (await firstResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var secondResponse = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Update two\"}", csrf,
            ("Idempotency-Key", "customer-group-test-11"));
        var second = (await secondResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var created = await CreateCustomerAsync(client, csrf, "customer-group-test-12", "Concurrent assignment", null);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        async Task<HttpResponseMessage> AssignAsync(Guid groupId) => await SendRawAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}",
            $"{{\"commercialGroupId\":\"{groupId:D}\"}}", csrf, ("If-Match", etag), ("Content-Type", "application/merge-patch+json"));
        var responses = await Task.WhenAll(AssignAsync(first.Id), AssignAsync(second.Id));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.PreconditionFailed));
        var current = (await client.GetFromJsonAsync<CustomerBody>($"/api/v1/customers/{customer.Id}"))!;
        Assert.True(current.CommercialGroupId == first.Id || current.CommercialGroupId == second.Id);
    }

    [Fact]
    public async Task Invalid_group_assignment_is_rejected_atomically_and_assigned_group_cannot_be_deleted()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var groupResponse = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Protected customer group\"}", csrf,
            ("Idempotency-Key", "customer-group-test-04"));
        var group = (await groupResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;

        var missing = await CreateCustomerAsync(client, csrf, "customer-group-test-05", "Rejected customer", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal(0, await CountCustomersAsync(factory));

        var created = await CreateCustomerAsync(client, csrf, "customer-group-test-06", "Protected customer", group.Id);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var groupEtag = groupResponse.Headers.GetValues("ETag").Single();
        var delete = await SendAsync(client, HttpMethod.Delete, $"/api/v1/commercial-groups/{group.Id}", csrf, ("If-Match", groupEtag));
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Contains("commercial_group_in_use", await delete.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1, await CountCustomersAsync(factory));
        Assert.Equal(group.Id, (await client.GetFromJsonAsync<CustomerBody>($"/api/v1/customers/{customer.Id}"))!.CommercialGroupId);
    }

    [Fact]
    public async Task Concurrent_group_assignment_and_group_deletion_leave_consistent_postgresql_state()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var firstResponse = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Race source\"}", csrf,
            ("Idempotency-Key", "customer-group-test-07"));
        var first = (await firstResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var secondResponse = await SendRawAsync(client, HttpMethod.Post, "/api/v1/commercial-groups", "{\"name\":\"Race target\"}", csrf,
            ("Idempotency-Key", "customer-group-test-08"));
        var second = (await secondResponse.Content.ReadFromJsonAsync<CommercialGroupResponse>())!;
        var created = await CreateCustomerAsync(client, csrf, "customer-group-test-09", "Race customer", first.Id);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerBody>())!;
        var customerEtag = created.Headers.GetValues("ETag").Single();
        var firstEtag = firstResponse.Headers.GetValues("ETag").Single();

        var deleteTask = SendAsync(client, HttpMethod.Delete, $"/api/v1/commercial-groups/{first.Id}", csrf, ("If-Match", firstEtag));
        var assignTask = SendRawAsync(client, HttpMethod.Patch, $"/api/v1/customers/{customer.Id}", $"{{\"commercialGroupId\":\"{second.Id:D}\"}}", csrf,
            ("If-Match", customerEtag), ("Content-Type", "application/merge-patch+json"));
        await Task.WhenAll(deleteTask, assignTask);
        var delete = await deleteTask;
        var assign = await assignTask;
        Assert.Contains(delete.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict });
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        var current = (await client.GetFromJsonAsync<CustomerBody>($"/api/v1/customers/{customer.Id}"))!;
        Assert.Equal(second.Id, current.CommercialGroupId);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.False(await db.Customers.AnyAsync(item => item.CommercialGroupId == first.Id && !db.CommercialGroups.Any(group => group.Id == first.Id)));
    }

    [Fact]
    public async Task Cleanup_removes_expired_group_operations_and_keeps_valid_records()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        _ = factory.CreateClient();
        var expired = Guid.NewGuid();
        var valid = Guid.NewGuid();
        await ExecuteSqlAsync($"INSERT INTO \"dictatia\".\"CommercialGroupCreationOperations\" (\"Id\",\"ActorKind\",\"ActorId\",\"Operation\",\"IdempotencyKey\",\"RequestFingerprint\",\"GroupId\",\"CreatedAtUtc\",\"ExpiresAtUtc\") VALUES ('{expired}','user','{Guid.NewGuid()}','commercial-group.create','commercial-group-cleanup-expired','fingerprint',NULL,CURRENT_TIMESTAMP - INTERVAL '8 days',CURRENT_TIMESTAMP - INTERVAL '1 day'), ('{valid}','user','{Guid.NewGuid()}','commercial-group.create','commercial-group-cleanup-valid','fingerprint',NULL,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP + INTERVAL '1 day')");

        var cleanup = factory.Services.GetRequiredService<CustomerIdempotencyCleanupService>();
        Assert.Equal(1, await cleanup.RunCleanupOnceAsync(CancellationToken.None));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.False(await db.CommercialGroupCreationOperations.AnyAsync(item => item.Id == expired));
        Assert.True(await db.CommercialGroupCreationOperations.AnyAsync(item => item.Id == valid));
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

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await SendJsonAsync(admin, HttpMethod.Post, "/api/v1/admin/integrations",
            $"{{\"identifier\":\"{identifier}\",\"name\":\"{identifier}\",\"credentialName\":\"{identifier}\",\"permissions\":[\"{permission}\"],\"expiresInDays\":365}}",
            await GetCsrfAsync(admin), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret!;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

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
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Group Member" };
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

    private static async Task<int> CountGroupsAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().CommercialGroups.CountAsync();
    }

    private static async Task<int> CountCustomersAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Customers.CountAsync();
    }

    private static Task<HttpResponseMessage> CreateCustomerAsync(HttpClient client, string csrf, string key, string legalName, Guid? groupId) =>
        SendRawAsync(client, HttpMethod.Post, "/api/v1/customers",
            $"{{\"legalName\":\"{legalName}\",\"commercialGroupId\":{(groupId is null ? "null" : $"\"{groupId:D}\"")}}}", csrf,
            ("Idempotency-Key", key));

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string path, string json, string? csrf, params (string Name, string Value)[] headers)
    {
        return await SendRawAsync(client, method, path, json, csrf, headers);
    }

    private static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, string json, string? csrf, params (string Name, string Value)[] headers)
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
        await SendRawAsync(client, method, path, "{}", csrf, headers);

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id, Guid? CommercialGroupId);
    private sealed record CustomerListResponse(CustomerListItem[] Items, int Page, int PageSize, int Total);
    private sealed record CustomerListItem(Guid Id, Guid? CommercialGroupId);
}
