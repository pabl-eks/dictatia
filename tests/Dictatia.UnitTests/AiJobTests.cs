using Dictatia.Api.AIProcessing.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiJobTests
{
    [Fact]
    public void New_job_keeps_the_source_order_and_starts_pending()
    {
        var ownerId = Guid.NewGuid();
        var noteId = Guid.NewGuid();
        var firstClipId = Guid.NewGuid();
        var secondClipId = Guid.NewGuid();
        var now = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

        var job = new AiJob(
            ownerId,
            noteId,
            [firstClipId, secondClipId],
            new string('A', 64),
            "ai-job-create-key-01",
            new string('B', 64),
            now);

        Assert.Equal(ownerId, job.OwnerUserId);
        Assert.Equal(noteId, job.PrivateNoteId);
        Assert.Equal([firstClipId, secondClipId], job.SourceClipIds);
        Assert.Equal(AiJobStatuses.Pending, job.Status);
        Assert.Equal(now, job.CreatedAtUtc);
        Assert.Equal(now.AddDays(7), job.CreationIdempotencyExpiresAtUtc);
    }

    [Fact]
    public void Job_rejects_empty_duplicate_or_oversized_source_selection()
    {
        var ownerId = Guid.NewGuid();
        var noteId = Guid.NewGuid();
        var clipId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        Assert.Throws<ArgumentException>(() => CreateJob(ownerId, noteId, [], now));
        Assert.Throws<ArgumentException>(() => CreateJob(ownerId, noteId, [clipId, clipId], now));
        Assert.Throws<ArgumentException>(() => CreateJob(ownerId, noteId, Enumerable.Range(0, 13).Select(_ => Guid.NewGuid()).ToArray(), now));
    }

    [Fact]
    public void Expired_creation_idempotency_metadata_can_be_reused_without_changing_source_state()
    {
        var ownerId = Guid.NewGuid();
        var noteId = Guid.NewGuid();
        var clipId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var job = CreateJob(ownerId, noteId, [clipId], now);

        Assert.False(job.ReleaseExpiredIdempotencyKey(now.AddDays(6)));
        Assert.True(job.ReleaseExpiredIdempotencyKey(now.AddDays(8)));
        Assert.Null(job.CreationIdempotencyKey);
        Assert.Null(job.CreationRequestFingerprint);
        Assert.Null(job.CreationIdempotencyExpiresAtUtc);
        Assert.Equal([clipId], job.SourceClipIds);
    }

    private static AiJob CreateJob(Guid ownerId, Guid noteId, IReadOnlyList<Guid> clipIds, DateTime now) =>
        new(ownerId, noteId, clipIds, new string('A', 64), "ai-job-create-key-01", new string('B', 64), now);
}
