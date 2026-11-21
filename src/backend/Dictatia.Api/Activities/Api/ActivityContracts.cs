using Dictatia.Api.Activities.Domain;
using System.Text.Json.Serialization;

namespace Dictatia.Api.Activities.Api;

public sealed record CreateActivityRequest(
    string? Title,
    ActivityType Type,
    ActivityStatus? Status,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    string? Summary,
    string? Location,
    ActivityCoordinatesRequest? Coordinates,
    Guid? ResponsibleUserId,
    IReadOnlyList<Guid>? ContactIds);

public sealed record Activity(
    Guid Id,
    Guid CustomerId,
    string Title,
    ActivityType Type,
    ActivityStatus Status,
    ActivityCreationOrigin CreationOrigin,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    string? Summary,
    string? Location,
    ActivityCoordinatesResponse? Coordinates,
    Guid? ResponsibleUserId,
    string? ResponsibleUserDisplayName,
    IReadOnlyList<Guid> ContactIds,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? CreatedByUserId,
    Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId,
    Guid? UpdatedByIntegrationId);

/// <summary>Metadata-only shape for the RFC 7396 merge-patch document.</summary>
public sealed record ActivityMergePatch(
    string? Title,
    ActivityType? Type,
    ActivityStatus? Status,
    DateTime? StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    string? Summary,
    string? Location,
    ActivityCoordinatesRequest? Coordinates,
    Guid? ResponsibleUserId,
    IReadOnlyList<Guid>? ContactIds);

public sealed record ActivityCoordinatesRequest
{
    public required decimal Latitude { get; init; }
    public required decimal Longitude { get; init; }
}
public sealed record ActivityCoordinatesResponse(decimal Latitude, decimal Longitude);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ActivitySection
{
    upcoming,
    history
}

public sealed record ActivityTimelineResponse(
    IReadOnlyList<Activity> Items,
    string? NextCursor,
    string TimelineReference,
    bool HasMore,
    DateTime AsOfUtc,
    ActivitySection Section);
