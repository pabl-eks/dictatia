using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;
using Dictatia.Api.Recordings.Application;
using Dictatia.Api.Recordings.Domain;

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
    public async Task Reusing_create_idempotency_key_with_a_different_customer_is_a_conflict()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var firstCustomer = await CreateCustomerAsync(client, await GetCsrfAsync(client), "private-note-idempotency-customer-01");
        var secondCustomer = await CreateCustomerAsync(client, await GetCsrfAsync(client), "private-note-idempotency-customer-02");

        var first = await CreateNoteAsync(client, await GetCsrfAsync(client), "Idempotency scope", firstCustomer.Id, "private-note-create-scope-01");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var conflictingReplay = await CreateNoteAsync(client, await GetCsrfAsync(client), "Idempotency scope", secondCustomer.Id, "private-note-create-scope-01");
        Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
        Assert.Equal("idempotency_conflict", await ReadProblemCodeAsync(conflictingReplay));

        var list = await client.GetFromJsonAsync<PrivateNoteListBody>("/api/v1/private-notes?page=1&pageSize=10");
        Assert.NotNull(list);
        Assert.Equal(1, list!.Total);
    }

    [Fact]
    public async Task Multiple_clip_fixture_is_ordered_and_legacy_operations_fail_closed()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Several clips", null, "private-note-multiclip-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var firstCreated = DateTime.UtcNow.AddMinutes(-1);
        Guid firstId;
        Guid secondId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var first = new PrivateNoteAudioClip(note.Id, "first.webm", "audio/webm", 100, 2, "first-clip.webm", firstCreated);
            var second = new PrivateNoteAudioClip(note.Id, "second.wav", "audio/wav", 200, 3, "second-clip.wav", firstCreated.AddSeconds(1));
            firstId = first.Id;
            secondId = second.Id;
            db.PrivateNoteAudioClips.AddRange(first, second);
            await db.SaveChangesAsync();
        }

        var current = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        using (var document = JsonDocument.Parse(await current.Content.ReadAsStringAsync()))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("audio").ValueKind == JsonValueKind.Null);
            var clips = root.GetProperty("audioClips");
            Assert.Equal(2, clips.GetArrayLength());
            Assert.Equal(firstId, clips[0].GetProperty("id").GetGuid());
            Assert.Equal(secondId, clips[1].GetProperty("id").GetGuid());
            Assert.Equal("first.webm", clips[0].GetProperty("originalFileName").GetString());
            Assert.False(clips[0].TryGetProperty("storageKey", out _));
        }

        var download = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio");
        Assert.Equal(HttpStatusCode.Conflict, download.StatusCode);
        Assert.Equal("private_note_multiple_audio_clips", await ReadProblemCodeAsync(download));

        using var deleteAudio = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        deleteAudio.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteAudio.Headers.Add("If-Match", current.Headers.GetValues("ETag").Single());
        var deleteResponse = await client.SendAsync(deleteAudio);
        Assert.Equal(HttpStatusCode.Conflict, deleteResponse.StatusCode);
        Assert.Equal("private_note_multiple_audio_clips", await ReadProblemCodeAsync(deleteResponse));

        var attachResponse = await SendAudioAttachAsync(client, note.Id, current.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-multiclip-attach");
        Assert.Equal(HttpStatusCode.Conflict, attachResponse.StatusCode);
        Assert.Equal("private_note_multiple_audio_clips", await ReadProblemCodeAsync(attachResponse));

        using var removePatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { removeAudio = true })
        };
        removePatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        removePatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        removePatch.Headers.Add("If-Match", current.Headers.GetValues("ETag").Single());
        var removeResponse = await client.SendAsync(removePatch);
        Assert.Equal(HttpStatusCode.Conflict, removeResponse.StatusCode);
        Assert.Equal("private_note_multiple_audio_clips", await ReadProblemCodeAsync(removeResponse));

        using var deleteNote = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}");
        deleteNote.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteNote.Headers.Add("If-Match", current.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(deleteNote)).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.PrivateNoteAudioClips.AsNoTracking().Where(item => item.PrivateNoteId == note.Id).ToListAsync());
        }
    }

    [Fact]
    public async Task Concurrent_note_deletes_with_the_same_etag_are_serialized()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateNoteAsync(client, await GetCsrfAsync(client), "Delete once", null, "private-note-delete-concurrent");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();
        var csrf = await GetCsrfAsync(client);

        async Task<HttpStatusCode> DeleteAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}");
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            request.Headers.Add("If-Match", etag);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        var responses = await Task.WhenAll(DeleteAsync(), DeleteAsync());

        Assert.Contains(HttpStatusCode.NoContent, responses);
        Assert.Contains(HttpStatusCode.NotFound, responses);
        Assert.DoesNotContain(HttpStatusCode.InternalServerError, responses);
    }

    [Fact]
    public async Task Whole_note_delete_remains_successful_when_post_commit_audio_cleanup_is_deferred()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(audioStorage: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Delete with deferred cleanup", null, "private-note-delete-cleanup");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-delete-cleanup-attach");
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);
        var storageFile = await GetAudioStorageFileAsync(factory, note.Id);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}");
        delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        delete.Headers.Add("If-Match", attached.Headers.GetValues("ETag").Single());
        var deleted = await client.SendAsync(delete);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{note.Id}")).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.PrivateNoteAudioClips.AsNoTracking().Where(item => item.PrivateNoteId == note.Id).ToListAsync());
        }
        Assert.True(File.Exists(storageFile));
    }

    [Fact]
    public async Task Audio_clip_table_enforces_parent_foreign_key_and_unique_storage_key()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Clip constraints", null, "private-note-multiclip-constraints");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.PrivateNoteAudioClips.Add(new PrivateNoteAudioClip(note.Id, "first.webm", "audio/webm", 100, 2, "unique-clip.webm", DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.PrivateNoteAudioClips.Add(new PrivateNoteAudioClip(note.Id, "duplicate.webm", "audio/webm", 100, 2, "unique-clip.webm", DateTime.UtcNow));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            db.PrivateNoteAudioClips.Add(new PrivateNoteAudioClip(Guid.NewGuid(), "orphan.webm", "audio/webm", 100, 2, "orphan-clip.webm", DateTime.UtcNow));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Imported_file_modified_time_is_persisted_separately_from_capture_time_on_create_and_save()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var importedTime = new DateTimeOffset(2024, 4, 3, 14, 15, 0, TimeSpan.Zero);
        var created = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(),
            "private-note-imported-file-time-create", fileLastModifiedAtUtc: importedTime);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var createdClip = Assert.Single(note.AudioClips);
        Assert.Null(createdClip.RecordedAtUtc);
        Assert.Equal(importedTime, createdClip.ImportedFileModifiedAtUtc);

        var textNote = await CreateNoteAsync(client, await GetCsrfAsync(client), "Append imported audio", null,
            "private-note-imported-file-time-save");
        var target = (await textNote.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var invalidAlignment = JsonSerializer.Serialize(new
        {
            fileLastModifiedAtUtc = Array.Empty<DateTimeOffset?>(),
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var rejected = await SendMultipartSaveAsync(client, target.Id, textNote.Headers.GetValues("ETag").Single(),
            await GetCsrfAsync(client), "private-note-imported-file-time-bad-alignment", invalidAlignment,
            (CreateWaveBytes(), "misaligned.wav"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("validation_error", await ReadProblemCodeAsync(rejected));
        Assert.Empty((await client.GetFromJsonAsync<PrivateNoteBody>($"/api/v1/private-notes/{target.Id:D}"))!.AudioClips);
        var operations = JsonSerializer.Serialize(new
        {
            recordedAtUtc = new DateTimeOffset?[] { null },
            fileLastModifiedAtUtc = new DateTimeOffset?[] { importedTime },
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var saved = await SendMultipartSaveAsync(client, target.Id, textNote.Headers.GetValues("ETag").Single(),
            await GetCsrfAsync(client), "private-note-imported-file-time-save-audio", operations,
            (CreateWaveBytes(), "imported.wav"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedClip = Assert.Single((await saved.Content.ReadFromJsonAsync<PrivateNoteBody>())!.AudioClips);
        Assert.Null(savedClip.RecordedAtUtc);
        Assert.Equal(importedTime, savedClip.ImportedFileModifiedAtUtc);

        var unknownTimestamp = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(),
            "private-note-imported-file-time-unknown", fileLastModifiedAtUtc: DateTimeOffset.UnixEpoch);
        Assert.Equal(HttpStatusCode.Created, unknownTimestamp.StatusCode);
        var unknownClip = Assert.Single((await unknownTimestamp.Content.ReadFromJsonAsync<PrivateNoteBody>())!.AudioClips);
        Assert.Null(unknownClip.ImportedFileModifiedAtUtc);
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
        using var appOnlyAudioDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        appOnlyAudioDelete.Headers.Add("If-Match", noteResponse.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.Forbidden, (await appOnly.SendAsync(appOnlyAudioDelete)).StatusCode);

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
    public async Task Concurrent_identical_audio_note_creates_converge_on_one_owner_private_note()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        var responses = await Task.WhenAll(
            SendAudioCreateAsync(client, csrf, CreateWaveBytes(), "private-note-audio-concurrent-01"),
            SendAudioCreateAsync(client, csrf, CreateWaveBytes(), "private-note-audio-concurrent-01"));

        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<PrivateNoteBody>()));
        Assert.NotNull(bodies[0]);
        Assert.NotNull(bodies[1]);
        Assert.Equal(bodies[0]!.Id, bodies[1]!.Id);
        Assert.NotNull(bodies[0]!.Audio);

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
        var attached = await SendAudioAttachAsync(admin, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-audio-owner-scope");
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);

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

        using var foreignDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        foreignDelete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(member));
        foreignDelete.Headers.Add("If-Match", attached.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await member.SendAsync(foreignDelete)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/private-notes/{note.Id}/audio")).StatusCode);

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

    [Fact]
    public async Task Owner_can_create_play_and_delete_audio_with_metadata_and_reject_a_second_attachment()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        using var createContent = new MultipartFormDataContent();
        createContent.Add(new ByteArrayContent(CreateWaveBytes()), "audio", "recording.wav");
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/private-notes") { Content = createContent };
        createRequest.Headers.Add("X-CSRF-TOKEN", csrf);
        createRequest.Headers.Add("Idempotency-Key", "private-note-audio-0001");
        var created = await client.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Null(body.Text);
        Assert.NotNull(body.Audio);
        Assert.Equal("audio/wav", body.Audio!.ContentType);
        Assert.Equal(1, body.Audio.DurationSeconds, 3);
        var etag = created.Headers.GetValues("ETag").Single();

        var replay = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(), "private-note-audio-0001");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(body.Id, (await replay.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Id);
        var conflictingReplay = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(2), "private-note-audio-0001");
        Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
        Assert.Contains("idempotency_conflict", await conflictingReplay.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var playback = await client.GetAsync($"/api/v1/private-notes/{body.Id}/audio");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
        Assert.Equal("audio/wav", playback.Content.Headers.ContentType?.MediaType);
        Assert.Equal(CreateWaveBytes(), await playback.Content.ReadAsByteArrayAsync());

        using var second = new MultipartFormDataContent();
        second.Add(new ByteArrayContent(CreateWaveBytes()), "audio", "second.wav");
        using var secondRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/private-notes/{body.Id}/audio") { Content = second };
        secondRequest.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        secondRequest.Headers.Add("If-Match", etag);
        secondRequest.Headers.Add("Idempotency-Key", "private-note-audio-0002");
        var secondResponse = await client.SendAsync(secondRequest);
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
        Assert.Contains("private_note_audio_exists", await secondResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var invalid = await SendAudioCreateAsync(client, await GetCsrfAsync(client), [0, 1, 2, 3], "private-note-audio-invalid");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{body.Id}");
        delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        delete.Headers.Add("If-Match", etag);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(delete)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{body.Id}")).StatusCode);
    }

    [Fact]
    public async Task Owner_can_select_original_or_mp3_download_without_mutating_the_private_note()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FakeAudioConverter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var source = CreateWaveBytes();
        var created = await SendAudioCreateAsync(client, await GetCsrfAsync(client), source,
            "private-note-audio-download-format-01", "recording.wav", "audio/wav");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        var original = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=original");
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal("audio/wav", original.Content.Headers.ContentType?.MediaType);
        Assert.Contains(".wav", original.Content.Headers.ContentDisposition?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(source, await original.Content.ReadAsByteArrayAsync());

        var converted = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=mp3");
        Assert.Equal(HttpStatusCode.OK, converted.StatusCode);
        Assert.Equal("audio/mpeg", converted.Content.Headers.ContentType?.MediaType);
        Assert.Contains(".mp3", converted.Content.Headers.ContentDisposition?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var mp3 = await converted.Content.ReadAsByteArrayAsync();
        Assert.True(mp3.Length > 128);
        Assert.True(mp3.AsSpan().IndexOf("ID3"u8) >= 0 || mp3.AsSpan().IndexOf(new byte[] { 0xFF, 0xFB }) >= 0);

        var after = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal(etag, after.Headers.GetValues("ETag").Single());
        var afterBody = (await after.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("audio/wav", afterBody.Audio?.ContentType);
        Assert.Equal(note.Audio?.ByteLength, afterBody.Audio?.ByteLength);

        var unsupported = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=flac");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unsupported.StatusCode);
        Assert.Contains("validation_error", await unsupported.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Already_mp3_download_is_a_direct_original_passthrough()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var source = CreateMp3Bytes();
        var created = await SendAudioCreateAsync(client, await GetCsrfAsync(client), source,
            "private-note-audio-download-mp3-01", "recording.mp3", "audio/mpeg");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        var converted = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=mp3");
        Assert.Equal(HttpStatusCode.OK, converted.StatusCode);
        Assert.Equal("audio/mpeg", converted.Content.Headers.ContentType?.MediaType);
        Assert.Equal(source, await converted.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Original_download_preserves_each_supported_audio_format_and_filename()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var fixtures = new[]
        {
            (Bytes: CreateWaveBytes(), FileName: "recording.wav", ContentType: "audio/wav", Extension: ".wav"),
            (Bytes: CreateM4aBytes(), FileName: "recording.m4a", ContentType: "audio/mp4", Extension: ".m4a"),
            (Bytes: CreateWebmBytes(), FileName: "recording.webm", ContentType: "audio/webm", Extension: ".webm")
        };

        foreach (var (bytes, fileName, contentType, extension) in fixtures)
        {
            var created = await SendAudioCreateAsync(client, await GetCsrfAsync(client), bytes,
                $"private-note-audio-original-{extension[1..]}", fileName, contentType);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

            var download = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=original");
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(contentType, download.Content.Headers.ContentType?.MediaType);
            Assert.Contains(extension, download.Content.Headers.ContentDisposition?.FileName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task Conversion_failures_are_returned_without_mutating_the_private_note()
    {
        await postgres.ResetAsync();
        var converter = new FakeAudioConverter();
        converter.Errors.Enqueue(new AudioConversionException("private_note_audio_conversion_failed", "conversion failed"));
        converter.Errors.Enqueue(new AudioConversionException("private_note_audio_conversion_timeout", "conversion timed out"));
        using var factory = CreateFactory(converter);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(),
            "private-note-audio-conversion-errors", "recording.wav", "audio/wav");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        foreach (var code in new[] { "private_note_audio_conversion_failed", "private_note_audio_conversion_timeout" })
        {
            var response = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=mp3");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains(code, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var current = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(etag, current.Headers.GetValues("ETag").Single());
        Assert.Equal(2, converter.Calls);
    }

    [Fact]
    public async Task Audio_download_remains_owner_scoped_and_unauthorized_requests_do_not_convert()
    {
        await postgres.ResetAsync();
        var converter = new FakeAudioConverter();
        using var factory = CreateFactory(converter);
        using var owner = factory.CreateClient();
        await BootstrapAsync(owner);
        var created = await SendAudioCreateAsync(owner, await GetCsrfAsync(owner), CreateWaveBytes(),
            "private-note-audio-download-security", "recording.wav", "audio/wav");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        var memberId = await CreateMemberAsync(factory, "private-note-audio-member@example.com");
        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await LoginAsync(member, "private-note-audio-member@example.com"));

        var foreignDownload = await member.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=mp3");
        Assert.Equal(HttpStatusCode.NotFound, foreignDownload.StatusCode);
        Assert.Equal(0, converter.Calls);

        await DeactivateMembershipAsync(factory, memberId);
        var inactiveDownload = await member.GetAsync($"/api/v1/private-notes/{note.Id}/audio?format=mp3");
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveDownload.StatusCode);
        Assert.Equal(0, converter.Calls);
    }

    [Fact]
    public async Task Concurrent_identical_audio_attachments_converge_and_invalid_media_is_rejected()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Audio attachment target", null, "private-note-audio-target");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();

        var responses = await Task.WhenAll(
            SendAudioAttachAsync(client, note.Id, etag, CreateWaveBytes(), "private-note-audio-attach-01"),
            SendAudioAttachAsync(client, note.Id, etag, CreateWaveBytes(), "private-note-audio-attach-01"));

        Assert.Equal(2, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var attached = (await client.GetFromJsonAsync<PrivateNoteBody>($"/api/v1/private-notes/{note.Id}"))!;
        Assert.NotNull(attached.Audio);
        Assert.Equal("audio/wav", attached.Audio!.ContentType);

        using var deleteAudio = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        deleteAudio.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteAudio.Headers.Add("If-Match", (await client.GetAsync($"/api/v1/private-notes/{note.Id}")).Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(deleteAudio)).StatusCode);
        Assert.Null((await client.GetFromJsonAsync<PrivateNoteBody>($"/api/v1/private-notes/{note.Id}"))!.Audio);

        var oversized = await SendAudioCreateAsync(client, await GetCsrfAsync(client), new byte[26_214_401], "private-note-audio-oversized");
        Assert.Equal((HttpStatusCode)413, oversized.StatusCode);
        var overDuration = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(601), "private-note-audio-too-long");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overDuration.StatusCode);
    }

    [Fact]
    public async Task Deleting_audio_from_a_text_note_preserves_content_and_returns_a_new_etag()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "private-note-delete-audio-customer");
        var created = await CreateNoteAsync(client, csrf, "Text survives audio deletion", customer.Id, "private-note-delete-audio-01");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-delete-audio-attach-01");
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);
        var attachedBody = (await attached.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attachedEtag = attached.Headers.GetValues("ETag").Single();

        var originalAudio = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio");
        Assert.Equal(HttpStatusCode.OK, originalAudio.StatusCode);
        var originalBytes = await originalAudio.Content.ReadAsByteArrayAsync();
        string storageFile;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var storageKey = await db.PrivateNoteAudioClips.AsNoTracking().Where(item => item.PrivateNoteId == note.Id).Select(item => item.StorageKey).SingleAsync();
            Assert.NotNull(storageKey);
            storageFile = Path.Combine(scope.ServiceProvider.GetRequiredService<IOptions<PrivateNoteAudioOptions>>().Value.StoragePath, storageKey!);
            Assert.True(File.Exists(storageFile));
        }

        using var staleDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        staleDelete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        staleDelete.Headers.Add("If-Match", created.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(staleDelete)).StatusCode);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        delete.Headers.Add("If-Match", attachedEtag);
        Assert.Null(delete.Content);
        var deleted = await client.SendAsync(delete);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Null(deleted.Content.Headers.ContentType);
        var deletedEtag = deleted.Headers.GetValues("ETag").Single();
        Assert.NotEqual(attachedEtag, deletedEtag);

        var current = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.Equal(deletedEtag, current.Headers.GetValues("ETag").Single());
        var currentBody = (await current.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Text survives audio deletion", currentBody.Text);
        Assert.Equal(customer.Id, currentBody.CustomerId);
        Assert.Null(currentBody.Audio);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio")).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Empty(await db.PrivateNoteAudioClips.AsNoTracking().Where(item => item.PrivateNoteId == note.Id).ToListAsync());
        }
        Assert.False(File.Exists(storageFile));
        Assert.NotNull(attachedBody.Audio);
        Assert.Equal(originalBytes.Length, attachedBody.Audio!.ByteLength);
    }

    [Fact]
    public async Task Deleting_only_audio_returns_private_note_empty_and_succeeds_after_text_is_saved()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var customer = await CreateCustomerAsync(client, csrf, "private-note-audio-only-customer");
        var created = await SendAudioCreateAsync(client, csrf, CreateWaveBytes(), "private-note-audio-only-delete-01", customerId: customer.Id);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Null(note.Text);
        Assert.Equal(customer.Id, note.CustomerId);
        var etag = created.Headers.GetValues("ETag").Single();

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        delete.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        delete.Headers.Add("If-Match", etag);
        var rejected = await client.SendAsync(delete);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        using (var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync()))
        {
            Assert.Equal("about:blank", problem.RootElement.GetProperty("type").GetString());
            Assert.Equal("Validation Failed", problem.RootElement.GetProperty("title").GetString());
            Assert.Equal(422, problem.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("private_note_empty", problem.RootElement.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("correlationId").GetString()));
        }

        var unchanged = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(etag, unchanged.Headers.GetValues("ETag").Single());
        var unchangedBody = (await unchanged.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Null(unchangedBody.Text);
        Assert.Equal(customer.Id, unchangedBody.CustomerId);
        Assert.NotNull(unchangedBody.Audio);
        Assert.Equal(CreateWaveBytes(), await (await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio")).Content.ReadAsByteArrayAsync());

        using var addText = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Text added before removing audio" })
        };
        addText.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        addText.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        addText.Headers.Add("If-Match", etag);
        var patched = await client.SendAsync(addText);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var patchedEtag = patched.Headers.GetValues("ETag").Single();

        using var deleteAfterText = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/private-notes/{note.Id}/audio");
        deleteAfterText.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        deleteAfterText.Headers.Add("If-Match", patchedEtag);
        var deleted = await client.SendAsync(deleteAfterText);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var final = (await client.GetFromJsonAsync<PrivateNoteBody>($"/api/v1/private-notes/{note.Id}"))!;
        Assert.Equal("Text added before removing audio", final.Text);
        Assert.Equal(customer.Id, final.CustomerId);
        Assert.Null(final.Audio);
    }

    [Fact]
    public async Task Updating_text_and_removing_audio_commits_both_changes_in_one_patch()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Original text", null, "private-note-patch-remove-audio-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-remove-audio-attach-01");
        var attachedEtag = attached.Headers.GetValues("ETag").Single();

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Updated text", removeAudio = true })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", attachedEtag);
        var updated = await client.SendAsync(patch);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var body = (await updated.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Updated text", body.Text);
        Assert.Null(body.Audio);
        Assert.NotEqual(attachedEtag, updated.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio")).StatusCode);
    }

    [Fact]
    public async Task Updating_audio_only_note_with_text_and_remove_audio_is_allowed()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await SendAudioCreateAsync(client, csrf, CreateWaveBytes(), "private-note-patch-audio-only-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Text added", removeAudio = true })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", created.Headers.GetValues("ETag").Single());
        var updated = await client.SendAsync(patch);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var body = (await updated.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Text added", body.Text);
        Assert.Null(body.Audio);
    }

    [Fact]
    public async Task Omitted_and_false_remove_audio_preserve_audio_and_invalid_customer_is_atomic()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Original text", null, "private-note-patch-preserve-audio-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-preserve-audio-attach-01");
        var attachedEtag = attached.Headers.GetValues("ETag").Single();

        using var omittedPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "Updated text" })
        };
        omittedPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        omittedPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        omittedPatch.Headers.Add("If-Match", attachedEtag);
        var omitted = await client.SendAsync(omittedPatch);
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        Assert.NotNull((await omitted.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Audio);

        using var falsePatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { removeAudio = false })
        };
        falsePatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        falsePatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        falsePatch.Headers.Add("If-Match", omitted.Headers.GetValues("ETag").Single());
        var falseResult = await client.SendAsync(falsePatch);
        Assert.Equal(HttpStatusCode.OK, falseResult.StatusCode);
        Assert.NotNull((await falseResult.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Audio);

        using var invalidCustomerPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { customerId = Guid.NewGuid(), removeAudio = true })
        };
        invalidCustomerPatch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        invalidCustomerPatch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        invalidCustomerPatch.Headers.Add("If-Match", falseResult.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(invalidCustomerPatch)).StatusCode);

        var unchanged = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(falseResult.Headers.GetValues("ETag").Single(), unchanged.Headers.GetValues("ETag").Single());
        var unchangedBody = (await unchanged.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Updated text", unchangedBody.Text);
        Assert.Null(unchangedBody.CustomerId);
        Assert.NotNull(unchangedBody.Audio);
    }

    [Fact]
    public async Task Removing_audio_without_meaningful_final_text_is_rejected_without_side_effects()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Original text", null, "private-note-patch-empty-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-empty-attach-01");
        var attachedEtag = attached.Headers.GetValues("ETag").Single();

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "   ", removeAudio = true })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", attachedEtag);
        var rejected = await client.SendAsync(patch);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var current = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(attachedEtag, current.Headers.GetValues("ETag").Single());
        var body = (await current.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Original text", body.Text);
        Assert.NotNull(body.Audio);
    }

    [Fact]
    public async Task Stale_remove_audio_patch_preserves_audio()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Original text", null, "private-note-patch-stale-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-stale-attach-01");
        var currentEtag = attached.Headers.GetValues("ETag").Single();

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { removeAudio = true })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", created.Headers.GetValues("ETag").Single());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(patch)).StatusCode);

        var current = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(currentEtag, current.Headers.GetValues("ETag").Single());
        Assert.NotNull((await current.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Audio);
    }

    [Fact]
    public async Task Failed_post_commit_audio_cleanup_does_not_restore_audio_and_is_reconciled()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(audioStorage: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Keep this text", null, "private-note-patch-cleanup-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-cleanup-attach-01");
        var storageFile = await GetAudioStorageFileAsync(factory, note.Id);

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { removeAudio = true })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", attached.Headers.GetValues("ETag").Single());
        var updated = await client.SendAsync(patch);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Null((await updated.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Audio);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio")).StatusCode);
        Assert.True(File.Exists(storageFile));

        File.SetLastWriteTimeUtc(storageFile, DateTime.UtcNow.AddHours(-2));
        var cleanupTarget = await CreateNoteAsync(client, await GetCsrfAsync(client), "Cleanup trigger", null, "private-note-patch-cleanup-trigger");
        var cleanupNote = (await cleanupTarget.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var cleanupAttach = await SendAudioAttachAsync(client, cleanupNote.Id, cleanupTarget.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-cleanup-trigger-attach");
        Assert.Equal(HttpStatusCode.OK, cleanupAttach.StatusCode);
        Assert.False(File.Exists(storageFile));
    }

    [Fact]
    public async Task Failed_database_transaction_preserves_audio_metadata_and_file()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(failNoteUpdate: true);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var created = await CreateNoteAsync(client, csrf, "Keep this text", null, "private-note-patch-db-failure-01");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attached = await SendAudioAttachAsync(client, note.Id, created.Headers.GetValues("ETag").Single(), CreateWaveBytes(), "private-note-patch-db-failure-attach-01");
        var attachedEtag = attached.Headers.GetValues("ETag").Single();
        var storageFile = await GetAudioStorageFileAsync(factory, note.Id);
        factory.Services.GetRequiredService<FailingNoteUpdateInterceptor>().FailNoteUpdates = true;

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{note.Id}")
        {
            Content = JsonContent.Create(new { text = "This must not commit", removeAudio = true })
        };
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/merge-patch+json");
        patch.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        patch.Headers.Add("If-Match", attachedEtag);
        var failed = await client.SendAsync(patch);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        var unchanged = await client.GetAsync($"/api/v1/private-notes/{note.Id}");
        Assert.Equal(attachedEtag, unchanged.Headers.GetValues("ETag").Single());
        var unchangedBody = (await unchanged.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Keep this text", unchangedBody.Text);
        Assert.NotNull(unchangedBody.Audio);
        Assert.True(File.Exists(storageFile));
    }

    [Fact]
    public async Task Supported_audio_containers_are_detected_from_content_not_filename_or_mime()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var fixtures = new[]
        {
            (Bytes: CreateMp3Bytes(), FileName: "spoofed.wav", ContentType: "text/plain", Expected: "audio/mpeg"),
            (Bytes: CreateWaveBytes(), FileName: "recording.mp3", ContentType: "audio/mpeg", Expected: "audio/wav"),
            (Bytes: CreateM4aBytes(), FileName: "recording.bin", ContentType: "application/octet-stream", Expected: "audio/mp4"),
            (Bytes: CreateWebmBytes(), FileName: "recording.mp3", ContentType: "audio/mpeg", Expected: "audio/webm")
        };

        for (var index = 0; index < fixtures.Length; index++)
        {
            var fixture = fixtures[index];
            var response = await SendAudioCreateAsync(client, await GetCsrfAsync(client), fixture.Bytes, $"private-note-audio-format-{index:00}", fixture.FileName, fixture.ContentType);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(fixture.Expected, (await response.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Audio!.ContentType);
        }

        var truncatedM4a = CreateM4aBytes()[..^1];
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await SendAudioCreateAsync(client, await GetCsrfAsync(client), truncatedM4a, "private-note-audio-truncated")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWebmBytes(includeAudioTrack: false), "private-note-audio-no-track")).StatusCode);
    }

    [Fact]
    public async Task Webm_and_weba_round_trip_with_mime_parameters_and_reject_unsupported_content()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var bytes = CreateWebmBytes();

        var webm = await SendAudioCreateAsync(client, await GetCsrfAsync(client), bytes,
            "private-note-webm-extension", "recording.webm", "audio/webm;codecs=opus");
        Assert.Equal(HttpStatusCode.Created, webm.StatusCode);
        var note = (await webm.Content.ReadFromJsonAsync<PrivateNoteBody>())!;

        var playback = await client.GetAsync($"/api/v1/private-notes/{note.Id}/audio");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
        Assert.Equal("audio/webm", playback.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"private-note-{note.Id:D}.webm", playback.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
        var downloaded = await playback.Content.ReadAsByteArrayAsync();
        Assert.Equal(bytes, downloaded);

        var weba = await SendAudioCreateAsync(client, await GetCsrfAsync(client), downloaded,
            "private-note-weba-extension", "recording.weba", "audio/webm;codecs=opus");
        Assert.Equal(HttpStatusCode.Created, weba.StatusCode);
        Assert.Equal("audio/webm", (await weba.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Audio!.ContentType);

        var disguised = await SendAudioCreateAsync(client, await GetCsrfAsync(client), [0, 1, 2, 3],
            "private-note-weba-invalid", "recording.weba", "audio/webm;codecs=opus");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, disguised.StatusCode);

        var unsupportedCodec = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(1_000, includeAudioTrack: true, includeDuration: true, codecId: "A_VORBIS"),
            "private-note-weba-codec", "recording.weba", "audio/webm");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unsupportedCodec.StatusCode);
    }

    [Fact]
    public async Task Webm_duration_uses_timecode_scale_units_instead_of_treating_milliseconds_as_seconds()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        // WebM Duration is expressed in TimecodeScale units. 30,000 units at
        // the one-millisecond default represent a 30-second recording.
        var response = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWebmDurationFixture(30_000), "private-note-webm-duration-units");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("audio/webm", body.Audio!.ContentType);
        Assert.InRange(body.Audio.DurationSeconds, 29.999, 30.001);
    }

    [Fact]
    public async Task Webm_without_duration_uses_audio_cluster_timestamps_and_unknown_segments()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var response = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(null, includeAudioTrack: true, includeDuration: false,
                clusterTimecodes: [0, 30_000], unknownSegment: true, unknownClusters: true),
            "private-note-webm-no-duration");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.InRange(body.Audio!.DurationSeconds, 29.999, 30.011);
    }

    [Fact]
    public async Task Webm_duration_boundary_and_timestamp_validation_are_enforced()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var nearLimit = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(null, includeAudioTrack: true, includeDuration: false, clusterTimecodes: [599_990]),
            "private-note-webm-near-limit");
        Assert.Equal(HttpStatusCode.Created, nearLimit.StatusCode);

        var overLimit = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(null, includeAudioTrack: true, includeDuration: false, clusterTimecodes: [600_100]),
            "private-note-webm-over-limit");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overLimit.StatusCode);
        Assert.Equal("audio_duration_exceeded", await ReadProblemCodeAsync(overLimit));

        var invalidScale = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(1_000, includeAudioTrack: true, includeDuration: true, timecodeScale: 0),
            "private-note-webm-invalid-scale");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidScale.StatusCode);
        Assert.Equal("invalid_audio", await ReadProblemCodeAsync(invalidScale));

        var unknownDuration = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(null, includeAudioTrack: true, includeDuration: false, blockFlags: 0x02, opusPacket: [0x00]),
            "private-note-webm-unknown-duration");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownDuration.StatusCode);
        Assert.Equal("audio_duration_unknown", await ReadProblemCodeAsync(unknownDuration));

        var overflowingDuration = await SendAudioCreateAsync(client, await GetCsrfAsync(client),
            CreateWebmFixture(double.MaxValue, includeAudioTrack: true, includeDuration: true),
            "private-note-webm-overflow-duration");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overflowingDuration.StatusCode);
        Assert.Equal("audio_duration_exceeded", await ReadProblemCodeAsync(overflowingDuration));
    }

    [Fact]
    public async Task Multiple_clip_create_save_replay_and_nested_download_are_atomic_and_owner_scoped()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FakeAudioConverter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        var firstAudio = CreateWaveBytes();
        var secondAudio = CreateWaveBytes(2);
        var create = await SendMultipartCreateAsync(client, await GetCsrfAsync(client), "Initial note", "private-note-multipart-create-01", (firstAudio, "first.wav"), (secondAudio, "second.wav"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = (await create.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal(2, created.AudioClips.Length);
        Assert.Null(created.Audio);
        var firstClip = created.AudioClips.Single(clip => clip.OriginalFileName == "first.wav");
        var secondClip = created.AudioClips.Single(clip => clip.OriginalFileName == "second.wav");

        var replay = await SendMultipartCreateAsync(client, await GetCsrfAsync(client), "Initial note", "private-note-multipart-create-01", (firstAudio, "first.wav"), (secondAudio, "second.wav"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(created.Id, (await replay.Content.ReadFromJsonAsync<PrivateNoteBody>())!.Id);

        var conflictingReplay = await SendMultipartCreateAsync(client, await GetCsrfAsync(client), "Changed note", "private-note-multipart-create-01", (firstAudio, "first.wav"), (secondAudio, "second.wav"));
        Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
        Assert.Equal("idempotency_conflict", await ReadProblemCodeAsync(conflictingReplay));

        var etag = create.Headers.GetValues("ETag").Single();
        var save = await SendMultipartSaveAsync(client, created.Id, etag, await GetCsrfAsync(client), "private-note-multipart-save-01",
            $"{{\"text\":\"Saved note\",\"removeClipIds\":[\"{firstClip.Id:D}\"]}}", (CreateWaveBytes(3), "third.wav"));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = (await save.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        Assert.Equal("Saved note", saved.Text);
        Assert.Equal(2, saved.AudioClips.Length);
        Assert.DoesNotContain(saved.AudioClips, clip => clip.Id == firstClip.Id);

        var saveReplay = await SendMultipartSaveAsync(client, created.Id, etag, await GetCsrfAsync(client), "private-note-multipart-save-01",
            $"{{\"removeClipIds\":[\"{firstClip.Id:D}\"],\"text\":\"Saved note\"}}", (CreateWaveBytes(3), "third.wav"));
        Assert.Equal(HttpStatusCode.OK, saveReplay.StatusCode);
        Assert.Equal(saved.AudioClips.Select(item => item.Id).OrderBy(id => id),
            (await saveReplay.Content.ReadFromJsonAsync<PrivateNoteBody>())!.AudioClips.Select(item => item.Id).OrderBy(id => id));

        var stale = await SendMultipartSaveAsync(client, created.Id, etag, await GetCsrfAsync(client), "private-note-multipart-save-stale",
            "{\"text\":\"stale\"}");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var survivingClip = saved.AudioClips.Single(clip => clip.Id == secondClip.Id);
        var original = await client.GetAsync($"/api/v1/private-notes/{created.Id}/audio-clips/{survivingClip.Id}/audio?format=original");
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal("audio/wav", original.Content.Headers.ContentType?.MediaType);
        Assert.Equal(secondAudio, await original.Content.ReadAsByteArrayAsync());
        var mp3 = await client.GetAsync($"/api/v1/private-notes/{created.Id}/audio-clips/{survivingClip.Id}/audio?format=mp3");
        Assert.Equal(HttpStatusCode.OK, mp3.StatusCode);
        Assert.Equal("audio/mpeg", mp3.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/private-notes/{created.Id}/audio-clips/{Guid.NewGuid()}/audio")).StatusCode);
    }

    [Fact]
    public async Task Multipart_clip_limits_and_remove_validation_leave_persisted_state_unchanged()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var clips = Enumerable.Range(0, 13).Select(index => (CreateWaveBytes(), $"clip-{index}.wav")).ToArray();
        var tooMany = await SendMultipartCreateAsync(client, await GetCsrfAsync(client), null, "private-note-multipart-limit-01", clips);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal("private_note_clip_limit_exceeded", await ReadProblemCodeAsync(tooMany));

        var create = await CreateNoteAsync(client, await GetCsrfAsync(client), "Text remains", null, "private-note-multipart-remove-01");
        var note = (await create.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var attach = await SendMultipartSaveAsync(client, note.Id, create.Headers.GetValues("ETag").Single(), await GetCsrfAsync(client), "private-note-multipart-add-01", "{}", (CreateWaveBytes(), "one.wav"));
        var attached = (await attach.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var duplicate = await SendMultipartSaveAsync(client, note.Id, attach.Headers.GetValues("ETag").Single(), await GetCsrfAsync(client), "private-note-multipart-remove-duplicate", $"{{\"removeClipIds\":[\"{attached.AudioClips[0].Id:D}\",\"{attached.AudioClips[0].Id:D}\"]}}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, duplicate.StatusCode);
        Assert.Equal("validation_error", await ReadProblemCodeAsync(duplicate));
        var unchanged = await client.GetFromJsonAsync<PrivateNoteBody>($"/api/v1/private-notes/{note.Id}");
        Assert.Single(unchanged!.AudioClips);
        Assert.Equal("Text remains", unchanged.Text);

        var audioOnly = await SendAudioCreateAsync(client, await GetCsrfAsync(client), CreateWaveBytes(), "private-note-multipart-empty-audio");
        var audioOnlyBody = (await audioOnly.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var removeLast = await SendMultipartSaveAsync(client, audioOnlyBody.Id, audioOnly.Headers.GetValues("ETag").Single(), await GetCsrfAsync(client), "private-note-multipart-empty-remove",
            $"{{\"removeClipIds\":[\"{audioOnlyBody.AudioClips[0].Id:D}\"]}}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, removeLast.StatusCode);
        Assert.Equal("private_note_empty", await ReadProblemCodeAsync(removeLast));
        Assert.Single((await client.GetFromJsonAsync<PrivateNoteBody>($"/api/v1/private-notes/{audioOnlyBody.Id}"))!.AudioClips);
    }

    [Fact]
    public async Task Concurrent_identical_multipart_saves_converge_on_one_clip_set()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var created = await CreateNoteAsync(client, await GetCsrfAsync(client), "Concurrent multipart", null, "private-note-multipart-concurrent-create");
        var note = (await created.Content.ReadFromJsonAsync<PrivateNoteBody>())!;
        var etag = created.Headers.GetValues("ETag").Single();
        var csrf = await GetCsrfAsync(client);
        var responses = await Task.WhenAll(
            SendMultipartSaveAsync(client, note.Id, etag, csrf, "private-note-multipart-concurrent-save", "{}", (CreateWaveBytes(), "same.wav")),
            SendMultipartSaveAsync(client, note.Id, etag, csrf, "private-note-multipart-concurrent-save", "{}", (CreateWaveBytes(), "same.wav")));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<PrivateNoteBody>()));
        Assert.All(bodies, body => Assert.NotNull(body));
        Assert.Single(bodies[0]!.AudioClips);
        Assert.Equal(bodies[0]!.AudioClips[0].Id, bodies[1]!.AudioClips[0].Id);
    }

    private WebApplicationFactory<Program> CreateFactory(IPrivateNoteAudioConverter? audioConverter = null, bool audioStorage = false, bool failNoteUpdate = false) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true"
        }));
        if (audioConverter is not null)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IPrivateNoteAudioConverter>();
                services.AddSingleton(audioConverter);
            });
        }
        if (audioStorage)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IPrivateNoteAudioStorage>();
                services.AddSingleton<IPrivateNoteAudioStorage>(serviceProvider =>
                    new FailingDeleteAudioStorage(ActivatorUtilities.CreateInstance<PrivateNoteAudioStorage>(serviceProvider)));
            });
        }
        if (failNoteUpdate)
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<FailingNoteUpdateInterceptor>();
                services.AddDbContext<DictatiaDbContext>((serviceProvider, options) =>
                {
                    options.UseNpgsql(postgres.Container.GetConnectionString(), npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"));
                    options.AddInterceptors(serviceProvider.GetRequiredService<FailingNoteUpdateInterceptor>());
                });
            });
        }
    });

    private static async Task<string> GetAudioStorageFileAsync(WebApplicationFactory<Program> factory, Guid noteId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var storageKey = await db.PrivateNoteAudioClips.AsNoTracking().Where(item => item.PrivateNoteId == noteId).Select(item => item.StorageKey).SingleAsync();
        Assert.NotNull(storageKey);
        var storagePath = scope.ServiceProvider.GetRequiredService<IOptions<PrivateNoteAudioOptions>>().Value.StoragePath;
        return Path.Combine(storagePath, storageKey!);
    }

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

    private static async Task<HttpResponseMessage> SendMultipartCreateAsync(HttpClient client, string csrf, string? text, string key, params (byte[] Bytes, string FileName)[] clips)
    {
        using var content = new MultipartFormDataContent();
        if (text is not null) content.Add(new StringContent(text), "text");
        foreach (var clip in clips) content.Add(new ByteArrayContent(clip.Bytes), "audio", clip.FileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/private-notes") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendMultipartSaveAsync(HttpClient client, Guid noteId, string etag, string csrf, string key, string operations, params (byte[] Bytes, string FileName)[] clips)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(operations, System.Text.Encoding.UTF8, "application/json"), "operations");
        foreach (var clip in clips) content.Add(new ByteArrayContent(clip.Bytes), "audio", clip.FileName);
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/private-notes/{noteId}") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("If-Match", etag);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAudioCreateAsync(HttpClient client, string csrf, byte[] bytes, string key, string fileName = "recording.wav", string? contentType = null, Guid? customerId = null, DateTimeOffset? fileLastModifiedAtUtc = null)
    {
        using var content = new MultipartFormDataContent();
        var audio = new ByteArrayContent(bytes);
        if (contentType is not null)
        {
            var parts = contentType.Split(';', 2, StringSplitOptions.TrimEntries);
            var mediaType = new MediaTypeHeaderValue(parts[0]);
            if (parts.Length == 2)
            {
                var parameter = parts[1].Split('=', 2, StringSplitOptions.TrimEntries);
                if (parameter.Length == 2) mediaType.Parameters.Add(new NameValueHeaderValue(parameter[0], parameter[1]));
            }
            audio.Headers.ContentType = mediaType;
        }
        content.Add(audio, "audio", fileName);
        if (customerId is { } id) content.Add(new StringContent(id.ToString("D")), "customerId");
        if (fileLastModifiedAtUtc is { } modifiedAt) content.Add(new StringContent(modifiedAt.ToString("O")), "fileLastModifiedAtUtc");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/private-notes") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAudioAttachAsync(HttpClient client, Guid noteId, string etag, byte[] bytes, string key)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(bytes), "audio", "recording.wav");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/private-notes/{noteId}/audio") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        request.Headers.Add("If-Match", etag);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private sealed class FakeAudioConverter : IPrivateNoteAudioConverter
    {
        public int Calls { get; private set; }
        public Queue<AudioConversionException> Errors { get; } = new();

        public Task<Stream> ConvertToMp3Async(Stream source, CancellationToken cancellationToken)
        {
            Calls++;
            return Errors.TryDequeue(out var error)
                ? Task.FromException<Stream>(error)
                : Task.FromResult<Stream>(new MemoryStream(CreateMp3Bytes(), writable: false));
        }

    }

    private sealed class FailingDeleteAudioStorage(IPrivateNoteAudioStorage inner) : IPrivateNoteAudioStorage
    {
        public Task<(string TempPath, ValidatedAudio Audio)> StageAsync(PrivateNoteAudioUpload upload, CancellationToken cancellationToken) => inner.StageAsync(upload, cancellationToken);
        public Task<string> FinalizeAsync(string tempPath, ValidatedAudio audio, CancellationToken cancellationToken) => inner.FinalizeAsync(tempPath, audio, cancellationToken);
        public Task DeleteAsync(string? storageKey, CancellationToken cancellationToken) => Task.FromException(new IOException("simulated post-commit cleanup failure"));
        public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken) => inner.OpenReadAsync(storageKey, cancellationToken);
        public Task ReconcileAsync(IReadOnlySet<string> referencedKeys, CancellationToken cancellationToken) => inner.ReconcileAsync(referencedKeys, cancellationToken);
    }

    private sealed class FailingNoteUpdateInterceptor : SaveChangesInterceptor
    {
        public bool FailNoteUpdates { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (FailNoteUpdates && eventData.Context?.ChangeTracker.Entries<PrivateNote>().Any(entry => entry.State == EntityState.Modified) == true)
                throw new DbUpdateException("Simulated note transaction failure.", new InvalidOperationException("Simulated failure."));
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static byte[] CreateWaveBytes(int seconds = 1)
    {
        const int sampleRate = 8_000;
        const short channels = 1;
        const short bitsPerSample = 16;
        var dataLength = sampleRate * channels * (bitsPerSample / 8) * seconds;
        var bytes = new byte[44 + dataLength];
        System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(bytes, 0);
        BitConverter.GetBytes(36 + dataLength).CopyTo(bytes, 4);
        System.Text.Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(bytes, 8);
        BitConverter.GetBytes(16).CopyTo(bytes, 16);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 20);
        BitConverter.GetBytes(channels).CopyTo(bytes, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(bytes, 24);
        BitConverter.GetBytes(sampleRate * channels * (bitsPerSample / 8)).CopyTo(bytes, 28);
        BitConverter.GetBytes((short)(channels * (bitsPerSample / 8))).CopyTo(bytes, 32);
        BitConverter.GetBytes(bitsPerSample).CopyTo(bytes, 34);
        System.Text.Encoding.ASCII.GetBytes("data").CopyTo(bytes, 36);
        BitConverter.GetBytes(dataLength).CopyTo(bytes, 40);
        return bytes;
    }

    private static byte[] CreateMp3Bytes()
    {
        var bytes = new byte[417];
        bytes[0] = 0xFF;
        bytes[1] = 0xFB;
        bytes[2] = 0x90;
        bytes[3] = 0x64;
        return bytes;
    }

    private static byte[] CreateM4aBytes()
    {
        var mvhd = new byte[28];
        WriteBigEndian(mvhd, 0, 28);
        System.Text.Encoding.ASCII.GetBytes("mvhd").CopyTo(mvhd, 4);
        WriteBigEndian(mvhd, 20, 1_000);
        WriteBigEndian(mvhd, 24, 1_000);
        var hdlr = new byte[20];
        WriteBigEndian(hdlr, 0, hdlr.Length);
        System.Text.Encoding.ASCII.GetBytes("hdlr").CopyTo(hdlr, 4);
        System.Text.Encoding.ASCII.GetBytes("soun").CopyTo(hdlr, 16);
        var moov = new byte[56];
        WriteBigEndian(moov, 0, moov.Length);
        System.Text.Encoding.ASCII.GetBytes("moov").CopyTo(moov, 4);
        mvhd.CopyTo(moov, 8);
        hdlr.CopyTo(moov, 36);
        var ftyp = new byte[16];
        WriteBigEndian(ftyp, 0, ftyp.Length);
        System.Text.Encoding.ASCII.GetBytes("ftypM4A ").CopyTo(ftyp, 4);
        return ftyp.Concat(moov).ToArray();
    }

    private static byte[] CreateWebmBytes(bool includeAudioTrack = true)
    {
        return CreateWebmFixture(1_000, includeAudioTrack, includeDuration: true);
    }

    private static byte[] CreateWebmDurationFixture(double durationUnits)
    {
        return CreateWebmFixture(durationUnits, includeAudioTrack: true, includeDuration: true);
    }

    private static byte[] CreateWebmFixture(double? durationUnits, bool includeAudioTrack, bool includeDuration,
        long timecodeScale = 1_000_000, IReadOnlyList<ulong>? clusterTimecodes = null,
        bool unknownSegment = false, bool unknownClusters = false, byte blockFlags = 0, byte[]? opusPacket = null,
        string codecId = "A_OPUS")
    {
        var ebmlHeader = EbmlElement(0x1A45DFA3,
            EbmlElement(0x4286, [0x01])
                .Concat(EbmlElement(0x42F7, [0x01]))
                .Concat(EbmlElement(0x42F2, [0x04]))
                .Concat(EbmlElement(0x42F3, [0x08]))
                .Concat(EbmlElement(0x4282, System.Text.Encoding.ASCII.GetBytes("webm")))
                .Concat(EbmlElement(0x4287, [0x02]))
                .Concat(EbmlElement(0x4285, [0x02]))
                .ToArray());

        var info = EbmlElement(0x1549A966, EbmlElement(0x2AD7B1, EncodeUnsigned((ulong)timecodeScale))
            .Concat(includeDuration && durationUnits is { } value ? EbmlElement(0x4489, BitConverter.GetBytes(value).Reverse().ToArray()) : [])
            .ToArray());
        var tracks = EbmlElement(0x1654AE6B, EbmlElement(0xAE,
            EbmlElement(0xD7, [0x01])
                .Concat(EbmlElement(0x73C5, [0x01]))
                .Concat(EbmlElement(0x83, [0x02]))
                .Concat(EbmlElement(0x86, System.Text.Encoding.ASCII.GetBytes(codecId)))
                .Concat(EbmlElement(0xE1, EbmlElement(0xB5, BitConverter.GetBytes(48_000d).Reverse().ToArray()).Concat(EbmlElement(0x9F, [0x01])).ToArray()))
                .ToArray()));
        var blockPayload = new byte[] { 0x81, 0x00, 0x00, blockFlags }
            .Concat(opusPacket ?? [0x00, 0x00])
            .ToArray();
        var block = EbmlElement(0xA3, blockPayload);
        var clusterPayloads = (clusterTimecodes ?? [0UL]).Select(timecode =>
            EbmlElement(0xE7, EncodeUnsigned(timecode)).Concat(block).ToArray()).ToArray();
        var clusters = clusterPayloads.Select(payload => unknownClusters ? EbmlUnknownElement(0x1F43B675, payload) : EbmlElement(0x1F43B675, payload));
        var segmentPayload = info.Concat(includeAudioTrack ? tracks : []).Concat(clusters.SelectMany(value => value)).ToArray();
        var segment = unknownSegment ? EbmlUnknownElement(0x18538067, segmentPayload) : EbmlElement(0x18538067, segmentPayload);
        return ebmlHeader.Concat(segment).ToArray();
    }

    private static byte[] EbmlElement(uint id, byte[] payload) => EncodeEbmlId(id).Concat(EncodeEbmlSize(payload.Length)).Concat(payload).ToArray();

    private static byte[] EbmlUnknownElement(uint id, byte[] payload) => EncodeEbmlId(id).Concat([(byte)0x01, (byte)0xFF, (byte)0xFF, (byte)0xFF, (byte)0xFF, (byte)0xFF, (byte)0xFF, (byte)0xFF]).Concat(payload).ToArray();

    private static byte[] EncodeEbmlId(uint id)
    {
        var length = id <= 0xFF ? 1 : id <= 0xFFFF ? 2 : id <= 0xFFFFFF ? 3 : 4;
        var bytes = new byte[length];
        for (var index = length - 1; index >= 0; index--) { bytes[index] = (byte)id; id >>= 8; }
        return bytes;
    }

    private static byte[] EncodeEbmlSize(int length)
    {
        for (var bytes = 1; bytes <= 8; bytes++)
        {
            var max = (1UL << (7 * bytes)) - 2;
            if ((ulong)length > max) continue;
            var value = (ulong)length;
            var encoded = new byte[bytes];
            for (var index = bytes - 1; index >= 0; index--) { encoded[index] = (byte)value; value >>= 8; }
            encoded[0] |= (byte)(1 << (8 - bytes));
            return encoded;
        }
        throw new InvalidOperationException("The test fixture is too large for an EBML size.");
    }

    private static byte[] EncodeUnsigned(ulong value)
    {
        var length = 1;
        while (length < 8 && value >= (1UL << (8 * length))) length++;
        var encoded = new byte[length];
        for (var index = length - 1; index >= 0; index--) { encoded[index] = (byte)value; value >>= 8; }
        return encoded;
    }

    private static void WriteBigEndian(byte[] bytes, int offset, int value)
    {
        bytes[offset] = (byte)(value >> 24);
        bytes[offset + 1] = (byte)(value >> 16);
        bytes[offset + 2] = (byte)(value >> 8);
        bytes[offset + 3] = (byte)value;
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

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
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
    private sealed record PrivateNoteBody(Guid Id, Guid? CustomerId, string? Text, PrivateNoteAudioBody? Audio, PrivateNoteAudioClipBody[] AudioClips, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
    private sealed record PrivateNoteAudioBody(string ContentType, long ByteLength, double DurationSeconds);
    private sealed record PrivateNoteAudioClipBody(Guid Id, string OriginalFileName, string ContentType, long ByteLength, double DurationSeconds,
        DateTime CreatedAtUtc, DateTimeOffset? RecordedAtUtc = null, DateTimeOffset? ImportedFileModifiedAtUtc = null);
    private sealed record PrivateNoteListBody(PrivateNoteBody[] Items, int Page, int PageSize, int Total);
    private sealed record IntegrationCredentialSecret(string Secret);
}
