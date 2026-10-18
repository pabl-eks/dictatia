using Dictatia.Api.Activities.Domain;
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Activities.Application;

public sealed class ActivitySummaryOptions
{
    public const string SectionName = "AI:ActivitySummaries";

    public bool Enabled { get; set; }

    [Range(1, 1000)]
    public int RateLimitPerIp { get; set; } = 30;

    [Range(1, 100)]
    public int RateLimitPerIdentity { get; set; } = 5;

    [Range(1, 3600)]
    public int RateLimitWindowSeconds { get; set; } = 60;
}

public sealed record ActivitySummaryInput(string Notes, ActivityType? ActivityType);

public interface IActivitySummaryGenerator
{
    Task<string?> GenerateAsync(ActivitySummaryInput input, CancellationToken cancellationToken);
}

public sealed class ActivitySummaryGeneratorUnavailableException : Exception { }

public sealed class ActivitySummaryGeneratorTimeoutException : Exception { }

public sealed class ActivitySummaryGeneratorException : Exception { }

public enum ActivitySummaryFailure
{
    None,
    Disabled,
    Unavailable,
    InvalidProviderResponse,
    ProviderFailure,
    Timeout
}

public sealed record ActivitySummaryGenerationResult(
    string? Summary,
    ActivitySummaryFailure Failure,
    Dictionary<string, string[]> Errors)
{
    public static ActivitySummaryGenerationResult Success(string summary) =>
        new(summary, ActivitySummaryFailure.None, new(StringComparer.Ordinal));

    public static ActivitySummaryGenerationResult Validation(Dictionary<string, string[]> errors) =>
        new(null, ActivitySummaryFailure.None, errors);

    public static ActivitySummaryGenerationResult Failed(ActivitySummaryFailure failure) =>
        new(null, failure, new(StringComparer.Ordinal));
}

public sealed class ActivitySummaryService(
    IOptions<ActivitySummaryOptions> options,
    IActivitySummaryGenerator generator)
{
    public const int MaxNotesLength = 20_000;
    public const int MaxSummaryLength = 2_000;

    public async Task<ActivitySummaryGenerationResult> GenerateAsync(
        ActivitySummaryInput input,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (input is null)
            return ActivitySummaryGenerationResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["notes"] = ["notes is required and must not be blank."]
            });

        if (string.IsNullOrWhiteSpace(input.Notes))
            errors["notes"] = ["notes is required and must not be blank."];
        else if (input.Notes.Length > MaxNotesLength)
            errors["notes"] = [$"notes must not exceed {MaxNotesLength} characters."];

        if (input.ActivityType is not null && !Enum.IsDefined(input.ActivityType.Value))
            errors["activityType"] = ["activityType must be VISIT, CALL, EMAIL, MEETING or MESSAGE."];

        if (errors.Count > 0)
            return ActivitySummaryGenerationResult.Validation(errors);

        if (!options.Value.Enabled)
            return ActivitySummaryGenerationResult.Failed(ActivitySummaryFailure.Disabled);

        string? generated;
        try
        {
            generated = await generator.GenerateAsync(input!, cancellationToken);
        }
        catch (ActivitySummaryGeneratorUnavailableException)
        {
            return ActivitySummaryGenerationResult.Failed(ActivitySummaryFailure.Unavailable);
        }
        catch (ActivitySummaryGeneratorTimeoutException)
        {
            return ActivitySummaryGenerationResult.Failed(ActivitySummaryFailure.Timeout);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ActivitySummaryGenerationResult.Failed(ActivitySummaryFailure.Timeout);
        }
        catch (ActivitySummaryGeneratorException)
        {
            return ActivitySummaryGenerationResult.Failed(ActivitySummaryFailure.ProviderFailure);
        }

        var summary = generated?.Trim();
        if (string.IsNullOrWhiteSpace(summary) || summary.Length > MaxSummaryLength)
            return ActivitySummaryGenerationResult.Failed(ActivitySummaryFailure.InvalidProviderResponse);

        return ActivitySummaryGenerationResult.Success(summary);
    }
}

/// <summary>
/// Production's safe default. Slice 1 deliberately does not include a real
/// provider or return fabricated summaries to users.
/// </summary>
public sealed class UnavailableActivitySummaryGenerator : IActivitySummaryGenerator
{
    public Task<string?> GenerateAsync(ActivitySummaryInput input, CancellationToken cancellationToken) =>
        throw new ActivitySummaryGeneratorUnavailableException();
}
