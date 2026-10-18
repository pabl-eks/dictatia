using Dictatia.Api.Activities.Domain;
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Activities.Application;

public sealed class ActivitySummaryOptions
{
    public const string SectionName = "AI:ActivitySummaries";

    public bool Enabled { get; set; }

    public string Provider { get; set; } = "OpenAI";

    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    public string Model { get; set; } = "gpt-4.1-mini";

    public string ApiKey { get; set; } = string.Empty;

    [Range(1, 120)]
    public int TimeoutSeconds { get; set; } = 30;

    [Range(1, 2_000)]
    public int MaxOutputTokens { get; set; } = 600;

    [Range(1, 32)]
    public int MaxConcurrentRequests { get; set; } = 2;

    [Range(1, 1000)]
    public int RateLimitPerIp { get; set; } = 30;

    [Range(1, 100)]
    public int RateLimitPerIdentity { get; set; } = 5;

    [Range(1, 3600)]
    public int RateLimitWindowSeconds { get; set; } = 60;
}

public sealed class ActivitySummaryOptionsValidator : IValidateOptions<ActivitySummaryOptions>
{
    public ValidateOptionsResult Validate(string? name, ActivitySummaryOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        var failures = new List<string>();
        if (!string.Equals(options.Provider, "OpenAI", StringComparison.OrdinalIgnoreCase))
            failures.Add("AI:ActivitySummaries:Provider must be OpenAI.");

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("AI:ActivitySummaries:BaseUrl must be an absolute HTTPS URL.");
        }

        if (string.IsNullOrWhiteSpace(options.Model))
            failures.Add("AI:ActivitySummaries:Model is required.");

        if (string.IsNullOrWhiteSpace(options.ApiKey))
            failures.Add("AI:ActivitySummaries:ApiKey is required when activity summaries are enabled.");

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}

public sealed record ActivitySummaryInput(
    string Notes,
    ActivityType? ActivityType,
    ActivitySummaryLength Length = ActivitySummaryLength.MEDIUM);

public enum ActivitySummaryLength
{
    SHORT,
    MEDIUM,
    LONG
}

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

        if (!Enum.IsDefined(input.Length))
            errors["length"] = ["length must be SHORT, MEDIUM or LONG."];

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
/// Production's safe default when AI is disabled. It never fabricates a
/// summary; the configured provider adapter is selected only after opt-in.
/// </summary>
public sealed class UnavailableActivitySummaryGenerator : IActivitySummaryGenerator
{
    public Task<string?> GenerateAsync(ActivitySummaryInput input, CancellationToken cancellationToken) =>
        throw new ActivitySummaryGeneratorUnavailableException();
}
