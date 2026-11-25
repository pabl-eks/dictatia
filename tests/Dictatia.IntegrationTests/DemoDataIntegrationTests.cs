using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Contacts.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.DemoData.Api;
using Dictatia.Api.DemoData.Domain;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class DemoDataIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Admin_can_seed_exact_versioned_dataset_once_and_same_key_replays()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedTimeProvider(FixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var admin = await client.GetFromJsonAsync<AuthenticatedUserResponse>("/api/v1/auth/me");
        Assert.NotNull(admin);
        var csrf = await GetCsrfAsync(client);

        var first = await SeedAsync(client, csrf, "demo-data-seed-key-0001");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<DemoDataSeedResponse>();
        Assert.NotNull(firstBody);
        Assert.Equal("demo-v2", firstBody!.Version);
        Assert.Equal(2, firstBody.GroupCount);
        Assert.Equal(10, firstBody.CustomerCount);
        Assert.Equal(20, firstBody.ContactCount);
        Assert.Equal(100, firstBody.ActivityCount);
        Assert.Equal(20, firstBody.CommitmentCount);
        Assert.Equal(100, firstBody.ActivitiesByType.Values.Sum());
        Assert.Equal(5, firstBody.ActivitiesByType.Count);
        Assert.All(firstBody.ActivitiesByType.Values, count => Assert.Equal(20, count));
        Assert.False(firstBody.Replayed);
        Assert.Equal(FixedNow.UtcDateTime, firstBody.SeededAtUtc);

        var replay = await SeedAsync(client, csrf, "demo-data-seed-key-0001");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayBody = await replay.Content.ReadFromJsonAsync<DemoDataSeedResponse>();
        Assert.NotNull(replayBody);
        Assert.True(replayBody!.Replayed);
        Assert.Equal(firstBody.GroupCount, replayBody.GroupCount);
        Assert.Equal(firstBody.CustomerCount, replayBody.CustomerCount);
        Assert.Equal(firstBody.ContactCount, replayBody.ContactCount);
        Assert.Equal(firstBody.ActivityCount, replayBody.ActivityCount);
        Assert.Equal(firstBody.CommitmentCount, replayBody.CommitmentCount);
        Assert.Equal(firstBody.SeededAtUtc, replayBody.SeededAtUtc);

        var otherKey = await SeedAsync(client, csrf, "demo-data-seed-key-0002");
        Assert.Equal(HttpStatusCode.Conflict, otherKey.StatusCode);
        Assert.Contains("demo_data_already_seeded", await otherKey.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await db.CommercialGroups.CountAsync());
        Assert.Equal(10, await db.Customers.CountAsync());
        Assert.Equal(10, await db.CustomerAddresses.CountAsync(address => address.IsPrimary));
        Assert.Equal(20, await db.Contacts.CountAsync());
        Assert.Equal(100, await db.Activities.CountAsync());
        Assert.Equal(20, await db.Commitments.CountAsync());
        Assert.Equal(1, await db.DemoDataSeedRecords.CountAsync());
        var customers = await db.Customers.AsNoTracking().Select(customer => new
        {
            customer.Id,
            customer.LegalName,
            customer.CommercialGroupId,
            customer.CreatedByUserId,
            customer.CreationOrigin
        }).ToListAsync();
        Assert.Equal(4, customers.Count(customer => customer.CommercialGroupId is null));
        var groupSizes = customers.Where(customer => customer.CommercialGroupId is not null)
            .GroupBy(customer => customer.CommercialGroupId)
            .Select(group => group.Count()).OrderBy(count => count).ToArray();
        Assert.Equal([3, 3], groupSizes);
        Assert.All(await db.Customers.Select(customer => customer.CreationOrigin).ToListAsync(),
            origin => Assert.Equal(CustomerCreationOrigin.STANDARD, origin));
        Assert.All(await db.Customers.Select(customer => customer.CreatedByUserId).ToListAsync(),
            createdBy => Assert.Equal(admin!.Id, createdBy));
        Assert.All(await db.Activities.Select(activity => activity.CreationOrigin).ToListAsync(),
            origin => Assert.Equal(ActivityCreationOrigin.STANDARD, origin));
        Assert.All(await db.Activities.Select(activity => activity.CreatedByUserId).ToListAsync(),
            createdBy => Assert.Equal(admin!.Id, createdBy));
        var contacts = await db.Contacts.AsNoTracking().ToListAsync();
        Assert.All(customers, customer => Assert.Equal(2, contacts.Count(contact => contact.CustomerId == customer.Id)));
        Assert.All(contacts, contact =>
        {
            Assert.Contains(customers, customer => customer.Id == contact.CustomerId);
            Assert.Null(contact.Email);
            Assert.Null(contact.Phone);
            Assert.Equal(admin!.Id, contact.CreatedByUserId);
        });
        var commitments = await db.Commitments.AsNoTracking().ToListAsync();
        Assert.All(customers, customer => Assert.Equal(2, commitments.Count(commitment => commitment.CustomerId == customer.Id)));
        Assert.All(commitments, commitment =>
        {
            Assert.Contains(customers, customer => customer.Id == commitment.CustomerId);
            var relatedCustomer = customers.Single(customer => customer.Id == commitment.CustomerId);
            Assert.Contains(relatedCustomer.LegalName, commitment.Description);
            Assert.DoesNotContain("{", commitment.Description);
            Assert.DoesNotContain("}", commitment.Description);
            Assert.Equal(admin!.Id, commitment.CreatedByUserId);
            Assert.Equal(admin.Id, commitment.AssignedUserId);
            Assert.Equal(CommitmentCreationOrigin.STANDARD, commitment.CreationOrigin);
            Assert.Equal(CommitmentStatus.OPEN, commitment.Status);
            Assert.Equal(CustomerCreationOrigin.STANDARD,
                customers.Single(customer => customer.Id == commitment.CustomerId).CreationOrigin);
        });
        var linkedVisits = await (from commitment in db.Commitments.AsNoTracking()
                                  join activity in db.Activities.AsNoTracking() on commitment.ActivityId equals (Guid?)activity.Id
                                  select new { commitment.CustomerId, ActivityCustomerId = activity.CustomerId, activity.Type })
            .ToListAsync();
        Assert.Equal(20, linkedVisits.Count);
        Assert.All(linkedVisits, visit =>
        {
            Assert.Equal(visit.CustomerId, visit.ActivityCustomerId);
            Assert.Equal(ActivityType.VISIT, visit.Type);
        });
        var today = DateOnly.FromDateTime(FixedNow.UtcDateTime);
        Assert.Equal(10, commitments.Count(commitment => commitment.DueDate > today));
        Assert.Equal(10, commitments.Count(commitment => commitment.DueDate < today));
        Assert.Equal(10, commitments.Where(commitment => commitment.DueDate > today)
            .Select(commitment => commitment.DueDate).Distinct().Count());
        Assert.Equal(10, commitments.Where(commitment => commitment.DueDate < today)
            .Select(commitment => commitment.DueDate).Distinct().Count());
        Assert.DoesNotContain(commitments, commitment => commitment.DueDate!.Value.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        Assert.True(today.DayNumber - commitments.Where(commitment => commitment.DueDate < today)
            .Min(commitment => commitment.DueDate!.Value.DayNumber) >= 90);
        Assert.True(commitments.Where(commitment => commitment.DueDate > today)
            .Max(commitment => commitment.DueDate!.Value.DayNumber) - today.DayNumber >= 90);
        Assert.All(customers, customer =>
        {
            var customerCommitments = commitments.Where(commitment => commitment.CustomerId == customer.Id).ToArray();
            Assert.Single(customerCommitments, commitment => commitment.DueDate < today);
            Assert.Single(customerCommitments, commitment => commitment.DueDate > today);
        });
        Assert.Equal(10, commitments.Where(commitment => commitment.Category == CommitmentCategory.TASK)
            .Select(commitment => commitment.Description).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(10, commitments.Where(commitment => commitment.Category == CommitmentCategory.FOLLOW_UP)
            .Select(commitment => commitment.Description).Distinct(StringComparer.Ordinal).Count());

        var typeStatusCounts = await db.Activities.AsNoTracking()
            .GroupBy(activity => new { activity.Type, activity.Status })
            .Select(group => new { group.Key.Type, group.Key.Status, Count = group.Count() })
            .ToListAsync();
        Assert.Equal(10, typeStatusCounts.Count);
        Assert.All(typeStatusCounts, item => Assert.Equal(10, item.Count));
        var activityDates = await db.Activities.AsNoTracking()
            .Select(activity => new { activity.Type, activity.Status, activity.StartsAtUtc })
            .ToListAsync();
        Assert.DoesNotContain(activityDates,
            activity => activity.StartsAtUtc.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        Assert.All(activityDates.Where(activity => activity.Status == ActivityStatus.COMPLETED),
            activity => Assert.True(activity.StartsAtUtc < FixedNow.UtcDateTime));
        foreach (var type in Enum.GetValues<ActivityType>())
        {
            var plannedDates = activityDates.Where(activity => activity.Type == type && activity.Status == ActivityStatus.PLANNED).ToArray();
            Assert.Equal(10, plannedDates.Length);
            Assert.Equal(5, plannedDates.Count(activity => activity.StartsAtUtc < FixedNow.UtcDateTime));
            Assert.Equal(5, plannedDates.Count(activity => activity.StartsAtUtc > FixedNow.UtcDateTime));
            Assert.Equal(10, plannedDates.Select(activity => DateOnly.FromDateTime(activity.StartsAtUtc)).Distinct().Count());
            Assert.True(today.DayNumber - plannedDates.Where(activity => activity.StartsAtUtc < FixedNow.UtcDateTime)
                .Min(activity => DateOnly.FromDateTime(activity.StartsAtUtc).DayNumber) >= 90);
            Assert.True(plannedDates.Where(activity => activity.StartsAtUtc > FixedNow.UtcDateTime)
                .Max(activity => DateOnly.FromDateTime(activity.StartsAtUtc).DayNumber) - today.DayNumber >= 90);
        }

        foreach (var type in new[] { ActivityType.VISIT, ActivityType.MEETING })
        {
            var completedDates = activityDates.Where(activity => activity.Type == type && activity.Status == ActivityStatus.COMPLETED)
                .Select(activity => DateOnly.FromDateTime(activity.StartsAtUtc)).ToArray();
            Assert.Equal(10, completedDates.Distinct().Count());
            Assert.True(today.DayNumber - completedDates.Min(date => date.DayNumber) >= 180);
        }

        var visitAndMeetingExamples = await db.Activities.AsNoTracking()
            .Where(activity => activity.Type == ActivityType.VISIT || activity.Type == ActivityType.MEETING)
            .Select(activity => new { activity.Type, activity.Status, activity.CustomerId, activity.Title, activity.Summary })
            .ToListAsync();
        foreach (var type in new[] { ActivityType.VISIT, ActivityType.MEETING })
            foreach (var status in new[] { ActivityStatus.COMPLETED, ActivityStatus.PLANNED })
            {
                var examples = visitAndMeetingExamples.Where(item => item.Type == type && item.Status == status).ToArray();
                Assert.Equal(10, examples.Length);
                Assert.Equal(10, examples.Select(item => item.CustomerId).Distinct().Count());
                Assert.Equal(10, examples.Select(item => item.Title).Distinct(StringComparer.Ordinal).Count());
                Assert.Equal(10, examples.Select(item => item.Summary).Distinct(StringComparer.Ordinal).Count());
            }

        var visits = await db.Activities.AsNoTracking().Where(activity => activity.Type == ActivityType.VISIT)
            .Select(activity => new { activity.CustomerId, activity.Latitude, activity.Longitude })
            .ToListAsync();
        Assert.Equal(20, visits.Count);
        foreach (var visit in visits)
        {
            var address = await db.CustomerAddresses.AsNoTracking()
                .SingleAsync(item => item.CustomerId == visit.CustomerId && item.IsPrimary);
            Assert.Equal(address.Latitude, visit.Latitude);
            Assert.Equal(address.Longitude, visit.Longitude);
        }

        var listed = await client.GetFromJsonAsync<JsonDocument>("/api/v1/customers?page=1&pageSize=10");
        Assert.NotNull(listed);
        Assert.Equal("STANDARD", listed!.RootElement.GetProperty("items")[0].GetProperty("creationOrigin").GetString());
    }

    [Fact]
    public async Task Seed_refuses_non_empty_workspace_and_missing_csrf_without_partial_writes()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        using (var createCustomer = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customers")
        { Content = JsonContent.Create(new { legalName = "Existing fictional customer", addresses = Array.Empty<object>() }) })
        {
            createCustomer.Headers.Add("X-CSRF-TOKEN", csrf);
            createCustomer.Headers.Add("Idempotency-Key", "existing-customer-key-001");
            Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(createCustomer)).StatusCode);
        }

        var nonEmpty = await SeedAsync(client, csrf, "demo-data-non-empty-key-01");
        Assert.Equal(HttpStatusCode.Conflict, nonEmpty.StatusCode);
        Assert.Contains("demo_data_workspace_not_empty", await nonEmpty.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var missingCsrf = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/demo-data/seed");
        missingCsrf.Headers.Add("Idempotency-Key", "demo-data-missing-csrf-01");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(missingCsrf)).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Customers.CountAsync());
        Assert.Equal(0, await db.Activities.CountAsync());
        Assert.Equal(0, await db.DemoDataSeedRecords.CountAsync());
    }

    [Fact]
    public async Task Seed_refuses_to_replace_a_legacy_demo_v1_package()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedTimeProvider(FixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var admin = await client.GetFromJsonAsync<AuthenticatedUserResponse>("/api/v1/auth/me");
        Assert.NotNull(admin);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.DemoDataSeedRecords.Add(new DemoDataSeedRecord("demo-v1", "legacy-seed-key-0001",
                "demo-v1-seed-request", admin!.Id, FixedNow.UtcDateTime, 0, 10, 0, 100, 0, "{}"));
            await db.SaveChangesAsync();
        }

        var response = await SeedAsync(client, await GetCsrfAsync(client), "demo-v2-after-v1-key-01");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("demo_data_already_seeded", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var verifyScope = factory.Services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(0, await verify.CommercialGroups.CountAsync());
        Assert.Equal(0, await verify.Customers.CountAsync());
        Assert.Equal(0, await verify.Contacts.CountAsync());
        Assert.Equal(0, await verify.Activities.CountAsync());
        Assert.Equal(0, await verify.Commitments.CountAsync());
        Assert.Equal("demo-v1", (await verify.DemoDataSeedRecords.SingleAsync()).Version);
    }

    [Fact]
    public async Task Concurrent_same_key_seed_requests_create_only_one_dataset()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedTimeProvider(FixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var responses = await Task.WhenAll(
            SeedAsync(client, csrf, "demo-data-concurrent-key-01"),
            SeedAsync(client, csrf, "demo-data-concurrent-key-01"));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await db.CommercialGroups.CountAsync());
        Assert.Equal(10, await db.Customers.CountAsync());
        Assert.Equal(20, await db.Contacts.CountAsync());
        Assert.Equal(100, await db.Activities.CountAsync());
        Assert.Equal(20, await db.Commitments.CountAsync());
        Assert.Equal(1, await db.DemoDataSeedRecords.CountAsync());
    }

    [Fact]
    public async Task Seed_rolls_back_all_records_when_activity_insert_fails_and_same_key_can_retry()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedTimeProvider(FixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION dictatia.fail_demo_seed_activity() RETURNS trigger
                LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'forced demo seed failure'; END; $$;
                CREATE TRIGGER fail_demo_seed_activity BEFORE INSERT ON dictatia."Activities"
                FOR EACH ROW EXECUTE FUNCTION dictatia.fail_demo_seed_activity();
                """);
        }

        try
        {
            var failed = await SeedAsync(client, csrf, "demo-data-rollback-key-001");
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Equal(0, await db.CommercialGroups.CountAsync());
            Assert.Equal(0, await db.Customers.CountAsync());
            Assert.Equal(0, await db.CustomerAddresses.CountAsync());
            Assert.Equal(0, await db.Contacts.CountAsync());
            Assert.Equal(0, await db.Activities.CountAsync());
            Assert.Equal(0, await db.Commitments.CountAsync());
            Assert.Equal(0, await db.DemoDataSeedRecords.CountAsync());
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS fail_demo_seed_activity ON dictatia."Activities";
                DROP FUNCTION IF EXISTS dictatia.fail_demo_seed_activity();
                """);
        }

        var retried = await SeedAsync(client, csrf, "demo-data-rollback-key-001");
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        using var verifyScope = factory.Services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await verify.CommercialGroups.CountAsync());
        Assert.Equal(10, await verify.Customers.CountAsync());
        Assert.Equal(20, await verify.Contacts.CountAsync());
        Assert.Equal(100, await verify.Activities.CountAsync());
        Assert.Equal(20, await verify.Commitments.CountAsync());
        Assert.Equal(1, await verify.DemoDataSeedRecords.CountAsync());
    }

    [Fact]
    public async Task Member_cannot_load_demo_data()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var memberId = await CreateMemberAsync(factory, "demo-member@example.com");
        using var member = factory.CreateClient();
        var login = await PostJsonAsync(member, "/api/v1/auth/login",
            new { email = "demo-member@example.com", password = "Password123!" }, await GetCsrfAsync(member));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.NotEqual(Guid.Empty, memberId);

        var response = await SeedAsync(member, await GetCsrfAsync(member), "demo-data-member-key-001");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("forbidden", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().DemoDataSeedRecords.CountAsync());
    }

    [Fact]
    public async Task Customer_created_by_human_confirmed_ai_proposal_gets_non_sensitive_origin_and_user_attribution()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var admin = await client.GetFromJsonAsync<AuthenticatedUserResponse>("/api/v1/auth/me");
        Assert.NotNull(admin);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var customerService = scope.ServiceProvider.GetRequiredService<CustomerService>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await customerService.CreateForAiProposalInTransactionAsync(
            new CreateCustomerCommand("Human confirmed fictional customer", null, null, "ES", null, null,
                null, null, null, []), admin!.Id, CancellationToken.None);

        Assert.NotNull(result.Customer);
        Assert.Empty(result.Errors);
        Assert.Equal(CustomerCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, result.Customer!.CreationOrigin);
        Assert.Equal(admin.Id, result.Customer.CreatedByUserId);
        await transaction.CommitAsync();

        var reloaded = await db.Customers.SingleAsync(customer => customer.Id == result.Customer.Id);
        Assert.Equal(CustomerCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, reloaded.CreationOrigin);
        Assert.Equal(admin.Id, reloaded.CreatedByUserId);
    }

    private WebApplicationFactory<Program> CreateFactory(TimeProvider? timeProvider = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true"
            }));
            if (timeProvider is not null)
                builder.ConfigureTestServices(services => services.AddSingleton(timeProvider));
        });

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await PostJsonAsync(client, "/api/v1/auth/bootstrap",
            new { email = "admin@example.com", displayName = "First Admin", password = "Password123!" }, await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SeedAsync(HttpClient client, string csrf, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/demo-data/seed");
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string path, object body, string csrf)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "Demo Member" };
        Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, member.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return member.Id;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private sealed record CsrfToken(string Token);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
