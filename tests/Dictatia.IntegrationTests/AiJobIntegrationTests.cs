using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class AiJobIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Owner_can_create_read_and_list_jobs_with_order_sensitive_idempotency()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 3);
        var csrf = await GetCsrfAsync(owner);
        var key = "ai-job-create-key-0001";
        var requestedOrder = new[] { clipIds[2], clipIds[0] };

        var responses = await Task.WhenAll(
            CreateJobAsync(owner, noteId, requestedOrder, csrf, key),
            CreateJobAsync(owner, noteId, requestedOrder, csrf, key));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var jobs = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<AiJobBody>()));
        Assert.All(jobs, job => Assert.NotNull(job));
        Assert.Equal(jobs[0]!.Id, jobs[1]!.Id);
        Assert.Equal("PENDING", jobs[0]!.Status);
        Assert.Equal(requestedOrder, jobs[0]!.SourceClipIds);
        Assert.Equal($"/api/v1/ai-jobs/{jobs[0]!.Id:D}", responses[0].Headers.Location?.OriginalString ?? responses[1].Headers.Location?.OriginalString);

        var reorderedWithSameKey = await CreateJobAsync(owner, noteId, [clipIds[0], clipIds[2]], csrf, key);
        Assert.Equal(HttpStatusCode.Conflict, reorderedWithSameKey.StatusCode);
        Assert.Equal("idempotency_conflict", await ReadProblemCodeAsync(reorderedWithSameKey));

        var reorderedWithNewKey = await CreateJobAsync(
            owner, noteId, [clipIds[0], clipIds[2]], csrf, "ai-job-other-order-key-01");
        Assert.Equal(HttpStatusCode.Accepted, reorderedWithNewKey.StatusCode);
        var reorderedJob = (await reorderedWithNewKey.Content.ReadFromJsonAsync<AiJobBody>())!;
        Assert.NotEqual(jobs[0]!.Id, reorderedJob.Id);
        Assert.Equal([clipIds[0], clipIds[2]], reorderedJob.SourceClipIds);

        var detail = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobs[0]!.Id:D}");
        Assert.NotNull(detail);
        Assert.Equal(jobs[0]!.SourceClipIds, detail!.SourceClipIds);

        var list = await owner.GetFromJsonAsync<AiJobListBody>("/api/v1/ai-jobs?page=1&pageSize=10");
        Assert.NotNull(list);
        Assert.Equal(2, list!.Total);
        Assert.Contains(list.Items, item => item.Id == jobs[0]!.Id);
        Assert.Contains(list.Items, item => item.Id == reorderedJob.Id);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await db.AiJobs.SingleAsync(job => job.Id == jobs[0]!.Id);
        Assert.Equal(ownerId, persisted.OwnerUserId);
        Assert.Equal(noteId, persisted.PrivateNoteId);
        Assert.Equal(requestedOrder, persisted.SourceClipIds);
        Assert.Equal(64, persisted.SourceFingerprint.Length);
        Assert.Equal(2, await db.AiJobs.CountAsync());
        Assert.NotEqual(persisted.SourceFingerprint,
            (await db.AiJobs.SingleAsync(job => job.Id == reorderedJob.Id)).SourceFingerprint);
    }

    [Fact]
    public async Task The_same_idempotency_key_is_independent_between_owners()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (ownerNoteId, ownerClipIds) = await SeedNoteAsync(factory, ownerId, 1);
        const string sharedKey = "ai-job-cross-owner-key-01";

        var ownerCreated = await CreateJobAsync(
            owner, ownerNoteId, ownerClipIds, await GetCsrfAsync(owner), sharedKey);
        Assert.Equal(HttpStatusCode.Accepted, ownerCreated.StatusCode);
        var ownerJob = (await ownerCreated.Content.ReadFromJsonAsync<AiJobBody>())!;

        var memberId = await CreateMemberAsync(factory, "ai-job-key-owner@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-key-owner@example.com"));
        var (memberNoteId, memberClipIds) = await SeedNoteAsync(factory, memberId, 1);
        var memberCreated = await CreateJobAsync(
            member, memberNoteId, memberClipIds, await GetCsrfAsync(member), sharedKey);

        Assert.Equal(HttpStatusCode.Accepted, memberCreated.StatusCode);
        var memberJob = (await memberCreated.Content.ReadFromJsonAsync<AiJobBody>())!;
        Assert.NotEqual(ownerJob.Id, memberJob.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/ai-jobs/{memberJob.Id:D}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/ai-jobs/{ownerJob.Id:D}")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await db.AiJobs.CountAsync(job => job.CreationIdempotencyKey == sharedKey));
    }

    [Fact]
    public async Task Deleting_a_private_note_cascades_to_its_ai_jobs_and_clips()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-note-cascade-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var job = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;

        var noteResponse = await owner.GetAsync($"/api/v1/private-notes/{noteId:D}");
        Assert.Equal(HttpStatusCode.OK, noteResponse.StatusCode);
        var etag = noteResponse.Headers.GetValues("ETag").Single();

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{noteId:D}");
        delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(owner));
        delete.Headers.Add("If-Match", etag);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.SendAsync(delete)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/ai-jobs/{job.Id:D}")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(0, await db.AiJobs.CountAsync(item => item.PrivateNoteId == noteId));
        Assert.Equal(0, await db.PrivateNotes.CountAsync(item => item.Id == noteId));
        Assert.Equal(0, await db.PrivateNoteAudioClips.CountAsync(item => item.PrivateNoteId == noteId));
    }

    [Fact]
    public async Task Jobs_are_hidden_from_other_users_inactive_members_and_app_only_bearer_callers()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-owner-key-001");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var job = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;

        var memberId = await CreateMemberAsync(factory, "ai-job-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-member@example.com"));
        var foreignSource = await CreateJobAsync(
            member, noteId, clipIds, await GetCsrfAsync(member), "ai-job-foreign-source-01");
        Assert.Equal(HttpStatusCode.NotFound, foreignSource.StatusCode);
        Assert.Equal("not_found", await ReadProblemCodeAsync(foreignSource));
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/ai-jobs/{job.Id:D}")).StatusCode);
        var memberList = await member.GetFromJsonAsync<AiJobListBody>("/api/v1/ai-jobs");
        Assert.NotNull(memberList);
        Assert.Empty(memberList!.Items);

        var credentialResponse = await SendJsonAsync(owner, HttpMethod.Post, "/api/v1/admin/integrations",
            "{\"identifier\":\"ai-job-app\",\"name\":\"AI job app\",\"credentialName\":\"AI job app\",\"permissions\":[\"private-notes.read\"],\"expiresInDays\":365}",
            await GetCsrfAsync(owner), "ai-job-app-key-001");
        Assert.Equal(HttpStatusCode.Created, credentialResponse.StatusCode);
        var secret = (await credentialResponse.Content.ReadFromJsonAsync<IntegrationCredentialSecret>())!.Secret;
        using var appOnly = factory.CreateClient();
        appOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        Assert.Equal(HttpStatusCode.Forbidden, (await appOnly.GetAsync("/api/v1/ai-jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await appOnly.GetAsync($"/api/v1/ai-jobs/{job.Id:D}")).StatusCode);

        await DeactivateMembershipAsync(factory, memberId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/v1/ai-jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/ai-jobs/{job.Id:D}")).StatusCode);
    }

    [Fact]
    public async Task Creation_validates_csrf_sources_and_runtime_openapi_exposes_only_implemented_routes()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);

        var missingCsrf = await CreateJobAsync(owner, noteId, clipIds, null, "ai-job-missing-csrf-01");
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var duplicateClip = await CreateJobAsync(owner, noteId, [clipIds[0], clipIds[0]], await GetCsrfAsync(owner), "ai-job-duplicate-key-01");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, duplicateClip.StatusCode);

        var missingClip = await CreateJobAsync(owner, noteId, [Guid.NewGuid()], await GetCsrfAsync(owner), "ai-job-missing-clip-01");
        Assert.Equal(HttpStatusCode.NotFound, missingClip.StatusCode);
        Assert.Equal("not_found", await ReadProblemCodeAsync(missingClip));

        var invalidPage = await owner.GetAsync("/api/v1/ai-jobs?pageSize=101");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidPage.StatusCode);

        using var openApiResponse = await owner.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);
        using var openApi = JsonDocument.Parse(await openApiResponse.Content.ReadAsStringAsync());
        var paths = openApi.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/ai-jobs", out var collection));
        Assert.True(paths.TryGetProperty("/api/v1/ai-jobs/{jobId}", out var detail));
        Assert.Equal("listAiJobs", collection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createAiJob", collection.GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("getAiJob", detail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.False(paths.TryGetProperty("/api/v1/ai-jobs/{jobId}/retry", out _));
        AssertCookieOnly(collection.GetProperty("get"));
        AssertCookieOnly(collection.GetProperty("post"));
        AssertCookieOnly(detail.GetProperty("get"));
        var schemas = openApi.RootElement.GetProperty("components").GetProperty("schemas");
        var responseSchema = schemas.GetProperty("AiJobResponse");
        var statuses = responseSchema.GetProperty("properties").GetProperty("status").GetProperty("enum").EnumerateArray()
            .Select(value => value.GetString()).ToArray();
        Assert.Equal(["PENDING", "PROCESSING", "COMPLETED", "FAILED"], statuses.Select(status => status!));
        Assert.True(schemas.GetProperty("AiJobResult").GetProperty("properties").TryGetProperty("source", out _));
    }

    [Fact]
    public async Task Hosted_worker_completes_and_persists_a_private_result_without_crm_writes()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(workerEnabled: true);
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        var requestedOrder = new[] { clipIds[1], clipIds[0] };
        var created = await CreateJobAsync(
            owner, noteId, requestedOrder, await GetCsrfAsync(owner), "ai-job-worker-complete-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var pending = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;

        var completed = await WaitForStatusAsync(owner, pending.Id, "COMPLETED");
        Assert.NotNull(completed.Result);
        Assert.Equal(1, completed.Result!.SchemaVersion);
        Assert.Equal("COMPLETED", completed.Result.Status);
        Assert.Equal(noteId, completed.Result.Source.PrivateNoteId);
        Assert.Equal(requestedOrder, completed.Result.Source.ClipIds);
        Assert.Equal("Deterministic simulated transcription.", completed.Result.Transcript);
        Assert.Equal("Deterministic simulated extraction.", completed.Result.Extraction.Summary);
        Assert.Equal("fake", completed.Result.Providers.TranscriptionProvider);
        Assert.Equal("deterministic-v1", completed.Result.Providers.ExtractionModel);

        var memberId = await CreateMemberAsync(factory, "ai-job-result-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-result-member@example.com"));
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/ai-jobs/{pending.Id:D}")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await db.AiJobs.SingleAsync(job => job.Id == pending.Id);
        Assert.Equal("COMPLETED", persisted.Status);
        Assert.NotNull(persisted.ResultJson);
        Assert.Null(persisted.LeaseOwnerId);
        Assert.Null(persisted.LeaseExpiresAtUtc);
        Assert.Equal(1, persisted.LeaseGeneration);
        Assert.Equal(0, await db.Customers.CountAsync());
        Assert.Equal(0, await db.Activities.CountAsync());
        Assert.Equal(0, await db.Commitments.CountAsync());
        Assert.NotEqual(ownerId, memberId);
    }

    [Fact]
    public async Task Completed_result_survives_API_host_restart()
    {
        await postgres.ResetAsync();
        Guid jobId;
        using (var factory = CreateFactory(workerEnabled: true))
        {
            using var owner = factory.CreateClient();
            var ownerId = await BootstrapAsync(factory, owner);
            var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
            var created = await CreateJobAsync(
                owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-worker-restart-key-01");
            Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
            var pending = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;
            var completed = await WaitForStatusAsync(owner, pending.Id, "COMPLETED");
            Assert.NotNull(completed.Result);
            jobId = pending.Id;
        }

        using var restartedFactory = CreateFactory();
        using var restartedOwner = restartedFactory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(restartedOwner, "ai-job-owner@example.com"));
        var afterRestart = await restartedOwner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
        Assert.NotNull(afterRestart);
        Assert.Equal("COMPLETED", afterRestart!.Status);
        Assert.Equal("Deterministic simulated transcription.", afterRestart.Result!.Transcript);
    }

    [Fact]
    public async Task New_API_host_recovers_a_lease_abandoned_during_shutdown()
    {
        await postgres.ResetAsync();
        var blockingProvider = new BlockingTranscriptionProvider();
        Guid jobId;
        using (var firstFactory = CreateFactory(workerEnabled: true, configureServices: services =>
               {
                   services.RemoveAll<IAiTranscriptionProvider>();
                   services.AddSingleton<IAiTranscriptionProvider>(blockingProvider);
               }))
        {
            using var owner = firstFactory.CreateClient();
            var ownerId = await BootstrapAsync(firstFactory, owner);
            var (noteId, clipIds) = await SeedNoteAsync(firstFactory, ownerId, 1);
            var created = await CreateJobAsync(
                owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-worker-abandoned-key-01");
            Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
            jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
            await blockingProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        using var restartedFactory = CreateFactory(workerEnabled: true);
        using var restartedOwner = restartedFactory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(restartedOwner, "ai-job-owner@example.com"));
        var recovered = await WaitForStatusAsync(restartedOwner, jobId, "COMPLETED");
        Assert.NotNull(recovered.Result);

        using var scope = restartedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await db.AiJobs.SingleAsync(job => job.Id == jobId);
        Assert.Equal(2, persisted.LeaseGeneration);
    }

    [Fact]
    public async Task Concurrent_workers_do_not_claim_the_same_job()
    {
        await postgres.ResetAsync();
        var blockingProvider = new BlockingTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(blockingProvider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-worker-concurrency-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);

        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var firstProcessor = firstScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var secondProcessor = secondScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var firstWorker = firstProcessor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None);
        await blockingProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var secondClaimed = await secondProcessor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.False(secondClaimed);
        blockingProvider.Release.TrySetResult(true);
        Assert.True(await firstWorker);
        Assert.Equal(1, blockingProvider.CallCount);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal("COMPLETED", await db.AiJobs.Select(job => job.Status).SingleAsync());
        Assert.Equal(1, await db.AiJobs.Select(job => job.LeaseGeneration).SingleAsync());
    }

    [Fact]
    public async Task Expired_lease_is_reclaimed_and_obsolete_worker_cannot_write_result()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-worker-fencing-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var recoveryScope = factory.Services.CreateAsyncScope();
        var firstProcessor = firstScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var recoveryProcessor = recoveryScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var staleWorkerId = Guid.NewGuid();
        var currentWorkerId = Guid.NewGuid();
        var staleLease = await firstProcessor.ClaimNextAsync(staleWorkerId, CancellationToken.None);
        Assert.NotNull(staleLease);

        using (var dbScope = factory.Services.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "dictatia"."AIJobs"
                SET "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second'
                WHERE "Id" = {jobId}
                """);
        }

        var recoveredLease = await recoveryProcessor.ClaimNextAsync(currentWorkerId, CancellationToken.None);
        Assert.NotNull(recoveredLease);
        Assert.Equal(staleLease!.Generation + 1, recoveredLease!.Generation);
        Assert.Equal(jobId, recoveredLease.JobId);

        var staleWrite = await firstProcessor.CompleteAsync(staleLease, CreateResult(staleLease), CancellationToken.None);
        Assert.False(staleWrite);
        var currentWrite = await recoveryProcessor.CompleteAsync(
            recoveredLease, CreateResult(recoveredLease), CancellationToken.None);
        Assert.True(currentWrite);

        using var resultScope = factory.Services.CreateScope();
        var resultDb = resultScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await resultDb.AiJobs.SingleAsync(job => job.Id == jobId);
        Assert.Equal("COMPLETED", persisted.Status);
        Assert.Equal(recoveredLease.Generation, persisted.LeaseGeneration);
        Assert.NotNull(persisted.ResultJson);
    }

    [Fact]
    public async Task Worker_fails_a_job_when_its_owner_no_longer_has_active_membership()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-worker-inactive-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
        await DeactivateMembershipAsync(factory, ownerId);

        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        var job = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs
            .AsNoTracking().SingleAsync(item => item.Id == jobId);
        Assert.Equal("FAILED", job.Status);
        Assert.Null(job.ResultJson);
        Assert.Null(job.LeaseOwnerId);
    }

    [Fact]
    public async Task Worker_does_not_commit_a_result_after_its_selected_audio_source_is_deleted()
    {
        await postgres.ResetAsync();
        var blockingProvider = new BlockingTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(blockingProvider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-worker-source-delete-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var processing = processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None);
        await blockingProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var noteResponse = await owner.GetAsync($"/api/v1/private-notes/{noteId:D}");
        var etag = noteResponse.Headers.GetValues("ETag").Single();
        using var deleteAudio = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{noteId:D}/audio");
        deleteAudio.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(owner));
        deleteAudio.Headers.Add("If-Match", etag);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.SendAsync(deleteAudio)).StatusCode);

        blockingProvider.Release.TrySetResult(true);
        Assert.True(await processing);
        var job = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs
            .AsNoTracking().SingleAsync(item => item.Id == jobId);
        Assert.Equal("FAILED", job.Status);
        Assert.Null(job.ResultJson);
    }

    private WebApplicationFactory<Program> CreateFactory(
        bool workerEnabled = false,
        Action<IServiceCollection>? configureServices = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true",
            ["AIProcessing:Worker:Enabled"] = workerEnabled.ToString(),
            ["AIProcessing:Worker:PollIntervalMilliseconds"] = "25",
            ["AIProcessing:Worker:LeaseDurationSeconds"] = "2"
        }));
        if (configureServices is not null) builder.ConfigureTestServices(configureServices);
    });

    private static async Task<AiJobBody> WaitForStatusAsync(HttpClient client, Guid jobId, string expectedStatus)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var job = await client.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
            if (job?.Status == expectedStatus) return job;
            await Task.Delay(50);
        }

        throw new TimeoutException($"AI job did not reach {expectedStatus} within the test timeout.");
    }

    private static AiJobResult CreateResult(AiJobLease lease) => new(
        1,
        new AiJobResultSource(lease.PrivateNoteId, lease.OrderedClipIds),
        "COMPLETED",
        "Deterministic simulated transcription.",
        new AiJobResultExtraction("Deterministic simulated extraction.", Array.Empty<string>()),
        new AiJobResultProviders("fake", "deterministic-v1", "fake", "deterministic-v1"));

    private static async Task<Guid> BootstrapAsync(WebApplicationFactory<Program> factory, HttpClient client)
    {
        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/bootstrap",
            "{\"email\":\"ai-job-owner@example.com\",\"displayName\":\"AI Job Owner\",\"password\":\"Password123!\"}",
            await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        return await db.Users.Where(user => user.Email == "ai-job-owner@example.com").Select(user => user.Id).SingleAsync();
    }

    private static async Task<(Guid NoteId, Guid[] ClipIds)> SeedNoteAsync(WebApplicationFactory<Program> factory, Guid ownerId, int clipCount)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var now = DateTime.UtcNow;
        var note = new PrivateNote(ownerId, "Fictional AI job source", null, now);
        var clipIds = new Guid[clipCount];
        for (var index = 0; index < clipCount; index++)
        {
            var clip = note.AddAudioClip(
                $"clip-{index + 1}.webm", "audio/webm", 512, 2,
                $"ai-job-test-{Guid.NewGuid():N}.webm", now.AddSeconds(index));
            clipIds[index] = clip.Id;
        }
        db.PrivateNotes.Add(note);
        await db.SaveChangesAsync();
        return (note.Id, clipIds);
    }

    private static async Task<HttpResponseMessage> CreateJobAsync(
        HttpClient client,
        Guid noteId,
        IReadOnlyCollection<Guid> clipIds,
        string? csrf,
        string idempotencyKey) =>
        await SendJsonAsync(client, HttpMethod.Post, "/api/v1/ai-jobs",
            JsonSerializer.Serialize(new { privateNoteId = noteId, clipIds }), csrf, idempotencyKey);

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string json,
        string? csrf,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(csrf)) request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (!string.IsNullOrWhiteSpace(idempotencyKey)) request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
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
        var member = new ApplicationUser { UserName = email, Email = email, DisplayName = "AI Job Member" };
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

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static void AssertCookieOnly(JsonElement operation)
    {
        var security = operation.GetProperty("security");
        Assert.Equal(1, security.GetArrayLength());
        Assert.True(security[0].TryGetProperty("cookieAuth", out _));
        Assert.False(security[0].TryGetProperty("bearerAuth", out _));
    }

    private sealed record CsrfToken(string Token);
    private sealed record AiJobBody(Guid Id, Guid PrivateNoteId, Guid[] SourceClipIds, string Status, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, AiJobResult? Result);
    private sealed record AiJobListBody(AiJobBody[] Items, int Page, int PageSize, int Total);
    private sealed record IntegrationCredentialSecret(string Secret);

    private sealed class BlockingTranscriptionProvider : IAiTranscriptionProvider
    {
        private int callCount;

        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount => Volatile.Read(ref callCount);

        public async Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref callCount);
            Started.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            return new AiTranscriptionOutput("Deterministic simulated transcription.", "test", "blocking-v1");
        }
    }
}
