using System.Data;
using System.Reflection;
using System.Text.Json;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Contacts.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.DemoData.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.DemoData.Application;

public sealed record DemoDataSeedResult(
    string Version,
    int GroupCount,
    int CustomerCount,
    int ContactCount,
    int ActivityCount,
    int CommitmentCount,
    IReadOnlyDictionary<string, int> ActivitiesByType,
    DateTime SeededAtUtc,
    bool Replayed);

public sealed record DemoDataSeedOutcome(DemoDataSeedResult? Result, string? ConflictCode)
{
    public static DemoDataSeedOutcome Success(DemoDataSeedResult result) => new(result, null);
    public static DemoDataSeedOutcome Conflict(string code) => new(null, code);
}

public sealed class DemoDataSeedService(
    DictatiaDbContext db,
    CommercialGroupService commercialGroups,
    CustomerService customers,
    ContactService contacts,
    ActivityService activities,
    CommitmentService commitments,
    TimeProvider timeProvider)
{
    public const string CurrentVersion = "demo-v2";
    private const string RequestFingerprint = "demo-v2-seed-request";
    private const long AdvisoryLockId = 1_129_131_569;
    private const string FixtureResourceName = "Dictatia.Api.DemoData.Data.demo-data-v2.json";

    public async Task<DemoDataSeedOutcome> SeedAsync(
        Guid administratorUserId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (administratorUserId == Guid.Empty) throw new ArgumentException("An active administrator is required.", nameof(administratorUserId));
        if (idempotencyKey.Length is < 16 or > 128 || idempotencyKey.Any(char.IsControl))
            return DemoDataSeedOutcome.Conflict("validation_error");

        await db.Database.OpenConnectionAsync(cancellationToken);
        var lockAcquired = false;
        try
        {
            // The session lock serializes seed calls before their transaction snapshots are taken.
            await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_lock({AdvisoryLockId})", cancellationToken);
            lockAcquired = true;

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var existing = await db.DemoDataSeedRecords.SingleOrDefaultAsync(
                    record => record.Version == CurrentVersion, cancellationToken);
                if (existing is not null)
                {
                    if (!string.Equals(existing.IdempotencyKey, idempotencyKey, StringComparison.Ordinal) ||
                        !string.Equals(existing.RequestFingerprint, RequestFingerprint, StringComparison.Ordinal))
                        return DemoDataSeedOutcome.Conflict("demo_data_already_seeded");

                    await transaction.CommitAsync(cancellationToken);
                    return DemoDataSeedOutcome.Success(ToResult(existing, replayed: true));
                }

                if (await db.DemoDataSeedRecords.AnyAsync(cancellationToken))
                    return DemoDataSeedOutcome.Conflict("demo_data_already_seeded");

                if (!await IsBusinessWorkspaceEmptyAsync(cancellationToken))
                    return DemoDataSeedOutcome.Conflict("demo_data_workspace_not_empty");

                var fixture = LoadFixture();
                var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                var dateBasedRandom = new Random(DateOnly.FromDateTime(nowUtc).DayNumber);
                var createdGroups = new Dictionary<string, CommercialGroup>(StringComparer.Ordinal);
                foreach (var groupFixture in fixture.Groups)
                {
                    var created = await commercialGroups.CreateForDemoDataInTransactionAsync(
                        groupFixture.Name, groupFixture.Description, administratorUserId, nowUtc, cancellationToken);
                    if (created.Group is null)
                        throw new InvalidOperationException("The versioned demo fixture contains invalid CommercialGroup data.");
                    createdGroups.Add(groupFixture.Key, created.Group);
                }
                await db.SaveChangesAsync(cancellationToken);

                var createdCustomers = new List<(DemoCustomer Fixture, Dictatia.Api.Customers.Domain.Customer Customer)>(fixture.Customers.Count);
                foreach (var customerFixture in fixture.Customers)
                {
                    Guid? commercialGroupId = null;
                    if (customerFixture.GroupKey is { } groupKey)
                    {
                        if (!createdGroups.TryGetValue(groupKey, out var group))
                            throw new InvalidOperationException("The versioned demo fixture references an unknown CommercialGroup.");
                        commercialGroupId = group.Id;
                    }
                    var command = new CreateCustomerCommand(
                        customerFixture.LegalName, null, null, "ES", null, null, null, null, commercialGroupId,
                        [new CreateAddressCommand("Principal", customerFixture.AddressLine1, null, null,
                            customerFixture.PostalCode, customerFixture.Locality, customerFixture.Province, "ES", true,
                            customerFixture.Latitude, customerFixture.Longitude)]);
                    var created = await customers.CreateForDemoDataInTransactionAsync(
                        command, administratorUserId, nowUtc, cancellationToken);
                    if (created.Customer is null)
                        throw new InvalidOperationException("The versioned demo fixture contains invalid Customer data.");
                    createdCustomers.Add((customerFixture, created.Customer));
                }

                // Persist Customers first so ActivityService can apply its normal customer lock and reference checks.
                await db.SaveChangesAsync(cancellationToken);

                var counts = fixture.Activities.ToDictionary(item => item.Type, _ => 0, StringComparer.Ordinal);
                var visitIdsByCustomer = new Dictionary<Guid, Guid>();
                for (var customerIndex = 0; customerIndex < createdCustomers.Count; customerIndex++)
                {
                    var (customerFixture, customer) = createdCustomers[customerIndex];
                    for (var activityIndex = 0; activityIndex < fixture.Activities.Count; activityIndex++)
                    {
                        var template = fixture.Activities[activityIndex];
                        if (!Enum.TryParse<ActivityType>(template.Type, ignoreCase: false, out var type) || !Enum.IsDefined(type))
                            throw new InvalidOperationException("The versioned demo fixture contains an unsupported Activity type.");

                        var completedDaysAgo = 14 + customerIndex * 28 + dateBasedRandom.Next(0, 16);
                        var plannedDayMagnitude = 14 + customerIndex * 12 + dateBasedRandom.Next(0, 12);
                        var plannedOffsetDays = customerIndex % 2 == 0 ? plannedDayMagnitude : -plannedDayMagnitude;
                        var completedStart = UtcAt(nowUtc.Date.AddDays(-completedDaysAgo), 9 + activityIndex, isFuture: false);
                        var plannedStart = UtcAt(nowUtc.Date.AddDays(plannedOffsetDays), 13 + activityIndex, plannedOffsetDays > 0);
                        var location = type == ActivityType.VISIT
                            ? $"{customerFixture.AddressLine1}, {customerFixture.Locality}"
                            : null;
                        var latitude = type == ActivityType.VISIT ? customerFixture.Latitude : (decimal?)null;
                        var longitude = type == ActivityType.VISIT ? customerFixture.Longitude : (decimal?)null;

                        var title = RenderDemoText(template.Title, customerFixture);
                        var summary = RenderDemoText(template.Summary, customerFixture);
                        foreach (var (status, startsAtUtc, suffix) in new[]
                        {
                            (ActivityStatus.COMPLETED, completedStart, "(completada)"),
                            (ActivityStatus.PLANNED, plannedStart, "(planificada)")
                        })
                        {
                            var command = new ActivityService.CreateActivityCommand(
                                $"{title} {suffix}", type, status, startsAtUtc,
                                status == ActivityStatus.COMPLETED ? startsAtUtc.AddMinutes(45) : null,
                                null, summary, location, null, [], latitude, longitude);
                            var created = await activities.CreateForDemoDataInTransactionAsync(
                                customer.Id, command, administratorUserId, nowUtc, cancellationToken);
                            if (created.Activity is null)
                                throw new InvalidOperationException("The versioned demo fixture contains invalid Activity data.");
                            counts[template.Type]++;
                            if (type == ActivityType.VISIT && status == ActivityStatus.COMPLETED)
                                visitIdsByCustomer[customer.Id] = created.Activity.Id;
                        }
                    }
                }

                // Persist Activities before adding related Commitments so the owning module can validate their references.
                await db.SaveChangesAsync(cancellationToken);

                var contactCount = 0;
                var commitmentCount = 0;
                for (var customerIndex = 0; customerIndex < createdCustomers.Count; customerIndex++)
                {
                    var (customerFixture, customer) = createdCustomers[customerIndex];
                    foreach (var contactFixture in fixture.Contacts)
                    {
                        var created = await contacts.CreateForDemoDataInTransactionAsync(
                            customer.Id, contactFixture.Name, contactFixture.Role, null, null,
                            administratorUserId, nowUtc, cancellationToken);
                        if (created.Contact is null)
                            throw new InvalidOperationException("The versioned demo fixture contains invalid Contact data.");
                        contactCount++;
                    }

                    if (!visitIdsByCustomer.TryGetValue(customer.Id, out var visitId))
                        throw new InvalidOperationException("The versioned demo fixture did not produce a visit Activity for a Customer.");
                    foreach (var commitmentFixture in fixture.Commitments)
                    {
                        if (!Enum.TryParse<CommitmentCategory>(commitmentFixture.Category, ignoreCase: false, out var category) ||
                            !Enum.IsDefined(category))
                            throw new InvalidOperationException("The versioned demo fixture contains an unsupported Commitment category.");

                        var dueDayMagnitude = 15 + customerIndex * 22 + dateBasedRandom.Next(0, 14);
                        var dueOffsetDays = commitmentFixture.DueOffsetDays > 0 ? dueDayMagnitude : -dueDayMagnitude;
                        var dueDate = ToBusinessDay(DateOnly.FromDateTime(nowUtc.AddDays(dueOffsetDays)), dueOffsetDays > 0);
                        var command = new CommitmentService.CreateCommitmentCommand(
                            RenderDemoText(commitmentFixture.Description, customerFixture), category,
                            administratorUserId, dueDate, visitId, customer.Id);
                        var created = await commitments.CreateForDemoDataInTransactionAsync(
                            command, customer.Id, visitId, administratorUserId, nowUtc, cancellationToken);
                        if (created.Commitment is null)
                            throw new InvalidOperationException("The versioned demo fixture contains invalid Commitment data.");
                        commitmentCount++;
                    }
                }

                var orderedCounts = counts.OrderBy(item => item.Key, StringComparer.Ordinal)
                    .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
                var marker = new DemoDataSeedRecord(CurrentVersion, idempotencyKey, RequestFingerprint,
                    administratorUserId, nowUtc, createdGroups.Count, createdCustomers.Count, contactCount,
                    counts.Values.Sum(), commitmentCount,
                    JsonSerializer.Serialize(orderedCounts));
                db.DemoDataSeedRecords.Add(marker);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return DemoDataSeedOutcome.Success(ToResult(marker, replayed: false));
            }
            catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.UniqueViolation)
            {
                await transaction.RollbackAsync(cancellationToken);
                return DemoDataSeedOutcome.Conflict("demo_data_concurrent_change");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return DemoDataSeedOutcome.Conflict("demo_data_concurrent_change");
            }
        }
        finally
        {
            if (lockAcquired)
                await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_unlock({AdvisoryLockId})", CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<bool> IsBusinessWorkspaceEmptyAsync(CancellationToken cancellationToken) =>
        !await db.Customers.AnyAsync(cancellationToken) &&
        !await db.CustomerAddresses.AnyAsync(cancellationToken) &&
        !await db.CommercialGroups.AnyAsync(cancellationToken) &&
        !await db.Contacts.AnyAsync(cancellationToken) &&
        !await db.Activities.AnyAsync(cancellationToken) &&
        !await db.ActivityContacts.AnyAsync(cancellationToken) &&
        !await db.Commitments.AnyAsync(cancellationToken) &&
        !await db.PrivateNotes.AnyAsync(cancellationToken) &&
        !await db.PrivateNoteAudioClips.AnyAsync(cancellationToken) &&
        !await db.AiJobs.AnyAsync(cancellationToken) &&
        !await db.AiProposals.AnyAsync(cancellationToken) &&
        !await db.CustomerDeletionAudits.AnyAsync(cancellationToken);

    private static DemoDataFixture LoadFixture()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(FixtureResourceName)
            ?? throw new InvalidOperationException("The versioned demo data fixture is missing.");
        var fixture = JsonSerializer.Deserialize<DemoDataFixture>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("The versioned demo data fixture is invalid.");
        var types = Enum.GetNames<ActivityType>().ToHashSet(StringComparer.Ordinal);
        var groupKeys = fixture.Groups.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var groupCounts = fixture.Customers.Where(customer => customer.GroupKey is not null)
            .GroupBy(customer => customer.GroupKey!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        if (fixture.Version != CurrentVersion || fixture.Groups.Count != 2 || groupKeys.Count != fixture.Groups.Count ||
            fixture.Customers.Count != 10 || groupCounts.Count != 2 || groupCounts.Any(item => item.Value != 3) ||
            fixture.Customers.Count(customer => customer.GroupKey is null) != 4 ||
            fixture.Customers.Any(customer => customer.GroupKey is not null && !groupKeys.Contains(customer.GroupKey)) ||
            fixture.Customers.Select(customer => customer.LegalName).Distinct(StringComparer.Ordinal).Count() != fixture.Customers.Count ||
            fixture.Customers.Any(customer => string.IsNullOrWhiteSpace(customer.VisitFocus) ||
                string.IsNullOrWhiteSpace(customer.MeetingFocus) || string.IsNullOrWhiteSpace(customer.FollowUpAction)) ||
            fixture.Contacts.Count != 2 || fixture.Commitments.Count != 2 ||
            fixture.Commitments.Any(item => !Enum.TryParse<CommitmentCategory>(item.Category, ignoreCase: false, out var category) || !Enum.IsDefined(category)) ||
            fixture.Commitments.Any(item => item.DueOffsetDays is < -365 or > 365 || item.DueOffsetDays == 0) ||
            fixture.Activities.Count != types.Count ||
            fixture.Activities.Select(item => item.Type).Distinct(StringComparer.Ordinal).Count() != types.Count ||
            !fixture.Activities.Select(item => item.Type).ToHashSet(StringComparer.Ordinal).SetEquals(types))
            throw new InvalidOperationException("The versioned demo data fixture does not match its declared version, requested relationships, or supported Activity types.");
        return fixture;
    }

    private static DateTime UtcAt(DateTime value, int hour, bool isFuture)
    {
        var date = value.Date;
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            date = date.AddDays(isFuture ? 1 : -1);
        return DateTime.SpecifyKind(date.AddHours(hour), DateTimeKind.Utc);
    }

    private static DateOnly ToBusinessDay(DateOnly value, bool isFuture)
    {
        while (value.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            value = value.AddDays(isFuture ? 1 : -1);
        return value;
    }

    private static string RenderDemoText(string template, DemoCustomer customer) =>
        template.Replace("{customer}", customer.LegalName, StringComparison.Ordinal)
            .Replace("{visitFocus}", customer.VisitFocus, StringComparison.Ordinal)
            .Replace("{meetingFocus}", customer.MeetingFocus, StringComparison.Ordinal)
            .Replace("{followUpAction}", customer.FollowUpAction, StringComparison.Ordinal);

    private static DemoDataSeedResult ToResult(DemoDataSeedRecord record, bool replayed)
    {
        var counts = JsonSerializer.Deserialize<Dictionary<string, int>>(record.ActivityTypeCountsJson)
            ?? new Dictionary<string, int>(StringComparer.Ordinal);
        return new DemoDataSeedResult(record.Version, record.GroupCount, record.CustomerCount, record.ContactCount,
            record.ActivityCount, record.CommitmentCount, counts, record.SeededAtUtc, replayed);
    }

    private sealed record DemoDataFixture(string Version, IReadOnlyList<DemoGroup> Groups,
        IReadOnlyList<DemoCustomer> Customers, IReadOnlyList<DemoContact> Contacts,
        IReadOnlyList<DemoActivity> Activities, IReadOnlyList<DemoCommitment> Commitments);

    private sealed record DemoGroup(string Key, string Name, string Description);

    private sealed record DemoCustomer(string LegalName, string AddressLine1, string PostalCode,
        string Locality, string Province, decimal Latitude, decimal Longitude, string? GroupKey,
        string VisitFocus, string MeetingFocus, string FollowUpAction);

    private sealed record DemoContact(string Name, string Role);

    private sealed record DemoActivity(string Type, string Title, string Summary);

    private sealed record DemoCommitment(string Description, string Category, int DueOffsetDays);
}
