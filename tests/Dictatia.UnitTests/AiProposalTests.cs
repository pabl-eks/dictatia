using Dictatia.Api.AIProcessing.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiProposalTests
{
    private readonly Guid ownerId = Guid.NewGuid();
    private readonly Guid jobId = Guid.NewGuid();

    [Fact]
    public void Discarded_proposal_can_be_restored_without_losing_its_draft()
    {
        var proposal = CreateProposal();

        proposal.UpdateDraft("{\"value\":\"edited\"}", DateTime.UtcNow.AddMinutes(1));
        Assert.True(proposal.Discard(DateTime.UtcNow.AddMinutes(2)));
        Assert.True(proposal.Restore(DateTime.UtcNow.AddMinutes(3)));

        Assert.Equal(AiProposalStates.Draft, proposal.State);
        Assert.Equal("{\"value\":\"edited\"}", proposal.DraftJson);
        Assert.Null(proposal.DiscardedAtUtc);
    }

    [Fact]
    public void Confirmed_proposal_is_terminal_and_rejects_restore_or_discard()
    {
        var proposal = CreateProposal();
        proposal.Confirm(ownerId, "proposal-confirm-key-0001", new string('a', 64),
            "{\"activityId\":\"00000000-0000-0000-0000-000000000001\"}", DateTime.UtcNow);

        Assert.Equal(AiProposalStates.Confirmed, proposal.State);
        Assert.Throws<InvalidOperationException>(() => proposal.Restore(DateTime.UtcNow.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => proposal.Discard(DateTime.UtcNow.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => proposal.UpdateDraft("{}", DateTime.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public void Proposal_keeps_result_extraction_and_proposal_versions_separate()
    {
        var proposal = CreateProposal(resultVersion: 2, extractionVersion: 1);

        Assert.Equal(2, proposal.ProposalSchemaVersion);
        Assert.Equal(2, proposal.ResultSchemaVersion);
        Assert.Equal(1, proposal.ExtractionSchemaVersion);
    }

    private AiProposal CreateProposal(int resultVersion = 2, int extractionVersion = 2) => new(
        ownerId, jobId, resultVersion, extractionVersion, [Guid.NewGuid()], "{\"value\":\"original\"}",
        "proposal-create-key-0001", new string('b', 64), DateTime.UtcNow);
}
