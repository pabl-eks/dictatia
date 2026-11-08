using System.ComponentModel.DataAnnotations;
using Dictatia.Api.Commitments.Domain;

namespace Dictatia.Api.Commitments.Api;

public sealed record CreateCommitmentRequest(
    [property: Required, StringLength(2_000, MinimumLength = 1)] string Description,
    CommitmentCategory Category,
    Guid AssignedUserId,
    DateOnly? DueDate = null,
    Guid? ActivityId = null,
    Guid? CustomerId = null);

public sealed record Commitment(
    Guid Id,
    [property: Required, StringLength(2_000, MinimumLength = 1)] string Description,
    CommitmentCategory Category,
    CommitmentStatus Status,
    CommitmentCreationOrigin CreationOrigin,
    Guid AssignedUserId,
    string? AssignedUserDisplayName,
    DateOnly? DueDate,
    Guid? ActivityId,
    Guid? CustomerId,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? CreatedByUserId,
    Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId,
    Guid? UpdatedByIntegrationId);

public sealed record CommitmentListResponse(
    IReadOnlyList<Commitment> Items,
    int Page,
    int PageSize,
    int Total);

/// <summary>Transport metadata for the RFC 7396 merge-patch document.</summary>
public sealed record CommitmentMergePatch(
    string? Description = null,
    CommitmentCategory? Category = null,
    Guid? AssignedUserId = null,
    DateOnly? DueDate = null,
    CommitmentStatus? Status = null);
