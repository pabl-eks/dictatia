using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class CommitmentIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Commitments_support_create_list_patch_terminal_state_and_idempotent_replay()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-customer-0001");

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { description = "  Call customer  ", category = "TASK", assignedUserId = customer.UserId, customerId = customer.CustomerId, dueDate = "2026-10-20" })
        };
        create.Headers.Add("X-CSRF-TOKEN", csrf);
        create.Headers.Add("Idempotency-Key", "commitment-create-0001");
        var created = await client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await ReadCommitmentBodyAsync(created.Content);
        Assert.Equal("Call customer", body.Description);
        Assert.Equal("OPEN", body.Status);
        Assert.Null(body.ActivityId);
        Assert.Equal(customer.CustomerId, body.CustomerId);
        var etag = created.Headers.GetValues("ETag").Single();

        var detail = await client.GetAsync($"/api/v1/commitments/{body.Id}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(etag, detail.Headers.GetValues("ETag").Single());
        var detailBody = await ReadCommitmentBodyAsync(detail.Content);
        Assert.Equal(body.Id, detailBody.Id);
        Assert.Null(detailBody.ActivityId);
        Assert.Equal(customer.CustomerId, detailBody.CustomerId);

        using var missingIfMatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { description = "Missing precondition" })
        };
        missingIfMatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        missingIfMatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(missingIfMatch)).StatusCode);

        using var stale = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { description = "Stale precondition" })
        };
        stale.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        stale.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        stale.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stale)).StatusCode);

        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { customerId = customer.CustomerId, assignedUserId = customer.UserId, dueDate = "2026-10-20", category = "TASK", description = "Call customer" })
        };
        replay.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        replay.Headers.Add("Idempotency-Key", "commitment-create-0001");
        var replayResponse = await client.SendAsync(replay);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        var replayBody = await ReadCommitmentBodyAsync(replayResponse.Content);
        Assert.Equal(body.Id, replayBody.Id);
        Assert.Null(replayBody.ActivityId);
        Assert.Equal(customer.CustomerId, replayBody.CustomerId);

        var listResponse = await client.GetAsync("/api/v1/commitments?status=OPEN&page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var list = await ReadCommitmentListBodyAsync(listResponse.Content);
        Assert.Equal(1, list!.Total);
        Assert.Equal(body.Id, list.Items.Single().Id);
        Assert.Null(list.Items.Single().ActivityId);
        Assert.Equal(customer.CustomerId, list.Items.Single().CustomerId);

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { status = "COMPLETED" })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.TryAddWithoutValidation("If-Match", etag);
        var patched = await client.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var patchedBody = await ReadCommitmentBodyAsync(patched.Content, expectedStatus: "COMPLETED");
        Assert.Equal("COMPLETED", patchedBody.Status);
        Assert.Null(patchedBody.ActivityId);
        Assert.Equal(customer.CustomerId, patchedBody.CustomerId);

        using var terminalPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { description = "Must not change" })
        };
        terminalPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        terminalPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        terminalPatch.Headers.TryAddWithoutValidation("If-Match", patched.Headers.GetValues("ETag").Single());
        var terminalResponse = await client.SendAsync(terminalPatch);
        Assert.Equal(HttpStatusCode.Conflict, terminalResponse.StatusCode);
        Assert.Contains("commitment_terminal", await terminalResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var customerResponse = await client.GetAsync($"/api/v1/customers/{customer.CustomerId}");
        var customerEtag = customerResponse.Headers.GetValues("ETag").Single();
        using var deleteCustomer = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.CustomerId}");
        deleteCustomer.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteCustomer.Headers.TryAddWithoutValidation("If-Match", customerEtag);
        var deleteCustomerResponse = await client.SendAsync(deleteCustomer);
        Assert.Equal(HttpStatusCode.Conflict, deleteCustomerResponse.StatusCode);
        Assert.Contains("customer_has_commitments", await deleteCustomerResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Admin_can_delete_cancelled_commitment_with_etag_and_unblock_its_activity()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf, "commitment-delete-customer-0001");
        var activity = await CreateActivityAsync(admin, customer, csrf);
        var created = await SendCreateAsync(admin, customer, "commitment-delete-create-01", csrf,
            "Customer feedback follow-up", activity.Id);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await ReadCommitmentBodyAsync(created.Content);

        using var cancel = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
        {
            Content = JsonContent.Create(new { status = "CANCELLED" })
        };
        cancel.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        cancel.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        cancel.Headers.TryAddWithoutValidation("If-Match", created.Headers.GetValues("ETag").Single());
        using var cancelled = await admin.SendAsync(cancel);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var currentEtag = cancelled.Headers.GetValues("ETag").Single();
        Assert.Equal("CANCELLED", (await ReadCommitmentBodyAsync(cancelled.Content, expectedStatus: "CANCELLED")).Status);

        var memberEmail = "commitment-delete-member@example.com";
        await CreateMemberAsync(factory, memberEmail);
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, memberEmail));
        using (var memberDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/commitments/{body.Id}"))
        {
            memberDelete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(member));
            memberDelete.Headers.TryAddWithoutValidation("If-Match", currentEtag);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(memberDelete)).StatusCode);
        }

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "commitment-delete-write", "commitments.write",
            "commitment-delete-bearer-key-01");
        using (var integration = factory.CreateClient())
        {
            integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
            using var integrationDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/commitments/{body.Id}");
            integrationDelete.Headers.TryAddWithoutValidation("If-Match", currentEtag);
            Assert.Equal(HttpStatusCode.Forbidden, (await integration.SendAsync(integrationDelete)).StatusCode);
        }

        using (var missingIfMatch = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/commitments/{body.Id}"))
        {
            missingIfMatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
            Assert.Equal(HttpStatusCode.PreconditionRequired, (await admin.SendAsync(missingIfMatch)).StatusCode);
        }
        using (var staleIfMatch = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/commitments/{body.Id}"))
        {
            staleIfMatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
            staleIfMatch.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await admin.SendAsync(staleIfMatch)).StatusCode);
        }

        using (var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/commitments/{body.Id}"))
        {
            delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
            delete.Headers.TryAddWithoutValidation("If-Match", currentEtag);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(delete)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/commitments/{body.Id}")).StatusCode);

        var activityDetail = await admin.GetAsync($"/api/v1/customers/{customer.CustomerId}/activities/{activity.Id}");
        Assert.Equal(HttpStatusCode.OK, activityDetail.StatusCode);
        using var deleteActivity = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/customers/{customer.CustomerId}/activities/{activity.Id}");
        deleteActivity.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        deleteActivity.Headers.TryAddWithoutValidation("If-Match", activityDetail.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(deleteActivity)).StatusCode);
    }

    [Fact]
    public async Task Commitment_permissions_are_independent_and_missing_csrf_is_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        var customer = await CreateCustomerAsync(admin, csrf, "commitment-customer-0002");
        var readSecret = await CreateIntegrationCredentialAsync(admin, "commitments-read", "commitments.read", "commitment-perm-001");
        using var readClient = factory.CreateClient();
        readClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readSecret);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync("/api/v1/commitments")).StatusCode);
        var deniedWrite = await SendCreateAsync(readClient, customer, "commitment-read-write-01", null);
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        var writeSecret = await CreateIntegrationCredentialAsync(admin, "commitments-write", "commitments.write", "commitment-perm-002");
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeSecret);
        var created = await SendCreateAsync(writeClient, customer, "commitment-write-create-01", null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writeClient.GetAsync("/api/v1/commitments")).StatusCode);

        var missingCsrf = await SendCreateAsync(admin, customer, "commitment-csrf-0001", null);
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
    }

    [Fact]
    public async Task Concurrent_commitment_retries_converge_and_conflicting_payload_is_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-customer-0005");
        var responses = await Task.WhenAll(
            SendCreateAsync(client, customer, "commitment-concurrent-01", csrf),
            SendCreateAsync(client, customer, "commitment-concurrent-01", csrf));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(responses.Select(async response => (await ReadCommitmentBodyAsync(response.Content)).Id));
        Assert.Equal(ids[0], ids[1]);

        var conflict = await SendCreateAsync(client, customer, "commitment-concurrent-01", csrf, "Different payload");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("idempotency_conflict", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commitment_activity_and_customer_references_must_match()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var first = await CreateCustomerAsync(client, csrf, "commitment-customer-0003");
        var second = await CreateCustomerAsync(client, csrf, "commitment-customer-0004");
        var activity = await CreateActivityAsync(client, first, csrf);

        using var mismatch = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { description = "Mismatch", category = "TASK", assignedUserId = first.UserId, activityId = activity.Id, customerId = second.CustomerId })
        };
        mismatch.Headers.Add("X-CSRF-TOKEN", csrf);
        mismatch.Headers.Add("Idempotency-Key", "commitment-mismatch-01");
        var response = await client.SendAsync(mismatch);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("commitment_customer_mismatch", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commitment_merge_patch_rejects_null_for_required_result_fields()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-patch-null-0001");
        var created = await SendCreateAsync(client, customer, "commitment-patch-null-key", csrf);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await ReadCommitmentBodyAsync(created.Content);
        var etag = created.Headers.GetValues("ETag").Single();

        foreach (var patch in new object?[] { new { description = (string?)null }, new { assignedUserId = (Guid?)null } })
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/commitments/{body.Id}")
            {
                Content = JsonContent.Create(patch)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
            request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
    }

    [Fact]
    public async Task Commitment_activity_customer_integrity_is_enforced_by_postgresql_and_ef()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var first = await CreateCustomerAsync(client, csrf, "commitment-integrity-customer-0001");
        var second = await CreateCustomerAsync(client, csrf, "commitment-integrity-customer-0002");
        var activity = await CreateActivityAsync(client, first, csrf);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();

        await InsertCommitmentDirectlyAsync(connection, first.UserId, null, null);
        await InsertCommitmentDirectlyAsync(connection, first.UserId, null, second.CustomerId);
        await InsertCommitmentDirectlyAsync(connection, first.UserId, activity.Id, first.CustomerId);
        var validCount = await CountCommitmentsAsync(connection);
        Assert.Equal(3, validCount);

        var activityWithoutCustomer = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, first.UserId, activity.Id, null));
        Assert.Equal(PostgresErrorCodes.CheckViolation, activityWithoutCustomer.SqlState);
        Assert.Equal("CK_Commitments_ActivityRequiresCustomer", activityWithoutCustomer.ConstraintName);

        var crossCustomer = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, first.UserId, activity.Id, second.CustomerId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, crossCustomer.SqlState);
        Assert.Equal("FK_Commitments_Activities_ActivityId_CustomerId", crossCustomer.ConstraintName);

        var missingActivity = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, first.UserId, Guid.NewGuid(), first.CustomerId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingActivity.SqlState);
        Assert.Equal("FK_Commitments_Activities_ActivityId_CustomerId", missingActivity.ConstraintName);

        var missingCustomer = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, first.UserId, null, Guid.NewGuid()));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingCustomer.SqlState);
        Assert.Equal("FK_Commitments_Customers_CustomerId", missingCustomer.ConstraintName);
        Assert.Equal(validCount, await CountCommitmentsAsync(connection));

        await using (var ef = CreateDbContext())
        {
            var invalid = new Commitment("EF cross-customer", CommitmentCategory.TASK, first.UserId, null,
                activity.Id, second.CustomerId, DateTime.UtcNow, first.UserId, null);
            ef.Commitments.Add(invalid);
            var efException = await Assert.ThrowsAsync<DbUpdateException>(() => ef.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(efException.InnerException).SqlState);
        }

        await using (var updateActivity = connection.CreateCommand())
        {
            updateActivity.CommandText = "UPDATE \"dictatia\".\"Activities\" SET \"CustomerId\" = @customerId WHERE \"Id\" = @activityId";
            updateActivity.Parameters.AddWithValue("customerId", second.CustomerId);
            updateActivity.Parameters.AddWithValue("activityId", activity.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => updateActivity.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
        }

        await using (var updateCommitment = connection.CreateCommand())
        {
            updateCommitment.CommandText = "UPDATE \"dictatia\".\"Commitments\" SET \"CustomerId\" = @customerId WHERE \"ActivityId\" = @activityId";
            updateCommitment.Parameters.AddWithValue("customerId", second.CustomerId);
            updateCommitment.Parameters.AddWithValue("activityId", activity.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => updateCommitment.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
        }

        await using var verify = CreateDbContext();
        Assert.Equal(validCount, await verify.Commitments.CountAsync());
        Assert.Equal(first.CustomerId, await verify.Activities.Where(item => item.Id == activity.Id).Select(item => item.CustomerId).SingleAsync());
    }

    [Fact]
    public async Task Concurrent_commitment_insert_and_activity_customer_change_preserve_integrity()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var first = await CreateCustomerAsync(client, csrf, "commitment-concurrent-integrity-0001");
        var second = await CreateCustomerAsync(client, csrf, "commitment-concurrent-integrity-0002");
        var activity = await CreateActivityAsync(client, first, csrf);

        await using var insertConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await using var updateConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await insertConnection.OpenAsync();
        await updateConnection.OpenAsync();
        await using var transaction = await insertConnection.BeginTransactionAsync();
        await InsertCommitmentDirectlyAsync(insertConnection, first.UserId, activity.Id, first.CustomerId, transaction);

        var updateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updateTask = Task.Run(async () =>
        {
            updateStarted.SetResult();
            await using var command = updateConnection.CreateCommand();
            command.CommandTimeout = 5;
            command.CommandText = "UPDATE \"dictatia\".\"Activities\" SET \"CustomerId\" = @customerId WHERE \"Id\" = @activityId";
            command.Parameters.AddWithValue("customerId", second.CustomerId);
            command.Parameters.AddWithValue("activityId", activity.Id);
            try
            {
                await command.ExecuteNonQueryAsync();
                return null;
            }
            catch (PostgresException exception)
            {
                return exception;
            }
        });

        await updateStarted.Task;
        await Task.Delay(50);
        await transaction.CommitAsync();
        var updateFailure = await updateTask;

        Assert.NotNull(updateFailure);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, updateFailure!.SqlState);
        Assert.Equal(1, await CountCommitmentsAsync(insertConnection));
        await using var verify = CreateDbContext();
        Assert.Equal(first.CustomerId, await verify.Activities.Where(item => item.Id == activity.Id).Select(item => item.CustomerId).SingleAsync());
    }

    [Fact]
    public async Task Integrity_migration_fails_clearly_when_legacy_commitments_are_inconsistent()
    {
        await postgres.ResetAsync();
        await using var db = CreateDbContext();
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261018204444_CommitmentsFoundation");

        var userId = await LegacyUserSeed.InsertAsync(db, "legacy-integrity@example.com", "Legacy integrity tester");
        var now = DateTime.UtcNow;
        var first = new Customer("Legacy first", null, null, "ES", null, null, null, null, null, null, now, userId, null);
        var second = new Customer("Legacy second", null, null, "ES", null, null, null, null, null, null, now, userId, null);
        var activity = new Activity(first.Id, ActivityType.VISIT, ActivityStatus.PLANNED, now, null, null, null, null, null, now, userId, null);
        await LegacyUserSeed.InsertCustomerAsync(db, first);
        await LegacyUserSeed.InsertCustomerAsync(db, second);

        await using (var connection = new NpgsqlConnection(postgres.Container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO "dictatia"."Activities"
                    ("Id", "CustomerId", "Title", "Type", "Status", "StartsAtUtc", "EndsAtUtc", "Notes", "Summary", "Location", "ResponsibleUserId",
                     "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId", "UpdatedByUserId", "UpdatedByIntegrationId", "ConcurrencyToken")
                VALUES (@activityId, @activityCustomerId, @activityTitle, 'VISIT', 'PLANNED', @now, NULL, NULL, NULL, NULL, NULL,
                        @now, @now, @userId, NULL, @userId, NULL, @activityToken);
                INSERT INTO "dictatia"."Commitments"
                    ("Id", "Description", "Category", "Status", "AssignedUserId", "DueDate", "ActivityId", "CustomerId",
                     "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId", "UpdatedByUserId",
                     "UpdatedByIntegrationId", "ConcurrencyToken")
                VALUES (@id, 'Legacy mismatch', 'TASK', 'OPEN', @userId, NULL, @activityId, @customerId,
                        @now, @now, @userId, NULL, @userId, NULL, @token)
                """;
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("activityId", activity.Id);
            command.Parameters.AddWithValue("activityCustomerId", first.Id);
            command.Parameters.AddWithValue("activityTitle", activity.Title);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("customerId", second.Id);
            command.Parameters.AddWithValue("now", now);
            command.Parameters.AddWithValue("activityToken", activity.ConcurrencyToken);
            command.Parameters.AddWithValue("token", Guid.NewGuid());
            await command.ExecuteNonQueryAsync();
        }

        var exception = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());
        Assert.Contains("inconsistent ActivityId and CustomerId", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("20261021050750_CommitmentActivityCustomerIntegrity", await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Commitment_foreign_keys_reject_missing_references_and_protect_referenced_rows()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "commitment-customer-0006");
        var created = await SendCreateAsync(client, customer, "commitment-fk-valid-01", csrf);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var commitment = await ReadCommitmentBodyAsync(created.Content);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        Assert.Equal(1, await CountCommitmentsAsync(connection));

        var missingCustomer = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, customer.UserId, null, Guid.NewGuid()));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingCustomer.SqlState);
        Assert.Equal("FK_Commitments_Customers_CustomerId", missingCustomer.ConstraintName);

        var missingActivity = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertCommitmentDirectlyAsync(connection, customer.UserId, Guid.NewGuid(), customer.CustomerId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingActivity.SqlState);
        Assert.Equal("FK_Commitments_Activities_ActivityId_CustomerId", missingActivity.ConstraintName);
        Assert.Equal(1, await CountCommitmentsAsync(connection));

        var customerDelete = await Assert.ThrowsAsync<PostgresException>(() =>
            DeleteCustomerDirectlyAsync(connection, customer.CustomerId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, customerDelete.SqlState);
        Assert.Equal("FK_Commitments_Customers_CustomerId", customerDelete.ConstraintName);
        Assert.True(await CommitmentExistsAsync(connection, commitment.Id));

        var activityCustomer = await CreateCustomerAsync(client, csrf, "commitment-customer-0007");
        var activity = await CreateActivityAsync(client, activityCustomer, csrf);
        var activityCommitmentResponse = await SendCreateAsync(client, activityCustomer, "commitment-fk-activity-01", csrf, "Activity reference", activity.Id);
        Assert.Equal(HttpStatusCode.Created, activityCommitmentResponse.StatusCode);
        await ReadCommitmentBodyAsync(activityCommitmentResponse.Content);

        var activityDelete = await Assert.ThrowsAsync<PostgresException>(() =>
            DeleteActivityDirectlyAsync(connection, activity.Id));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, activityDelete.SqlState);
        Assert.Equal("FK_Commitments_Activities_ActivityId_CustomerId", activityDelete.ConstraintName);
        Assert.Equal(2, await CountCommitmentsAsync(connection));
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

    private DictatiaDbContext CreateDbContext() => new(new DbContextOptionsBuilder<DictatiaDbContext>()
        .UseNpgsql(postgres.Container.GetConnectionString(), npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"))
        .Options);

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Commitment member" };
        Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, member.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return member.Id;
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email)
    {
        using var response = await PostAsync(client, "/api/v1/auth/login", await GetCsrfAsync(client),
            new { email, password = "Password123!" });
        return response.StatusCode;
    }

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await PostAsync(client, "/api/v1/auth/bootstrap", await GetCsrfAsync(client), new { email = "admin@example.com", displayName = "First Admin", password = "Password123!" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<(Guid CustomerId, Guid UserId)> CreateCustomerAsync(HttpClient client, string csrf, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        {
            Content = JsonContent.Create(new { legalName = key, taxCountryCode = "ES" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<CustomerBody>())!;
        return (body.Id, body.CreatedByUserId!.Value);
    }

    private static async Task<ActivityBody> CreateActivityAsync(HttpClient client, (Guid CustomerId, Guid UserId) customer, string csrf)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/customers/{customer.CustomerId}/activities")
        {
            Content = JsonContent.Create(new { title = "Activity", type = "VISIT", startsAtUtc = "2026-10-18T10:00:00Z", responsibleUserId = customer.UserId })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", "commitment-activity-0001");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<ActivityBody>())!;
        return body;
    }

    private static async Task<HttpResponseMessage> SendCreateAsync(HttpClient client, (Guid CustomerId, Guid UserId) customer, string key, string? csrf, string description = "Write commitment", Guid? activityId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commitments")
        {
            Content = JsonContent.Create(new { description, category = "TASK", assignedUserId = customer.UserId, customerId = customer.CustomerId, activityId })
        };
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string key)
    {
        var response = await PostAsync(admin, "/api/v1/admin/integrations", await GetCsrfAsync(admin), new { identifier, name = identifier, credentialName = identifier, permissions = new[] { permission }, expiresInDays = 365 }, ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("secret").GetString()!;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) => (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<CommitmentBody> ReadCommitmentBodyAsync(HttpContent content, string expectedCategory = "TASK", string expectedStatus = "OPEN")
    {
        using var document = JsonDocument.Parse(await content.ReadAsStringAsync());
        var root = document.RootElement;
        var category = root.GetProperty("category");
        var status = root.GetProperty("status");
        Assert.Equal(JsonValueKind.String, category.ValueKind);
        Assert.Equal(JsonValueKind.String, status.ValueKind);
        Assert.Equal(expectedCategory, category.GetString());
        Assert.Equal(expectedStatus, status.GetString());
        return root.Deserialize<CommitmentBody>(WebJsonOptions)!;
    }

    private static async Task<CommitmentListBody> ReadCommitmentListBodyAsync(HttpContent content)
    {
        using var document = JsonDocument.Parse(await content.ReadAsStringAsync());
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            Assert.Equal(JsonValueKind.String, item.GetProperty("category").ValueKind);
            Assert.Equal(JsonValueKind.String, item.GetProperty("status").ValueKind);
            Assert.Equal("TASK", item.GetProperty("category").GetString());
            Assert.Equal("OPEN", item.GetProperty("status").GetString());
        }
        return document.RootElement.Deserialize<CommitmentListBody>(WebJsonOptions)!;
    }

    private static async Task InsertCommitmentDirectlyAsync(NpgsqlConnection connection, Guid assignedUserId, Guid? activityId, Guid? customerId, NpgsqlTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO "dictatia"."Commitments"
                ("Id", "Description", "Category", "Status", "AssignedUserId", "DueDate", "ActivityId", "CustomerId",
                 "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId", "UpdatedByUserId",
                 "UpdatedByIntegrationId", "ConcurrencyToken")
            VALUES (@id, 'Direct FK probe', 'TASK', 'OPEN', @assignedUserId, NULL, @activityId, @customerId,
                    @now, @now, @actorUserId, NULL, @actorUserId, NULL, @token);
            """;
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("assignedUserId", assignedUserId);
        command.Parameters.AddWithValue("activityId", (object?)activityId ?? DBNull.Value);
        command.Parameters.AddWithValue("customerId", (object?)customerId ?? DBNull.Value);
        command.Parameters.AddWithValue("now", DateTime.UtcNow);
        command.Parameters.AddWithValue("actorUserId", assignedUserId);
        command.Parameters.AddWithValue("token", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteCustomerDirectlyAsync(NpgsqlConnection connection, Guid customerId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM \"dictatia\".\"Customers\" WHERE \"Id\" = @id";
        command.Parameters.AddWithValue("id", customerId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteActivityDirectlyAsync(NpgsqlConnection connection, Guid activityId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM \"dictatia\".\"Activities\" WHERE \"Id\" = @id";
        command.Parameters.AddWithValue("id", activityId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> CountCommitmentsAsync(NpgsqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"dictatia\".\"Commitments\"";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<bool> CommitmentExistsAsync(NpgsqlConnection connection, Guid commitmentId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM \"dictatia\".\"Commitments\" WHERE \"Id\" = @id)";
        command.Parameters.AddWithValue("id", commitmentId);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body, (string Name, string Value)? extra = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (extra is { } header) request.Headers.Add(header.Name, header.Value);
        return await client.SendAsync(request);
    }

    private sealed record CsrfToken(string Token);
    private sealed record CustomerBody(Guid Id, Guid? CreatedByUserId);
    private sealed record ActivityBody(Guid Id);
    private sealed record CommitmentBody(Guid Id, string Description, string Category, string Status, Guid AssignedUserId, string? AssignedUserDisplayName, DateOnly? DueDate, Guid? ActivityId, Guid? CustomerId);
    private sealed record CommitmentListBody(CommitmentBody[] Items, int Page, int PageSize, int Total);
}
