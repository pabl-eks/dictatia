using Dictatia.Api.Activities.Domain;

namespace Dictatia.Api.Activities.Api;

public sealed record GenerateActivitySummaryRequest(string? Notes, ActivityType? ActivityType);

public sealed record ActivitySummaryProposal(string Summary);
