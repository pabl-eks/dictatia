using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Dictatia.Api.Recordings.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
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
        Assert.Matches("^[a-f0-9]{64}$", persisted.SourceFingerprint);
        Assert.Equal(2, await db.AiJobs.CountAsync());
        Assert.NotEqual(persisted.SourceFingerprint,
            (await db.AiJobs.SingleAsync(job => job.Id == reorderedJob.Id)).SourceFingerprint);
    }

    [Fact]
    public async Task Explicit_reprocessing_creates_a_separate_job_and_preserves_the_completed_result()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var csrf = await GetCsrfAsync(owner);

        var initialResponse = await CreateJobAsync(
            owner, noteId, clipIds, csrf, "ai-job-reprocess-original-key-01");
        Assert.Equal(HttpStatusCode.Accepted, initialResponse.StatusCode);
        var initial = (await initialResponse.Content.ReadFromJsonAsync<AiJobBody>())!;
        var concurrentReprocess = await CreateJobAsync(
            owner, noteId, clipIds, csrf, "ai-job-reprocess-active-key-0001");
        Assert.Equal(HttpStatusCode.Conflict, concurrentReprocess.StatusCode);
        Assert.Equal("ai_job_source_already_processing", await ReadProblemCodeAsync(concurrentReprocess));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }

        var completedBefore = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{initial.Id:D}");
        Assert.NotNull(completedBefore);
        Assert.Equal("COMPLETED", completedBefore!.Status);
        Assert.NotNull(completedBefore.Result);

        var reprocessedResponse = await CreateJobAsync(
            owner, noteId, clipIds, csrf, "ai-job-reprocess-new-key-0001");
        Assert.Equal(HttpStatusCode.Accepted, reprocessedResponse.StatusCode);
        var reprocessed = (await reprocessedResponse.Content.ReadFromJsonAsync<AiJobBody>())!;
        Assert.NotEqual(initial.Id, reprocessed.Id);
        Assert.Equal(initial.SourceClipIds, reprocessed.SourceClipIds);
        Assert.Equal("PENDING", reprocessed.Status);

        var completedAfter = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{initial.Id:D}");
        Assert.NotNull(completedAfter);
        Assert.Equal("COMPLETED", completedAfter!.Status);
        Assert.Equal(completedBefore.Result!.Value.GetRawText(), completedAfter.Result!.Value.GetRawText());

        using var verificationScope = factory.Services.CreateScope();
        var db = verificationScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await db.AiJobs.CountAsync(job => job.PrivateNoteId == noteId));
        Assert.Empty(await db.Activities.ToListAsync());
        Assert.Empty(await db.Commitments.ToListAsync());
    }

    [Fact]
    public async Task Manual_retry_is_rejected_while_another_job_processes_the_same_source()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var csrf = await GetCsrfAsync(owner);
        var failedResponse = await CreateJobAsync(
            owner, noteId, clipIds, csrf, "ai-job-reprocess-retry-failed-key-01");
        var failed = (await failedResponse.Content.ReadFromJsonAsync<AiJobBody>())!;
        await MarkJobFailedAsync(factory, failed.Id, "provider_failure", recoverable: true);

        var activeResponse = await CreateJobAsync(
            owner, noteId, clipIds, csrf, "ai-job-reprocess-retry-active-key-01");
        Assert.Equal(HttpStatusCode.Accepted, activeResponse.StatusCode);

        var retry = await RetryJobAsync(
            owner, failed.Id, failed.ExecutionNumber, csrf, "ai-job-reprocess-retry-key-01");

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal("ai_job_source_already_processing", await ReadProblemCodeAsync(retry));
        var unchanged = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{failed.Id:D}");
        Assert.NotNull(unchanged);
        Assert.Equal("FAILED", unchanged!.Status);
        Assert.Equal(1, unchanged.ExecutionNumber);
    }

    [Fact]
    public async Task Creation_rejects_selected_audio_over_ten_minutes_and_accepts_the_boundary()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        await SetClipDurationAsync(factory, clipIds[0], 300);
        await SetClipDurationAsync(factory, clipIds[1], 300);

        var boundary = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-duration-boundary-key-01");
        Assert.Equal(HttpStatusCode.Accepted, boundary.StatusCode);

        await SetClipDurationAsync(factory, clipIds[1], 301);
        var overLimit = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-duration-over-limit-key-01");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overLimit.StatusCode);
        Assert.Equal("ai_job_source_duration_exceeded", await ReadProblemCodeAsync(overLimit));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Single(await db.AiJobs.ToListAsync());
    }

    [Fact]
    public async Task Worker_fails_legacy_over_limit_jobs_before_transmitting_audio()
    {
        await postgres.ResetAsync();
        var transcriptionProvider = new CountingTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(transcriptionProvider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-duration-worker-guard-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
        await SetClipDurationAsync(factory, clipIds[0], 300);
        await SetClipDurationAsync(factory, clipIds[1], 301);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }

        var failed = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
        Assert.NotNull(failed);
        Assert.Equal("FAILED", failed!.Status);
        Assert.Equal("ai_job_source_duration_exceeded", failed.LastFailureCode);
        Assert.False(failed.LastFailureRecoverable);
        Assert.Equal(1, failed.TotalAutomaticAttempts);
        Assert.Equal(0, transcriptionProvider.CallCountFor(clipIds[0]));
        Assert.Equal(0, transcriptionProvider.CallCountFor(clipIds[1]));
    }

    [Fact]
    public async Task Manual_retry_rejects_a_source_that_exceeds_the_audio_duration_limit()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-duration-retry-create-key-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
        await MarkJobFailedAsync(factory, jobId, "provider_failure", recoverable: true);
        await SetClipDurationAsync(factory, clipIds[0], 300);
        await SetClipDurationAsync(factory, clipIds[1], 301);

        var retry = await RetryJobAsync(
            owner, jobId, 1, await GetCsrfAsync(owner), "ai-job-duration-retry-over-limit-key-01");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, retry.StatusCode);
        Assert.Equal("ai_job_source_duration_exceeded", await ReadProblemCodeAsync(retry));
        var unchanged = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
        Assert.NotNull(unchanged);
        Assert.Equal("FAILED", unchanged!.Status);
        Assert.Equal(1, unchanged.ExecutionNumber);
        Assert.Equal("provider_failure", unchanged.LastFailureCode);
        Assert.True(unchanged.LastFailureRecoverable);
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
    public async Task Creation_is_rate_limited_per_authenticated_owner_without_duplicate_jobs_or_csrf_regression()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 6);
        var csrf = await GetCsrfAsync(owner);

        var missingCsrf = await CreateJobAsync(owner, noteId, [clipIds[0]], null, "ai-job-create-rate-missing-csrf");
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        AiJobBody? firstJob = null;
        for (var requestNumber = 0; requestNumber < 5; requestNumber++)
        {
            var created = await CreateJobAsync(
                owner, noteId, [clipIds[requestNumber]], csrf, $"ai-job-create-rate-key-{requestNumber:D2}");
            Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
            var job = await created.Content.ReadFromJsonAsync<AiJobBody>();
            Assert.NotNull(job);
            firstJob ??= job;
        }

        var rateLimited = await CreateJobAsync(owner, noteId, [clipIds[5]], csrf, "ai-job-create-rate-key-05");
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimited.StatusCode);
        Assert.Equal("rate_limited", await ReadProblemCodeAsync(rateLimited));
        Assert.True(rateLimited.Headers.RetryAfter?.Delta is { } retryAfter && retryAfter >= TimeSpan.FromSeconds(1));

        var rateLimitedReplay = await CreateJobAsync(owner, noteId, [clipIds[0]], csrf, "ai-job-create-rate-key-00");
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimitedReplay.StatusCode);
        Assert.Equal("rate_limited", await ReadProblemCodeAsync(rateLimitedReplay));
        var original = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{firstJob!.Id:D}");
        Assert.NotNull(original);
        Assert.Equal(firstJob.Id, original!.Id);

        // Idempotency is persisted in PostgreSQL, independently of the local
        // fixed-window cache. A fresh host gives this regression a
        // deterministic later-window boundary without waiting on wall-clock time.
        using (var laterFactory = CreateFactory())
        using (var laterOwner = laterFactory.CreateClient())
        {
            Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(laterOwner, "ai-job-owner@example.com"));
            var replay = await CreateJobAsync(
                laterOwner, noteId, [clipIds[0]], await GetCsrfAsync(laterOwner), "ai-job-create-rate-key-00");
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(firstJob.Id, (await replay.Content.ReadFromJsonAsync<AiJobBody>())!.Id);
        }

        var memberId = await CreateMemberAsync(factory, "ai-job-create-rate-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-create-rate-member@example.com"));
        var (memberNoteId, memberClipIds) = await SeedNoteAsync(factory, memberId, 1);
        var memberCreated = await CreateJobAsync(
            member, memberNoteId, memberClipIds, await GetCsrfAsync(member), "ai-job-create-rate-member-key");
        Assert.Equal(HttpStatusCode.Accepted, memberCreated.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(5, await db.AiJobs.CountAsync(job => job.OwnerUserId == ownerId));
        Assert.Equal(1, await db.AiJobs.CountAsync(job => job.OwnerUserId == memberId));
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
        Assert.True(paths.TryGetProperty("/api/v1/ai-jobs/{jobId}/retry", out var retryPath));
        Assert.True(paths.TryGetProperty("/api/v1/ai-jobs/{jobId}/proposal", out var proposalCreate));
        Assert.True(paths.TryGetProperty("/api/v1/ai-proposals/{proposalId}/confirm", out var proposalConfirm));
        Assert.Equal("listAiJobs", collection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createAiJob", collection.GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("getAiJob", detail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("retryAiJob", retryPath.GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("createAiProposalFromJob", proposalCreate.GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("confirmAiProposal", proposalConfirm.GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("no-store", proposalCreate.GetProperty("post").GetProperty("responses").GetProperty("201").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        Assert.Equal("no-store", proposalConfirm.GetProperty("post").GetProperty("responses").GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        var listResponses = collection.GetProperty("get").GetProperty("responses");
        var createResponses = collection.GetProperty("post").GetProperty("responses");
        var getResponses = detail.GetProperty("get").GetProperty("responses");
        var retryResponses = retryPath.GetProperty("post").GetProperty("responses");
        Assert.False(listResponses.TryGetProperty("429", out _));
        Assert.True(createResponses.TryGetProperty("429", out var createRateLimited));
        Assert.False(getResponses.TryGetProperty("429", out _));
        Assert.True(retryResponses.TryGetProperty("429", out var retryRateLimited));
        Assert.True(createRateLimited.GetProperty("headers").TryGetProperty("Retry-After", out _));
        Assert.True(retryRateLimited.GetProperty("headers").TryGetProperty("Retry-After", out _));
        Assert.Equal("no-store", listResponses.GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        Assert.Equal("no-store", createResponses.GetProperty("202").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        Assert.Equal("no-store", getResponses.GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        Assert.Equal("no-store", retryResponses.GetProperty("202").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        AssertCookieOnly(collection.GetProperty("get"));
        AssertCookieOnly(collection.GetProperty("post"));
        AssertCookieOnly(detail.GetProperty("get"));
        AssertCookieOnly(retryPath.GetProperty("post"));
        var schemas = openApi.RootElement.GetProperty("components").GetProperty("schemas");
        var creationOrigins = schemas.GetProperty("CreationOrigin").GetProperty("enum").EnumerateArray().Select(value => value.GetString()!).ToArray();
        Assert.Equal(["STANDARD", "HUMAN_CONFIRMED_AI_PROPOSAL"], creationOrigins);
        Assert.True(schemas.GetProperty("Activity").GetProperty("properties").GetProperty("creationOrigin").GetProperty("readOnly").GetBoolean());
        Assert.True(schemas.GetProperty("Commitment").GetProperty("properties").GetProperty("creationOrigin").GetProperty("readOnly").GetBoolean());
        var responseSchema = schemas.GetProperty("AiJobResponse");
        var statuses = responseSchema.GetProperty("properties").GetProperty("status").GetProperty("enum").EnumerateArray()
            .Select(value => value.GetString()).ToArray();
        Assert.Equal(["PENDING", "PROCESSING", "COMPLETED", "FAILED"], statuses.Select(status => status!));
        Assert.True(schemas.GetProperty("AiJobResult").GetProperty("properties").TryGetProperty("source", out _));
        var multiClipResult = schemas.GetProperty("AiJobMultiClipResult");
        var resultVariants = multiClipResult.GetProperty("oneOf").EnumerateArray()
            .Select(variant => variant.GetProperty("$ref").GetString()).ToArray();
        Assert.Contains("#/components/schemas/AiJobMultiClipResultV2", resultVariants);
        Assert.Contains("#/components/schemas/AiJobMultiClipResultV3", resultVariants);
        var multiClipResultV2 = schemas.GetProperty("AiJobMultiClipResultV2");
        var multiClipResultV3 = schemas.GetProperty("AiJobMultiClipResultV3");
        Assert.Equal(2, multiClipResultV2.GetProperty("properties").GetProperty("schemaVersion").GetProperty("enum")[0].GetInt32());
        Assert.Equal(3, multiClipResultV3.GetProperty("properties").GetProperty("schemaVersion").GetProperty("enum")[0].GetInt32());
        Assert.True(multiClipResultV2.GetProperty("properties").TryGetProperty("transcriptions", out _));
        Assert.Contains("unverified_extraction_items_omitted", schemas.GetProperty("AiJobResultWarningCode")
            .GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        var extractionVariants = schemas.GetProperty("AiJobStructuredExtraction").GetProperty("oneOf").EnumerateArray()
            .Select(variant => variant.GetProperty("$ref").GetString()).ToArray();
        Assert.Contains("#/components/schemas/AiJobStructuredExtractionV1", extractionVariants);
        Assert.Contains("#/components/schemas/AiJobStructuredExtractionV2", extractionVariants);
        Assert.Contains("#/components/schemas/AiJobStructuredExtractionV3", extractionVariants);
        Assert.Equal(2, schemas.GetProperty("AiJobStructuredExtractionV2").GetProperty("properties")
            .GetProperty("schemaVersion").GetProperty("enum")[0].GetInt32());
        Assert.True(schemas.GetProperty("AiJobStructuredExtractionV2").GetProperty("properties").TryGetProperty("items", out _));
        Assert.True(schemas.GetProperty("AiJobStructuredExtractionV2").GetProperty("properties").TryGetProperty("promptVersion", out _));
        Assert.Equal(3, schemas.GetProperty("AiJobStructuredExtractionV3").GetProperty("properties")
            .GetProperty("schemaVersion").GetProperty("enum")[0].GetInt32());
        Assert.True(schemas.GetProperty("AiJobExtractedCommercialItemV3").GetProperty("properties").TryGetProperty("interpretation", out _));
        Assert.True(schemas.GetProperty("AiJobTemporalInterpretation").GetProperty("properties").TryGetProperty("relatedItemIndex", out _));
        Assert.True(schemas.GetProperty("AiProposalSourceItem").GetProperty("properties").TryGetProperty("interpretation", out _));
        Assert.True(schemas.GetProperty("AiProposalTemporalSuggestion").GetProperty("properties").TryGetProperty("confirmedDateLocal", out _));
        foreach (var property in new[] { "warningCode", "alternativeDateLocal", "referenceDateLocal", "contextualMonthYear", "confidence", "dateKind", "explanation", "referenceSource" })
            Assert.True(schemas.GetProperty("AiProposalTemporalSuggestion").GetProperty("properties").GetProperty(property).GetProperty("readOnly").GetBoolean());
        Assert.True(schemas.GetProperty("AiProposalConfirmationReceipt").GetProperty("properties").TryGetProperty("confirmedTemporalValues", out _));
        Assert.Equal("^[a-f0-9]{64}$", schemas.GetProperty("AiJobMultiClipSource")
            .GetProperty("properties").GetProperty("sourceFingerprint").GetProperty("pattern").GetString());
        Assert.True(schemas.GetProperty("AiJobRetryRequest").GetProperty("properties")
            .TryGetProperty("expectedExecutionNumber", out _));
        Assert.True(responseSchema.GetProperty("properties").TryGetProperty("automaticAttemptsInExecution", out _));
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
        var result = completed.Result!.Value;
        Assert.Equal(3, result.GetProperty("schemaVersion").GetInt32());
        Assert.Empty(result.GetProperty("warnings").EnumerateArray());
        Assert.Equal("COMPLETED", result.GetProperty("status").GetString());
        var source = result.GetProperty("source");
        Assert.Equal(noteId, source.GetProperty("privateNoteId").GetGuid());
        Assert.Equal(requestedOrder, source.GetProperty("clipIds").EnumerateArray().Select(item => item.GetGuid()));
        var sourceFingerprint = source.GetProperty("sourceFingerprint").GetString()!;
        Assert.Equal(64, sourceFingerprint.Length);
        Assert.Matches("^[a-f0-9]{64}$", sourceFingerprint);
        var transcriptions = result.GetProperty("transcriptions").EnumerateArray().ToArray();
        Assert.Equal(requestedOrder, transcriptions.Select(item => item.GetProperty("clipId").GetGuid()));
        Assert.All(transcriptions, transcription => Assert.Contains(
            transcription.GetProperty("clipId").GetGuid().ToString("D"),
            transcription.GetProperty("transcript").GetString(),
            StringComparison.Ordinal));
        var extraction = result.GetProperty("extraction");
        Assert.Equal(2, extraction.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Deterministic simulated extraction.", extraction.GetProperty("summary").GetString());
        Assert.Empty(extraction.GetProperty("items").EnumerateArray());
        Assert.Equal("fake-extraction-v1", extraction.GetProperty("promptVersion").GetString());
        Assert.Equal("fake", extraction.GetProperty("provider").GetString());
        Assert.Equal("deterministic-v1", extraction.GetProperty("model").GetString());

        var memberId = await CreateMemberAsync(factory, "ai-job-result-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-result-member@example.com"));
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/ai-jobs/{pending.Id:D}")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await db.AiJobs.SingleAsync(job => job.Id == pending.Id);
        Assert.Equal("COMPLETED", persisted.Status);
        Assert.NotNull(persisted.ResultJson);
        using var persistedResult = JsonDocument.Parse(persisted.ResultJson!);
        Assert.Equal(persisted.SourceFingerprint, persistedResult.RootElement.GetProperty("source")
            .GetProperty("sourceFingerprint").GetString());
        Assert.Null(persisted.LeaseOwnerId);
        Assert.Null(persisted.LeaseExpiresAtUtc);
        Assert.Equal(1, persisted.LeaseGeneration);
        Assert.Equal(0, await db.Customers.CountAsync());
        Assert.Equal(0, await db.Activities.CountAsync());
        Assert.Equal(0, await db.Commitments.CountAsync());
        Assert.NotEqual(ownerId, memberId);
    }

    [Fact]
    public async Task Historical_uppercase_source_fingerprint_remains_idempotent_readable_and_recoverable()
    {
        await postgres.ResetAsync();
        var transcriptionProvider = new CountingTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(transcriptionProvider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        var csrf = await GetCsrfAsync(owner);
        const string idempotencyKey = "ai-job-legacy-fingerprint-key-01";
        var created = await CreateJobAsync(owner, noteId, clipIds, csrf, idempotencyKey);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var pending = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;

        string historicalFingerprint;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var job = await db.AiJobs.AsNoTracking().SingleAsync(item => item.Id == pending.Id);
            historicalFingerprint = job.SourceFingerprint.ToUpperInvariant();
            Assert.NotEqual(job.SourceFingerprint, historicalFingerprint);

            var oldPartial = new AiJobMultiClipResult(
                2,
                new AiJobMultiClipSource(noteId, clipIds, historicalFingerprint),
                "PARTIAL",
                [new AiJobClipTranscript(clipIds[0], "historically saved transcript", "fake", "old-model")],
                null);
            var oldPartialJson = JsonSerializer.Serialize(oldPartial, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "dictatia"."AIJobs"
                SET "SourceFingerprint" = {historicalFingerprint},
                    "Status" = 'PROCESSING',
                    "LeaseOwnerId" = {Guid.NewGuid()},
                    "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second',
                    "LeaseGeneration" = 1,
                    "ResultJson" = {oldPartialJson}::jsonb
                WHERE "Id" = {pending.Id}
                """);
        }

        var oldPartialResponse = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{pending.Id:D}");
        Assert.Equal("PROCESSING", oldPartialResponse!.Status);
        Assert.Equal(historicalFingerprint.ToLowerInvariant(), oldPartialResponse.Result!.Value
            .GetProperty("source").GetProperty("sourceFingerprint").GetString());
        Assert.Equal("historically saved transcript", oldPartialResponse.Result.Value
            .GetProperty("transcriptions")[0].GetProperty("transcript").GetString());

        var replay = await CreateJobAsync(owner, noteId, clipIds, csrf, idempotencyKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(pending.Id, (await replay.Content.ReadFromJsonAsync<AiJobBody>())!.Id);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.False(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }
        await MakeAutomaticRetryDueAsync(factory, pending.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }

        var completed = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{pending.Id:D}");
        Assert.Equal("COMPLETED", completed!.Status);
        var completedResult = completed.Result!.Value;
        var canonicalFingerprint = completedResult.GetProperty("source").GetProperty("sourceFingerprint").GetString()!;
        Assert.Matches("^[a-f0-9]{64}$", canonicalFingerprint);
        var transcripts = completedResult.GetProperty("transcriptions").EnumerateArray().ToArray();
        Assert.Equal("historically saved transcript", transcripts[0].GetProperty("transcript").GetString());
        Assert.Equal(clipIds[0], transcripts[0].GetProperty("clipId").GetGuid());
        Assert.Equal(clipIds[1], transcripts[1].GetProperty("clipId").GetGuid());
        Assert.Equal(0, transcriptionProvider.CallCountFor(clipIds[0]));
        Assert.Equal(1, transcriptionProvider.CallCountFor(clipIds[1]));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var job = await db.AiJobs.AsNoTracking().SingleAsync(item => item.Id == pending.Id);
            Assert.Equal(historicalFingerprint, job.SourceFingerprint);
            using var persistedResult = JsonDocument.Parse(job.ResultJson!);
            Assert.Equal(canonicalFingerprint, persistedResult.RootElement.GetProperty("source")
                .GetProperty("sourceFingerprint").GetString());

            var oldCompletedResult = JsonNode.Parse(job.ResultJson!)!.AsObject();
            oldCompletedResult["source"]!.AsObject()["sourceFingerprint"] = historicalFingerprint;
            var oldCompletedJson = oldCompletedResult.ToJsonString();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "dictatia"."AIJobs"
                SET "ResultJson" = {oldCompletedJson}::jsonb
                WHERE "Id" = {pending.Id}
                """);
        }

        var oldCompletedResponse = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{pending.Id:D}");
        Assert.Equal("COMPLETED", oldCompletedResponse!.Status);
        Assert.Equal(canonicalFingerprint, oldCompletedResponse.Result!.Value.GetProperty("source")
            .GetProperty("sourceFingerprint").GetString());
    }

    [Fact]
    public async Task Invalid_structured_extraction_is_rejected_without_completing_the_job()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiExtractionProvider>();
            services.AddSingleton<IAiExtractionProvider>(new FixedExtractionProvider(
                new AiExtractionOutput(" ", [], [], "test-extraction-v1", "test", "invalid-v1")));
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-invalid-extraction-key-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        var persisted = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs
            .AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("FAILED", persisted.Status);
        using var result = JsonDocument.Parse(persisted.ResultJson!);
        Assert.Equal("PARTIAL", result.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, result.RootElement.GetProperty("transcriptions").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("extraction").ValueKind);
    }

    [Fact]
    public async Task Worker_completes_with_a_private_warning_when_some_extraction_evidence_is_unverifiable()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiExtractionProvider>();
            services.AddSingleton<IAiExtractionProvider>(new EvidenceMismatchExtractionProvider());
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-unverified-evidence-key-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        var response = await owner.GetAsync($"/api/v1/ai-jobs/{jobId:D}");
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var persisted = (await response.Content.ReadFromJsonAsync<AiJobBody>())!;
        Assert.Equal("COMPLETED", persisted.Status);
        Assert.Null(persisted.LastFailureCode);
        var result = persisted.Result!.Value;
        Assert.Equal(3, result.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(["unverified_extraction_items_omitted"], result.GetProperty("warnings")
            .EnumerateArray().Select(item => item.GetString()));
        Assert.Single(result.GetProperty("transcriptions").EnumerateArray());
        var extraction = result.GetProperty("extraction");
        Assert.Equal("Fictional visit summary", extraction.GetProperty("summary").GetString());
        var item = Assert.Single(extraction.GetProperty("items").EnumerateArray());
        Assert.Equal("ACTIVITY", item.GetProperty("kind").GetString());
        Assert.DoesNotContain("not in the transcript", item.GetProperty("evidence").GetString(), StringComparison.Ordinal);

        var proposalResponse = await SendJsonAsync(owner, HttpMethod.Post,
            $"/api/v1/ai-jobs/{jobId:D}/proposal", "{\"timeZoneId\":\"Europe/Madrid\"}",
            await GetCsrfAsync(owner), "ai-job-unverified-evidence-proposal-01");
        Assert.Equal(HttpStatusCode.Created, proposalResponse.StatusCode);
        using var proposal = JsonDocument.Parse(await proposalResponse.Content.ReadAsStringAsync());
        Assert.Equal(3, proposal.RootElement.GetProperty("resultSchemaVersion").GetInt32());
        Assert.Equal(3, proposal.RootElement.GetProperty("extractionSchemaVersion").GetInt32());

        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Empty(await db.Customers.AsNoTracking().ToListAsync());
        Assert.Empty(await db.Activities.AsNoTracking().ToListAsync());
        Assert.Empty(await db.Commitments.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Embedded_action_temporal_data_completes_the_job_and_projects_for_manual_review()
    {
        await postgres.ResetAsync();
        const string transcript = "Visité el taller ficticio. Acordamos enviar la oferta el 9 de noviembre de 2026. También acordamos hacer seguimiento el próximo viernes.";
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(new FixedTranscriptionProvider(transcript));
            services.RemoveAll<IAiExtractionProvider>();
            services.AddSingleton<IAiExtractionProvider>(new OptionalSemanticExtractionProvider());
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var csrf = await GetCsrfAsync(owner);
        var created = await CreateJobAsync(owner, noteId, clipIds, csrf, "ai-job-optional-semantics-key-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }

        var completed = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
        Assert.NotNull(completed);
        Assert.Equal("COMPLETED", completed!.Status);
        var extraction = completed.Result!.Value.GetProperty("extraction");
        Assert.Equal(3, extraction.GetProperty("schemaVersion").GetInt32());
        var persistedActivity = extraction.GetProperty("items")[0].GetProperty("interpretation");
        Assert.Equal("NOT_APPLICABLE", persistedActivity.GetProperty("actorRole").GetString());
        var persistedAction = extraction.GetProperty("items")[1];
        Assert.Equal("PENDING_ACTION", persistedAction.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, persistedAction.GetProperty("interpretation").GetProperty("temporal")
            .GetProperty("localDate").ValueKind);
        var persistedDate = extraction.GetProperty("items")[2];
        Assert.Equal("el próximo viernes", persistedDate.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, persistedDate.GetProperty("interpretation").GetProperty("temporal").ValueKind);

        var proposalResponse = await SendJsonAsync(owner, HttpMethod.Post,
            $"/api/v1/ai-jobs/{jobId:D}/proposal", "{\"timeZoneId\":\"Europe/Madrid\"}",
            csrf, "ai-proposal-optional-semantics-key-01");
        Assert.Equal(HttpStatusCode.Created, proposalResponse.StatusCode);
        using var proposal = JsonDocument.Parse(await proposalResponse.Content.ReadAsStringAsync());
        var sourceDate = Assert.Single(proposal.RootElement.GetProperty("sourceItems").EnumerateArray(),
            item => item.GetProperty("text").GetString() == "el próximo viernes");
        Assert.Equal(JsonValueKind.Null, sourceDate.GetProperty("interpretation").GetProperty("temporal").ValueKind);
        var suggestions = proposal.RootElement.GetProperty("draft").GetProperty("temporalSuggestions").EnumerateArray().ToArray();
        Assert.Equal(2, suggestions.Length);
        var suggestion = Assert.Single(suggestions, item => item.GetProperty("originalText").GetString() == "el próximo viernes");
        Assert.Equal("el próximo viernes", suggestion.GetProperty("originalText").GetString());
        Assert.Equal(JsonValueKind.Null, suggestion.GetProperty("target").ValueKind);
        Assert.Equal("UNRESOLVED", suggestion.GetProperty("status").GetString());
        var embeddedSuggestion = Assert.Single(suggestions,
            item => item.GetProperty("originalText").GetString() == "enviar la oferta el 9 de noviembre de 2026");
        Assert.Equal("COMMITMENT", embeddedSuggestion.GetProperty("target").GetString());
        Assert.Equal("2026-11-09", embeddedSuggestion.GetProperty("proposedDateLocal").GetString());
        var commitment = Assert.Single(proposal.RootElement.GetProperty("draft").GetProperty("commitments").EnumerateArray());
        Assert.Equal("2026-11-09", commitment.GetProperty("dueDate").GetString());
        Assert.Equal(commitment.GetProperty("itemId").GetGuid(), embeddedSuggestion.GetProperty("targetItemId").GetGuid());

        using var verificationScope = factory.Services.CreateScope();
        var db = verificationScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Empty(await db.Activities.ToListAsync());
        Assert.Empty(await db.Commitments.ToListAsync());
    }

    [Fact]
    public async Task Oversized_transcription_is_rejected_before_a_partial_result_is_persisted()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(
            configureServices: services =>
            {
                services.RemoveAll<IAiTranscriptionProvider>();
                services.AddSingleton<IAiTranscriptionProvider>(new FixedTranscriptionProvider(new string('x', 9)));
            },
            configureConfiguration: settings =>
            {
                settings["AIProcessing:ResultLimits:MaxTranscriptBytesPerClip"] = "8";
                settings["AIProcessing:ResultLimits:MaxTotalTranscriptBytes"] = "4096";
                settings["AIProcessing:ResultLimits:MaxExtractionBytes"] = "4096";
                settings["AIProcessing:ResultLimits:MaxPersistedResultBytes"] = "16384";
            });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-oversized-transcript-key-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        var persisted = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs
            .AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("FAILED", persisted.Status);
        Assert.Null(persisted.ResultJson);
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
        Assert.Equal(3, afterRestart.Result!.Value.GetProperty("schemaVersion").GetInt32());
        Assert.Single(afterRestart.Result.Value.GetProperty("transcriptions").EnumerateArray());
    }

    [Fact]
    public async Task New_API_host_recovers_a_lease_abandoned_during_shutdown()
    {
        await postgres.ResetAsync();
        Guid noteId;
        Guid[] clipIds;
        Guid jobId;
        Guid ownerId;
        Guid[] requestedOrder;
        BlockingSecondClipTranscriptionProvider? blockingProvider = null;
        var sharedAudioStorage = new TestPrivateNoteAudioStorage();
        using (var firstFactory = CreateFactory(workerEnabled: true, configureServices: services =>
               {
                   blockingProvider ??= new BlockingSecondClipTranscriptionProvider();
                   services.RemoveAll<IAiTranscriptionProvider>();
                   services.AddSingleton<IAiTranscriptionProvider>(blockingProvider);
               }, testAudioStorage: sharedAudioStorage))
        {
            using var owner = firstFactory.CreateClient();
            ownerId = await BootstrapAsync(firstFactory, owner);
            (noteId, clipIds) = await SeedNoteAsync(firstFactory, ownerId, 2);
            requestedOrder = [clipIds[1], clipIds[0]];
            var created = await CreateJobAsync(
                owner, noteId, requestedOrder, await GetCsrfAsync(owner), "ai-job-worker-abandoned-key-01");
            Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
            jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
            await blockingProvider!.SecondClipStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            using var partialReadScope = firstFactory.Services.CreateScope();
            var partialDb = partialReadScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var partialJob = await partialDb.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
            using var partialJson = JsonDocument.Parse(partialJob.ResultJson!);
            Assert.Equal([requestedOrder[0]], partialJson.RootElement.GetProperty("transcriptions")
                .EnumerateArray().Select(item => item.GetProperty("clipId").GetGuid()));

            var ownerPartial = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
            Assert.Equal("PROCESSING", ownerPartial!.Status);
            Assert.Equal("PARTIAL", ownerPartial.Result!.Value.GetProperty("status").GetString());
            Assert.Single(ownerPartial.Result.Value.GetProperty("transcriptions").EnumerateArray());
            await CreateMemberAsync(firstFactory, "ai-job-partial-member@example.com");
            using var member = firstFactory.CreateClient();
            Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-partial-member@example.com"));
            Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/ai-jobs/{jobId:D}")).StatusCode);
        }

        using var restartedFactory = CreateFactory(workerEnabled: true, configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(blockingProvider!);
        }, testAudioStorage: sharedAudioStorage);
        using var restartedOwner = restartedFactory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(restartedOwner, "ai-job-owner@example.com"));
        var recovered = await WaitForStatusAsync(restartedOwner, jobId, "COMPLETED");
        Assert.NotNull(recovered.Result);

        using var scope = restartedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await db.AiJobs.SingleAsync(job => job.Id == jobId);
        Assert.Equal(2, persisted.LeaseGeneration);
        Assert.Equal(2, persisted.AutomaticAttemptsInExecution);
        Assert.Equal(2, persisted.TotalAutomaticAttempts);
        using var resultJson = JsonDocument.Parse(persisted.ResultJson!);
        var transcriptions = resultJson.RootElement.GetProperty("transcriptions").EnumerateArray().ToArray();
        Assert.Equal(requestedOrder, transcriptions.Select(item => item.GetProperty("clipId").GetGuid()));
        Assert.Equal(1, blockingProvider!.CallCountFor(requestedOrder[0]));
        Assert.Equal(2, blockingProvider.CallCountFor(requestedOrder[1]));
        Assert.Equal("recovered", transcriptions[1].GetProperty("transcript").GetString());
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

        await Task.Delay(TimeSpan.FromSeconds(2.5));
        using var leaseScope = factory.Services.CreateScope();
        var leaseIsLive = await leaseScope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Database
            .SqlQueryRaw<bool>("SELECT \"LeaseExpiresAtUtc\" > clock_timestamp() AS \"Value\" FROM \"dictatia\".\"AIJobs\"")
            .SingleAsync();
        Assert.True(leaseIsLive);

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

    [Theory]
    [InlineData("deactivation-first")]
    [InlineData("worker-first")]
    [InlineData("expires-while-waiting")]
    public async Task Heartbeat_serializes_membership_changes_and_rechecks_lease_at_write_time(string scenario)
    {
        await postgres.ResetAsync();
        var provider = new BlockingTranscriptionProvider();
        var gate = new HeartbeatLockGate(scenario == "worker-first");
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(provider);
            services.ConfigureDbContext<DictatiaDbContext>(options => options.AddInterceptors(gate));
        }, configureConfiguration: options => options["AIProcessing:Worker:LeaseDurationSeconds"] = "30");
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        using var created = await CreateJobAsync(owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-membership-lock-test");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var writerScope = factory.Services.CreateAsyncScope();
        await using var observerScope = factory.Services.CreateAsyncScope();
        await using var workerScope = factory.Services.CreateAsyncScope();
        var writer = writerScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var observer = observerScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var processor = workerScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        await using var membershipTransaction = await writer.Database.BeginTransactionAsync(ct);
        if (scenario != "worker-first")
        {
            await writer.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT "Id" FROM "dictatia"."Memberships" WHERE "UserId" = {ownerId} FOR UPDATE
                """, ct);
        }

        var processing = processor.ProcessNextAsync(Guid.NewGuid(), ct);
        try
        {
            await provider.Started.Task.WaitAsync(ct);
            var before = await observer.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId, ct);
            if (scenario == "worker-first")
            {
                await gate.Updating.Task.WaitAsync(ct);
                using var retry = await RetryJobAsync(owner, jobId, before.ExecutionNumber,
                    await GetCsrfAsync(owner), "ai-job-retry-during-heartbeat").WaitAsync(ct);
                Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
                Assert.Equal("retry_not_allowed", await ReadProblemCodeAsync(retry));
                await writer.Database.ExecuteSqlRawAsync("SAVEPOINT verify_membership_lock", ct);
                var locked = await Assert.ThrowsAsync<PostgresException>(() =>
                    writer.Database.ExecuteSqlInterpolatedAsync($"""
                        SELECT "Id" FROM "dictatia"."Memberships" WHERE "UserId" = {ownerId} FOR UPDATE NOWAIT
                        """, ct));
                Assert.Equal(PostgresErrorCodes.LockNotAvailable, locked.SqlState);
                await writer.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT verify_membership_lock", ct);
                gate.ContinueUpdate.TrySetResult();
            }
            else
            {
                var waitingPid = await gate.Locking.Task.WaitAsync(ct);
                while (!await observer.Database.SqlQuery<bool>(
                    $"""SELECT cardinality(pg_blocking_pids({waitingPid})) > 0 AS "Value" """).SingleAsync(ct))
                    await Task.Yield();
            }

            if (scenario == "expires-while-waiting")
            {
                await writer.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "dictatia"."AIJobs" SET "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second'
                    WHERE "Id" = {jobId}
                    """, ct);
            }
            else
            {
                var membership = await writer.Memberships.SingleAsync(item => item.UserId == ownerId, ct);
                membership.Deactivate(DateTime.UtcNow);
                await writer.SaveChangesAsync(ct);
            }
            await membershipTransaction.CommitAsync(ct);
            Assert.True(await processing.WaitAsync(ct));

            var after = await observer.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId, ct);
            Assert.Equal("PROCESSING", after.Status);
            Assert.Equal(before.LeaseGeneration, after.LeaseGeneration);
            Assert.Null(after.ResultJson);
            Assert.Equal(scenario == "worker-first", after.LeaseExpiresAtUtc > before.LeaseExpiresAtUtc);
        }
        finally
        {
            gate.ContinueUpdate.TrySetResult();
            provider.Release.TrySetResult(true);
        }
    }

    private sealed class HeartbeatLockGate(bool pauseUpdate) : DbCommandInterceptor
    {
        public TaskCompletionSource<int> Locking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Updating { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueUpdate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"Memberships\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal) && command.Connection is NpgsqlConnection connection)
                Locking.TrySetResult(connection.ProcessID);
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (pauseUpdate && command.CommandText.Contains("SET \"LeaseExpiresAtUtc\" = clock_timestamp()", StringComparison.Ordinal))
            {
                Updating.TrySetResult();
                await ContinueUpdate.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Deactivation_before_result_lock_prevents_partial_or_final_write(int lockNumber)
    {
        await postgres.ResetAsync();
        var gate = new ResultMembershipGate(lockNumber);
        using var factory = CreateFactory(
            configureServices: services =>
                services.ConfigureDbContext<DictatiaDbContext>(options => options.AddInterceptors(gate)),
            configureConfiguration: options =>
            {
                options["AIProcessing:Worker:LeaseDurationSeconds"] = "30";
                options["AIProcessing:Worker:LeaseRenewalIntervalMilliseconds"] = "10000";
            });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        using var created = await CreateJobAsync(owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-result-membership-lock");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
        await using var workerScope = factory.Services.CreateAsyncScope();
        await using var readScope = factory.Services.CreateAsyncScope();
        gate.WorkerContext = workerScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var readDb = readScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var processor = workerScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var ct = deadline.Token;
        var processing = processor.ProcessNextAsync(Guid.NewGuid(), ct);
        try
        {
            await gate.BeforeLock.Task.WaitAsync(ct);
            var before = await readDb.AiJobs.AsNoTracking().SingleAsync(item => item.Id == jobId, ct);
            Assert.Equal(lockNumber == 1, before.ResultJson is null);
            await DeactivateMembershipAsync(factory, ownerId);
            gate.Continue.TrySetResult();
            Assert.True(await processing.WaitAsync(ct));
            var after = await readDb.AiJobs.AsNoTracking().SingleAsync(item => item.Id == jobId, ct);
            Assert.Equal("FAILED", after.Status);
            Assert.Equal("owner_inactive", after.LastFailureCode);
            Assert.Equal(before.ResultJson, after.ResultJson);
        }
        finally
        {
            gate.Continue.TrySetResult();
        }
    }

    private sealed class ResultMembershipGate(int lockNumber) : DbCommandInterceptor
    {
        private int resultLocks;
        public DictatiaDbContext? WorkerContext { get; set; }
        public TaskCompletionSource BeforeLock { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (WorkerContext is not null && ReferenceEquals(WorkerContext, eventData.Context) &&
                command.CommandText.Contains("\"Memberships\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal) &&
                ++resultLocks == lockNumber)
            {
                BeforeLock.TrySetResult();
                await Continue.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    [Fact]
    public async Task Heartbeat_database_failure_cancels_provider_without_stale_state_writes()
    {
        await postgres.ResetAsync();
        var provider = new BlockingTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(provider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-heartbeat-failure-key-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var processing = processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION dictatia.test_ai_job_heartbeat_failure() RETURNS trigger AS $$
            BEGIN
                IF OLD."Status" = 'PROCESSING' AND NEW."Status" = 'PROCESSING'
                   AND NEW."LeaseGeneration" = OLD."LeaseGeneration"
                   AND NEW."LeaseExpiresAtUtc" > OLD."LeaseExpiresAtUtc" THEN
                    RAISE EXCEPTION 'simulated transient heartbeat failure' USING ERRCODE = '40001';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER test_ai_job_heartbeat_failure
            BEFORE UPDATE ON dictatia."AIJobs"
            FOR EACH ROW EXECUTE FUNCTION dictatia.test_ai_job_heartbeat_failure();
            """);

        try
        {
            Assert.True(await processing.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS test_ai_job_heartbeat_failure ON dictatia."AIJobs";
                DROP FUNCTION IF EXISTS dictatia.test_ai_job_heartbeat_failure();
                """);
        }

        var abandoned = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("PROCESSING", abandoned.Status);
        Assert.Equal(1, abandoned.AutomaticAttemptsInExecution);
        Assert.Equal(1, abandoned.TotalAutomaticAttempts);
        Assert.Null(abandoned.LastFailureCode);
        Assert.Null(abandoned.ResultJson);
        Assert.Equal(1, provider.CallCount);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second'
            WHERE "Id" = {jobId}
            """);
        Assert.False(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        await MakeAutomaticRetryDueAsync(factory, jobId);
        provider.Release.TrySetResult(true);
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        var recovered = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("COMPLETED", recovered.Status);
        Assert.Equal(2, recovered.AutomaticAttemptsInExecution);
        Assert.Equal(2, recovered.TotalAutomaticAttempts);
    }

    [Fact]
    public async Task Transient_failures_use_three_total_attempts_then_manual_retry_reuses_valid_progress_idempotently()
    {
        await postgres.ResetAsync();
        var extractionProvider = new FailFirstNExtractionProvider(3);
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiExtractionProvider>();
            services.AddSingleton<IAiExtractionProvider>(extractionProvider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-auto-retry-key-0001");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (attempt > 1) await MakeAutomaticRetryDueAsync(factory, original.Id);
            await using var scope = factory.Services.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
            if (attempt == 1)
            {
                Assert.False(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
                var retryIsScheduledInFuture = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Database
                    .SqlQuery<bool>($"SELECT \"NextAttemptAtUtc\" > clock_timestamp() AS \"Value\" FROM \"dictatia\".\"AIJobs\" WHERE \"Id\" = {original.Id}")
                    .SingleAsync();
                Assert.True(retryIsScheduledInFuture);
            }
        }

        var failed = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{original.Id:D}");
        Assert.NotNull(failed);
        Assert.Equal("FAILED", failed!.Status);
        Assert.Equal(1, failed.ExecutionNumber);
        Assert.Equal(3, failed.AutomaticAttemptsInExecution);
        Assert.Equal(3, failed.TotalAutomaticAttempts);
        Assert.Equal("provider_timeout", failed.LastFailureCode);
        Assert.True(failed.LastFailureRecoverable);
        Assert.NotNull(failed.Result);
        Assert.Single(failed.Result!.Value.GetProperty("transcriptions").EnumerateArray());

        var csrf = await GetCsrfAsync(owner);
        const string retryKey = "ai-job-manual-retry-key-0001";
        var retries = await Task.WhenAll(
            RetryJobAsync(owner, original.Id, failed.ExecutionNumber, csrf, retryKey),
            RetryJobAsync(owner, original.Id, failed.ExecutionNumber, csrf, retryKey));
        var retryDiagnostics = await Task.WhenAll(retries.Select(async response =>
        {
            var problemCode = response.Content.Headers.ContentType?.MediaType == "application/problem+json"
                ? await ReadProblemCodeAsync(response)
                : null;
            return $"{(int)response.StatusCode} {response.StatusCode}{(problemCode is null ? string.Empty : $" ({problemCode})")}";
        }));
        var retryDiagnostic = string.Join(", ", retryDiagnostics);
        Assert.True(
            retries.Count(response => response.StatusCode == HttpStatusCode.Accepted) == 1,
            $"Expected exactly one Accepted response; received: {retryDiagnostic}");
        Assert.True(
            retries.Count(response => response.StatusCode == HttpStatusCode.OK) == 1,
            $"Expected exactly one replayed OK response; received: {retryDiagnostic}");
        var retriedResponses = await Task.WhenAll(retries.Select(response => response.Content.ReadFromJsonAsync<AiJobBody>()));
        Assert.All(retriedResponses, response => Assert.Equal(original.Id, response!.Id));
        Assert.All(retriedResponses, response => Assert.Equal(2, response!.ExecutionNumber));
        Assert.All(retriedResponses, response => Assert.Equal(0, response!.AutomaticAttemptsInExecution));
        Assert.All(retriedResponses, response => Assert.Equal(3, response!.TotalAutomaticAttempts));
        Assert.All(retriedResponses, response => Assert.Equal("PARTIAL", response!.Result!.Value.GetProperty("status").GetString()));

        var replay = await RetryJobAsync(owner, original.Id, failed.ExecutionNumber, csrf, retryKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original.Id, (await replay.Content.ReadFromJsonAsync<AiJobBody>())!.Id);
        var changedRequest = await RetryJobAsync(owner, original.Id, 2, csrf, retryKey);
        Assert.Equal(HttpStatusCode.Conflict, changedRequest.StatusCode);
        Assert.Equal("idempotency_conflict", await ReadProblemCodeAsync(changedRequest));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }

        var completed = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{original.Id:D}");
        Assert.Equal("COMPLETED", completed!.Status);
        Assert.Equal(2, completed.ExecutionNumber);
        Assert.Equal(1, completed.AutomaticAttemptsInExecution);
        Assert.Equal(4, completed.TotalAutomaticAttempts);
        Assert.NotNull(completed.Result);
        Assert.Single(completed.Result!.Value.GetProperty("transcriptions").EnumerateArray());
        Assert.Equal(4, extractionProvider.CallCount);
    }

    [Fact]
    public async Task Permanent_provider_failure_is_not_scheduled_for_automatic_retry()
    {
        await postgres.ResetAsync();
        var provider = new PermanentFailureTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(provider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-permanent-provider-key-01");
        var pending = (await created.Content.ReadFromJsonAsync<AiJobBody>())!;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
            Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
            Assert.False(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }

        var failed = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{pending.Id:D}");
        Assert.NotNull(failed);
        Assert.Equal("FAILED", failed!.Status);
        Assert.Equal("provider_authentication_failed", failed.LastFailureCode);
        Assert.False(failed.LastFailureRecoverable);
        Assert.Equal(1, failed.AutomaticAttemptsInExecution);
        Assert.Equal(1, failed.TotalAutomaticAttempts);
        Assert.Equal(1, provider.CallCount);
        Assert.Null(failed.NextAttemptAtUtc);
    }

    [Fact]
    public async Task Manual_retry_rejects_cross_owner_integration_and_missing_csrf_requests()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-retry-private-create-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
        await MarkJobFailedAsync(factory, jobId, "provider_failure", recoverable: true);

        var missingCsrf = await RetryJobAsync(owner, jobId, 1, null, "ai-job-retry-missing-csrf-01");
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        var memberId = await CreateMemberAsync(factory, "ai-job-retry-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "ai-job-retry-member@example.com"));
        var foreign = await RetryJobAsync(member, jobId, 1, await GetCsrfAsync(member), "ai-job-retry-foreign-key-01");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        var ownerCsrf = await GetCsrfAsync(owner);
        for (var requestNumber = 0; requestNumber < 5; requestNumber++)
        {
            var limited = await RetryJobAsync(
                owner, jobId, 1, ownerCsrf, $"ai-job-retry-rate-key-{requestNumber:D2}");
            Assert.Equal(requestNumber == 0 ? HttpStatusCode.Accepted : HttpStatusCode.Conflict, limited.StatusCode);
        }
        var rateLimited = await RetryJobAsync(owner, jobId, 1, ownerCsrf, "ai-job-retry-rate-key-05");
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimited.StatusCode);
        Assert.True(rateLimited.Headers.Contains("Retry-After"));

        var credentialResponse = await SendJsonAsync(owner, HttpMethod.Post, "/api/v1/admin/integrations",
            "{\"identifier\":\"ai-job-retry-app\",\"name\":\"AI job retry app\",\"credentialName\":\"AI job retry app\",\"permissions\":[\"private-notes.read\"],\"expiresInDays\":365}",
            await GetCsrfAsync(owner), "ai-job-retry-integration-key-01");
        Assert.Equal(HttpStatusCode.Created, credentialResponse.StatusCode);
        var secret = (await credentialResponse.Content.ReadFromJsonAsync<IntegrationCredentialSecret>())!.Secret;
        using var appOnly = factory.CreateClient();
        appOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await RetryJobAsync(appOnly, jobId, 1, null, "ai-job-retry-bearer-key-01")).StatusCode);

        await DeactivateMembershipAsync(factory, ownerId);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await RetryJobAsync(owner, jobId, 1, await GetCsrfAsync(owner), "ai-job-retry-inactive-key-01")).StatusCode);
        Assert.NotEqual(Guid.Empty, memberId);
    }

    [Fact]
    public async Task Manual_retry_rejects_pending_jobs_and_permanent_failures()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-retry-state-create-01");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;
        var csrf = await GetCsrfAsync(owner);

        var pending = await RetryJobAsync(owner, jobId, 1, csrf, "ai-job-retry-pending-key-01");
        Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);
        Assert.Equal("retry_not_allowed", await ReadProblemCodeAsync(pending));

        await MarkJobFailedAsync(factory, jobId, "source_unavailable", recoverable: false);
        var permanent = await RetryJobAsync(owner, jobId, 1, csrf, "ai-job-retry-terminal-key-01");
        Assert.Equal(HttpStatusCode.Conflict, permanent.StatusCode);
        Assert.Equal("retry_not_allowed", await ReadProblemCodeAsync(permanent));

        var job = await owner.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
        Assert.Equal("FAILED", job!.Status);
        Assert.Equal("source_unavailable", job.LastFailureCode);
        Assert.False(job.LastFailureRecoverable);
        Assert.Equal(1, job.ExecutionNumber);
        Assert.Equal(0, job.TotalAutomaticAttempts);
    }

    [Fact]
    public async Task Host_cancellation_abandons_the_claimed_attempt_and_allows_bounded_recovery()
    {
        await postgres.ResetAsync();
        var provider = new BlockingTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(provider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-host-cancel-key-0001");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        using var hostStopping = new CancellationTokenSource();
        var processing = processor.ProcessNextAsync(Guid.NewGuid(), hostStopping.Token);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        hostStopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);

        var abandoned = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("PROCESSING", abandoned.Status);
        Assert.Equal(1, abandoned.AutomaticAttemptsInExecution);
        Assert.Equal(1, abandoned.TotalAutomaticAttempts);
        Assert.Null(abandoned.LastFailureCode);
        Assert.Null(abandoned.ResultJson);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second'
            WHERE "Id" = {jobId}
            """);
        Assert.False(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        await MakeAutomaticRetryDueAsync(factory, jobId);
        provider.Release.TrySetResult(true);
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        var recovered = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("COMPLETED", recovered.Status);
        Assert.Equal(2, recovered.AutomaticAttemptsInExecution);
        Assert.Equal(2, recovered.TotalAutomaticAttempts);
    }

    [Fact]
    public async Task Transient_postgres_failure_preserves_claim_budget_and_recovers_after_lease_expiry()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var created = await CreateJobAsync(
            owner, noteId, clipIds, await GetCsrfAsync(owner), "ai-job-transient-pg-key-0001");
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION dictatia.test_ai_job_transient_failure() RETURNS trigger AS $$
            BEGIN
                IF OLD."LeaseGeneration" = 1 AND NEW."ResultJson" IS DISTINCT FROM OLD."ResultJson" THEN
                    RAISE EXCEPTION 'simulated transient write failure' USING ERRCODE = '40001';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER test_ai_job_transient_failure
            BEFORE UPDATE ON dictatia."AIJobs"
            FOR EACH ROW EXECUTE FUNCTION dictatia.test_ai_job_transient_failure();
            """);

        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        try
        {
            await Assert.ThrowsAsync<PostgresException>(() => processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS test_ai_job_transient_failure ON dictatia."AIJobs";
                DROP FUNCTION IF EXISTS dictatia.test_ai_job_transient_failure();
                """);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second'
            WHERE "Id" = {jobId}
            """);

        Assert.False(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        var scheduled = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("PENDING", scheduled.Status);
        Assert.Equal(1, scheduled.AutomaticAttemptsInExecution);
        Assert.Equal(1, scheduled.TotalAutomaticAttempts);
        Assert.Equal("worker_interrupted", scheduled.LastFailureCode);
        Assert.True(scheduled.LastFailureRecoverable);
        Assert.NotNull(scheduled.NextAttemptAtUtc);

        await MakeAutomaticRetryDueAsync(factory, jobId);
        Assert.True(await processor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));
        var completed = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.Equal("COMPLETED", completed.Status);
        Assert.Equal(2, completed.AutomaticAttemptsInExecution);
        Assert.Equal(2, completed.TotalAutomaticAttempts);
        Assert.NotNull(completed.ResultJson);
    }

    [Fact]
    public async Task Expired_lease_is_reclaimed_and_obsolete_worker_cannot_write_result()
    {
        await postgres.ResetAsync();
        var provider = new BlockingSecondClipTranscriptionProvider();
        using var factory = CreateFactory(configureServices: services =>
        {
            services.RemoveAll<IAiTranscriptionProvider>();
            services.AddSingleton<IAiTranscriptionProvider>(provider);
        });
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 2);
        var requestedOrder = new[] { clipIds[1], clipIds[0] };
        var created = await CreateJobAsync(
            owner, noteId, requestedOrder, await GetCsrfAsync(owner), "ai-job-worker-fencing-key-01");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<AiJobBody>())!.Id;

        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var recoveryScope = factory.Services.CreateAsyncScope();
        var firstProcessor = firstScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var recoveryProcessor = recoveryScope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        var obsoleteWorker = firstProcessor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None);
        await provider.SecondClipStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using (var partialScope = factory.Services.CreateScope())
        {
            var db = partialScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var partial = await db.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
            using var json = JsonDocument.Parse(partial.ResultJson!);
            Assert.Equal([requestedOrder[0]], json.RootElement.GetProperty("transcriptions")
                .EnumerateArray().Select(item => item.GetProperty("clipId").GetGuid()));
        }

        using (var dbScope = factory.Services.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "dictatia"."AIJobs"
                SET "LeaseExpiresAtUtc" = clock_timestamp() - interval '1 second'
                WHERE "Id" = {jobId}
                """);
        }

        Assert.True(await obsoleteWorker.WaitAsync(TimeSpan.FromSeconds(5)));
        using (var staleScope = factory.Services.CreateScope())
        {
            var staleDb = staleScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var staleJob = await staleDb.AiJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
            Assert.Equal("PROCESSING", staleJob.Status);
            Assert.Equal(1, staleJob.AutomaticAttemptsInExecution);
            Assert.Null(staleJob.LastFailureCode);
        }
        Assert.False(await recoveryProcessor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        using (var dbScope = factory.Services.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "dictatia"."AIJobs"
                SET "NextAttemptAtUtc" = clock_timestamp() - interval '1 second'
                WHERE "Id" = {jobId} AND "Status" = 'PENDING'
                """);
        }

        Assert.True(await recoveryProcessor.ProcessNextAsync(Guid.NewGuid(), CancellationToken.None));

        using var resultScope = factory.Services.CreateScope();
        var resultDb = resultScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var persisted = await resultDb.AiJobs.SingleAsync(job => job.Id == jobId);
        Assert.Equal("COMPLETED", persisted.Status);
        Assert.Equal(2, persisted.LeaseGeneration);
        Assert.Equal(2, persisted.AutomaticAttemptsInExecution);
        Assert.Equal(2, persisted.TotalAutomaticAttempts);
        Assert.NotNull(persisted.ResultJson);
        using var resultJson = JsonDocument.Parse(persisted.ResultJson!);
        var transcriptions = resultJson.RootElement.GetProperty("transcriptions").EnumerateArray().ToArray();
        Assert.Equal(requestedOrder, transcriptions.Select(item => item.GetProperty("clipId").GetGuid()));
        Assert.Equal("recovered", transcriptions[1].GetProperty("transcript").GetString());
        Assert.Equal(1, provider.CallCountFor(requestedOrder[0]));
        Assert.Equal(2, provider.CallCountFor(requestedOrder[1]));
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
        Assert.Equal("owner_inactive", job.LastFailureCode);
        Assert.False(job.LastFailureRecoverable);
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
        Assert.Equal("source_unavailable", job.LastFailureCode);
        Assert.False(job.LastFailureRecoverable);
    }

    [Fact]
    public async Task Current_extraction_v3_projects_commercial_semantics_and_separately_linked_dates_into_a_private_draft()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var csrf = await GetCsrfAsync(owner);
        var createdJob = await CreateJobAsync(owner, noteId, clipIds, csrf, "mvp012-v3-job-create-01");
        Assert.Equal(HttpStatusCode.Accepted, createdJob.StatusCode);
        var job = (await createdJob.Content.ReadFromJsonAsync<AiJobBody>())!;
        const string transcript = "El 5 de noviembre de 2026 visité a Talleres Mengano. La clienta necesita 40 válvulas y compara con Acero Norte. Acordamos enviar una oferta de 40 válvulas el 9 de noviembre de 2026; su equipo confirmará internamente.";

        AiCommercialInterpretation Meaning(string? activityType = null, string? activityStatus = null,
            string actorRole = "NOT_APPLICABLE", string actionIntent = "NOT_APPLICABLE",
            string? category = null, string? signal = null, AiTemporalInterpretation? temporal = null) =>
            new(activityType, activityStatus, actorRole, actionIntent, category, signal, temporal);

        AiTemporalInterpretation Date(string target, string localDate, int relatedIndex) =>
            new("ABSOLUTE_DATE", target, "EXACT", localDate, null, null, null, null, null, null,
                null, "NOT_APPLICABLE", relatedIndex, null);

        var items = new[]
        {
            new AiExtractedCommercialItem("CUSTOMER_MENTION", "Talleres Mengano", transcript, "EXPLICIT", clipIds[0], Meaning()),
            new AiExtractedCommercialItem("ACTIVITY", "visité a Talleres Mengano", transcript, "INFERRED", clipIds[0], Meaning("VISIT", "COMPLETED")),
            new AiExtractedCommercialItem("CUSTOMER_NEED", "necesita 40 válvulas", transcript, "EXPLICIT", clipIds[0], Meaning(signal: "NEED")),
            new AiExtractedCommercialItem("PRODUCT_MENTION", "40 válvulas", transcript, "EXPLICIT", clipIds[0], Meaning(signal: "PRODUCT")),
            new AiExtractedCommercialItem("COMMERCIAL_SIGNAL", "40 válvulas", transcript, "EXPLICIT", clipIds[0], Meaning(signal: "QUANTITY")),
            new AiExtractedCommercialItem("COMPETITOR_MENTION", "Acero Norte", transcript, "EXPLICIT", clipIds[0], Meaning(signal: "COMPETITOR")),
            new AiExtractedCommercialItem("PENDING_ACTION", "enviar una oferta de 40 válvulas", transcript, "EXPLICIT", clipIds[0], Meaning(actorRole: "SELF", actionIntent: "AGREED", category: "DELIVERABLE")),
            new AiExtractedCommercialItem("PENDING_ACTION", "su equipo confirmará internamente", transcript, "EXPLICIT", clipIds[0], Meaning(actorRole: "CUSTOMER", actionIntent: "UNCONFIRMED")),
            new AiExtractedCommercialItem("DATE", "5 de noviembre de 2026", transcript, "EXPLICIT", clipIds[0], Meaning(temporal: Date("ACTIVITY", "2026-11-05", 1))),
            new AiExtractedCommercialItem("DATE", "9 de noviembre de 2026", transcript, "EXPLICIT", clipIds[0], Meaning(temporal: Date("COMMITMENT", "2026-11-09", 6)))
        };
        var result = new AiJobMultiClipResult(2,
            new AiJobMultiClipSource(noteId, clipIds, await ReadJobFingerprintAsync(factory, job.Id)), "COMPLETED",
            [new AiJobClipTranscript(clipIds[0], transcript, "Fake", "Fake")],
            new AiJobStructuredExtraction(3, "Visita y oferta", ["Necesidad de 40 válvulas", "Oferta acordada"], items,
                "private-visit-extraction-v3", "Fake", "Fake"));
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"dictatia\".\"AIJobs\" SET \"Status\" = 'COMPLETED', \"ResultJson\" = {json}::jsonb WHERE \"Id\" = {job.Id}");
        }

        using var createProposal = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        createProposal.Headers.Add("X-CSRF-TOKEN", csrf);
        createProposal.Headers.Add("Idempotency-Key", "mvp012-v3-proposal-create-01");
        var response = await owner.SendAsync(createProposal);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var proposal = (await response.Content.ReadFromJsonAsync<AiProposalResponse>())!;

        Assert.Equal(3, proposal.ExtractionSchemaVersion);
        Assert.Equal("DRAFT", proposal.State);
        Assert.Null(proposal.Receipt);
        Assert.Equal("VISIT", proposal.Draft.Activity.Type);
        Assert.Equal("COMPLETED", proposal.Draft.Activity.Status);
        Assert.Equal(new DateOnly(2026, 11, 5), proposal.Draft.Activity.ActivityDateLocal);
        Assert.Equal("INFERRED", Assert.Single(proposal.SourceItems, item => item.Kind == "ACTIVITY").Certainty);
        Assert.Equal("QUANTITY", Assert.Single(proposal.SourceItems, item => item.Kind == "COMMERCIAL_SIGNAL").Interpretation!.CommercialSignal);
        Assert.Contains(proposal.SourceItems, item => item.Kind == "CUSTOMER_NEED" && item.Text == "necesita 40 válvulas");
        Assert.Contains(proposal.SourceItems, item => item.Kind == "PRODUCT_MENTION" && item.Text == "40 válvulas");
        Assert.Contains(proposal.SourceItems, item => item.Kind == "COMPETITOR_MENTION" && item.Text == "Acero Norte");

        var commitment = Assert.Single(proposal.Draft.Commitments);
        Assert.Equal("enviar una oferta de 40 válvulas", commitment.Description);
        Assert.Equal("DELIVERABLE", commitment.Category);
        Assert.False(commitment.Selected);
        Assert.Null(commitment.AssignedUserId);
        Assert.Equal(new DateOnly(2026, 11, 9), commitment.DueDate);
        var activityTemporal = Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "5 de noviembre de 2026");
        Assert.Equal("ACTIVITY", activityTemporal.Target);
        Assert.Equal(new DateOnly(2026, 11, 5), activityTemporal.ProposedDateLocal);
        Assert.Equal(new DateOnly(2026, 11, 9), Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "9 de noviembre de 2026").ProposedDateLocal);
        Assert.DoesNotContain(proposal.Draft.Commitments, item => item.Description.Contains("su equipo", StringComparison.Ordinal));

        var persisted = await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposal.Id:D}");
        Assert.Equal(3, persisted!.ExtractionSchemaVersion);
        Assert.Equal("INFERRED", Assert.Single(persisted.SourceItems, item => item.Kind == "ACTIVITY").Certainty);
        Assert.Equal(new DateOnly(2026, 11, 5), persisted.Draft.Activity.ActivityDateLocal);
        Assert.Equal(new DateOnly(2026, 11, 9), Assert.Single(persisted.Draft.Commitments).DueDate);
    }

    [Fact]
    public async Task Completed_visit_uses_local_recording_date_and_new_customer_creation_is_atomic_and_idempotent()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var recordingTime = new DateTimeOffset(2026, 11, 5, 23, 30, 0, TimeSpan.Zero);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1, recordedAtUtc: recordingTime);
        var csrf = await GetCsrfAsync(owner);
        var createdJob = await CreateJobAsync(owner, noteId, clipIds, csrf, "mvp0121-customer-job-create-01");
        Assert.Equal(HttpStatusCode.Accepted, createdJob.StatusCode);
        var job = (await createdJob.Content.ReadFromJsonAsync<AiJobBody>())!;
        const string transcript = "I visited Northwind Fictional Workshop.";
        var interpretation = new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null);
        var items = new[]
        {
            new AiExtractedCommercialItem("CUSTOMER_MENTION", "Northwind Fictional Workshop", transcript, "EXPLICIT", clipIds[0],
                new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null)),
            new AiExtractedCommercialItem("ACTIVITY", "visited the workshop", transcript, "INFERRED", clipIds[0], interpretation)
        };
        var result = new AiJobMultiClipResult(2,
            new AiJobMultiClipSource(noteId, clipIds, await ReadJobFingerprintAsync(factory, job.Id)), "COMPLETED",
            [new AiJobClipTranscript(clipIds[0], transcript, "Fake", "Fake")],
            new AiJobStructuredExtraction(3, "Fictional workshop visit", [], items, "mvp0121-fixture", "Fake", "Fake"));
        var resultJson = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"dictatia\".\"AIJobs\" SET \"Status\" = 'COMPLETED', \"ResultJson\" = {resultJson}::jsonb WHERE \"Id\" = {job.Id}");
        }

        using var createProposal = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        createProposal.Headers.Add("X-CSRF-TOKEN", csrf);
        createProposal.Headers.Add("Idempotency-Key", "mvp0121-customer-proposal-01");
        var proposalResponse = await owner.SendAsync(createProposal);
        Assert.Equal(HttpStatusCode.Created, proposalResponse.StatusCode);
        var proposal = (await proposalResponse.Content.ReadFromJsonAsync<AiProposalResponse>())!;
        Assert.Equal(2, proposal.ProposalSchemaVersion);
        Assert.Equal(new DateOnly(2026, 11, 6), proposal.Draft.Activity.ActivityDateLocal);
        Assert.Equal("RECORDING_DATE_DEFAULT", proposal.Draft.Activity.ActivityDateSource);
        Assert.Equal(clipIds[0], proposal.Draft.Activity.ActivityDateSourceClipId);
        Assert.Null(proposal.Draft.Activity.ActivityTimeLocal);

        var matchesResponse = await owner.GetAsync($"/api/v1/ai-proposals/{proposal.Id:D}/customer-matches");
        Assert.Equal(HttpStatusCode.OK, matchesResponse.StatusCode);
        Assert.Equal("no-store", matchesResponse.Headers.CacheControl?.ToString());
        var matches = await matchesResponse.Content.ReadFromJsonAsync<AiProposalCustomerMatchesResponse>();
        Assert.Equal("NO_MATCH", Assert.Single(matches!.Mentions).Status);
        var queryMatch = await owner.GetAsync($"/api/v1/ai-proposals/{proposal.Id:D}/customer-matches?name=not-accepted");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, queryMatch.StatusCode);
        Assert.Equal("validation_error", await ReadProblemCodeAsync(queryMatch));

        var activity = proposal.Draft.Activity with
        {
            CustomerDecisionState = "USER_EDITED_NEW_CUSTOMER_DRAFT",
            NewCustomer = new AiProposalNewCustomerDraft("Northwind Fictional Workshop"),
            ActivityTimeLocal = new TimeOnly(10, 30)
        };
        async Task<HttpResponseMessage> PatchActivityAsync(AiProposalActivityDraft activityDraft, string ifMatch)
        {
            var patchJson = JsonSerializer.Serialize(new
            {
                activity = activityDraft,
                commitments = proposal.Draft.Commitments,
                temporalMappings = Array.Empty<object>()
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposal.Id:D}")
            {
                Content = new StringContent(patchJson, System.Text.Encoding.UTF8, "application/merge-patch+json")
            };
            patch.Headers.Add("X-CSRF-TOKEN", csrf);
            patch.Headers.Add("If-Match", ifMatch);
            return await owner.SendAsync(patch);
        }

        var invalidOwnerActivity = await PatchActivityAsync(activity with { ResponsibleUserId = Guid.NewGuid() }, proposalResponse.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, invalidOwnerActivity.StatusCode);
        var invalidOwnerSaved = (await invalidOwnerActivity.Content.ReadFromJsonAsync<AiProposalResponse>())!;
        var invalidOwnerConfirm = await SendEmptyPostAsync(owner, $"/api/v1/ai-proposals/{proposal.Id:D}/confirm", csrf,
            invalidOwnerActivity.Headers.ETag!.Tag, "mvp0121-invalid-owner-confirm-01");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidOwnerConfirm.StatusCode);
        Assert.Equal("DRAFT", (await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposal.Id:D}"))!.State);
        using (var rollbackScope = factory.Services.CreateScope())
        {
            var db = rollbackScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.Customers.ToListAsync());
            Assert.Empty(await db.Activities.ToListAsync());
        }

        var updated = await PatchActivityAsync(invalidOwnerSaved.Draft.Activity with { ResponsibleUserId = null },
            invalidOwnerActivity.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var saved = (await updated.Content.ReadFromJsonAsync<AiProposalResponse>())!;

        async Task<HttpResponseMessage> ConfirmAsync() => await SendEmptyPostAsync(owner,
            $"/api/v1/ai-proposals/{proposal.Id:D}/confirm", csrf, updated.Headers.ETag!.Tag, "mvp0121-confirm-new-customer-01");
        var confirmations = await Task.WhenAll(ConfirmAsync(), ConfirmAsync());
        Assert.All(confirmations, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var receipts = await Task.WhenAll(confirmations.Select(response => response.Content.ReadFromJsonAsync<AiProposalConfirmationReceipt>()));
        var receipt = receipts[0]!;
        Assert.Equal(receipt.ActivityId, receipts[1]!.ActivityId);
        Assert.NotNull(receipt.CustomerId);
        Assert.Equal(receipt.CustomerId, receipts[1]!.CustomerId);
        var replay = await ConfirmAsync();
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayReceipt = (await replay.Content.ReadFromJsonAsync<AiProposalConfirmationReceipt>())!;
        Assert.Equal(receipt.ActivityId, replayReceipt.ActivityId);
        Assert.Equal(receipt.CustomerId, replayReceipt.CustomerId);
        Assert.Equal(receipt.CommitmentIds, replayReceipt.CommitmentIds);
        Assert.Equal(receipt.ConfirmedAtUtc, replayReceipt.ConfirmedAtUtc);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var customer = await db.Customers.SingleAsync(item => item.Id == receipt.CustomerId);
            var createdActivity = await db.Activities.SingleAsync();
            Assert.Equal("Northwind Fictional Workshop", customer.LegalName);
            Assert.Equal(ownerId, customer.CreatedByUserId);
            Assert.Equal(customer.Id, createdActivity.CustomerId);
            Assert.Equal(ActivityCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, createdActivity.CreationOrigin);
            Assert.Equal(new DateTime(2026, 11, 6, 9, 30, 0, DateTimeKind.Utc), createdActivity.StartsAtUtc);
            Assert.Equal(1, await db.Customers.CountAsync());
            Assert.Equal(1, await db.Activities.CountAsync());
            Assert.Equal("CONFIRMED", (await db.AiProposals.SingleAsync(item => item.Id == saved.Id)).State);
        }
    }

    [Fact]
    public async Task Customer_promise_proposes_an_unselected_follow_up_check_with_its_date()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var csrf = await GetCsrfAsync(owner);
        const string evidence = "El cliente se compromete a darnos feedback sobre la oferta el 12 de febrero de 2026.";
        var customer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Fictional Workshop",
            "I visited Fictional Workshop.", "EXPLICIT", Guid.Empty);
        var activity = new AiExtractedCommercialItem("ACTIVITY", "visited the workshop", "I visited Fictional Workshop.",
            "INFERRED", Guid.Empty, new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var customerCommitment = new AiExtractedCommercialItem("PENDING_ACTION",
            "enviarnos feedback sobre la oferta", evidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "CUSTOMER", "AGREED", null, null, null));
        var suggestedCheck = new AiExtractedCommercialItem("PENDING_ACTION",
            "Confirmar con el cliente si ha enviado el feedback sobre la oferta", evidence, "INFERRED", Guid.Empty,
            new AiCommercialInterpretation(null, null, "TEAM", "SUGGESTED", "FOLLOW_UP", null, null));
        var checkDate = new AiExtractedCommercialItem("DATE", "12 de febrero de 2026", evidence, "INFERRED", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("ABSOLUTE_DATE", "FOLLOW_UP", "EXACT", "2026-02-12", null,
                    null, null, null, null, null, null, "NOT_APPLICABLE", 3, null)));

        var proposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf,
            new DateTimeOffset(2026, 2, 1, 22, 30, 0, TimeSpan.Zero), "customer-promise-follow-up",
            [customer, activity, customerCommitment, suggestedCheck, checkDate]);

        var followUp = Assert.Single(proposal.Draft.Commitments);
        Assert.Equal("Confirmar con el cliente si ha enviado el feedback sobre la oferta", followUp.Description);
        Assert.Equal("FOLLOW_UP", followUp.Category);
        Assert.False(followUp.Selected);
        Assert.Equal(new DateOnly(2026, 2, 12), followUp.DueDate);
    }

    [Fact]
    public async Task Imported_file_date_defaults_and_resolves_relative_dates_unless_an_absolute_date_is_present()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var importedTime = new DateTimeOffset(2026, 2, 1, 22, 30, 0, TimeSpan.Zero);
        var csrf = await GetCsrfAsync(owner);

        Task<AiProposalResponse> CreateProposalAsync(string suffix, IReadOnlyList<AiExtractedCommercialItem> items) =>
            CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, importedTime, suffix, items);

        AiCommercialInterpretation Visit(string status) => new("VISIT", status, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null);
        var customer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Fictional Workshop", "I visited Fictional Workshop.", "EXPLICIT", Guid.Empty);
        var completed = new AiExtractedCommercialItem("ACTIVITY", "visited the workshop", "I visited Fictional Workshop.", "INFERRED", Guid.Empty, Visit("COMPLETED"));
        var unclassifiedCustomer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Fictional Workshop",
            "Customer: Fictional Workshop.", "EXPLICIT", Guid.Empty);
        var unclassifiedActivity = new AiExtractedCommercialItem("ACTIVITY", "discussion with the customer",
            "Discussion with the customer.", "EXPLICIT", Guid.Empty);
        var defaulted = await CreateProposalAsync("default", [unclassifiedCustomer, unclassifiedActivity]);
        Assert.Null(defaulted.Draft.Activity.Type);
        Assert.Null(defaulted.Draft.Activity.Status);
        Assert.Equal(new DateOnly(2026, 2, 1), defaulted.Draft.Activity.ActivityDateLocal);
        Assert.Equal("FILE_METADATA_HINT", defaulted.Draft.Activity.ActivityDateSource);
        Assert.Equal(Assert.Single(defaulted.SourceItems, item => item.Kind == "ACTIVITY").ClipId,
            defaulted.Draft.Activity.ActivityDateSourceClipId);

        const string visitEvidence = "Salgo de realizar una visita a las instalaciones de Industrias Metal\u00fargicas del Centro, en Getafe, aqu\u00ed en Madrid. La visita ha comenzado sobre las 10 de la ma\u00f1ana y ha terminado a las 11 y media.";
        var lexicalCustomer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Industrias Metal\u00fargicas del Centro", visitEvidence, "EXPLICIT", Guid.Empty);
        var lexicalVisitEvidence = "Me he reunido con Carlos Mart\u00ednez y Laura S\u00e1nchez.";
        var lexicalVisit = new AiExtractedCommercialItem("ACTIVITY", "meeting with the customer contacts", lexicalVisitEvidence, "INFERRED", Guid.Empty);
        var untypedStartTime = new AiExtractedCommercialItem("DATE", "sobre las 10 de la ma\u00f1ana", visitEvidence, "EXPLICIT", Guid.Empty);
        var untypedEndTime = new AiExtractedCommercialItem("DATE", "a las 11 y media", visitEvidence, "EXPLICIT", Guid.Empty);
        var prefilledVisit = await CreateProposalAsync("lexical-times", [lexicalCustomer, lexicalVisit, untypedStartTime, untypedEndTime]);
        Assert.Equal("VISIT", prefilledVisit.Draft.Activity.Type);
        Assert.Equal("COMPLETED", prefilledVisit.Draft.Activity.Status);
        Assert.Equal(new DateOnly(2026, 2, 1), prefilledVisit.Draft.Activity.ActivityDateLocal);
        Assert.Equal("FILE_METADATA_HINT", prefilledVisit.Draft.Activity.ActivityDateSource);
        Assert.Equal(new TimeOnly(10, 0), prefilledVisit.Draft.Activity.ActivityTimeLocal);
        Assert.Equal(new TimeOnly(11, 30), prefilledVisit.Draft.Activity.ActivityEndTimeLocal);
        Assert.Contains(prefilledVisit.Draft.TemporalSuggestions, item => item.TimeRole == "START" && item.ProposedLocalTime == new TimeOnly(10, 0));
        Assert.Contains(prefilledVisit.Draft.TemporalSuggestions, item => item.TimeRole == "END" &&
            item.ProposedLocalTime == new TimeOnly(11, 30) && item.ResolutionBasis == "SAME_ACTIVITY_PERIOD_INFERRED");
        Assert.All(prefilledVisit.Draft.TemporalSuggestions, item => Assert.True(item.Evidence.Length <= 1_000));

        var structuredVisit = new AiExtractedCommercialItem("ACTIVITY", "Visita a las instalaciones del cliente", visitEvidence,
            "EXPLICIT", Guid.Empty, Visit("COMPLETED"));
        var structuredStartInterpretation = new AiTemporalInterpretation("TIME_OF_DAY", "ACTIVITY", "EXACT", null, null,
            null, null, null, null, null, "10:00", "START", 1, null);
        var structuredEndInterpretation = new AiTemporalInterpretation("TIME_OF_DAY", "ACTIVITY", "EXACT", null, null,
            null, null, null, null, null, "11:30", "END", 1, null);
        var structuredStart = new AiExtractedCommercialItem("DATE", "sobre las 10 de la mañana", visitEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, structuredStartInterpretation));
        var structuredEnd = new AiExtractedCommercialItem("DATE", "a las 11 y media", visitEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, structuredEndInterpretation));
        var structuredVisitProposal = await CreateProposalAsync("structured-visit-no-spoken-date",
            [lexicalCustomer, structuredVisit, structuredStart, structuredEnd]);
        Assert.Equal("VISIT", structuredVisitProposal.Draft.Activity.Type);
        Assert.Equal("COMPLETED", structuredVisitProposal.Draft.Activity.Status);
        Assert.Equal(new DateOnly(2026, 2, 1), structuredVisitProposal.Draft.Activity.ActivityDateLocal);
        Assert.Equal("FILE_METADATA_HINT", structuredVisitProposal.Draft.Activity.ActivityDateSource);
        Assert.Equal(new TimeOnly(10, 0), structuredVisitProposal.Draft.Activity.ActivityTimeLocal);
        Assert.Equal(new TimeOnly(11, 30), structuredVisitProposal.Draft.Activity.ActivityEndTimeLocal);
        Assert.All(structuredVisitProposal.Draft.TemporalSuggestions, item => Assert.Equal("ACTIVITY", item.Target));

        var relative = new AiTemporalInterpretation("RELATIVE_DAY", "ACTIVITY", "EXACT", null, null, 1, null, null,
            null, null, null, "NOT_APPLICABLE", 1, null);
        var relativeItem = new AiExtractedCommercialItem("DATE", "tomorrow", "I visited Fictional Workshop; the date was tomorrow.",
            "EXPLICIT", Guid.Empty, new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, relative));
        var unresolvedRelative = await CreateProposalAsync("relative", [customer, completed, relativeItem]);
        Assert.Equal(new DateOnly(2026, 2, 2), unresolvedRelative.Draft.Activity.ActivityDateLocal);
        Assert.Equal("FILE_METADATA_RELATIVE", unresolvedRelative.Draft.Activity.ActivityDateSource);
        var relativeSuggestion = Assert.Single(unresolvedRelative.Draft.TemporalSuggestions);
        Assert.Equal(new DateOnly(2026, 2, 2), relativeSuggestion.ProposedDateLocal);
        Assert.Equal("FILE_METADATA_RELATIVE", relativeSuggestion.ResolutionBasis);
        using (var loadedRelative = await owner.GetAsync($"/api/v1/ai-proposals/{unresolvedRelative.Id:D}"))
        {
            var patchBody = JsonSerializer.Serialize(new
            {
                timeZoneId = unresolvedRelative.Draft.TimeZoneId,
                activity = unresolvedRelative.Draft.Activity,
                commitments = unresolvedRelative.Draft.Commitments,
                temporalMappings = unresolvedRelative.Draft.TemporalSuggestions.Select(item => new
                {
                    sourceItemId = item.SourceItemId,
                    target = item.Target,
                    targetItemId = item.TargetItemId
                })
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var update = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{unresolvedRelative.Id:D}")
            {
                Content = new StringContent(patchBody, System.Text.Encoding.UTF8, "application/merge-patch+json")
            };
            update.Headers.Add("X-CSRF-TOKEN", csrf);
            update.Headers.Add("If-Match", loadedRelative.Headers.ETag!.Tag);
            var updated = await owner.SendAsync(update);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            var saved = (await updated.Content.ReadFromJsonAsync<AiProposalResponse>())!;
            Assert.Equal("FILE_METADATA_RELATIVE", saved.Draft.Activity.ActivityDateSource);
            Assert.Equal(new DateOnly(2026, 2, 2), saved.Draft.Activity.ActivityDateLocal);
        }

        var absolute = new AiTemporalInterpretation("ABSOLUTE_DATE", "ACTIVITY", "EXACT", "2026-01-31", null,
            null, null, null, null, null, null, "NOT_APPLICABLE", 1, null);
        var absoluteItem = new AiExtractedCommercialItem("DATE", "2026-01-31", "I visited Fictional Workshop on 2026-01-31.",
            "EXPLICIT", Guid.Empty, new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, absolute));
        var absoluteDate = await CreateProposalAsync("absolute", [customer, completed, absoluteItem, relativeItem]);
        Assert.Equal(new DateOnly(2026, 1, 31), absoluteDate.Draft.Activity.ActivityDateLocal);
        Assert.Equal("EXPLICIT", absoluteDate.Draft.Activity.ActivityDateSource);

    }

    [Fact]
    public async Task Activity_date_falls_back_to_imported_file_date_when_a_relative_reference_is_ambiguous()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var importedTime = new DateTimeOffset(2026, 2, 1, 22, 30, 0, TimeSpan.Zero);
        var csrf = await GetCsrfAsync(owner);
        var customer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Fictional Workshop",
            "I visited Fictional Workshop.", "EXPLICIT", Guid.Empty);
        var completed = new AiExtractedCommercialItem("ACTIVITY", "visited the workshop", "I visited Fictional Workshop.",
            "INFERRED", Guid.Empty, new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));

        var ambiguousWeekday = new AiTemporalInterpretation("WEEKDAY", "ACTIVITY", "EXACT", null, null,
            null, null, null, "FRIDAY", "NEXT", null, "NOT_APPLICABLE", 1, null);
        var ambiguousWeekdayItem = new AiExtractedCommercialItem("DATE", "next Friday", "I visited Fictional Workshop next Friday.",
            "EXPLICIT", Guid.Empty, new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, ambiguousWeekday));
        var unresolvedAmbiguous = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, importedTime,
            "ambiguous", [customer, completed, ambiguousWeekdayItem]);
        Assert.Equal(new DateOnly(2026, 2, 1), unresolvedAmbiguous.Draft.Activity.ActivityDateLocal);
        Assert.Equal("FILE_METADATA_HINT", unresolvedAmbiguous.Draft.Activity.ActivityDateSource);
        Assert.Contains(unresolvedAmbiguous.Draft.TemporalSuggestions,
            item => item.Status == "UNRESOLVED" && item.TemporalKind == "WEEKDAY");

        var planned = new AiExtractedCommercialItem("ACTIVITY", "will visit the workshop", "I will visit Fictional Workshop.",
            "INFERRED", Guid.Empty, new AiCommercialInterpretation("VISIT", "PLANNED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var defaultPlanned = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, importedTime,
            "planned", [customer, planned]);
        Assert.Equal("PLANNED", defaultPlanned.Draft.Activity.Status);
        Assert.Equal(new DateOnly(2026, 2, 1), defaultPlanned.Draft.Activity.ActivityDateLocal);
        Assert.Equal("FILE_METADATA_HINT", defaultPlanned.Draft.Activity.ActivityDateSource);
    }

    [Fact]
    public async Task Upload_date_populates_an_undated_activity_and_coherent_relative_commitment()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var csrf = await GetCsrfAsync(owner);
        var uploadedAt = new DateTimeOffset(2023, 10, 9, 10, 0, 0, TimeSpan.Zero);
        const string visitEvidence = "I visited Fictional Workshop.";
        const string commitmentEvidence = "Tomorrow Tuesday I must send an email to the customer.";
        var customer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Fictional Workshop", visitEvidence, "EXPLICIT", Guid.Empty);
        var activity = new AiExtractedCommercialItem("ACTIVITY", "visited the workshop", visitEvidence, "INFERRED", Guid.Empty,
            new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var commitment = new AiExtractedCommercialItem("PENDING_ACTION", "Send an email to the customer", commitmentEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "SELF", "AGREED", "TASK", null, null));
        var relativeDate = new AiExtractedCommercialItem("DATE", "Tomorrow Tuesday", commitmentEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("RELATIVE_DAY", "COMMITMENT", "EXACT", null, null, 1, null, null,
                    "TUESDAY", null, null, "NOT_APPLICABLE", 2, null)));

        var proposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, null,
            "upload-fallback-relative-commitment", [customer, activity, commitment, relativeDate], uploadedAt.UtcDateTime);

        Assert.Equal(new DateOnly(2023, 10, 9), proposal.Draft.Activity.ActivityDateLocal);
        Assert.Equal("SYSTEM_DATE_DEFAULT", proposal.Draft.Activity.ActivityDateSource);
        Assert.Equal(Assert.Single(proposal.SourceItems, item => item.Kind == "ACTIVITY").ClipId,
            proposal.Draft.Activity.ActivityDateSourceClipId);
        Assert.Equal(new DateOnly(2023, 10, 10), Assert.Single(proposal.Draft.Commitments).DueDate);
        Assert.Contains(proposal.Draft.TemporalSuggestions,
            item => item.Target == "COMMITMENT" && item.ProposedDateLocal == new DateOnly(2023, 10, 10) &&
                item.ResolutionBasis == "ACTIVITY_DATE_RELATIVE");
    }

    [Fact]
    public async Task Commitment_relative_deadlines_resolve_from_the_activity_date()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var csrf = await GetCsrfAsync(owner);
        var importedTime = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        const string activityEvidence = "Visité Fictional Workshop el 7 de noviembre de 2026.";
        const string offerEvidence = "Me comprometo a enviar a Laura una oferta comercial de 200 unidades de discos de corte de 125 milímetros y 80 pares de guantes antes de una semana.";
        const string exactOfferEvidence = "Enviar una segunda oferta antes de una semana. La fecha acordada es el 12 de noviembre de 2026.";
        const string documentsEvidence = "Enviar a Carlos las fichas técnicas como tarde el lunes que viene.";
        var customer = new AiExtractedCommercialItem("CUSTOMER_MENTION", "Fictional Workshop", activityEvidence, "EXPLICIT", Guid.Empty);
        var activity = new AiExtractedCommercialItem("ACTIVITY", "visita a Fictional Workshop", activityEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var activityDate = new AiExtractedCommercialItem("DATE", "7 de noviembre de 2026", activityEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("ABSOLUTE_DATE", "ACTIVITY", "EXACT", "2026-11-07", null,
                    null, null, null, null, null, null, "NOT_APPLICABLE", 1, null)));
        var offer = new AiExtractedCommercialItem("PENDING_ACTION", "Preparar y enviar a Laura una oferta comercial", offerEvidence,
            "EXPLICIT", Guid.Empty, new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, null));
        var offerDeadline = new AiExtractedCommercialItem("DATE", "antes de una semana", offerEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("RELATIVE_DURATION", "COMMITMENT", "BEFORE", null, null,
                    null, 1, "WEEK", null, null, null, "NOT_APPLICABLE", 3, null)));
        var documents = new AiExtractedCommercialItem("PENDING_ACTION", "Enviar a Carlos las fichas técnicas", documentsEvidence,
            "EXPLICIT", Guid.Empty, new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, null));
        var documentsDeadline = new AiExtractedCommercialItem("DATE", "como tarde el lunes que viene", documentsEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("WEEKDAY", "COMMITMENT", "ON_OR_BEFORE", null, null,
                    null, null, null, "MONDAY", "NEXT", null, "NOT_APPLICABLE", 5, null)));
        var exactOffer = new AiExtractedCommercialItem("PENDING_ACTION", "Enviar una segunda oferta", exactOfferEvidence,
            "EXPLICIT", Guid.Empty, new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, null));
        var exactOfferRelativeDate = new AiExtractedCommercialItem("DATE", "antes de una semana", exactOfferEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("RELATIVE_DURATION", "COMMITMENT", "BEFORE", null, null,
                    null, 1, "WEEK", null, null, null, "NOT_APPLICABLE", 7, null)));
        var exactOfferAbsoluteDate = new AiExtractedCommercialItem("DATE", "12 de noviembre de 2026", exactOfferEvidence, "EXPLICIT", Guid.Empty,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("ABSOLUTE_DATE", "COMMITMENT", "EXACT", "2026-11-12", null,
                    null, null, null, null, null, null, "NOT_APPLICABLE", 7, null)));

        var proposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, importedTime,
            "activity-date-commitment-anchor", [customer, activity, activityDate, offer, offerDeadline, documents,
                documentsDeadline, exactOffer, exactOfferRelativeDate, exactOfferAbsoluteDate]);
        var commitments = proposal.Draft.Commitments.ToDictionary(item => item.Description, StringComparer.Ordinal);

        Assert.DoesNotContain(offer.Text, offerEvidence, StringComparison.Ordinal);
        Assert.Equal(new DateOnly(2026, 11, 7), proposal.Draft.Activity.ActivityDateLocal);
        Assert.Equal(new DateOnly(2026, 11, 13), commitments[offer.Text].DueDate);
        Assert.Equal(new DateOnly(2026, 11, 9), commitments[documents.Text].DueDate);
        Assert.Equal(new DateOnly(2026, 11, 12), commitments[exactOffer.Text].DueDate);
        Assert.Contains(proposal.Draft.TemporalSuggestions,
            item => item.Target == "COMMITMENT" && item.OriginalText == "antes de una semana" &&
                item.Evidence == offerEvidence && item.ProposedDateLocal == new DateOnly(2026, 11, 13) &&
                item.ResolutionBasis == "ACTIVITY_DATE_RELATIVE_DURATION");
        Assert.Contains(proposal.Draft.TemporalSuggestions,
            item => item.Target == "COMMITMENT" && item.OriginalText == "como tarde el lunes que viene" &&
                item.ProposedDateLocal == new DateOnly(2026, 11, 9) && item.BoundaryDateLocal == new DateOnly(2026, 11, 9) &&
                item.Interpretation == "ON_OR_BEFORE" && item.ResolutionBasis == "ACTIVITY_DATE_WEEKDAY");
    }

    [Fact]
    public async Task Distinct_commitment_deadlines_keep_their_owners_and_contextual_conflict_after_manual_save()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var csrf = await GetCsrfAsync(owner);
        const string visit = "Visité Talleres Delta el 7 de noviembre de 2026.";
        const string offer = "Prepararé y enviaré a Nora la oferta de treinta filtros.";
        const string offerDeadlineEvidence = "Prepararé y enviaré a Nora la oferta de treinta filtros. La oferta tengo que enviarla antes de una semana.";
        const string sheets = "Enviaré a Iván las fichas de dos válvulas como tarde el lunes que viene.";
        const string logistics = "Debo consultar a logística si podemos entregar en cuarenta y ocho horas.";
        const string answer = "Daré a Iván una respuesta el día 16 como tarde, es decir, en diez días.";
        const string generalFollowUp = "Haremos seguimiento comercial de esta oportunidad durante las próximas dos semanas para buscar suministro recurrente.";
        AiExtractedCommercialItem Action(string evidence) => new("PENDING_ACTION", evidence, evidence, "EXPLICIT", Guid.Empty,
            new(null, null, "SELF", "AGREED", "TASK", null, null));
        AiExtractedCommercialItem Date(string phrase, string evidence, int? index, string kind, string bound = "ON_OR_BEFORE",
            int? amount = null, string? unit = null, string? weekday = null, int? day = null, string target = "COMMITMENT") => new("DATE", phrase, evidence, "EXPLICIT", Guid.Empty,
                new(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                    new(kind, target, bound, null, null, null, amount, unit, weekday, weekday is null ? null : "NEXT", null, "NOT_APPLICABLE", index, day)));
        AiExtractedCommercialItem[] items = [
            new("ACTIVITY", "Visita a Talleres Delta", visit, "EXPLICIT", Guid.Empty, new("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null)),
            new("CUSTOMER_MENTION", "Talleres Delta", visit, "EXPLICIT", Guid.Empty),
            Action(offer),
            new("COMMERCIAL_SIGNAL", "treinta filtros", offer, "EXPLICIT", Guid.Empty),
            Action(sheets), Action(logistics), Action(answer), Action(generalFollowUp),
            new("DATE", "7 de noviembre de 2026", visit, "EXPLICIT", Guid.Empty,
                new(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                    new("ABSOLUTE_DATE", "ACTIVITY", "EXACT", "2026-11-07", null, null, null, null, null, null, null, "NOT_APPLICABLE", 0, null))),
            Date("antes de una semana", offerDeadlineEvidence, null, "RELATIVE_DURATION", "BEFORE", 1, "WEEK"),
            Date("como tarde el lunes que viene", sheets, 4, "WEEKDAY", weekday: "MONDAY"),
            Date("el día 16 como tarde, es decir, en diez días", answer, 6, "RELATIVE_DURATION", amount: 10, unit: "DAY", day: 16),
            Date("durante las próximas dos semanas", generalFollowUp, null, "APPROXIMATE_PERIOD", "RANGE", amount: 2, unit: "WEEK", target: "FOLLOW_UP")
        ];
        var reference = new DateTimeOffset(2026, 11, 7, 10, 0, 0, TimeSpan.Zero);
        var proposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, reference, "relationship-fixture", items);
        Assert.Equal(new DateOnly(2026, 11, 13), proposal.Draft.Commitments.Single(item => item.Description == offer).DueDate);
        var offerDeadline = proposal.Draft.TemporalSuggestions.Single(item => item.OriginalText == "antes de una semana");
        Assert.Equal("COMMITMENT", offerDeadline.Target);
        Assert.Equal(proposal.Draft.Commitments.Single(item => item.Description == offer).ItemId, offerDeadline.TargetItemId);
        Assert.Null(offerDeadline.WarningCode);
        Assert.Equal(new DateOnly(2026, 11, 9), proposal.Draft.Commitments.Single(item => item.Description == sheets).DueDate);
        Assert.Null(proposal.Draft.Commitments.Single(item => item.Description == logistics).DueDate);
        Assert.Equal(new DateOnly(2026, 11, 16), proposal.Draft.Commitments.Single(item => item.Description == answer).DueDate);
        var generalFollowUpSuggestion = proposal.Draft.TemporalSuggestions.Single(item => item.OriginalText == "durante las próximas dos semanas");
        var followUpCommitment = proposal.Draft.Commitments.Single(item => item.Description == generalFollowUp);
        Assert.Equal("COMMITMENT", generalFollowUpSuggestion.Target);
        Assert.Equal(followUpCommitment.ItemId, generalFollowUpSuggestion.TargetItemId);
        Assert.Equal(new DateOnly(2026, 11, 21), followUpCommitment.DueDate);
        Assert.Contains(new AiProposalTemporalExplanation("operational_follow_up_window", 14), generalFollowUpSuggestion.ExplanationMessages!);
        Assert.NotEqual(proposal.Draft.Commitments.Single(item => item.Description == offer).ItemId, generalFollowUpSuggestion.TargetItemId);
        var conflict = proposal.Draft.TemporalSuggestions.Single(item => item.OriginalText.StartsWith("el día 16", StringComparison.Ordinal));
        Assert.Equal("day_duration_conflict", conflict.WarningCode);
        Assert.Contains(new AiProposalTemporalExplanation("day_duration_conflict"), conflict.ExplanationMessages!);
        Assert.Equal(new DateOnly(2026, 11, 17), conflict.AlternativeDateLocal);
        Assert.Equal(new DateOnly(2026, 11, 7), conflict.ReferenceDateLocal);
        Assert.True(conflict.ContextualMonthYear);
        foreach (var suggestion in proposal.Draft.TemporalSuggestions.Where(item => item.Target == "COMMITMENT"))
            Assert.Contains(proposal.Draft.Commitments.Single(item => item.ItemId == suggestion.TargetItemId).Description,
                suggestion.Evidence, StringComparison.OrdinalIgnoreCase);

        // The raw historical source remains immutable, while a new projection refuses its crossed link.
        var crossed = items.ToArray();
        var sheetsDateIndex = Array.FindIndex(crossed, item => item.Kind == "DATE" && item.Text == "como tarde el lunes que viene");
        crossed[sheetsDateIndex] = crossed[sheetsDateIndex] with { Interpretation = crossed[sheetsDateIndex].Interpretation! with { Temporal = crossed[sheetsDateIndex].Interpretation!.Temporal! with { RelatedItemIndex = 2 } } };
        var crossedProposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, reference, "crossed-fixture", crossed);
        Assert.Equal(new DateOnly(2026, 11, 13), crossedProposal.Draft.Commitments.Single(item => item.Description == offer).DueDate);
        Assert.Null(crossedProposal.Draft.Commitments.Single(item => item.Description == sheets).DueDate);
        var unresolved = crossedProposal.Draft.TemporalSuggestions.Single(item => item.OriginalText == "como tarde el lunes que viene");
        Assert.Null(unresolved.TargetItemId);
        Assert.Null(unresolved.Target);
        Assert.Equal("temporal_link_unresolved", unresolved.WarningCode);
        var unmatchedFollowUpItems = items.Where(item => !(item.Kind == "PENDING_ACTION" && item.Text == generalFollowUp)).ToArray();
        var unmatchedFollowUpProposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, reference,
            "unmatched-general-follow-up", unmatchedFollowUpItems);
        var unmatchedFollowUp = Assert.Single(unmatchedFollowUpProposal.Draft.TemporalSuggestions,
            item => item.OriginalText == "durante las próximas dos semanas");
        Assert.Null(unmatchedFollowUp.Target);
        Assert.Null(unmatchedFollowUp.TargetItemId);
        Assert.Null(unmatchedFollowUp.ProposedDateLocal);
        Assert.Equal(new DateOnly(2026, 11, 13), unmatchedFollowUpProposal.Draft.Commitments.Single(item => item.Description == offer).DueDate);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.Activities.ToListAsync());
            Assert.Empty(await db.Commitments.ToListAsync());
            var job = await db.AiJobs.SingleAsync(item => item.Id == crossedProposal.AiJobId);
            using var raw = JsonDocument.Parse(job.ResultJson!);
            Assert.Equal(2, raw.RootElement.GetProperty("extraction").GetProperty("items")[sheetsDateIndex].GetProperty("interpretation").GetProperty("temporal").GetProperty("relatedItemIndex").GetInt32());
        }
        using var loaded = await owner.GetAsync($"/api/v1/ai-proposals/{proposal.Id:D}");
        var edits = proposal.Draft.Commitments.Select(item => item.Description == answer ? item with { DueDate = new DateOnly(2026, 11, 18) } : item);
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposal.Id:D}")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { commitments = edits }), System.Text.Encoding.UTF8, "application/merge-patch+json")
        };
        patch.Headers.Add("X-CSRF-TOKEN", csrf);
        patch.Headers.Add("If-Match", loaded.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(patch)).StatusCode);
        var reopened = (await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposal.Id:D}"))!;
        Assert.Equal(new DateOnly(2026, 11, 18), reopened.Draft.Commitments.Single(item => item.Description == answer).DueDate);
        AssertSameTemporalSuggestion(conflict, reopened.Draft.TemporalSuggestions.Single(item => item.SourceItemId == conflict.SourceItemId));

        using var crossedLoaded = await owner.GetAsync($"/api/v1/ai-proposals/{crossedProposal.Id:D}");
        using var mappingPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{crossedProposal.Id:D}")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { temporalMappings = crossedProposal.Draft.TemporalSuggestions.Select(item => new { item.SourceItemId, item.Target, item.TargetItemId }) },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)), System.Text.Encoding.UTF8, "application/merge-patch+json")
        };
        mappingPatch.Headers.Add("X-CSRF-TOKEN", csrf);
        mappingPatch.Headers.Add("If-Match", crossedLoaded.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(mappingPatch)).StatusCode);

        Guid customerId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var customer = new Customer("Talleres Delta", null, null, "ES", null, null, null, null, null, null, DateTime.UtcNow, ownerId, null);
            db.Customers.Add(customer);
            await db.SaveChangesAsync();
            customerId = customer.Id;
        }
        using var current = await owner.GetAsync($"/api/v1/ai-proposals/{proposal.Id:D}");
        var confirmedDraft = reopened.Draft with
        {
            Activity = reopened.Draft.Activity with { CustomerId = customerId, CustomerDecisionState = "USER_SELECTED", ActivityTimeLocal = new TimeOnly(10, 0) },
            Commitments = reopened.Draft.Commitments.Select(item => item.Description == answer ? item with { Selected = true, AssignedUserId = ownerId } : item).ToArray()
        };
        using var confirmPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposal.Id:D}")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { activity = confirmedDraft.Activity, commitments = confirmedDraft.Commitments },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)), System.Text.Encoding.UTF8, "application/merge-patch+json")
        };
        confirmPatch.Headers.Add("X-CSRF-TOKEN", csrf);
        confirmPatch.Headers.Add("If-Match", current.Headers.ETag!.Tag);
        var ready = await owner.SendAsync(confirmPatch);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var confirmed = await SendEmptyPostAsync(owner, $"/api/v1/ai-proposals/{proposal.Id:D}/confirm", csrf,
            ready.Headers.ETag!.Tag, "mvp0121-relationship-confirm-01");
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var receipt = (await confirmed.Content.ReadFromJsonAsync<AiProposalConfirmationReceipt>())!;
        Assert.Equal(new DateOnly(2026, 11, 18), Assert.Single(receipt.ConfirmedTemporalValues!, item => item.Target == "COMMITMENT").ConfirmedDateLocal);
        var persistedConfirmed = (await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposal.Id:D}"))!;
        Assert.Equal("day_duration_conflict", persistedConfirmed.Draft.TemporalSuggestions.Single(item => item.SourceItemId == conflict.SourceItemId).WarningCode);
        Assert.Equal(new DateOnly(2026, 11, 18), persistedConfirmed.Draft.TemporalSuggestions.Single(item => item.SourceItemId == conflict.SourceItemId).ConfirmedDateLocal);
    }

    [Fact]
    public async Task Operational_dates_are_preloaded_with_reference_aware_confidence_and_preserve_manual_edits()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var csrf = await GetCsrfAsync(owner);
        var reference = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        AiExtractedCommercialItem Activity() => new("ACTIVITY", "Visita a Talleres Delta", "Visité Talleres Delta.", "EXPLICIT", Guid.Empty,
            new("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        foreach (var (suffix, phrase, kind, expected, confidence, dateKind) in new[]
        {
            ("first-week", "durante la primera semana de diciembre", "APPROXIMATE_PERIOD", new DateOnly(2026, 12, 4), "MEDIUM", "APPROXIMATE"),
            ("early-month", "a principios del mes que viene", "APPROXIMATE_PERIOD", new DateOnly(2026, 12, 4), "MEDIUM", "APPROXIMATE"),
            ("window", "durante las próximas dos semanas", "APPROXIMATE_PERIOD", new DateOnly(2026, 11, 21), "MEDIUM", "APPROXIMATE"),
            ("next-month", "el día 9 del mes que viene", "RELATIVE_DURATION", new DateOnly(2026, 12, 9), "MEDIUM", "CALCULATED"),
            ("explicit", "el 9 de diciembre de 2026", "ABSOLUTE_DATE", new DateOnly(2026, 12, 9), "HIGH", "EXACT")
        })
        {
            var evidence = $"Haré seguimiento {phrase}.";
            var action = new AiExtractedCommercialItem("PENDING_ACTION", "Hacer seguimiento", evidence, "EXPLICIT", Guid.Empty,
                new(null, null, "SELF", "AGREED", "FOLLOW_UP", null, null));
            var temporal = new AiExtractedCommercialItem("DATE", phrase, evidence, "EXPLICIT", Guid.Empty,
                new(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                    new(kind, "COMMITMENT", kind == "APPROXIMATE_PERIOD" ? "APPROXIMATE" : "EXACT", null, null,
                        null, null, null, null, null, null, "NOT_APPLICABLE", suffix == "first-week" ? null : 1, null)));
            var proposal = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, reference, $"useful-{suffix}", [Activity(), action, temporal]);
            Assert.Equal(expected, Assert.Single(proposal.Draft.Commitments).DueDate);
            var suggestion = Assert.Single(proposal.Draft.TemporalSuggestions);
            Assert.Equal(confidence, suggestion.Confidence);
            Assert.Equal(dateKind, suggestion.DateKind);
            if (kind != "ABSOLUTE_DATE") Assert.Equal("FILE_METADATA_HINT", suggestion.ReferenceSource);
            using var loaded = await owner.GetAsync($"/api/v1/ai-proposals/{proposal.Id:D}");
            using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposal.Id:D}")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { commitments = proposal.Draft.Commitments.Select(item => item with { DueDate = expected.AddDays(1) }) },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)), System.Text.Encoding.UTF8, "application/merge-patch+json")
            };
            patch.Headers.Add("X-CSRF-TOKEN", csrf);
            patch.Headers.Add("If-Match", loaded.Headers.ETag!.Tag);
            var saved = await owner.SendAsync(patch);
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var reopened = (await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposal.Id:D}"))!;
            Assert.Equal(expected.AddDays(1), Assert.Single(reopened.Draft.Commitments).DueDate);
            AssertSameTemporalSuggestion(suggestion, Assert.Single(reopened.Draft.TemporalSuggestions));
        }
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.Activities.ToListAsync());
            Assert.Empty(await db.Commitments.ToListAsync());
        }
    }

    private static void AssertSameTemporalSuggestion(AiProposalTemporalSuggestion expected, AiProposalTemporalSuggestion actual)
    {
        Assert.Equal(expected with { ExplanationMessages = null }, actual with { ExplanationMessages = null });
        Assert.Equal(expected.ExplanationMessages?.ToArray(), actual.ExplanationMessages?.ToArray());
    }

    [Fact]
    public async Task Recovered_activity_times_have_stable_distinct_ids_and_no_pending_duplicate_when_saved()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var csrf = await GetCsrfAsync(owner);
        var reference = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        AiExtractedCommercialItem Activity() => new("ACTIVITY", "Visita a Talleres Delta", "Visité Talleres Delta.", "EXPLICIT", Guid.Empty,
            new("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        const string timesEvidence = "Salgo de realizar una visita. La visita ha comenzado sobre las 10 de la mañana y ha terminado a las 11 y media.";
        var timing = Activity() with { Evidence = timesEvidence };
        var untypedTime = new AiExtractedCommercialItem("DATE", "sobre las 10 de la mañana", timesEvidence, "EXPLICIT", Guid.Empty);
        var timed = await CreateImportedFileDateProposalAsync(factory, owner, ownerId, csrf, reference, "useful-times", [timing, untypedTime]);
        Assert.Equal(new TimeOnly(10, 0), timed.Draft.Activity.ActivityTimeLocal);
        Assert.Equal(2, timed.Draft.TemporalSuggestions.Count);
        Assert.All(timed.Draft.TemporalSuggestions, item => Assert.Equal("PROPOSED", item.Status));
        Assert.Equal(2, timed.Draft.TemporalSuggestions.Select(item => item.SourceItemId).Distinct().Count());
        using var timedLoaded = await owner.GetAsync($"/api/v1/ai-proposals/{timed.Id:D}");
        using var timedPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{timed.Id:D}")
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                activity = timed.Draft.Activity,
                temporalMappings = timed.Draft.TemporalSuggestions.Select(item => new { item.SourceItemId, item.Target, item.TargetItemId })
            },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)), System.Text.Encoding.UTF8, "application/merge-patch+json")
        };
        timedPatch.Headers.Add("X-CSRF-TOKEN", csrf);
        timedPatch.Headers.Add("If-Match", timedLoaded.Headers.ETag!.Tag);
        var timedSaved = await owner.SendAsync(timedPatch);
        Assert.True(timedSaved.StatusCode == HttpStatusCode.OK, $"Time draft save failed: {await timedSaved.Content.ReadAsStringAsync()}");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Empty(await db.Activities.ToListAsync());
        Assert.Empty(await db.Commitments.ToListAsync());
    }

    [Fact]
    public async Task New_customer_confirmation_detects_candidates_added_after_review_and_preserves_proposal()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1,
            recordedAtUtc: new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        var csrf = await GetCsrfAsync(owner);
        var jobResponse = await CreateJobAsync(owner, noteId, clipIds, csrf, "mvp0121-duplicate-job-create-01");
        var job = (await jobResponse.Content.ReadFromJsonAsync<AiJobBody>())!;
        const string name = "Fictional Candidate Workshop";
        const string transcript = "I visited Fictional Candidate Workshop.";
        var items = new[]
        {
            new AiExtractedCommercialItem("CUSTOMER_MENTION", name, transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("ACTIVITY", "visited the workshop", transcript, "INFERRED", clipIds[0],
                new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null))
        };
        var result = new AiJobMultiClipResult(2,
            new AiJobMultiClipSource(noteId, clipIds, await ReadJobFingerprintAsync(factory, job.Id)), "COMPLETED",
            [new AiJobClipTranscript(clipIds[0], transcript, "Fake", "Fake")],
            new AiJobStructuredExtraction(3, "Fictional workshop visit", [], items, "mvp0121-duplicate-fixture", "Fake", "Fake"));
        var resultJson = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"dictatia\".\"AIJobs\" SET \"Status\" = 'COMPLETED', \"ResultJson\" = {resultJson}::jsonb WHERE \"Id\" = {job.Id}");
        }
        using var createProposal = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        createProposal.Headers.Add("X-CSRF-TOKEN", csrf);
        createProposal.Headers.Add("Idempotency-Key", "mvp0121-duplicate-proposal-01");
        var created = await owner.SendAsync(createProposal);
        var proposal = (await created.Content.ReadFromJsonAsync<AiProposalResponse>())!;
        Assert.Equal("NO_MATCH", Assert.Single((await owner.GetFromJsonAsync<AiProposalCustomerMatchesResponse>(
            $"/api/v1/ai-proposals/{proposal.Id:D}/customer-matches"))!.Mentions).Status);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.Customers.Add(new Customer(name, null, null, "ES", null, null, null, null, null, null, DateTime.UtcNow, ownerId, null));
            await db.SaveChangesAsync();
        }
        var activity = proposal.Draft.Activity with
        {
            CustomerDecisionState = "USER_EDITED_NEW_CUSTOMER_DRAFT",
            NewCustomer = new AiProposalNewCustomerDraft(name),
            ActivityTimeLocal = new TimeOnly(10, 30)
        };
        var body = JsonSerializer.Serialize(new { activity, commitments = proposal.Draft.Commitments, temporalMappings = Array.Empty<object>() },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposal.Id:D}")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/merge-patch+json")
        };
        patch.Headers.Add("X-CSRF-TOKEN", csrf);
        patch.Headers.Add("If-Match", created.Headers.ETag!.Tag);
        var updated = await owner.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var savedMatchesResponse = await owner.GetAsync($"/api/v1/ai-proposals/{proposal.Id:D}/customer-matches");
        Assert.Equal("no-store", savedMatchesResponse.Headers.CacheControl?.ToString());
        var savedMatchesJson = await savedMatchesResponse.Content.ReadAsStringAsync();
        Assert.Contains("EXACT_MATCH", savedMatchesJson, StringComparison.Ordinal);
        Assert.DoesNotContain("taxIdentifier", savedMatchesJson, StringComparison.OrdinalIgnoreCase);

        var failed = await SendEmptyPostAsync(owner, $"/api/v1/ai-proposals/{proposal.Id:D}/confirm", csrf,
            updated.Headers.ETag!.Tag, "mvp0121-duplicate-confirm-01");
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal("customer_possible_duplicates", await ReadProblemCodeAsync(failed));
        var stillDraft = await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposal.Id:D}");
        Assert.Equal("DRAFT", stillDraft!.State);
        Assert.Equal(name, stillDraft.Draft.Activity.NewCustomer!.LegalName);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Equal(1, await db.Customers.CountAsync());
            Assert.Empty(await db.Activities.ToListAsync());
            Assert.Empty(await db.Commitments.ToListAsync());
        }

        var reviewedMatches = await owner.GetFromJsonAsync<AiProposalCustomerMatchesResponse>(
            $"/api/v1/ai-proposals/{proposal.Id:D}/customer-matches");
        var candidate = Assert.Single(Assert.Single(reviewedMatches!.Mentions).Candidates);
        Assert.Equal("EXACT", candidate.MatchKind);
        var acknowledgedActivity = stillDraft.Draft.Activity with
        {
            CustomerDecisionState = "USER_CONFIRMED_DISTINCT",
            AcknowledgedDuplicateIds = [candidate.CustomerId]
        };
        var acknowledgedBody = JsonSerializer.Serialize(new
        {
            activity = acknowledgedActivity,
            commitments = stillDraft.Draft.Commitments,
            temporalMappings = Array.Empty<object>()
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var acknowledgePatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposal.Id:D}")
        {
            Content = new StringContent(acknowledgedBody, System.Text.Encoding.UTF8, "application/merge-patch+json")
        };
        acknowledgePatch.Headers.Add("X-CSRF-TOKEN", csrf);
        acknowledgePatch.Headers.Add("If-Match", updated.Headers.ETag!.Tag);
        var acknowledged = await owner.SendAsync(acknowledgePatch);
        Assert.Equal(HttpStatusCode.OK, acknowledged.StatusCode);
        var confirmed = await SendEmptyPostAsync(owner, $"/api/v1/ai-proposals/{proposal.Id:D}/confirm", csrf,
            acknowledged.Headers.ETag!.Tag, "mvp0121-distinct-confirm-01");
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var receipt = (await confirmed.Content.ReadFromJsonAsync<AiProposalConfirmationReceipt>())!;
        Assert.NotNull(receipt.CustomerId);
        Assert.NotEqual(candidate.CustomerId, receipt.CustomerId);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Equal(2, await db.Customers.CountAsync());
            Assert.Single(await db.Activities.ToListAsync());
        }
    }

    [Fact]
    public async Task Owner_can_generate_edit_confirm_replay_and_delete_source_without_losing_crm_records()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        var ownerId = await BootstrapAsync(factory, owner);
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1);
        var csrf = await GetCsrfAsync(owner);
        var createdJob = await CreateJobAsync(owner, noteId, clipIds, csrf, "mvp012-job-create-key-01");
        Assert.Equal(HttpStatusCode.Accepted, createdJob.StatusCode);
        var job = (await createdJob.Content.ReadFromJsonAsync<AiJobBody>())!;

        var transcript = "El 5 de noviembre de 2026 visité Industrias Metalúrgicas del Centro a las diez de la mañana y terminé a las 11:30. El lunes 9 de noviembre haremos seguimiento de la decisión del cliente; enviaremos una oferta antes del 12 de noviembre de 2026; el 16 de noviembre consultaremos logística; confirmaremos la respuesta antes del 20 de noviembre de 2026. La primera semana de diciembre revisaremos disponibilidad. Laura revisará internamente nuestra propuesta económica.";
        var sourceFingerprint = await ReadJobFingerprintAsync(factory, job.Id);
        var items = new[]
        {
            new AiExtractedCommercialItem("CUSTOMER_MENTION", "Industrias Metalúrgicas del Centro", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("ACTIVITY", "visité Industrias Metalúrgicas del Centro", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("DATE", "5 de noviembre de 2026", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("PENDING_ACTION", "hacer seguimiento de la decisión del cliente", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("FOLLOW_UP", "lunes 9 de noviembre", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("PENDING_ACTION", "enviar una oferta", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("FOLLOW_UP", "antes del 12 de noviembre de 2026", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("PENDING_ACTION", "consultar logística", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("DATE", "16 de noviembre", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("PENDING_ACTION", "confirmar la respuesta del cliente", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("FOLLOW_UP", "antes del 20 de noviembre de 2026", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("PENDING_ACTION", "revisar disponibilidad", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("FOLLOW_UP", "primera semana de diciembre", transcript, "EXPLICIT", clipIds[0]),
            new AiExtractedCommercialItem("PENDING_ACTION", "Laura revisará internamente nuestra propuesta económica", transcript, "EXPLICIT", clipIds[0])
        };
        var result = new AiJobMultiClipResult(2,
            new AiJobMultiClipSource(noteId, clipIds, sourceFingerprint), "COMPLETED",
            [new AiJobClipTranscript(clipIds[0], transcript, "Fake", "Fake")],
            new AiJobStructuredExtraction(2, "Visit and offer", ["Discussed the offer."], items, "test-v1", "Fake", "Fake"));
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"dictatia\".\"AIJobs\" SET \"Status\" = 'COMPLETED', \"ResultJson\" = {json}::jsonb WHERE \"Id\" = {job.Id}");
        }

        var createProposal = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        using (var missingCsrf = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        })
        {
            missingCsrf.Headers.Add("Idempotency-Key", "mvp012-no-csrf-create-key");
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.SendAsync(missingCsrf)).StatusCode);
        }
        createProposal.Headers.Add("X-CSRF-TOKEN", csrf);
        createProposal.Headers.Add("Idempotency-Key", "mvp012-proposal-create-01");
        var proposalResponse = await owner.SendAsync(createProposal);
        Assert.Equal(HttpStatusCode.Created, proposalResponse.StatusCode);
        var proposal = (await proposalResponse.Content.ReadFromJsonAsync<AiProposalResponse>())!;
        Assert.Equal("DRAFT", proposal.State);
        Assert.Equal("VISIT", proposal.Draft.Activity.Type);
        Assert.Equal("COMPLETED", proposal.Draft.Activity.Status);
        Assert.Equal("Visita comercial a Industrias Metalúrgicas del Centro", proposal.Draft.Activity.Title);
        Assert.Equal(new DateOnly(2026, 11, 5), proposal.Draft.Activity.ActivityDateLocal);
        Assert.Equal(new TimeOnly(10, 0), proposal.Draft.Activity.ActivityTimeLocal);
        Assert.Equal(new TimeOnly(11, 30), proposal.Draft.Activity.ActivityEndTimeLocal);
        var commitmentDraft = Assert.Single(proposal.Draft.Commitments, item => item.Description == "enviar una oferta");
        Assert.Equal("DELIVERABLE", commitmentDraft.Category);
        Assert.Null(commitmentDraft.AssignedUserId);
        var sendDeadline = Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "antes del 12 de noviembre de 2026");
        Assert.Equal("COMMITMENT", sendDeadline.Target);
        Assert.Equal(commitmentDraft.ItemId, sendDeadline.TargetItemId);
        Assert.Equal(new DateOnly(2026, 11, 11), commitmentDraft.DueDate);
        Assert.Equal(new DateOnly(2026, 11, 9), Assert.Single(proposal.Draft.Commitments, item => item.Description == "hacer seguimiento de la decisión del cliente").DueDate);
        Assert.Equal(new DateOnly(2026, 11, 16), Assert.Single(proposal.Draft.Commitments, item => item.Description == "consultar logística").DueDate);
        Assert.Equal(new DateOnly(2026, 11, 19), Assert.Single(proposal.Draft.Commitments, item => item.Description == "confirmar la respuesta del cliente").DueDate);
        var periodCommitment = Assert.Single(proposal.Draft.Commitments, item => item.Description == "revisar disponibilidad");
        Assert.Equal(new DateOnly(2026, 12, 4), periodCommitment.DueDate);
        var clientAction = Assert.Single(proposal.Draft.Commitments, item => item.Description.StartsWith("Laura ", StringComparison.Ordinal));
        Assert.Equal("OTHER", clientAction.Category);
        Assert.Null(clientAction.AssignedUserId);
        Assert.False(clientAction.Selected);
        Assert.Equal("5 de noviembre de 2026", Assert.Single(proposal.SourceItems, item => item.Kind == "DATE" && item.Text == "5 de noviembre de 2026").Text);
        var activityDateSuggestion = Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "5 de noviembre de 2026");
        Assert.Equal(new DateOnly(2026, 11, 5), activityDateSuggestion.ProposedDateLocal);
        var inheritedDate = Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "lunes 9 de noviembre");
        Assert.Equal(new DateOnly(2026, 11, 9), inheritedDate.ProposedDateLocal);
        Assert.Equal("SAME_SENTENCE_YEAR_INHERITED", inheritedDate.ResolutionBasis);
        var commitmentDeadline = Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "antes del 12 de noviembre de 2026");
        Assert.Equal("BEFORE", commitmentDeadline.Interpretation);
        Assert.Equal(new DateOnly(2026, 11, 12), commitmentDeadline.BoundaryDateLocal);
        Assert.Equal(new DateOnly(2026, 11, 11), commitmentDeadline.ProposedDateLocal);
        Assert.Equal("APPROXIMATE_PERIOD", Assert.Single(proposal.Draft.TemporalSuggestions, item => item.OriginalText == "primera semana de diciembre").Interpretation);
        var proposalId = proposal.Id;
        var proposalEtag = proposalResponse.Headers.ETag!.Tag;

        await CreateMemberAsync(factory, "mvp012-proposal-foreign@example.com");
        using (var member = factory.CreateClient())
        {
            Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "mvp012-proposal-foreign@example.com"));
            Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/ai-proposals/{proposalId:D}")).StatusCode);
        }
        using (var appOnly = factory.CreateClient())
        {
            var credentialResponse = await SendJsonAsync(owner, HttpMethod.Post, "/api/v1/admin/integrations",
                "{\"identifier\":\"mvp012-proposal-app\",\"name\":\"MVP proposal app\",\"credentialName\":\"MVP proposal app\",\"permissions\":[\"private-notes.read\"],\"expiresInDays\":365}",
                csrf, "mvp012-proposal-app-key-01");
            Assert.Equal(HttpStatusCode.Created, credentialResponse.StatusCode);
            var secret = (await credentialResponse.Content.ReadFromJsonAsync<IntegrationCredentialSecret>())!.Secret;
            appOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            Assert.Equal(HttpStatusCode.Forbidden, (await appOnly.GetAsync($"/api/v1/ai-proposals/{proposalId:D}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await appOnly.GetAsync($"/api/v1/ai-proposals/{proposalId:D}/customer-matches")).StatusCode);
        }

        var repeatCreate = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        repeatCreate.Headers.Add("X-CSRF-TOKEN", csrf);
        repeatCreate.Headers.Add("Idempotency-Key", "mvp012-proposal-create-02");
        var repeatedProposal = await owner.SendAsync(repeatCreate);
        Assert.Equal(HttpStatusCode.OK, repeatedProposal.StatusCode);
        Assert.Equal(proposalId, (await repeatedProposal.Content.ReadFromJsonAsync<AiProposalResponse>())!.Id);

        var legacyJobResponse = await CreateJobAsync(owner, noteId, clipIds, csrf, "mvp012-legacy-job-create-01");
        Assert.Equal(HttpStatusCode.Accepted, legacyJobResponse.StatusCode);
        var legacyJob = (await legacyJobResponse.Content.ReadFromJsonAsync<AiJobBody>())!;
        var legacyResult = new AiJobResult(1, new AiJobResultSource(noteId, clipIds), "COMPLETED", transcript,
            new AiJobResultExtraction("Legacy summary only", ["Legacy point"]),
            new AiJobResultProviders("Fake", "Fake", "Fake", "Fake"));
        var legacyJson = JsonSerializer.Serialize(legacyResult, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"dictatia\".\"AIJobs\" SET \"Status\" = 'COMPLETED', \"ResultJson\" = {legacyJson}::jsonb WHERE \"Id\" = {legacyJob.Id}");
        }
        var legacyCreate = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{legacyJob.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        legacyCreate.Headers.Add("X-CSRF-TOKEN", csrf);
        legacyCreate.Headers.Add("Idempotency-Key", "mvp012-legacy-proposal-01");
        var legacyProposalResponse = await owner.SendAsync(legacyCreate);
        Assert.Equal(HttpStatusCode.Created, legacyProposalResponse.StatusCode);
        var legacyProposal = (await legacyProposalResponse.Content.ReadFromJsonAsync<AiProposalResponse>())!;
        Assert.Equal(1, legacyProposal.ResultSchemaVersion);
        Assert.Equal(1, legacyProposal.ExtractionSchemaVersion);
        Assert.Empty(legacyProposal.SourceItems);
        Assert.Empty(legacyProposal.Draft.Commitments);
        Assert.Empty(legacyProposal.Draft.TemporalSuggestions);

        var ownerCustomer = new Customer("MVP-012 Fictional Workshop", null, null, "ES", null, null, null, null, null,
            null, DateTime.UtcNow, ownerId, null);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.Customers.Add(ownerCustomer);
            await db.SaveChangesAsync();
        }

        var invalidAssignee = Guid.NewGuid();
        var activityDraft = new
        {
            customerId = ownerCustomer.Id,
            title = "Customer visit",
            type = "VISIT",
            status = "COMPLETED",
            activityDateLocal = "2026-11-05",
            activityTimeLocal = "10:30:00",
            activityEndTimeLocal = "11:30:00",
            notes = proposal.Draft.Activity.Notes,
            summary = proposal.Draft.Activity.Summary,
            location = (string?)null,
            responsibleUserId = (Guid?)null,
            contactIds = Array.Empty<Guid>()
        };
        async Task<HttpResponseMessage> UpdateProposalAsync(Guid assignedUserId, string version)
        {
            var body = JsonSerializer.Serialize(new
            {
                timeZoneId = "Europe/Madrid",
                activity = activityDraft,
                commitments = proposal.Draft.Commitments.Select(item => new
                {
                    itemId = item.ItemId,
                    sourceItemId = item.SourceItemId,
                    selected = item.ItemId == commitmentDraft.ItemId,
                    description = item.Description,
                    category = item.Category,
                    assignedUserId = item.ItemId == commitmentDraft.ItemId ? (Guid?)assignedUserId : null,
                    dueDate = item.DueDate?.ToString("yyyy-MM-dd")
                }).ToArray(),
                temporalMappings = proposal.Draft.TemporalSuggestions.Select(item => new
                {
                    sourceItemId = item.SourceItemId,
                    target = item.Target,
                    targetItemId = item.TargetItemId
                }).ToArray()
            });
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/ai-proposals/{proposalId:D}")
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/merge-patch+json")
            };
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            request.Headers.Add("If-Match", version);
            return await owner.SendAsync(request);
        }

        var updated = await UpdateProposalAsync(invalidAssignee, proposalEtag);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        proposalEtag = updated.Headers.ETag!.Tag;
        var staleUpdate = await UpdateProposalAsync(invalidAssignee, proposalResponse.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleUpdate.StatusCode);
        var failedConfirmRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-proposals/{proposalId:D}/confirm");
        failedConfirmRequest.Headers.Add("X-CSRF-TOKEN", csrf);
        failedConfirmRequest.Headers.Add("If-Match", proposalEtag);
        failedConfirmRequest.Headers.Add("Idempotency-Key", "mvp012-confirm-fail-key-01");
        var failedConfirm = await owner.SendAsync(failedConfirmRequest);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failedConfirm.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.Activities.ToListAsync());
            Assert.Empty(await db.Commitments.ToListAsync());
            Assert.Equal("DRAFT", (await db.AiProposals.SingleAsync(item => item.Id == proposalId)).State);
        }

        var corrected = await UpdateProposalAsync(ownerId, proposalEtag);
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        proposalEtag = corrected.Headers.ETag!.Tag;
        using var confirmOne = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-proposals/{proposalId:D}/confirm");
        using var confirmTwo = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-proposals/{proposalId:D}/confirm");
        foreach (var request in new[] { confirmOne, confirmTwo })
        {
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            request.Headers.Add("If-Match", proposalEtag);
            request.Headers.Add("Idempotency-Key", "mvp012-confirm-once-key-01");
        }
        var confirmed = await Task.WhenAll(owner.SendAsync(confirmOne), owner.SendAsync(confirmTwo));
        foreach (var response in confirmed)
            Assert.True(response.StatusCode == HttpStatusCode.OK,
                response.IsSuccessStatusCode ? null : await response.Content.ReadAsStringAsync());
        var receipts = await Task.WhenAll(confirmed.Select(response => response.Content.ReadFromJsonAsync<AiProposalConfirmationReceipt>()));
        Assert.NotNull(receipts[0]);
        Assert.Equal(receipts[0]!.ActivityId, receipts[1]!.ActivityId);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var activity = await db.Activities.SingleAsync();
            var createdCommitment = await db.Commitments.SingleAsync();
            Assert.Equal(ActivityCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, activity.CreationOrigin);
            Assert.Equal(CommitmentCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, createdCommitment.CreationOrigin);
            Assert.Equal("Customer visit", activity.Title);
            Assert.Equal("enviar una oferta", createdCommitment.Description);
            Assert.Equal(new DateTime(2026, 11, 5, 9, 30, 0, DateTimeKind.Utc), activity.StartsAtUtc);
            Assert.Equal(new DateTime(2026, 11, 5, 10, 30, 0, DateTimeKind.Utc), activity.EndsAtUtc);
            Assert.Equal(new DateOnly(2026, 11, 11), createdCommitment.DueDate);
            Assert.Equal(ownerId, activity.CreatedByUserId);
            Assert.Equal(ownerId, createdCommitment.CreatedByUserId);
            var confirmedProposal = await db.AiProposals.SingleAsync(item => item.Id == proposalId);
            using var savedReceipt = JsonDocument.Parse(confirmedProposal.ConfirmationReceiptJson!);
            var confirmedActivityDate = Assert.Single(savedReceipt.RootElement.GetProperty("confirmedTemporalValues").EnumerateArray(), item =>
                item.GetProperty("confirmedDateLocal").GetString() == "2026-11-05");
            Assert.Equal("ACTIVITY", confirmedActivityDate.GetProperty("target").GetString());
        }
        var confirmedProposalResponse = await owner.GetFromJsonAsync<AiProposalResponse>($"/api/v1/ai-proposals/{proposalId:D}");
        var confirmedActivityDateSuggestion = Assert.Single(confirmedProposalResponse!.Draft.TemporalSuggestions,
            item => item.OriginalText == "5 de noviembre de 2026");
        Assert.Equal("USER_CONFIRMED", confirmedActivityDateSuggestion.Status);
        Assert.Equal(new DateOnly(2026, 11, 5), confirmedActivityDateSuggestion.ConfirmedDateLocal);

        var noteDetail = await owner.GetAsync($"/api/v1/private-notes/{noteId:D}");
        Assert.Equal(HttpStatusCode.OK, noteDetail.StatusCode);
        var deleteNote = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{noteId:D}");
        deleteNote.Headers.Add("X-CSRF-TOKEN", csrf);
        deleteNote.Headers.Add("If-Match", noteDetail.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.SendAsync(deleteNote)).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Equal(1, await db.Activities.CountAsync());
            Assert.Equal(1, await db.Commitments.CountAsync());
            Assert.Empty(await db.AiProposals.ToListAsync());
        }
    }

    private async Task<string> ReadJobFingerprintAsync(WebApplicationFactory<Program> factory, Guid jobId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs
            .Where(item => item.Id == jobId).Select(item => item.SourceFingerprint).SingleAsync();
    }

    private WebApplicationFactory<Program> CreateFactory(
        bool workerEnabled = false,
        Action<IServiceCollection>? configureServices = null,
        Action<Dictionary<string, string?>>? configureConfiguration = null,
        TestPrivateNoteAudioStorage? testAudioStorage = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true",
                ["AIProcessing:Worker:Enabled"] = workerEnabled.ToString(),
                ["AIProcessing:Provider:Name"] = "Fake",
                ["AIProcessing:Worker:PollIntervalMilliseconds"] = "25",
                ["AIProcessing:Worker:LeaseDurationSeconds"] = "2",
                ["AIProcessing:Worker:LeaseRenewalIntervalMilliseconds"] = "250"
            };
            configureConfiguration?.Invoke(settings);
            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPrivateNoteAudioStorage>();
            services.AddSingleton(testAudioStorage ?? new TestPrivateNoteAudioStorage());
            services.AddSingleton<IPrivateNoteAudioStorage>(serviceProvider =>
                serviceProvider.GetRequiredService<TestPrivateNoteAudioStorage>());
            configureServices?.Invoke(services);
        });
    });

    private static async Task<AiJobBody> WaitForStatusAsync(HttpClient client, Guid jobId, string expectedStatus)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var job = await client.GetFromJsonAsync<AiJobBody>($"/api/v1/ai-jobs/{jobId:D}");
            if (job?.Status == expectedStatus) return job;
            await Task.Delay(50);
        }

        throw new TimeoutException($"AI job did not reach {expectedStatus} within the test timeout.");
    }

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

    private async Task<AiProposalResponse> CreateImportedFileDateProposalAsync(
        WebApplicationFactory<Program> factory, HttpClient owner, Guid ownerId, string csrf,
        DateTimeOffset? importedTime, string suffix, IReadOnlyList<AiExtractedCommercialItem> items,
        DateTime? uploadedAtUtc = null)
    {
        var (noteId, clipIds) = await SeedNoteAsync(factory, ownerId, 1,
            importedFileModifiedAtUtc: importedTime, createdAtUtc: uploadedAtUtc);
        var jobResponse = await CreateJobAsync(owner, noteId, clipIds, csrf, $"mvp0121-file-date-job-{suffix}");
        Assert.Equal(HttpStatusCode.Accepted, jobResponse.StatusCode);
        var job = (await jobResponse.Content.ReadFromJsonAsync<AiJobBody>())!;
        var sourceItems = items.Select(item => item with { ClipId = clipIds[0] }).ToArray();
        var fixtureTranscript = string.Join(" ", sourceItems.Select(item => item.Evidence).Distinct(StringComparer.Ordinal));
        var result = new AiJobMultiClipResult(2,
            new AiJobMultiClipSource(noteId, clipIds, await ReadJobFingerprintAsync(factory, job.Id)), "COMPLETED",
            [new AiJobClipTranscript(clipIds[0], fixtureTranscript, "Fake", "Fake")],
            new AiJobStructuredExtraction(3, "Fictional visit", [], sourceItems, $"mvp0121-file-date-{suffix}", "Fake", "Fake"));
        var resultJson = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"dictatia\".\"AIJobs\" SET \"Status\" = 'COMPLETED', \"ResultJson\" = {resultJson}::jsonb WHERE \"Id\" = {job.Id}");
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai-jobs/{job.Id:D}/proposal")
        {
            Content = JsonContent.Create(new { timeZoneId = "Europe/Madrid" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", $"mvp0121-file-date-proposal-{suffix}");
        var response = await owner.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.Created,
            $"Proposal create returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<AiProposalResponse>())!;
    }

    private static async Task<(Guid NoteId, Guid[] ClipIds)> SeedNoteAsync(WebApplicationFactory<Program> factory, Guid ownerId, int clipCount,
        DateTimeOffset? recordedAtUtc = null, DateTimeOffset? importedFileModifiedAtUtc = null, DateTime? createdAtUtc = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<TestPrivateNoteAudioStorage>();
        var now = recordedAtUtc?.UtcDateTime.AddSeconds(5) ?? createdAtUtc ?? DateTime.UtcNow;
        var note = new PrivateNote(ownerId, "Fictional AI job source", null, now);
        var clipIds = new Guid[clipCount];
        for (var index = 0; index < clipCount; index++)
        {
            var storageKey = $"ai-job-test-{Guid.NewGuid():N}.webm";
            var audioBytes = Enumerable.Range(0, 512).Select(value => (byte)((value + index) % 251)).ToArray();
            var clip = note.AddAudioClip(
                $"clip-{index + 1}.webm", "audio/webm", audioBytes.Length, 2,
                storageKey, now.AddSeconds(index), recordedAtUtc, importedFileModifiedAtUtc);
            storage.Add(storageKey, audioBytes);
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

    private static async Task<HttpResponseMessage> RetryJobAsync(
        HttpClient client,
        Guid jobId,
        long expectedExecutionNumber,
        string? csrf,
        string idempotencyKey) =>
        await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/ai-jobs/{jobId:D}/retry",
            JsonSerializer.Serialize(new { expectedExecutionNumber }), csrf, idempotencyKey);

    private static async Task MakeAutomaticRetryDueAsync(WebApplicationFactory<Program> factory, Guid jobId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "NextAttemptAtUtc" = clock_timestamp() - interval '1 second'
            WHERE "Id" = {jobId} AND "Status" = 'PENDING'
            """);
    }

    private static async Task MarkJobFailedAsync(
        WebApplicationFactory<Program> factory,
        Guid jobId,
        string failureCode,
        bool recoverable)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = 'FAILED',
                "LastFailureCode" = {failureCode},
                "LastFailureRecoverable" = {recoverable}
            WHERE "Id" = {jobId}
            """);
    }

    private static async Task SetClipDurationAsync(
        WebApplicationFactory<Program> factory,
        Guid clipId,
        double durationSeconds)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."PrivateNoteAudioClips"
            SET "DurationSeconds" = {durationSeconds}
            WHERE "Id" = {clipId}
            """);
    }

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

    private static async Task<HttpResponseMessage> SendEmptyPostAsync(
        HttpClient client, string path, string csrf, string ifMatch, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("If-Match", ifMatch);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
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
    private sealed record AiJobBody(
        Guid Id,
        Guid PrivateNoteId,
        Guid[] SourceClipIds,
        string Status,
        long ExecutionNumber,
        int AutomaticAttemptsInExecution,
        long TotalAutomaticAttempts,
        string? LastFailureCode,
        bool LastFailureRecoverable,
        DateTime? NextAttemptAtUtc,
        DateTime CreatedAtUtc,
        DateTime UpdatedAtUtc,
        JsonElement? Result);
    private sealed record AiJobListBody(AiJobBody[] Items, int Page, int PageSize, int Total);
    private sealed record IntegrationCredentialSecret(string Secret);

    private sealed class TestPrivateNoteAudioStorage : IPrivateNoteAudioStorage
    {
        private readonly Dictionary<string, byte[]> files = new(StringComparer.Ordinal);

        public void Add(string storageKey, byte[] content) => files.Add(storageKey, content);

        public Task<(string TempPath, ValidatedAudio Audio)> StageAsync(
            PrivateNoteAudioUpload upload,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("AI job tests seed source metadata and bytes directly.");

        public Task<string> FinalizeAsync(string tempPath, ValidatedAudio audio, CancellationToken cancellationToken) =>
            throw new NotSupportedException("AI job tests do not upload audio through this storage fake.");

        public Task DeleteAsync(string? storageKey, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(storageKey)) files.Remove(storageKey);
            return Task.CompletedTask;
        }

        public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Stream? stream = files.TryGetValue(storageKey, out var content)
                ? new MemoryStream(content, writable: false)
                : null;
            return Task.FromResult(stream);
        }

        public Task ReconcileAsync(IReadOnlySet<string> referencedKeys, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var storageKey in files.Keys.Where(key => !referencedKeys.Contains(key)).ToArray())
                files.Remove(storageKey);
            return Task.CompletedTask;
        }
    }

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
            return new AiTranscriptionOutput($"transcribed {request.ClipId:D}", "test", "blocking-v1");
        }
    }

    private sealed class BlockingSecondClipTranscriptionProvider : IAiTranscriptionProvider
    {
        private int callCount;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> calls = new();

        public TaskCompletionSource<bool> SecondClipStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseStaleSecondClip { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCountFor(Guid clipId) => calls.GetValueOrDefault(clipId);

        public async Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken)
        {
            var perClipCall = calls.AddOrUpdate(request.ClipId, 1, (_, current) => current + 1);
            var call = Interlocked.Increment(ref callCount);
            if (call == 2)
            {
                SecondClipStarted.TrySetResult(true);
                await ReleaseStaleSecondClip.Task.WaitAsync(cancellationToken);
                return new AiTranscriptionOutput("stale", "test", "blocking-v1");
            }

            var transcript = call == 1 ? $"first {request.ClipId:D}" : perClipCall == 1 ? "current" : "recovered";
            return new AiTranscriptionOutput(transcript, "test", "blocking-v1");
        }
    }

    private sealed class FixedTranscriptionProvider(string transcript) : IAiTranscriptionProvider
    {
        public Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AiTranscriptionOutput(transcript, "test", "fixed-v1"));
        }
    }

    private sealed class PermanentFailureTranscriptionProvider : IAiTranscriptionProvider
    {
        private int callCount;
        public int CallCount => Volatile.Read(ref callCount);

        public Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref callCount);
            throw new AiProviderException("provider_authentication_failed", recoverable: false);
        }
    }

    private sealed class CountingTranscriptionProvider : IAiTranscriptionProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> calls = new();

        public int CallCountFor(Guid clipId) => calls.GetValueOrDefault(clipId);

        public Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls.AddOrUpdate(request.ClipId, 1, (_, current) => current + 1);
            return Task.FromResult(new AiTranscriptionOutput($"new {request.ClipId:D}", "test", "counting-v1"));
        }
    }

    private sealed class FixedExtractionProvider(AiExtractionOutput output) : IAiExtractionProvider
    {
        public Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(output);
        }
    }

    private sealed class EvidenceMismatchExtractionProvider : IAiExtractionProvider
    {
        public Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(request.Transcript);
            var clipId = document.RootElement[0].GetProperty("clipId").GetGuid();
            var transcript = document.RootElement[0].GetProperty("transcript").GetString()!;
            var unsupported = new AiExtractedCommercialItem(
                "CUSTOMER_MENTION", "Fictional Customer", "Fictional Customer not in the transcript", "EXPLICIT", clipId);
            var supported = new AiExtractedCommercialItem(
                "ACTIVITY", "Fictional visit", transcript, "EXPLICIT", clipId,
                new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
            return Task.FromResult(new AiExtractionOutput("Fictional visit summary", ["Fictional discussion"],
                [unsupported, supported], "test-evidence-filter-v1", "fake", "fake-model", 3));
        }
    }

    private sealed class OptionalSemanticExtractionProvider : IAiExtractionProvider
    {
        public Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(request.Transcript);
            var clipId = document.RootElement[0].GetProperty("clipId").GetGuid();
            var actionTemporal = new AiTemporalInterpretation("ABSOLUTE_DATE", "COMMITMENT", "EXACT", "2026-02-30",
                null, null, null, null, null, null, null, "NOT_APPLICABLE", null, null);
            var output = new AiExtractionOutput(
                "Fictional workshop visit",
                [],
                [
                    new AiExtractedCommercialItem(
                        "ACTIVITY", "visité el taller ficticio", "Visité el taller ficticio.", "INFERRED", clipId, null),
                    new AiExtractedCommercialItem(
                        "PENDING_ACTION", "enviar la oferta el 9 de noviembre de 2026", "Acordamos enviar la oferta el 9 de noviembre de 2026.",
                        "EXPLICIT", clipId, new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, actionTemporal)),
                    new AiExtractedCommercialItem(
                        "DATE", "el próximo viernes", "También acordamos hacer seguimiento el próximo viernes.", "UNCERTAIN", clipId,
                        new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null))
                ],
                "private-visit-extraction-v3.2", "fake", "optional-semantics-test", 3);
            return Task.FromResult(output);
        }
    }

    private sealed class FailFirstNExtractionProvider(int failures) : IAiExtractionProvider
    {
        private int callCount;
        public int CallCount => Volatile.Read(ref callCount);

        public Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref callCount) <= failures)
                throw new TimeoutException("Simulated transient provider failure.");
            return Task.FromResult(new AiExtractionOutput(
                "deterministic retry succeeded.", ["source order retained"], [], "test-extraction-v1", "test", "retry-v1"));
        }
    }
}
