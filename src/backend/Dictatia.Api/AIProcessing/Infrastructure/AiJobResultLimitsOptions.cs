namespace Dictatia.Api.AIProcessing.Infrastructure;

public sealed class AiJobResultLimitsOptions
{
    public const string SectionName = "AIProcessing:ResultLimits";

    public int MaxTranscriptBytesPerClip { get; set; } = 65_536;
    public int MaxTotalTranscriptBytes { get; set; } = 524_288;
    public int MaxExtractionBytes { get; set; } = 262_144;
    public int MaxPersistedResultBytes { get; set; } = 1_048_576;
    public double MaxSourceDurationSeconds { get; set; } = 600;
}
