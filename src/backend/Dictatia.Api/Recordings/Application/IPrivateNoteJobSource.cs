namespace Dictatia.Api.Recordings.Application;

public sealed record PrivateNoteJobSource(Guid PrivateNoteId, IReadOnlyList<Guid> OrderedClipIds, double TotalDurationSeconds);
public sealed record PrivateNoteJobAudioClip(
    Guid PrivateNoteId,
    Guid ClipId,
    string ContentType,
    long ByteLength,
    double DurationSeconds,
    Stream Content);
public sealed record PrivateNoteClipCaptureTime(
    Guid ClipId,
    DateTimeOffset? RecordedAtUtc,
    DateTimeOffset? ImportedFileModifiedAtUtc = null,
    DateTimeOffset? UploadedAtUtc = null);

public interface IPrivateNoteJobSource
{
    /// <summary>
    /// Resolves a requested selection while the caller holds a transaction.
    /// The parent note is locked until that transaction completes so a
    /// concurrent clip edit cannot change the source snapshot during job creation.
    /// The returned clip IDs retain the exact order supplied by the caller.
    /// </summary>
    Task<PrivateNoteJobSource?> ResolveJobSourceAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken);

    /// <summary>Checks that the persisted source still belongs to its recorded owner.</summary>
    Task<bool> IsJobSourceAvailableAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads the total duration of an owner-authorized ordered clip selection
    /// without opening or returning any audio content.
    /// </summary>
    Task<double?> GetJobSourceDurationSecondsAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// Revalidates ownership and opens one original clip for a persisted job.
    /// The returned stream is owned by the caller and no storage key crosses
    /// the Recordings boundary.
    /// </summary>
    Task<PrivateNoteJobAudioClip?> OpenJobClipAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        Guid clipId,
        CancellationToken cancellationToken);

    /// <summary>Locks the note against concurrent source edits while a result is committed.</summary>
    Task<bool> LockJobSourceForResultAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads only owner-authorized, server-validated capture timestamps for
    /// source clips. Missing/deleted clips and imported audio return null.
    /// No audio bytes or storage keys cross this boundary.
    /// </summary>
    Task<IReadOnlyList<PrivateNoteClipCaptureTime>?> GetJobClipCaptureTimesAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        CancellationToken cancellationToken);
}
