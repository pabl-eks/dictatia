namespace Dictatia.Api.AIProcessing.Infrastructure;

public sealed class AiJobWorkerOptions
{
    public const string SectionName = "AIProcessing:Worker";

    public bool Enabled { get; set; } = true;
    public int PollIntervalMilliseconds { get; set; } = 1_000;
    public int LeaseDurationSeconds { get; set; } = 120;
    public int LeaseRenewalIntervalMilliseconds { get; set; } = 30_000;
}
