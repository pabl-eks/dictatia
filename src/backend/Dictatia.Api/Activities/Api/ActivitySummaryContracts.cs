using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Activities.Application;

namespace Dictatia.Api.Activities.Api;

public sealed record GenerateActivitySummaryRequest(
    string? Notes,
    ActivityType? ActivityType,
    ActivitySummaryLength? Length);

public sealed record ActivitySummaryProposal(string Summary);

public sealed record ActivitySummaryCapability(bool Available);
