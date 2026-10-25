using Dictatia.Api.Recordings.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class PrivateNoteTests
{
    [Fact]
    public void Text_is_trimmed_and_owner_is_server_supplied()
    {
        var owner = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var note = new PrivateNote(owner, "  Keep this private  ", customer, DateTime.UtcNow);

        Assert.Equal(owner, note.OwnerUserId);
        Assert.Equal(customer, note.CustomerId);
        Assert.Equal("Keep this private", note.Text);
    }

    [Fact]
    public void Updating_text_keeps_customer_association_when_it_is_not_changed()
    {
        var customer = Guid.NewGuid();
        var note = new PrivateNote(Guid.NewGuid(), "Original", customer, DateTime.UtcNow);

        note.UpdateText(" Updated ", DateTime.UtcNow.AddMinutes(1));

        Assert.Equal(customer, note.CustomerId);
        Assert.Equal("Updated", note.Text);
    }

    [Fact]
    public void Updating_customer_association_preserves_text_and_changes_concurrency_state()
    {
        var originalCustomer = Guid.NewGuid();
        var replacementCustomer = Guid.NewGuid();
        var created = DateTime.UtcNow;
        var note = new PrivateNote(Guid.NewGuid(), "Original", originalCustomer, created);
        var originalToken = note.ConcurrencyToken;

        note.Update("Original", replacementCustomer, created.AddMinutes(1));

        Assert.Equal("Original", note.Text);
        Assert.Equal(replacementCustomer, note.CustomerId);
        Assert.NotEqual(originalToken, note.ConcurrencyToken);
        Assert.True(note.UpdatedAtUtc > note.CreatedAtUtc);
    }

    [Fact]
    public void Audio_clips_are_added_with_stable_metadata_and_parent_concurrency()
    {
        var note = new PrivateNote(Guid.NewGuid(), "Visit notes", null, DateTime.UtcNow);
        var created = DateTime.UtcNow.AddMinutes(1);
        var first = note.AddAudioClip("first.weba", "audio/webm", 10, 2.5, "first-key.webm", created);
        var originalToken = note.ConcurrencyToken;
        var second = note.AddAudioClip("second.wav", "audio/wav", 20, 3, "second-key.wav", created.AddSeconds(1));

        Assert.Equal(note.Id, first.PrivateNoteId);
        Assert.Equal([first, second], note.AudioClips.ToArray());
        Assert.NotEqual(originalToken, note.ConcurrencyToken);
        Assert.True(note.HasAudio);
    }

    [Fact]
    public void Audio_clip_rejects_invalid_metadata()
    {
        var noteId = Guid.NewGuid();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PrivateNoteAudioClip(noteId, "audio.webm", "audio/webm", 0, 1, "key.webm", DateTime.UtcNow));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PrivateNoteAudioClip(noteId, "audio.webm", "audio/webm", 1, -1, "key.webm", DateTime.UtcNow));
        Assert.Throws<ArgumentException>(() =>
            new PrivateNoteAudioClip(noteId, "audio.webm", "audio/webm", 1, 1, "../key.webm", DateTime.UtcNow));
    }

    [Fact]
    public void Legacy_audio_removal_requires_exactly_one_clip()
    {
        var note = new PrivateNote(Guid.NewGuid(), "Visit notes", null, DateTime.UtcNow);
        note.AddAudioClip("first.webm", "audio/webm", 10, 1, "first-key.webm", DateTime.UtcNow);
        note.AddAudioClip("second.webm", "audio/webm", 10, 1, "second-key.webm", DateTime.UtcNow.AddSeconds(1));

        Assert.Throws<InvalidOperationException>(() => note.DetachAudio(DateTime.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public void Removing_a_specific_clip_keeps_other_clips_and_changes_parent_concurrency()
    {
        var note = new PrivateNote(Guid.NewGuid(), "Visit notes", null, DateTime.UtcNow);
        var first = note.AddAudioClip("first.webm", "audio/webm", 10, 1, "first-key.webm", DateTime.UtcNow);
        var second = note.AddAudioClip("second.webm", "audio/webm", 10, 1, "second-key.webm", DateTime.UtcNow.AddSeconds(1));
        var originalToken = note.ConcurrencyToken;

        var removed = note.RemoveAudioClip(first.Id, DateTime.UtcNow.AddMinutes(1));

        Assert.Same(first, removed);
        Assert.Equal([second], note.AudioClips.ToArray());
        Assert.NotEqual(originalToken, note.ConcurrencyToken);
        Assert.Null(note.RemoveAudioClip(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(2)));
    }
}
