using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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
    IOptions<PrivateNoteAudioOptions> audioOptions,
    ILogger<PrivateNoteService> logger) : IPrivateNoteJobSource
{
    private const int MaxTextLength = 20_000;
    private const string CreateOperation = "private-note.create";
    private const string AudioOperation = "private-note.audio";
    private const string SaveOperation = "private-note.save";
    private readonly PrivateNoteAudioOptions limits = audioOptions.Value;

    public async Task<PrivateNoteCreateResult> CreateAsync(Guid ownerUserId, string? text, Guid? customerId, string idempotencyKey, string fingerprint,
        IReadOnlyList<PrivateNoteAudioUpload> uploads, CancellationToken cancellationToken)
    {
        var stagedUploads = new List<(PrivateNoteAudioUpload Upload, string TempPath, ValidatedAudio Audio)>();
        var finalizedKeys = new List<string>();
        var committed = false;
        try
        {
            if (uploads.Count > limits.MaxClipsPerNote)
                return PrivateNoteCreateResult.Conflict("private_note_clip_limit_exceeded");
            if (uploads.Count > 0)
            {
                await ReconcileStorageAsync(cancellationToken);
                foreach (var upload in uploads)
                {
                    var staged = await audioStorage.StageAsync(upload, cancellationToken);
                    stagedUploads.Add((upload, staged.TempPath, staged.Audio));
                }
            }
            var validation = ValidateText(text, requireText: stagedUploads.Count == 0);
            if (validation.Count > 0) return PrivateNoteCreateResult.Validation(validation);
            if (stagedUploads.Count == 0 && string.IsNullOrWhiteSpace(text)) return PrivateNoteCreateResult.Validation(new() { ["text"] = ["Text or audio is required."] });
            var aggregate = ValidateAggregate(stagedUploads.Select(item => item.Audio));
            if (aggregate is not null) return PrivateNoteCreateResult.Conflict(aggregate);
            if (customerId is { } requestedCustomerId && !await customers.CustomerExistsAsync(requestedCustomerId, cancellationToken)) return PrivateNoteCreateResult.Conflict("not_found");

            var effectiveFingerprint = WithAudioFingerprints(fingerprint, stagedUploads.Select(item => item.Audio.Sha256).ToArray());
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = DateTime.UtcNow;
            // Note creation is actor/operation/key scoped. The optional Customer
            // association is part of the fingerprint, never part of the
            // idempotency resource scope; changing it must conflict rather than
            // create a second note with the same key.
            var operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item => item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == CreateOperation && item.TargetCustomerId == null && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > now)
            {
                if (!string.Equals(operation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal)) return PrivateNoteCreateResult.Conflict("idempotency_conflict");
                var replay = operation.CustomerId is { } replayId ? await NotesForOwner(ownerUserId).SingleOrDefaultAsync(note => note.Id == replayId, cancellationToken) : null;
                return replay is null ? PrivateNoteCreateResult.Conflict("idempotency_conflict") : PrivateNoteCreateResult.Success(replay, true);
            }
            if (operation is not null) db.CustomerCreationOperations.Remove(operation);
            var note = new PrivateNote(ownerUserId, text, customerId, now);
            foreach (var stagedUpload in stagedUploads)
            {
                await audioStorage.FinalizeAsync(stagedUpload.TempPath, stagedUpload.Audio, cancellationToken);
                finalizedKeys.Add(stagedUpload.Audio.StorageKey);
                note.AddAudioClip(SanitizeFileName(stagedUpload.Upload.FileName, stagedUpload.Audio.ContentType, note.Id),
                    stagedUpload.Audio.ContentType, stagedUpload.Audio.ByteLength, stagedUpload.Audio.DurationSeconds,
                    stagedUpload.Audio.StorageKey, now, stagedUpload.Upload.RecordedAtUtc, stagedUpload.Upload.ImportedFileModifiedAtUtc);
            }
            db.PrivateNotes.Add(note);
            if (note.AudioClips.Count > 0) db.PrivateNoteAudioClips.AddRange(note.AudioClips);
            db.CustomerCreationOperations.Add(new CustomerCreationOperation("user", ownerUserId, CreateOperation, idempotencyKey, effectiveFingerprint, note.Id, null, null, now));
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
                var replayOperation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item => item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == CreateOperation && item.TargetCustomerId == null && item.IdempotencyKey == idempotencyKey, cancellationToken);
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
            foreach (var staged in stagedUploads) TryDelete(staged.TempPath);
            if (!committed)
                foreach (var key in finalizedKeys) await DeleteFailedAttemptFileAsync(key);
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

    public async Task<PrivateNoteMutationResult> SaveMultipartAsync(
        Guid ownerUserId,
        Guid noteId,
        JsonObject operations,
        IReadOnlyList<PrivateNoteAudioUpload> uploads,
        string? ifMatch,
        string idempotencyKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_required");

        var stagedUploads = new List<(PrivateNoteAudioUpload Upload, string TempPath, ValidatedAudio Audio)>();
        var finalizedKeys = new List<string>();
        var removedKeys = new List<string>();
        string? effectiveFingerprint = null;
        var committed = false;
        try
        {
            if (uploads.Count > limits.MaxClipsPerNote)
                return PrivateNoteMutationResult.Conflict("private_note_clip_limit_exceeded");
            if (uploads.Count > 0)
            {
                await ReconcileStorageAsync(cancellationToken);
                foreach (var upload in uploads)
                {
                    var staged = await audioStorage.StageAsync(upload, cancellationToken);
                    stagedUploads.Add((upload, staged.TempPath, staged.Audio));
                }
            }

            effectiveFingerprint = WithAudioFingerprints(fingerprint, stagedUploads.Select(item => item.Audio.Sha256).ToArray());
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = DateTime.UtcNow;
            var operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item =>
                item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == SaveOperation &&
                item.TargetCustomerId == noteId && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > now)
            {
                if (!string.Equals(operation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal))
                    return PrivateNoteMutationResult.Conflict("idempotency_conflict");
                var replay = operation.CustomerId is { } replayId
                    ? await NotesForOwner(ownerUserId).SingleOrDefaultAsync(item => item.Id == replayId, cancellationToken)
                    : null;
                return replay is null ? PrivateNoteMutationResult.Conflict("idempotency_conflict") : PrivateNoteMutationResult.Success(replay);
            }
            if (operation is not null) db.CustomerCreationOperations.Remove(operation);

            var note = await db.PrivateNotes.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {noteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
            if (note is null) return PrivateNoteMutationResult.Conflict("not_found");
            await LoadAudioClipsAsync(note, cancellationToken);
            operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item =>
                item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == SaveOperation &&
                item.TargetCustomerId == noteId && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > now)
            {
                if (!string.Equals(operation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal))
                    return PrivateNoteMutationResult.Conflict("idempotency_conflict");
                var replay = operation.CustomerId is { } replayId
                    ? await NotesForOwner(ownerUserId).SingleOrDefaultAsync(item => item.Id == replayId, cancellationToken)
                    : null;
                return replay is null ? PrivateNoteMutationResult.Conflict("idempotency_conflict") : PrivateNoteMutationResult.Success(replay);
            }
            if (operation is not null) db.CustomerCreationOperations.Remove(operation);
            var parsed = ParseClipOperations(operations);
            if (parsed.Errors.Count > 0) return PrivateNoteMutationResult.Validation(parsed.Errors);
            if (parsed.RecordedAtUtc is { } captureTimes && captureTimes.Count != stagedUploads.Count)
                return PrivateNoteMutationResult.Validation(new() { ["recordedAtUtc"] = ["Provide one capture timestamp for each new audio part or omit the field."] });
            if (parsed.FileLastModifiedAtUtc is { } modifiedTimes && modifiedTimes.Count != stagedUploads.Count)
                return PrivateNoteMutationResult.Validation(new() { ["fileLastModifiedAtUtc"] = ["Provide one file timestamp for each new audio part or omit the field."] });
            if (!CustomerService.ETagMatches(note.ConcurrencyToken, ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_failed");

            var removeIds = parsed.RemoveClipIds;
            var duplicateIds = removeIds.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
            if (duplicateIds.Length > 0) return PrivateNoteMutationResult.Validation(new() { ["removeClipIds"] = ["Clip identifiers must not be repeated."] });
            var clipsById = note.AudioClips.ToDictionary(item => item.Id);
            if (removeIds.Any(id => !clipsById.ContainsKey(id))) return PrivateNoteMutationResult.Conflict("not_found");

            var nextText = parsed.TextSpecified ? parsed.Text : note.Text;
            var nextCustomerId = parsed.CustomerSpecified ? parsed.CustomerId : note.CustomerId;
            if (nextCustomerId is { } requestedCustomerId && !await customers.CustomerExistsAsync(requestedCustomerId, cancellationToken))
                return PrivateNoteMutationResult.Conflict("not_found");

            var remainingClips = note.AudioClips.Where(item => !removeIds.Contains(item.Id)).ToArray();
            var aggregate = ValidateAggregate(remainingClips.Select(item => new ValidatedAudio(item.ContentType, item.ByteLength, item.DurationSeconds, string.Empty, item.StorageKey)).Concat(stagedUploads.Select(item => item.Audio)));
            if (aggregate is not null) return PrivateNoteMutationResult.Conflict(aggregate);
            var finalHasAudio = remainingClips.Length + stagedUploads.Count > 0;
            var validation = ValidateText(nextText, requireText: !finalHasAudio);
            if (!finalHasAudio && string.IsNullOrWhiteSpace(nextText))
                return PrivateNoteMutationResult.Conflict("private_note_empty");
            if (validation.Count > 0) return PrivateNoteMutationResult.Validation(validation);

            var textChanged = parsed.TextSpecified && !string.Equals(note.Text, nextText is null ? null : PrivateNote.NormalizeText(nextText), StringComparison.Ordinal);
            var customerChanged = parsed.CustomerSpecified && note.CustomerId != nextCustomerId;
            var hasChanges = textChanged || customerChanged || removeIds.Count > 0 || stagedUploads.Count > 0;
            if (hasChanges)
            {
                foreach (var removeId in removeIds)
                {
                    var removed = note.RemoveAudioClip(removeId, now)!;
                    removedKeys.Add(removed.StorageKey);
                    db.PrivateNoteAudioClips.Remove(removed);
                }
                for (var uploadIndex = 0; uploadIndex < stagedUploads.Count; uploadIndex++)
                {
                    var stagedUpload = stagedUploads[uploadIndex];
                    await audioStorage.FinalizeAsync(stagedUpload.TempPath, stagedUpload.Audio, cancellationToken);
                    finalizedKeys.Add(stagedUpload.Audio.StorageKey);
                    var recordedAtUtc = parsed.RecordedAtUtc is { } timestamps ? timestamps[uploadIndex] : stagedUpload.Upload.RecordedAtUtc;
                    var importedFileModifiedAtUtc = parsed.FileLastModifiedAtUtc is { } fileTimestamps ? fileTimestamps[uploadIndex] : stagedUpload.Upload.ImportedFileModifiedAtUtc;
                    var clip = note.AddAudioClip(SanitizeFileName(stagedUpload.Upload.FileName, stagedUpload.Audio.ContentType, note.Id),
                        stagedUpload.Audio.ContentType, stagedUpload.Audio.ByteLength, stagedUpload.Audio.DurationSeconds,
                        stagedUpload.Audio.StorageKey, now, recordedAtUtc, importedFileModifiedAtUtc);
                    db.PrivateNoteAudioClips.Add(clip);
                }
                if (textChanged || customerChanged) note.Update(nextText is null ? null : PrivateNote.NormalizeText(nextText), nextCustomerId, now);
            }

            db.CustomerCreationOperations.Add(new CustomerCreationOperation("user", ownerUserId, SaveOperation, idempotencyKey, effectiveFingerprint, note.Id, note.Id, null, now));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            committed = true;
            foreach (var removedKey in removedKeys) await DeleteAudioAfterCommitAsync(removedKey);
            return PrivateNoteMutationResult.Success(note);
        }
        catch (AudioValidationException exception) { return PrivateNoteMutationResult.Conflict(exception.Code); }
        catch (DbUpdateConcurrencyException) { return PrivateNoteMutationResult.Conflict("precondition_failed"); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }) { return PrivateNoteMutationResult.Conflict("not_found"); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            if (db.Database.CurrentTransaction is { } currentTransaction)
                await currentTransaction.RollbackAsync(CancellationToken.None);
            var replayOperation = await db.CustomerCreationOperations.SingleOrDefaultAsync(item =>
                item.ActorKind == "user" && item.ActorId == ownerUserId && item.Operation == SaveOperation &&
                item.TargetCustomerId == noteId && item.IdempotencyKey == idempotencyKey, cancellationToken);
            if (replayOperation is not null && string.Equals(replayOperation.RequestFingerprint, effectiveFingerprint, StringComparison.Ordinal) && replayOperation.CustomerId is { } replayId)
            {
                var replay = await NotesForOwner(ownerUserId).SingleOrDefaultAsync(item => item.Id == replayId, cancellationToken);
                if (replay is not null) return PrivateNoteMutationResult.Success(replay);
            }
            return PrivateNoteMutationResult.Conflict("idempotency_conflict");
        }
        catch (IOException) { return PrivateNoteMutationResult.Conflict("private_note_storage_failure"); }
        finally
        {
            foreach (var staged in stagedUploads) TryDelete(staged.TempPath);
            if (!committed)
                foreach (var key in finalizedKeys) await DeleteFailedAttemptFileAsync(key);
        }
    }

    public Task<PrivateNote?> GetAsync(Guid ownerUserId, Guid noteId, CancellationToken cancellationToken) => NotesForOwner(ownerUserId).SingleOrDefaultAsync(note => note.Id == noteId, cancellationToken);

    public async Task<PrivateNoteJobSource?> ResolveJobSourceAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Resolving an AI job source requires the caller's database transaction.");

        var note = await db.PrivateNotes.FromSqlInterpolated(
                $"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {privateNoteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (note is null) return null;

        await LoadAudioClipsAsync(note, cancellationToken);
        var requestedClipIds = selectedClipIds.ToArray();
        if (requestedClipIds.Length is < 1 or > 12 ||
            requestedClipIds.Distinct().Count() != requestedClipIds.Length)
            return null;

        var availableClipIds = note.AudioClips.Select(clip => clip.Id).ToHashSet();
        if (requestedClipIds.Any(clipId => !availableClipIds.Contains(clipId))) return null;

        var selectedDuration = requestedClipIds
            .Select(clipId => note.AudioClips.Single(clip => clip.Id == clipId).DurationSeconds)
            .Sum();
        return new PrivateNoteJobSource(note.Id, requestedClipIds, selectedDuration);
    }

    public async Task<bool> IsJobSourceAvailableAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken)
    {
        var requestedClipIds = selectedClipIds.ToArray();
        if (requestedClipIds.Length is < 1 or > 12 ||
            requestedClipIds.Any(clipId => clipId == Guid.Empty) ||
            requestedClipIds.Distinct().Count() != requestedClipIds.Length)
            return false;

        var noteExists = await db.PrivateNotes.AsNoTracking().AnyAsync(
            note => note.Id == privateNoteId && note.OwnerUserId == ownerUserId,
            cancellationToken);
        if (!noteExists) return false;

        var availableClipCount = await db.PrivateNoteAudioClips.AsNoTracking()
            .CountAsync(clip => clip.PrivateNoteId == privateNoteId && requestedClipIds.Contains(clip.Id), cancellationToken);
        return availableClipCount == requestedClipIds.Length;
    }

    public async Task<double?> GetJobSourceDurationSecondsAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken)
    {
        var requestedClipIds = selectedClipIds.ToArray();
        if (ownerUserId == Guid.Empty || privateNoteId == Guid.Empty ||
            requestedClipIds.Length is < 1 or > 12 || requestedClipIds.Any(clipId => clipId == Guid.Empty) ||
            requestedClipIds.Distinct().Count() != requestedClipIds.Length)
            return null;

        var ownsNote = await db.PrivateNotes.AsNoTracking().AnyAsync(
            note => note.Id == privateNoteId && note.OwnerUserId == ownerUserId,
            cancellationToken);
        if (!ownsNote) return null;

        var durations = await db.PrivateNoteAudioClips.AsNoTracking()
            .Where(clip => clip.PrivateNoteId == privateNoteId && requestedClipIds.Contains(clip.Id))
            .ToDictionaryAsync(clip => clip.Id, clip => clip.DurationSeconds, cancellationToken);
        if (durations.Count != requestedClipIds.Length) return null;

        return requestedClipIds.Sum(clipId => durations[clipId]);
    }

    public async Task<IReadOnlyList<PrivateNoteClipCaptureTime>?> GetJobClipCaptureTimesAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken)
    {
        var requestedClipIds = selectedClipIds.ToArray();
        if (ownerUserId == Guid.Empty || privateNoteId == Guid.Empty ||
            requestedClipIds.Length is < 1 or > 12 || requestedClipIds.Any(id => id == Guid.Empty) ||
            requestedClipIds.Distinct().Count() != requestedClipIds.Length)
            return null;

        var ownsNote = await db.PrivateNotes.AsNoTracking().AnyAsync(
            note => note.Id == privateNoteId && note.OwnerUserId == ownerUserId,
            cancellationToken);
        if (!ownsNote) return null;

        var captureTimes = await db.PrivateNoteAudioClips.AsNoTracking()
            .Where(clip => clip.PrivateNoteId == privateNoteId && requestedClipIds.Contains(clip.Id))
            .ToDictionaryAsync(clip => clip.Id,
                clip => new { clip.RecordedAtUtc, clip.ImportedFileModifiedAtUtc, clip.CreatedAtUtc }, cancellationToken);

        return requestedClipIds
            .Select(clipId =>
            {
                var value = captureTimes.GetValueOrDefault(clipId);
                var uploadedAtUtc = value is null
                    ? (DateTimeOffset?)null
                    : new DateTimeOffset(DateTime.SpecifyKind(value.CreatedAtUtc, DateTimeKind.Utc));
                return new PrivateNoteClipCaptureTime(clipId, value?.RecordedAtUtc, value?.ImportedFileModifiedAtUtc, uploadedAtUtc);
            })
            .ToArray();
    }

    public async Task<PrivateNoteJobAudioClip?> OpenJobClipAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        Guid clipId,
        CancellationToken cancellationToken)
    {
        if (ownerUserId == Guid.Empty || privateNoteId == Guid.Empty || clipId == Guid.Empty)
            return null;

        var (clip, stream, conflictCode) = await OpenAudioClipAsync(
            ownerUserId, privateNoteId, clipId, "original", cancellationToken);
        if (conflictCode is not null || clip is null || stream is null)
        {
            if (stream is not null) await stream.DisposeAsync();
            return null;
        }

        return new PrivateNoteJobAudioClip(
            privateNoteId, clip.Id, clip.ContentType, clip.ByteLength, clip.DurationSeconds, stream);
    }

    public async Task<bool> LockJobSourceForResultAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Locking an AI job source requires the caller's database transaction.");

        var requestedClipIds = selectedClipIds.ToArray();
        if (requestedClipIds.Length is < 1 or > 12 ||
            requestedClipIds.Any(clipId => clipId == Guid.Empty) ||
            requestedClipIds.Distinct().Count() != requestedClipIds.Length)
            return false;

        var note = await db.PrivateNotes.FromSqlInterpolated(
                $"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {privateNoteId} AND \"OwnerUserId\" = {ownerUserId} FOR SHARE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        if (note is null) return false;

        var availableClipCount = await db.PrivateNoteAudioClips.AsNoTracking()
            .CountAsync(clip => clip.PrivateNoteId == privateNoteId && requestedClipIds.Contains(clip.Id), cancellationToken);
        return availableClipCount == requestedClipIds.Length;
    }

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

    private async Task DeleteFailedAttemptFileAsync(string storageKey)
    {
        try
        {
            await audioStorage.DeleteAsync(storageKey, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Private note audio cleanup could not remove a file from a failed metadata transaction.");
        }
    }

    public async Task<PrivateNoteMutationResult> DeleteAsync(Guid ownerUserId, Guid noteId, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_required");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var note = await db.PrivateNotes.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"PrivateNotes\" WHERE \"Id\" = {noteId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
            if (note is null) return PrivateNoteMutationResult.Conflict("not_found");
            await LoadAudioClipsAsync(note, cancellationToken);
            if (!CustomerService.ETagMatches(note.ConcurrencyToken, ifMatch)) return PrivateNoteMutationResult.Conflict("precondition_failed");
            var keys = note.AudioClips.Select(item => item.StorageKey).ToArray();
            db.PrivateNotes.Remove(note);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            foreach (var key in keys) await DeleteAudioAfterCommitAsync(key);
            return PrivateNoteMutationResult.Success(note);
        }
        catch (DbUpdateConcurrencyException) { return PrivateNoteMutationResult.Conflict("precondition_failed"); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }) { return PrivateNoteMutationResult.Conflict("not_found"); }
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
            var clip = note.AttachAudio(SanitizeFileName(upload.FileName, staged.Audio.ContentType, note.Id),
                staged.Audio.ContentType, staged.Audio.ByteLength, staged.Audio.DurationSeconds,
                staged.Audio.StorageKey, DateTime.UtcNow, upload.RecordedAtUtc, upload.ImportedFileModifiedAtUtc);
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
            if (finalizedKey is not null && !committed) await DeleteFailedAttemptFileAsync(finalizedKey);
        }
    }

    public async Task<(PrivateNote? Note, string? ConflictCode)> DeleteAudioAsync(Guid ownerUserId, Guid noteId, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return (null, "precondition_required");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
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
            await transaction.CommitAsync(cancellationToken);
            await DeleteAudioAfterCommitAsync(key);
            return (note, null);
        }
        catch (DbUpdateConcurrencyException) { return (null, "precondition_failed"); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }) { return (null, "not_found"); }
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

    public async Task<(PrivateNoteAudioClip? Clip, Stream? Stream, string? ConflictCode)> OpenAudioClipAsync(
        Guid ownerUserId,
        Guid noteId,
        Guid clipId,
        string format,
        CancellationToken cancellationToken)
    {
        var note = await GetAsync(ownerUserId, noteId, cancellationToken);
        var clip = note?.AudioClips.SingleOrDefault(item => item.Id == clipId);
        if (clip is null) return (null, null, "not_found");
        var stream = await audioStorage.OpenReadAsync(clip.StorageKey, cancellationToken);
        if (stream is null) return (null, null, "private_note_storage_failure");
        if (!string.Equals(format, "mp3", StringComparison.Ordinal) || string.Equals(clip.ContentType, "audio/mpeg", StringComparison.Ordinal))
            return (clip, stream, null);

        await using (stream)
        {
            try
            {
                var converted = await audioConverter.ConvertToMp3Async(stream, cancellationToken);
                return (clip, converted, null);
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

    private static string WithAudioFingerprints(string fingerprint, IReadOnlyList<string> audioSha256)
    {
        if (audioSha256.Count == 0) return fingerprint;
        if (audioSha256.Count == 1) return WithAudioFingerprint(fingerprint, audioSha256[0]);
        var combined = Encoding.UTF8.GetBytes($"{fingerprint}|audio:{string.Join(',', audioSha256)}");
        return Convert.ToHexString(SHA256.HashData(combined)).ToLowerInvariant();
    }

    private string? ValidateAggregate(IEnumerable<ValidatedAudio> clips)
    {
        var values = clips.ToArray();
        if (values.Length > limits.MaxClipsPerNote) return "private_note_clip_limit_exceeded";
        if (values.Sum(item => item.ByteLength) > limits.MaxAggregateBytes || values.Sum(item => item.DurationSeconds) > limits.MaxAggregateDurationSeconds + 0.001)
            return "private_note_audio_aggregate_limit_exceeded";
        return null;
    }

    private static (string? Text, bool TextSpecified, Guid? CustomerId, bool CustomerSpecified,
        IReadOnlyList<Guid> RemoveClipIds, IReadOnlyList<DateTimeOffset?>? RecordedAtUtc,
        IReadOnlyList<DateTimeOffset?>? FileLastModifiedAtUtc,
        Dictionary<string, string[]> Errors) ParseClipOperations(JsonObject operations)
    {
        string? text = null;
        Guid? customerId = null;
        var textSpecified = false;
        var customerSpecified = false;
        var removeIds = new List<Guid>();
        IReadOnlyList<DateTimeOffset?>? recordedAtUtc = null;
        IReadOnlyList<DateTimeOffset?>? fileLastModifiedAtUtc = null;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var property in operations)
        {
            if (property.Key is not ("text" or "customerId" or "removeClipIds" or "recordedAtUtc" or "fileLastModifiedAtUtc"))
            {
                errors[property.Key] = ["The field is not writable."];
                continue;
            }
            if (property.Key == "text")
            {
                textSpecified = true;
                if (property.Value is null || property.Value.GetValueKind() == System.Text.Json.JsonValueKind.Null) text = null;
                else if (property.Value is JsonValue textValue && textValue.TryGetValue<string>(out var value)) text = value;
                else errors[property.Key] = ["The field must be a string or null."];
            }
            else if (property.Key == "customerId")
            {
                customerSpecified = true;
                if (property.Value is null || property.Value.GetValueKind() == System.Text.Json.JsonValueKind.Null) customerId = null;
                else if (property.Value is JsonValue guidValue && guidValue.TryGetValue<Guid>(out var parsed)) customerId = parsed;
                else if (property.Value is JsonValue stringValue && stringValue.TryGetValue<string>(out var textValue) && Guid.TryParse(textValue, out var parsedString)) customerId = parsedString;
                else errors[property.Key] = ["The field must be a UUID or null."];
            }
            else if (property.Key == "removeClipIds")
            {
                if (property.Value is not JsonArray array)
                {
                    errors[property.Key] = ["The field must be an array of UUIDs."];
                    continue;
                }
                if (array.Count > PrivateNoteAudioStorage.MaxClipsPerNote)
                {
                    errors[property.Key] = [$"The field must contain at most {PrivateNoteAudioStorage.MaxClipsPerNote} UUIDs."];
                    continue;
                }
                foreach (var item in array)
                {
                    if (item is JsonValue value && value.TryGetValue<Guid>(out var id)) removeIds.Add(id);
                    else if (item is JsonValue stringItem && stringItem.TryGetValue<string>(out var idText) && Guid.TryParse(idText, out var parsedId)) removeIds.Add(parsedId);
                    else errors[property.Key] = ["The field must contain only UUIDs."];
                }
            }
            else if (property.Key == "recordedAtUtc")
            {
                if (property.Value is not JsonArray array)
                {
                    errors[property.Key] = ["The field must be an array of timestamps or null values."];
                    continue;
                }
                if (array.Count > PrivateNoteAudioStorage.MaxClipsPerNote)
                {
                    errors[property.Key] = [$"The field must contain at most {PrivateNoteAudioStorage.MaxClipsPerNote} timestamps."];
                    continue;
                }
                var values = new List<DateTimeOffset?>(array.Count);
                foreach (var item in array)
                {
                    if (item is null || item.GetValueKind() == System.Text.Json.JsonValueKind.Null)
                    {
                        values.Add(null);
                        continue;
                    }
                    if (TryReadExplicitOffsetDateTime(item, out var parsed)) values.Add(parsed.ToUniversalTime());
                    else errors[property.Key] = ["Capture timestamps must be ISO 8601 values with an explicit UTC offset or null."];
                }
                recordedAtUtc = values;
            }
            else
            {
                if (property.Value is not JsonArray array || array.Count > PrivateNoteAudioStorage.MaxClipsPerNote)
                {
                    errors[property.Key] = [$"The field must be an array of at most {PrivateNoteAudioStorage.MaxClipsPerNote} timestamps."];
                    continue;
                }
                var values = new List<DateTimeOffset?>(array.Count);
                foreach (var item in array)
                    values.Add(item is not null && TryReadExplicitOffsetDateTime(item, out var parsed) && IsPlausibleImportedFileTimestamp(parsed)
                        ? parsed.ToUniversalTime()
                        : null);
                fileLastModifiedAtUtc = values;
            }
        }
        return (text, textSpecified, customerId, customerSpecified, removeIds, recordedAtUtc, fileLastModifiedAtUtc, errors);
    }

    private static bool IsPlausibleImportedFileTimestamp(DateTimeOffset value) =>
        value > DateTimeOffset.UnixEpoch && value <= DateTimeOffset.UtcNow.AddDays(1);

    private static bool TryReadExplicitOffsetDateTime(JsonNode node, out DateTimeOffset value)
    {
        value = default;
        if (node is not JsonValue jsonValue || !jsonValue.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            return false;
        var offsetIndex = text.Length - 6;
        var hasExplicitOffset = text.EndsWith('Z') || text.EndsWith('z') ||
            (offsetIndex >= 0 && (text[offsetIndex] == '+' || text[offsetIndex] == '-') && text[offsetIndex + 3] == ':');
        return hasExplicitOffset && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out value);
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
