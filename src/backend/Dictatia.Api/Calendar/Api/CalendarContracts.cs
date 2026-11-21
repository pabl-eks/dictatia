using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Domain;

namespace Dictatia.Api.Calendar.Api;

public sealed record CalendarActivityList(
    IReadOnlyList<CalendarActivityItem> Items,
    string? NextCursor,
    bool HasMore);

public sealed record CalendarActivityItem(
    Guid Id,
    Guid CustomerId,
    string Title,
    ActivityType Type,
    ActivityStatus Status,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    Guid? ResponsibleUserId,
    string? ResponsibleUserDisplayName);

public sealed record CalendarCommitmentList(
    IReadOnlyList<CalendarCommitmentItem> Items,
    string? NextCursor,
    bool HasMore);

public sealed record CalendarCommitmentItem(
    Guid Id,
    Guid? CustomerId,
    string Description,
    CommitmentCategory Category,
    CommitmentStatus Status,
    DateOnly DueDate,
    Guid AssignedUserId,
    string? AssignedUserDisplayName);
