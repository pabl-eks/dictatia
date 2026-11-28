using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Infrastructure;

public sealed class AiJobProviderOptions
{
    public const string SectionName = "AIProcessing:Provider";

    public string Name { get; set; } = "Fake";
    public string ApiKey { get; set; } = string.Empty;
    public string TranscriptionModel { get; set; } = "gpt-transcribe";
    public string ExtractionModel { get; set; } = "gpt-6-luna";
    public string? ReasoningEffort { get; set; } = "none";
    public int TimeoutSeconds { get; set; } = 180;
    public long MaxAudioBytes { get; set; } = 25_000_000;
    public int MaxOutputTokens { get; set; } = 15_000;
    public int AssistantQueryMaxOutputTokens { get; set; } = 2_048;
}

public sealed class AiJobProviderOptionsValidator : IValidateOptions<AiJobProviderOptions>
{
    public ValidateOptionsResult Validate(string? name, AiJobProviderOptions options)
    {
        var failures = new List<string>();
        var provider = options.Name?.Trim();
        if (!string.Equals(provider, "Fake", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(provider, "OpenAI", StringComparison.OrdinalIgnoreCase))
            failures.Add("AIProcessing:Provider:Name must be Fake or OpenAI.");

        if (options.TimeoutSeconds is < 1 or > 600)
            failures.Add("AIProcessing:Provider:TimeoutSeconds must be between 1 and 600.");

        if (options.MaxAudioBytes is < 1 or > 25_000_000)
            failures.Add("AIProcessing:Provider:MaxAudioBytes must be between 1 and 25000000.");

        if (options.MaxOutputTokens is < 256 or > 15_000)
            failures.Add("AIProcessing:Provider:MaxOutputTokens must be between 256 and 15000.");

        if (options.AssistantQueryMaxOutputTokens is < 512 or > 15_000)
            failures.Add("AIProcessing:Provider:AssistantQueryMaxOutputTokens must be between 512 and 15000.");

        if (!string.IsNullOrWhiteSpace(options.ReasoningEffort) &&
            options.ReasoningEffort is not ("none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max"))
            failures.Add("AIProcessing:Provider:ReasoningEffort must be empty or one of none, minimal, low, medium, high, xhigh, max.");

        if (string.Equals(provider, "OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(options.ApiKey))
                failures.Add("AIProcessing:Provider:ApiKey is required when OpenAI is selected.");
            if (string.IsNullOrWhiteSpace(options.TranscriptionModel) || options.TranscriptionModel.Length > 128)
                failures.Add("AIProcessing:Provider:TranscriptionModel must contain between 1 and 128 characters.");
            if (string.IsNullOrWhiteSpace(options.ExtractionModel) || options.ExtractionModel.Length > 128)
                failures.Add("AIProcessing:Provider:ExtractionModel must contain between 1 and 128 characters.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
