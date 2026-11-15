namespace Dictatia.Api.Recordings.Domain;

public sealed class PrivateNote
{
    private readonly List<PrivateNoteAudioClip> audioClips = [];

    private PrivateNote() { }

    public PrivateNote(Guid ownerUserId, string? text, Guid? customerId, DateTime nowUtc, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        OwnerUserId = ownerUserId;
        CustomerId = customerId;
        Text = text is null ? null : NormalizeText(text);
        CreatedAtUtc = UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public string? Text { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid ConcurrencyToken { get; private set; }
    public IReadOnlyCollection<PrivateNoteAudioClip> AudioClips => audioClips;
    public bool HasAudio => audioClips.Count > 0;

    public void UpdateText(string? text, DateTime nowUtc)
    {
        Update(text, CustomerId, nowUtc);
    }

    public void Update(string? text, Guid? customerId, DateTime nowUtc)
    {
        ApplyUpdate(text, customerId, nowUtc);
    }

    public string? UpdateAndDetachAudio(string? text, Guid? customerId, DateTime nowUtc)
    {
        if (audioClips.Count != 1) throw new InvalidOperationException("Legacy single-audio removal requires exactly one clip.");
        var storageKey = audioClips[0].StorageKey;
        audioClips.Clear();
        ApplyUpdate(text, customerId, nowUtc);
        return storageKey;
    }

    public PrivateNoteAudioClip AttachAudio(string originalFileName, string contentType, long byteLength, double durationSeconds, string storageKey, DateTime nowUtc, DateTimeOffset? recordedAtUtc = null, DateTimeOffset? importedFileModifiedAtUtc = null)
    {
        if (HasAudio) throw new InvalidOperationException("A private note already has audio.");
        return AddAudioClip(originalFileName, contentType, byteLength, durationSeconds, storageKey, nowUtc, recordedAtUtc, importedFileModifiedAtUtc);
    }

    public PrivateNoteAudioClip AddAudioClip(string originalFileName, string contentType, long byteLength, double durationSeconds, string storageKey, DateTime nowUtc, DateTimeOffset? recordedAtUtc = null, DateTimeOffset? importedFileModifiedAtUtc = null)
    {
        var clip = new PrivateNoteAudioClip(Id, originalFileName, contentType, byteLength, durationSeconds, storageKey, nowUtc, recordedAtUtc: recordedAtUtc, importedFileModifiedAtUtc: importedFileModifiedAtUtc);
        audioClips.Add(clip);
        Touch(nowUtc);
        return clip;
    }

    public PrivateNoteAudioClip? RemoveAudioClip(Guid clipId, DateTime nowUtc)
    {
        var clip = audioClips.SingleOrDefault(item => item.Id == clipId);
        if (clip is null) return null;
        audioClips.Remove(clip);
        Touch(nowUtc);
        return clip;
    }

    public string? DetachAudio(DateTime nowUtc)
    {
        if (audioClips.Count != 1) throw new InvalidOperationException("Legacy single-audio removal requires exactly one clip.");
        return UpdateAndDetachAudio(Text, CustomerId, nowUtc);
    }

    private void ApplyUpdate(string? text, Guid? customerId, DateTime nowUtc)
    {
        Text = text is null ? null : NormalizeText(text);
        CustomerId = customerId;
        Touch(nowUtc);
    }

    private void Touch(DateTime nowUtc)
    {
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public static string NormalizeText(string value) => value.Trim();
}
