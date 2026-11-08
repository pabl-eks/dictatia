using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Contacts.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class ActivityPersistenceIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Activities_and_links_persist_with_restrictive_fks_and_expected_indexes()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, customer, contact) = await SeedCustomerAndContactAsync(db);
        var activity = NewActivity(customer.Id, userId);

        db.Activities.Add(activity);
        db.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contact.Id, customer.Id, customer.Id));
        await db.SaveChangesAsync();

        await using var queryContext = CreateContext();
        var persisted = await queryContext.Activities
            .Include(item => item.Contacts)
            .SingleAsync(item => item.Id == activity.Id);
        Assert.Equal(customer.Id, persisted.CustomerId);
        Assert.Equal(ActivityType.VISIT, persisted.Type);
        Assert.Equal(ActivityStatus.PLANNED, persisted.Status);
        Assert.Equal(DateTimeKind.Utc, persisted.StartsAtUtc.Kind);
        Assert.Single(persisted.Contacts);
        Assert.Equal(contact.Id, persisted.Contacts.Single().ContactId);
        Assert.Equal(customer.Id, persisted.Contacts.Single().CustomerId);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var indexes = connection.CreateCommand();
        indexes.CommandText = """
            SELECT COUNT(*) FROM pg_indexes
            WHERE schemaname = 'dictatia' AND tablename = 'Activities'
            AND indexname IN ('IX_Activities_Status', 'IX_Activities_StartsAtUtc',
                                'IX_Activities_CustomerTimeline')
            """;
        Assert.Equal(3L, (long)(await indexes.ExecuteScalarAsync())!);

        await using var customerFk = connection.CreateCommand();
        customerFk.CommandText = "SELECT delete_rule FROM information_schema.referential_constraints WHERE constraint_schema = 'dictatia' AND constraint_name = 'FK_Activities_Customers_CustomerId'";
        Assert.True((string)(await customerFk.ExecuteScalarAsync())! is "NO ACTION" or "RESTRICT");
        await using var contactFk = connection.CreateCommand();
        contactFk.CommandText = "SELECT COUNT(*) FROM pg_constraint WHERE connamespace = 'dictatia'::regnamespace AND conrelid = '\"dictatia\".\"ActivityContacts\"'::regclass AND contype = 'f' AND conname IN ('FK_ActivityContacts_Activities_ActivityId_CustomerId', 'FK_ActivityContacts_Contacts_ContactId_CustomerId')";
        Assert.Equal(2L, (long)(await contactFk.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Database_checks_reject_invalid_activity_type_and_end_order()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, customer, _) = await SeedCustomerAndContactAsync(db);
        var activity = NewActivity(customer.Id, userId);
        db.Activities.Add(activity);
        await db.SaveChangesAsync();

        await using (var invalidType = new NpgsqlConnection(postgres.Container.GetConnectionString()))
        {
            await invalidType.OpenAsync();
            await using var command = invalidType.CreateCommand();
            command.CommandText = "UPDATE \"dictatia\".\"Activities\" SET \"Type\" = 'UNKNOWN' WHERE \"Id\" = @id";
            command.Parameters.AddWithValue("id", activity.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        }

        await using (var invalidEnd = new NpgsqlConnection(postgres.Container.GetConnectionString()))
        {
            await invalidEnd.OpenAsync();
            await using var command = invalidEnd.CreateCommand();
            command.CommandText = "UPDATE \"dictatia\".\"Activities\" SET \"EndsAtUtc\" = \"StartsAtUtc\" - INTERVAL '1 second' WHERE \"Id\" = @id";
            command.Parameters.AddWithValue("id", activity.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        }
    }

    [Fact]
    public async Task Database_rejects_activity_without_a_customer()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, customer, _) = await SeedCustomerAndContactAsync(db);
        var activity = NewActivity(customer.Id, userId);

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "dictatia"."Activities"
                ("Id", "CustomerId", "Type", "Status", "StartsAtUtc", "EndsAtUtc", "Notes", "Summary", "Location",
                 "ResponsibleUserId", "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId",
                 "UpdatedByUserId", "UpdatedByIntegrationId", "ConcurrencyToken")
            VALUES (@id, NULL, 'VISIT', 'PLANNED', @startsAtUtc, NULL, NULL, NULL, NULL,
                    NULL, @now, @now, @userId, NULL, @userId, NULL, @token)
            """;
        command.Parameters.AddWithValue("id", activity.Id);
        command.Parameters.AddWithValue("startsAtUtc", activity.StartsAtUtc);
        command.Parameters.AddWithValue("now", DateTime.UtcNow);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("token", Guid.NewGuid());
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.NotNullViolation, exception.SqlState);

        Assert.Empty(await db.Activities.Where(item => item.Id == activity.Id).ToListAsync());
    }

    [Fact]
    public async Task Activity_contact_links_reject_missing_and_duplicate_contacts()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, customer, contact) = await SeedCustomerAndContactAsync(db);
        var activity = NewActivity(customer.Id, userId);
        db.Activities.Add(activity);
        db.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contact.Id, customer.Id, customer.Id));
        await db.SaveChangesAsync();

        await using (var duplicateContext = CreateContext())
        {
            duplicateContext.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contact.Id, customer.Id, customer.Id));
            var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
            Assert.IsType<PostgresException>(duplicate.InnerException);
        }

        await using (var missingContext = CreateContext())
        {
            missingContext.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, Guid.NewGuid(), customer.Id, customer.Id));
            var missing = await Assert.ThrowsAsync<DbUpdateException>(() => missingContext.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(missing.InnerException).SqlState);
        }
    }

    [Fact]
    public async Task Database_rejects_cross_customer_contact_associations()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, firstCustomer, _) = await SeedCustomerAndContactAsync(db, "first-sql@example.com");
        var (_, secondCustomer, secondContact) = await SeedCustomerAndContactAsync(db, "second-sql@example.com");
        var activity = NewActivity(firstCustomer.Id, userId);
        db.Activities.Add(activity);
        await db.SaveChangesAsync();

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "dictatia"."ActivityContacts" ("ActivityId", "ContactId", "CustomerId")
            VALUES (@activityId, @contactId, @customerId)
            """;
        command.Parameters.AddWithValue("activityId", activity.Id);
        command.Parameters.AddWithValue("contactId", secondContact.Id);
        command.Parameters.AddWithValue("customerId", firstCustomer.Id);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);

        await using var verifyContext = CreateContext();
        Assert.Empty(await verifyContext.ActivityContacts.Where(link => link.ActivityId == activity.Id).ToListAsync());
        Assert.Equal(secondCustomer.Id, await verifyContext.Contacts.Where(item => item.Id == secondContact.Id).Select(item => item.CustomerId).SingleAsync());
    }

    [Fact]
    public async Task Ef_rejects_cross_customer_contact_associations_with_composite_foreign_keys()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, firstCustomer, _) = await SeedCustomerAndContactAsync(db, "first-ef@example.com");
        var (_, secondCustomer, secondContact) = await SeedCustomerAndContactAsync(db, "second-ef@example.com");
        var activity = NewActivity(firstCustomer.Id, userId);
        db.Activities.Add(activity);
        await db.SaveChangesAsync();

        // The factory guard is intentionally given matching customer arguments;
        // the persisted Contact row still belongs to the other customer.
        db.ActivityContacts.Add(ActivityContact.ForCustomer(
            activity.Id, secondContact.Id, firstCustomer.Id, firstCustomer.Id));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);

        await using var verifyContext = CreateContext();
        Assert.Empty(await verifyContext.ActivityContacts.Where(link => link.ActivityId == activity.Id).ToListAsync());
        Assert.Equal(secondCustomer.Id, await verifyContext.Contacts.Where(item => item.Id == secondContact.Id).Select(item => item.CustomerId).SingleAsync());
    }

    [Fact]
    public async Task Activity_references_block_customer_and_contact_deletion()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, customer, contact) = await SeedCustomerAndContactAsync(db);
        var activity = NewActivity(customer.Id, userId);
        db.Activities.Add(activity);
        db.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contact.Id, customer.Id, customer.Id));
        await db.SaveChangesAsync();

        await using var contactContext = CreateContext();
        var contactToDelete = await contactContext.Contacts.SingleAsync(item => item.Id == contact.Id);
        contactContext.Contacts.Remove(contactToDelete);
        var contactDelete = await Assert.ThrowsAsync<DbUpdateException>(() => contactContext.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(contactDelete.InnerException).SqlState);

        await using var customerContext = CreateContext();
        var customerToDelete = await customerContext.Customers.SingleAsync(item => item.Id == customer.Id);
        customerContext.Customers.Remove(customerToDelete);
        var customerDelete = await Assert.ThrowsAsync<DbUpdateException>(() => customerContext.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(customerDelete.InnerException).SqlState);
    }

    [Fact]
    public async Task Activity_updates_use_the_existing_optimistic_concurrency_token()
    {
        await postgres.ResetAsync();
        await using var seedContext = CreateContext();
        await seedContext.Database.MigrateAsync();
        var (userId, customer, _) = await SeedCustomerAndContactAsync(seedContext);
        var activity = NewActivity(customer.Id, userId);
        seedContext.Activities.Add(activity);
        await seedContext.SaveChangesAsync();

        await using var firstContext = CreateContext();
        await using var secondContext = CreateContext();
        var first = await firstContext.Activities.SingleAsync(item => item.Id == activity.Id);
        var second = await secondContext.Activities.SingleAsync(item => item.Id == activity.Id);
        first.ApplyUpdate(ActivityType.CALL, ActivityStatus.COMPLETED, first.StartsAtUtc, first.EndsAtUtc,
            "first", first.Summary, first.Location, first.ResponsibleUserId, DateTime.UtcNow.AddMinutes(1), userId, null);
        await firstContext.SaveChangesAsync();
        var tokenAfterFirstSave = first.ConcurrencyToken;

        second.ApplyUpdate(ActivityType.VISIT, ActivityStatus.CANCELLED, second.StartsAtUtc, second.EndsAtUtc,
            second.Notes, "stale", second.Location, second.ResponsibleUserId, DateTime.UtcNow.AddMinutes(2), userId, null);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => secondContext.SaveChangesAsync());

        await using var verifyContext = CreateContext();
        var persisted = await verifyContext.Activities.SingleAsync(item => item.Id == activity.Id);
        Assert.Equal(tokenAfterFirstSave, persisted.ConcurrencyToken);
        Assert.Equal("first", persisted.Notes);
        Assert.Equal(ActivityStatus.COMPLETED, persisted.Status);
    }

    [Fact]
    public async Task Migration_upgrades_existing_contact_data_without_backfill_or_data_loss()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261016051900_SharedContactsFoundation");
        var (_, customer, contact) = await SeedCustomerAndContactAsync(db);

        await migrator.MigrateAsync();

        await using var verifyContext = CreateContext();
        Assert.True(await verifyContext.Customers.AnyAsync(item => item.Id == customer.Id && item.CommercialGroupId == null));
        Assert.True(await verifyContext.Contacts.AnyAsync(item => item.Id == contact.Id && item.CustomerId == customer.Id));
        Assert.Empty(await verifyContext.Activities.ToListAsync());
        Assert.Empty(await verifyContext.ActivityContacts.ToListAsync());
    }

    [Fact]
    public async Task Mvp012_migration_preserves_existing_crm_rows_with_standard_origin_and_null_capture_time()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261103120000_AiJobProviderFailureCodes");
        var (userId, customer, _) = await SeedCustomerAndContactAsync(db, "mvp012-migration@example.com");
        var now = DateTime.UtcNow;
        var activityId = Guid.NewGuid();
        var commitmentId = Guid.NewGuid();
        var note = new PrivateNote(userId, "Fictional legacy note", null, now);
        db.PrivateNotes.Add(note);
        await db.SaveChangesAsync();

        await using (var connection = new NpgsqlConnection(postgres.Container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO "dictatia"."Activities"
                    ("Id", "CustomerId", "Title", "Type", "Status", "StartsAtUtc", "EndsAtUtc", "Notes", "Summary", "Location", "ResponsibleUserId", "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId", "UpdatedByUserId", "UpdatedByIntegrationId", "ConcurrencyToken")
                VALUES (@activityId, @customerId, 'Legacy visit', 'VISIT', 'COMPLETED', @now, NULL, NULL, NULL, NULL, NULL, @now, @now, @userId, NULL, @userId, NULL, @activityToken);
                INSERT INTO "dictatia"."Commitments"
                    ("Id", "Description", "Category", "Status", "AssignedUserId", "DueDate", "ActivityId", "CustomerId", "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId", "UpdatedByUserId", "UpdatedByIntegrationId", "ConcurrencyToken")
                VALUES (@commitmentId, 'Legacy task', 'TASK', 'OPEN', @userId, NULL, @activityId, @customerId, @now, @now, @userId, NULL, @userId, NULL, @commitmentToken);
                INSERT INTO "dictatia"."PrivateNoteAudioClips"
                    ("Id", "PrivateNoteId", "OriginalFileName", "ContentType", "ByteLength", "DurationSeconds", "StorageKey", "CreatedAtUtc")
                VALUES (@clipId, @noteId, 'legacy.wav', 'audio/wav', 1, 1, @storageKey, @now);
                """;
            command.Parameters.AddWithValue("activityId", activityId);
            command.Parameters.AddWithValue("commitmentId", commitmentId);
            command.Parameters.AddWithValue("clipId", Guid.NewGuid());
            command.Parameters.AddWithValue("noteId", note.Id);
            command.Parameters.AddWithValue("customerId", customer.Id);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("now", now);
            command.Parameters.AddWithValue("activityToken", Guid.NewGuid());
            command.Parameters.AddWithValue("commitmentToken", Guid.NewGuid());
            command.Parameters.AddWithValue("storageKey", "mvp012-legacy-migration.wav");
            await command.ExecuteNonQueryAsync();
        }

        await migrator.MigrateAsync();

        await using var verify = CreateContext();
        Assert.Equal(ActivityCreationOrigin.STANDARD, await verify.Activities.Where(item => item.Id == activityId).Select(item => item.CreationOrigin).SingleAsync());
        Assert.Equal(CommitmentCreationOrigin.STANDARD, await verify.Commitments.Where(item => item.Id == commitmentId).Select(item => item.CreationOrigin).SingleAsync());
        Assert.Null(await verify.PrivateNoteAudioClips.Where(item => item.PrivateNoteId == note.Id).Select(item => item.RecordedAtUtc).SingleAsync());
    }

    [Fact]
    public async Task Activity_titles_migration_backfills_existing_rows_deterministically()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261017085941_ManualActivitiesFoundation");
        var (userId, customer, _) = await SeedCustomerAndContactAsync(db, "legacy-title@example.com");
        var activityId = Guid.NewGuid();
        var startsAtUtc = new DateTime(2026, 10, 17, 10, 30, 0, DateTimeKind.Utc);

        await using (var connection = new NpgsqlConnection(postgres.Container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO "dictatia"."Activities"
                    ("Id", "CustomerId", "Type", "Status", "StartsAtUtc", "EndsAtUtc", "Notes", "Summary", "Location",
                     "ResponsibleUserId", "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "CreatedByIntegrationId",
                     "UpdatedByUserId", "UpdatedByIntegrationId", "ConcurrencyToken")
                VALUES
                    (@id, @customerId, 'VISIT', 'PLANNED', @startsAtUtc, NULL, NULL, NULL, NULL,
                     NULL, @createdAtUtc, @updatedAtUtc, @userId, NULL, @userId, NULL, @concurrencyToken)
                """;
            command.Parameters.AddWithValue("id", activityId);
            command.Parameters.AddWithValue("customerId", customer.Id);
            command.Parameters.AddWithValue("startsAtUtc", startsAtUtc);
            command.Parameters.AddWithValue("createdAtUtc", startsAtUtc);
            command.Parameters.AddWithValue("updatedAtUtc", startsAtUtc);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("concurrencyToken", Guid.NewGuid());
            await command.ExecuteNonQueryAsync();
        }

        await migrator.MigrateAsync();

        await using var verifyContext = CreateContext();
        var title = await verifyContext.Activities
            .Where(item => item.Id == activityId)
            .Select(item => item.Title)
            .SingleAsync();
        Assert.Equal("VISIT — 2026-10-17 10:30 UTC", title);
    }

    [Fact]
    public async Task Migration_down_removes_only_the_activity_tables()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync();
        await migrator.MigrateAsync("20261016051900_SharedContactsFoundation");

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'dictatia' AND table_name IN ('Activities', 'ActivityContacts')
            """;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.False(await reader.ReadAsync());
        }

        await using var existingTables = connection.CreateCommand();
        existingTables.CommandText = """
            SELECT COUNT(*)
            FROM information_schema.tables
            WHERE table_schema = 'dictatia' AND table_name IN ('Customers', 'Contacts')
            """;
        Assert.Equal(2L, (long)(await existingTables.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Cross_customer_contact_associations_are_rejected_before_persistence()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, firstCustomer, _) = await SeedCustomerAndContactAsync(db, "first@example.com");
        var (_, secondCustomer, secondContact) = await SeedCustomerAndContactAsync(db, "second@example.com");
        var activity = NewActivity(firstCustomer.Id, userId);
        db.Activities.Add(activity);
        await db.SaveChangesAsync();

        Assert.Throws<ArgumentException>(() => ActivityContact.ForCustomer(
            activity.Id, secondContact.Id, firstCustomer.Id, secondCustomer.Id));
        Assert.Empty(await db.ActivityContacts.Where(link => link.ActivityId == activity.Id).ToListAsync());
    }

    [Fact]
    public async Task Concurrent_association_and_customer_reference_change_leave_consistent_rows()
    {
        await postgres.ResetAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (userId, firstCustomer, firstContact) = await SeedCustomerAndContactAsync(db, "concurrent-first@example.com");
        var (_, secondCustomer, _) = await SeedCustomerAndContactAsync(db, "concurrent-second@example.com");
        var activity = NewActivity(firstCustomer.Id, userId);
        db.Activities.Add(activity);
        await db.SaveChangesAsync();

        await using var linkConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await linkConnection.OpenAsync();
        await using var linkTransaction = await linkConnection.BeginTransactionAsync();
        await using (var linkCommand = linkConnection.CreateCommand())
        {
            linkCommand.Transaction = linkTransaction;
            linkCommand.CommandText = """
                INSERT INTO "dictatia"."ActivityContacts" ("ActivityId", "ContactId", "CustomerId")
                VALUES (@activityId, @contactId, @customerId)
                """;
            linkCommand.Parameters.AddWithValue("activityId", activity.Id);
            linkCommand.Parameters.AddWithValue("contactId", firstContact.Id);
            linkCommand.Parameters.AddWithValue("customerId", firstCustomer.Id);
            await linkCommand.ExecuteNonQueryAsync();
        }

        await using var updateConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await updateConnection.OpenAsync();
        await using var updateTransaction = await updateConnection.BeginTransactionAsync();
        await using var updateCommand = updateConnection.CreateCommand();
        updateCommand.Transaction = updateTransaction;
        updateCommand.CommandText = "UPDATE \"dictatia\".\"Contacts\" SET \"CustomerId\" = @customerId WHERE \"Id\" = @contactId";
        updateCommand.Parameters.AddWithValue("customerId", secondCustomer.Id);
        updateCommand.Parameters.AddWithValue("contactId", firstContact.Id);
        var updateTask = updateCommand.ExecuteNonQueryAsync();

        var completedBeforeCommit = await Task.WhenAny(updateTask, Task.Delay(TimeSpan.FromSeconds(1)));
        Assert.NotSame(updateTask, completedBeforeCommit);
        await linkTransaction.CommitAsync();
        var exception = await Assert.ThrowsAsync<PostgresException>(() => updateTask);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
        await updateTransaction.RollbackAsync();

        await using var verifyContext = CreateContext();
        var persistedLink = await verifyContext.ActivityContacts.SingleAsync(link => link.ActivityId == activity.Id && link.ContactId == firstContact.Id);
        Assert.Equal(firstCustomer.Id, persistedLink.CustomerId);
        Assert.Equal(firstCustomer.Id, await verifyContext.Contacts.Where(item => item.Id == firstContact.Id).Select(item => item.CustomerId).SingleAsync());

        await using var activityConnection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await activityConnection.OpenAsync();
        await using var activityCommand = activityConnection.CreateCommand();
        activityCommand.CommandText = "UPDATE \"dictatia\".\"Activities\" SET \"CustomerId\" = @customerId WHERE \"Id\" = @activityId";
        activityCommand.Parameters.AddWithValue("customerId", secondCustomer.Id);
        activityCommand.Parameters.AddWithValue("activityId", activity.Id);
        var activityException = await Assert.ThrowsAsync<PostgresException>(() => activityCommand.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, activityException.SqlState);
    }

    private DictatiaDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql(postgres.Container.GetConnectionString(), npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"))
            .Options;
        return new DictatiaDbContext(options);
    }

    private static Activity NewActivity(Guid customerId, Guid userId) => new(
        customerId,
        ActivityType.VISIT,
        ActivityStatus.PLANNED,
        DateTime.UtcNow.AddMinutes(10),
        DateTime.UtcNow.AddMinutes(70),
        "Notes",
        null,
        "Madrid",
        null,
        DateTime.UtcNow,
        userId,
        null);

    private static async Task<(Guid UserId, Customer Customer, Contact Contact)> SeedCustomerAndContactAsync(
        DictatiaDbContext db,
        string email = "activity@example.com")
    {
        var userId = Guid.NewGuid();
        db.Users.Add(new ApplicationUser
        {
            Id = userId,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "Activity tester",
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString()
        });
        var now = DateTime.UtcNow;
        var customer = new Customer("Activity customer", null, null, "ES", null, null, null, null, null, null, now, userId, null);
        var contact = new Contact(customer.Id, "Activity contact", null, null, null, now, userId, null);
        db.Customers.Add(customer);
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return (userId, customer, contact);
    }
}
