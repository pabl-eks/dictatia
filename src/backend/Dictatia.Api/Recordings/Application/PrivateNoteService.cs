using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.Recordings.Application;

public sealed record PrivateNoteListQuery(string? Query, Guid? CustomerId, int Page, int PageSize);
public sealed record PrivateNoteListResult(IReadOnlyList<PrivateNote> Items, int Page, int PageSize, int Total);

public sealed record PrivateNoteCreateResult(PrivateNote? Note, bool Replayed, string? ConflictCode, Dictionary<string, string[]> Errors)
{
    public static PrivateNoteCreateResult Validation(Dictionary<string, string[]> errors) => new(null, false, null, errors);
    public static PrivateNoteCreateResult Conflict(string code) => new(null, false, code, []);
    public static PrivateNoteCreateResult Success(PrivateNote note, bool replayed) => new(note, replayed, null, []);
}

public sealed record PrivateNoteMutationResult(PrivateNote? Note, string? ConflictCode, Dictionary<string, string[]> Errors)
{
    public static PrivateNoteMutationResult Success(PrivateNote note) => new(note, null, []);
    public static PrivateNoteMutationResult Conflict(string code) => new(null, code, []);
    public static PrivateNoteMutationResult Validation(Dictionary<string, string[]> errors) => new(null, null, errors);
}

