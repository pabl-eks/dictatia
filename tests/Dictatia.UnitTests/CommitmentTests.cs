using Dictatia.Api.Commitments.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class CommitmentTests
{
    private static readonly Guid ResponsibleUserId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();

    [Fact]
    public void Creation_trims_description_and_starts_open()
    {
        var commitment = new Commitment("  Follow up with the customer  ", CommitmentCategory.FOLLOW_UP,
            ResponsibleUserId, new DateOnly(2026, 10, 18), null, CustomerId,
            DateTime.UtcNow, Guid.NewGuid(), null);

        Assert.Equal("Follow up with the customer", commitment.Description);
        Assert.Equal(CommitmentStatus.OPEN, commitment.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_description_is_rejected(string description)
    {
        Assert.Throws<ArgumentException>(() => new Commitment(description, CommitmentCategory.TASK,
            ResponsibleUserId, null, null, null, DateTime.UtcNow, Guid.NewGuid(), null));
    }

    [Fact]
    public void Open_commitment_can_transition_once_to_terminal()
    {
        var commitment = New();
        commitment.ApplyUpdate(commitment.Description, commitment.Category, commitment.AssignedUserId,
            commitment.DueDate, CommitmentStatus.COMPLETED, DateTime.UtcNow, Guid.NewGuid(), null);

        Assert.Equal(CommitmentStatus.COMPLETED, commitment.Status);
        Assert.Throws<InvalidOperationException>(() => commitment.ApplyUpdate("changed", CommitmentCategory.TASK,
            commitment.AssignedUserId, null, CommitmentStatus.OPEN, DateTime.UtcNow, Guid.NewGuid(), null));
    }

    [Fact]
    public void Terminal_commitment_cannot_be_edited()
    {
        var commitment = New();
        commitment.ApplyUpdate(commitment.Description, commitment.Category, commitment.AssignedUserId,
            commitment.DueDate, CommitmentStatus.CANCELLED, DateTime.UtcNow, Guid.NewGuid(), null);

        Assert.Throws<InvalidOperationException>(() => commitment.ApplyUpdate("other", CommitmentCategory.OTHER,
            commitment.AssignedUserId, null, CommitmentStatus.CANCELLED, DateTime.UtcNow, Guid.NewGuid(), null));
    }

    private static Commitment New() => new("Initial", CommitmentCategory.TASK, ResponsibleUserId, null, null, CustomerId,
        DateTime.UtcNow, Guid.NewGuid(), null);
}
