using System.ComponentModel.DataAnnotations;

namespace Dictatia.Api.Recordings.Api;

public sealed record PrivateNoteCreateRequest(
    [property: StringLength(20_000)] string? Text,
    Guid? CustomerId,
    IReadOnlyList<Stream>? Audio,
    IReadOnlyList<DateTimeOffset?>? RecordedAtUtc = null,
    IReadOnlyList<DateTimeOffset?>? FileLastModifiedAtUtc = null);

public sealed record PrivateNoteMergePatch(
    [property: StringLength(20_000)] string? Text = null,
    Guid? CustomerId = null,
    bool RemoveAudio = false);

public sealed record PrivateNoteAudio(
    [property: StringLength(100)] string ContentType,
    [property: Range(1, 26_214_400)] long ByteLength,
    [property: Range(0, 600)] double DurationSeconds,
    DateTimeOffset? RecordedAtUtc);

public sealed record PrivateNoteAudioClip(
    Guid Id,
    [property: StringLength(255, MinimumLength = 1)] string OriginalFileName,
    [property: StringLength(100, MinimumLength = 1)] string ContentType,
    [property: Range(1, 26_214_400)] long ByteLength,
    [property: Range(0, 600)] double DurationSeconds,
    DateTime CreatedAtUtc,
    DateTimeOffset? RecordedAtUtc,
    DateTimeOffset? ImportedFileModifiedAtUtc = null);

public sealed record PrivateNoteAudioUploadRequest(Stream Audio, DateTimeOffset? RecordedAtUtc = null, DateTimeOffset? FileLastModifiedAtUtc = null);

public sealed record PrivateNoteClipOperations(
    [property: StringLength(20_000)] string? Text,
    Guid? CustomerId,
    IReadOnlyList<Guid>? RemoveClipIds,
    IReadOnlyList<DateTimeOffset?>? RecordedAtUtc,
    IReadOnlyList<DateTimeOffset?>? FileLastModifiedAtUtc = null);

public sealed record PrivateNoteMultipartSaveRequest(
    PrivateNoteClipOperations Operations,
    IReadOnlyList<Stream>? Audio);

public sealed record PrivateNote(
    Guid Id,
    Guid? CustomerId,
    string? Text,
    PrivateNoteAudio? Audio,
    IReadOnlyList<PrivateNoteAudioClip> AudioClips,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record PrivateNoteListResponse(
    IReadOnlyList<PrivateNote> Items,
    int Page,
    int PageSize,
    int Total);
