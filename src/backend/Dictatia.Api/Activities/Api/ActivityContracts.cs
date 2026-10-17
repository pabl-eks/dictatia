using Dictatia.Api.Activities.Domain;

namespace Dictatia.Api.Activities.Api;

public sealed record CreateActivityRequest(
    ActivityType Type,
    ActivityStatus? Status,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    string? Summary,
    string? Location,
    Guid? ResponsibleUserId,
    IReadOnlyList<Guid>? ContactIds);

public sealed record Activity(
    Guid Id,
    Guid CustomerId,
    ActivityType Type,
    ActivityStatus Status,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    string? Summary,
    string? Location,
    Guid? ResponsibleUserId,
    IReadOnlyList<Guid> ContactIds,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? CreatedByUserId,
    Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId,
    Guid? UpdatedByIntegrationId);

/// <summary>Metadata-only shape for the RFC 7396 merge-patch document.</summary>
public sealed record ActivityMergePatch(
    ActivityType? Type,
    ActivityStatus? Status,
    DateTime? StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    string? Summary,
    string? Location,
    Guid? ResponsibleUserId,
    IReadOnlyList<Guid>? ContactIds);