public sealed class PrivateNoteService(
    DictatiaDbContext db,
    CustomerService customers,
    IPrivateNoteAudioStorage audioStorage,
    IPrivateNoteAudioConverter audioConverter,
    ILogger<PrivateNoteService> logger)
{
    private const int MaxTextLength = 20_000;
    private const string CreateOperation = "private-note.create";
    private const string AudioOperation = "private-note.audio";

    public async Task<PrivateNoteCreateResult> CreateAsync(Guid ownerUserId, string? text, Guid? customerId, string idempotencyKey, string fingerprint,
        PrivateNoteAudioUpload? upload, CancellationToken cancellationToken)
    {
        string? tempPath = null;
        string? finalizedKey = null;
        var committed = false;
        try
        {
            ValidatedAudio? audio = null;
            if (upload is not null)
            {
                await ReconcileStorageAsync(cancellationToken);
                var staged = await audioStorage.StageAsync(upload, cancellationToken);
                tempPath = staged.TempPath;
                audio = staged.Audio;
            }
            var validation = ValidateText(text, requireText: audio is null);
            if (validation.Count > 0) return PrivateNoteCreateResult.Validation(validation);
            if (audio is null && string.IsNullOrWhiteSpace(text)) return PrivateNoteCreateResult.Validation(new() { ["text"] = ["Text or audio is required."] });
            if (customerId is { } requestedCustomerId && !await customers.CustomerExistsAsync(requestedCustomerId, cancellationToken)) return PrivateNoteCreateResult.Conflict("not_found");

            var effectiveFingerprint = WithAudioFingerprint(fingerprint, audio?.Sha256);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = DateTime.UtcNow;
            var operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item => item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == CreateOperation && item.TargetCustomerId == customerId && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > now)
            {
                if (!string.Equals(operation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal)) return PrivateNoteCreateResult.Conflict("idempotency_conflict");
                var replay = operation.CustomerId is { } replayId ? await NotesForOwner(ownerUserId).SingleOrDefaultAsync(note => note.Id == replayId, cancellationToken) : null;
                return replay is null ? PrivateNoteCreateResult.Conflict("idempotency_conflict") : PrivateNoteCreateResult.Success(replay, true);
            }
            if (operation is not null) db.CustomerCreationOperations.Remove(operation);
            var note = new PrivateNote(ownerUserId, text, customerId, now);
            if (audio is not null)
            {
                await audioStorage.FinalizeAsync(tempPath!, audio, cancellationToken);
                tempPath = null;
                finalizedKey = audio.StorageKey;
                note.AttachAudio(SanitizeFileName(upload!.FileName, audio.ContentType, note.Id), audio.ContentType, audio.ByteLength, audio.DurationSeconds, audio.StorageKey, now);
            }
            db.PrivateNotes.Add(note);
            db.CustomerCreationOperations.Add(new CustomerCreationOperation("user", ownerUserId, CreateOperation, idempotencyKey, effectiveFingerprint, note.Id, customerId, null, now));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                committed = true;
                return PrivateNoteCreateResult.Success(note, false);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                var replayOperation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item => item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == CreateOperation && item.TargetCustomerId == customerId && item.IdempotencyKey == idempotencyKey, cancellationToken);
                if (replayOperation is not null && string.Equals(replayOperation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal) && replayOperation.CustomerId is { } replayId)
                {
                    var replay = await NotesForOwner(ownerUserId).SingleOrDefaultAsync(item => item.Id == replayId, cancellationToken);
                    if (replay is not null) return PrivateNoteCreateResult.Success(replay, true);
                }
                return PrivateNoteCreateResult.Conflict("idempotency_conflict");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return PrivateNoteCreateResult.Conflict("not_found");
            }
        }
        catch (AudioValidationException exception) { return PrivateNoteCreateResult.Conflict(exception.Code); }
        catch (IOException) { return PrivateNoteCreateResult.Conflict("private_note_storage_failure"); }
        finally
        {
            if (tempPath is not null) TryDelete(tempPath);
            if (finalizedKey is not null && !committed) await audioStorage.DeleteAsync(finalizedKey, CancellationToken.None);
        }
    }

    public async Task<PrivateNoteListResult> ListAsync(Guid ownerUserId, PrivateNoteListQuery request, CancellationToken cancellationToken)
    {
        var query = NotesForOwner(ownerUserId);
        if (request.CustomerId is { } customerId) query = query.Where(note => note.CustomerId == customerId);
        if (!string.IsNullOrWhiteSpace(request.Query)) { var text = request.Query.Trim(); query = query.Where(note => note.Text != null && EF.Functions.ILike(note.Text, $"%{text}%")); }
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(note => note.CreatedAtUtc).ThenByDescending(note => note.Id).Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToListAsync(cancellationToken);
        return new PrivateNoteListResult(items, request.Page, request.PageSize, total);
    }

    public Task<PrivateNote?> GetAsync(Guid ownerUserId, Guid noteId, CancellationToken cancellationToken) => NotesForOwner(ownerUserId).SingleOrDefaultAsync(note => note.Id == noteId, cancellationToken);

    public async Task<PrivateNoteMutationResult> UpdateAsync(Guid ownerUserId, Guid noteId, JsonObject patch, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_required");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var note = await db.PrivateNotes.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {noteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
            if (note is null) return PrivateNoteMutationResult.Conflict("not_found");
            await LoadAudioClipsAsync(note, cancellationToken);
            if (!CustomerService.ETagMatches(note.ConcurrencyToken, ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_failed");
            string? nextText = note.Text; Guid? nextCustomerId = note.CustomerId; var removeAudio = false;
            foreach (var item in patch)
            {
                if (item.Key is not ("text" or "customerId" or "removeAudio")) return PrivateNoteMutationResult.Validation(new() { [item.Key] = ["The field is not writable."] });
                if (item.Key == "text")
                {
                    if (item.Value is null || item.Value.GetValueKind() == System.Text.Json.JsonValueKind.Null) nextText = null;
                    else if (item.Value is JsonValue value && value.TryGetValue<string>(out var text)) nextText = text;
                    else return PrivateNoteMutationResult.Validation(new() { [item.Key] = ["The field must be a string or null."] });
                }
                else if (item.Key == "customerId")
                {
                    if (item.Value is null || item.Value.GetValueKind() == System.Text.Json.JsonValueKind.Null) nextCustomerId = null;
                    else if (item.Value is JsonValue value && value.TryGetValue<Guid>(out var customerId)) nextCustomerId = customerId;
                    else if (item.Value is JsonValue stringValue && stringValue.TryGetValue<string>(out var customerText) && Guid.TryParse(customerText, out var parsedCustomerId)) nextCustomerId = parsedCustomerId;
                    else return PrivateNoteMutationResult.Validation(new() { [item.Key] = ["The field must be a UUID or null."] });
                }
                else
                {
                    if (item.Value is JsonValue value && value.TryGetValue<bool>(out var requestedRemoveAudio)) removeAudio = requestedRemoveAudio;
                    else return PrivateNoteMutationResult.Validation(new() { [item.Key] = ["The field must be a boolean."] });
                }
            }
            if (removeAudio && note.AudioClips.Count > 1) return PrivateNoteMutationResult.Conflict("private_note_multiple_audio_clips");
            var finalHasAudio = note.HasAudio && !removeAudio;
            var validation = ValidateText(nextText, requireText: !finalHasAudio); if (validation.Count > 0) return PrivateNoteMutationResult.Validation(validation);
            if (nextCustomerId is { } requestedCustomerId && !await customers.CustomerExistsAsync(requestedCustomerId, cancellationToken)) return PrivateNoteMutationResult.Conflict("not_found");
            var normalized = nextText is null ? null : PrivateNote.NormalizeText(nextText);
            var changes = !string.Equals(note.Text, normalized, StringComparison.Ordinal) || note.CustomerId != nextCustomerId || (removeAudio && note.HasAudio);
            if (!changes)
            {
                await transaction.CommitAsync(cancellationToken);
                return PrivateNoteMutationResult.Success(note);
            }

            var hadAudio = note.HasAudio;
            var removedClip = removeAudio && hadAudio ? note.AudioClips.Single() : null;
            var removedAudioKey = removeAudio && hadAudio
                ? note.UpdateAndDetachAudio(normalized, nextCustomerId, DateTime.UtcNow)
                : null;
            if (removedClip is not null)
                db.PrivateNoteAudioClips.Remove(removedClip);
            if (!removeAudio || !hadAudio)
                note.Update(normalized, nextCustomerId, DateTime.UtcNow);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await DeleteAudioAfterCommitAsync(removedAudioKey);
            return PrivateNoteMutationResult.Success(note);
        }
        catch (DbUpdateConcurrencyException) { return PrivateNoteMutationResult.Conflict("precondition_failed"); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }) { return PrivateNoteMutationResult.Conflict("not_found"); }
    }

    private async Task DeleteAudioAfterCommitAsync(string? storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey)) return;
        try
        {
            await audioStorage.DeleteAsync(storageKey, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Private note audio cleanup was deferred after metadata commit.");
        }
    }

    public async Task<PrivateNoteMutationResult> DeleteAsync(Guid ownerUserId, Guid noteId, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_required");
        var note = await db.PrivateNotes.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {noteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (note is null) return PrivateNoteMutationResult.Conflict("not_found");
        await LoadAudioClipsAsync(note, cancellationToken);
        if (!CustomerService.ETagMatches(note.ConcurrencyToken, ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_failed");
        var keys = note.AudioClips.Select(item => item.StorageKey).ToArray();
        db.PrivateNotes.Remove(note); await db.SaveChangesAsync(cancellationToken);
        try { foreach (var key in keys) await audioStorage.DeleteAsync(key, cancellationToken); return PrivateNoteMutationResult.Success(note); }
        catch (IOException) { return PrivateNoteMutationResult.Conflict("private_note_storage_failure"); }
    }

    public async Task<PrivateNoteMutationResult> AttachAudioAsync(Guid ownerUserId, Guid noteId, string? ifMatch, string idempotencyKey, string fingerprint, PrivateNoteAudioUpload upload, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_required");
        string? tempPath = null;
        string? finalizedKey = null;
        var committed = false;
        try
        {
            await ReconcileStorageAsync(cancellationToken);
            var staged = await audioStorage.StageAsync(upload, cancellationToken); tempPath = staged.TempPath;
            var effectiveFingerprint = WithAudioFingerprint(fingerprint, staged.Audio.Sha256);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item => item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == AudioOperation && item.TargetCustomerId == noteId && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > DateTime.UtcNow)
            {
                if (!string.Equals(operation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal)) return PrivateNoteMutationResult.Conflict("idempotency_conflict");
                var replay = operation.CustomerId is { } id ? await NotesForOwner(ownerUserId).SingleOrDefaultAsync(item => item.Id == id, cancellationToken) : null;
                return replay is null ? PrivateNoteMutationResult.Conflict("idempotency_conflict") : PrivateNoteMutationResult.Success(replay);
            }
            var note = await db.PrivateNotes.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {noteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
            if (note is null) return PrivateNoteMutationResult.Conflict("not_found");
            await LoadAudioClipsAsync(note, cancellationToken);
            operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item => item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == AudioOperation && item.TargetCustomerId == noteId && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > DateTime.UtcNow)
            {
                if (!string.Equals(operation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal)) return PrivateNoteMutationResult.Conflict("idempotency_conflict");
                var replay = operation.CustomerId is { } replayId ? await NotesForOwner(ownerUserId).SingleOrDefaultAsync(item => item.Id == replayId, cancellationToken) : null;
                return replay is null ? PrivateNoteMutationResult.Conflict("idempotency_conflict") : PrivateNoteMutationResult.Success(replay);
            }
            if (operation is not null) db.CustomerCreationOperations.Remove(operation);
            if (!CustomerService.ETagMatches(note.ConcurrencyToken, ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_failed");
            if (note.AudioClips.Count > 1) return PrivateNoteMutationResult.Conflict("private_note_multiple_audio_clips");
            if (note.HasAudio) return PrivateNoteMutationResult.Conflict("private_note_audio_exists");
            await audioStorage.FinalizeAsync(tempPath, staged.Audio, cancellationToken); tempPath = null;
            finalizedKey = staged.Audio.StorageKey;
            var clip = note.AttachAudio(SanitizeFileName(upload.FileName, staged.Audio.ContentType, note.Id), staged.Audio.ContentType, staged.Audio.ByteLength, staged.Audio.DurationSeconds, staged.Audio.StorageKey, DateTime.UtcNow);
            db.PrivateNoteAudioClips.Add(clip);
            db.CustomerCreationOperations.Add(new CustomerCreationOperation("user", ownerUserId, AudioOperation, idempotencyKey, effectiveFingerprint, note.Id, note.Id, null, DateTime.UtcNow));
            await db.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken); committed = true;
            return PrivateNoteMutationResult.Success(note);
        }
        catch (AudioValidationException exception) { return PrivateNoteMutationResult.Conflict(exception.Code); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { return PrivateNoteMutationResult.Conflict("idempotency_conflict"); }
        catch (IOException) { return PrivateNoteMutationResult.Conflict("private_note_storage_failure"); }
        finally
        {
            if (tempPath is not null) TryDelete(tempPath);
            if (finalizedKey is not null && !committed) await audioStorage.DeleteAsync(finalizedKey, CancellationToken.None);
        }
    }

    public async Task<(PrivateNote? Note, string? ConflictCode)> DeleteAudioAsync(Guid ownerUserId, Guid noteId, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return (null, "precondition_required");
        var note = await db.PrivateNotes.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {noteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (note is null) return (null, "not_found");
        await LoadAudioClipsAsync(note, cancellationToken);
        if (!CustomerService.ETagMatches(note.ConcurrencyToken, ifMatch)) return (null, "precondition_failed");
        if (!note.HasAudio) return (null, "not_found");
        if (note.AudioClips.Count > 1) return (null, "private_note_multiple_audio_clips");
        if (string.IsNullOrWhiteSpace(note.Text)) return (null, "private_note_empty");
        var clip = note.AudioClips.Single();
        var key = note.DetachAudio(DateTime.UtcNow);
        db.PrivateNoteAudioClips.Remove(clip);
        await db.SaveChangesAsync(cancellationToken);
        try { await audioStorage.DeleteAsync(key, cancellationToken); return (note, null); }
        catch (IOException) { return (note, "private_note_storage_failure"); }
    }

    public async Task<(PrivateNote? Note, Stream? Stream, string? ConflictCode)> OpenAudioAsync(
        Guid ownerUserId,
        Guid noteId,
        string format,
        CancellationToken cancellationToken)
    {
        var note = await GetAsync(ownerUserId, noteId, cancellationToken);
        if (note is null || !note.HasAudio) return (null, null, "not_found");
        if (note.AudioClips.Count > 1) return (null, null, "private_note_multiple_audio_clips");
        var clip = note.AudioClips.Single();
        var stream = await audioStorage.OpenReadAsync(clip.StorageKey, cancellationToken);
        if (stream is null) return (null, null, "private_note_storage_failure");
        if (!string.Equals(format, "mp3", StringComparison.Ordinal)) return (note, stream, null);
        if (string.Equals(clip.ContentType, "audio/mpeg", StringComparison.Ordinal)) return (note, stream, null);

        await using (stream)
        {
            try
            {
                var converted = await audioConverter.ConvertToMp3Async(stream, cancellationToken);
                return (note, converted, null);
            }
            catch (AudioConversionException exception)
            {
                return (null, null, exception.Code);
            }
        }
    }

    public async Task ReconcileStorageAsync(CancellationToken cancellationToken)
    {
        var keys = (await db.PrivateNoteAudioClips.AsNoTracking().Select(item => item.StorageKey).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        await audioStorage.ReconcileAsync(keys, cancellationToken);
    }

    private IQueryable<PrivateNote> NotesForOwner(Guid ownerUserId) =>
        db.PrivateNotes.AsNoTracking().Where(note => note.OwnerUserId == ownerUserId).Include(note => note.AudioClips);

    private Task LoadAudioClipsAsync(PrivateNote note, CancellationToken cancellationToken) =>
        db.Entry(note).Collection(item => item.AudioClips).LoadAsync(cancellationToken);

    private static string SanitizeFileName(string? fileName, string contentType, Guid noteId)
    {
        var candidate = (fileName ?? string.Empty).Replace('\\', '/');
        candidate = Path.GetFileName(candidate).Trim();
        candidate = string.Concat(candidate.Where(character => !char.IsControl(character)));
        if (candidate.Length == 0 || candidate is "." or "..") candidate = $"private-note-{noteId:D}{ExtensionFor(contentType)}";
        if (candidate.Length > 255) candidate = candidate[..255];
        return candidate;
    }

    private static string ExtensionFor(string contentType) => contentType switch
    {
        "audio/mpeg" => ".mp3",
        "audio/wav" => ".wav",
        "audio/mp4" => ".m4a",
        _ => ".webm"
    };

    private static Dictionary<string, string[]> ValidateText(string? text, bool requireText)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (text is null) { if (requireText) errors["text"] = ["Text is required for a text-only private note."]; return errors; }
        var normalized = PrivateNote.NormalizeText(text);
        if (requireText && normalized.Length == 0) errors["text"] = ["Text must not be empty."];
        else if (normalized.Length > MaxTextLength) errors["text"] = [$"Text must not exceed {MaxTextLength} characters."];
        return errors;
    }

    private static string WithAudioFingerprint(string fingerprint, string? audioSha256)
    {
        if (audioSha256 is null) return fingerprint;
        var combined = Encoding.UTF8.GetBytes($"{fingerprint}|audio:{audioSha256}");
        return Convert.ToHexString(SHA256.HashData(combined)).ToLowerInvariant();
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
