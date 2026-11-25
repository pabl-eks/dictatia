namespace Dictatia.Api.DemoData.Domain;

public sealed class DemoDataSeedRecord
{
    private DemoDataSeedRecord() { }

    public DemoDataSeedRecord(string version, string idempotencyKey, string requestFingerprint,
        Guid seededByUserId, DateTime seededAtUtc, int groupCount, int customerCount,
        int contactCount, int activityCount, int commitmentCount, string activityTypeCountsJson)
    {
        Version = version;
        IdempotencyKey = idempotencyKey;
        RequestFingerprint = requestFingerprint;
        SeededByUserId = seededByUserId;
        SeededAtUtc = DateTime.SpecifyKind(seededAtUtc, DateTimeKind.Utc);
        GroupCount = groupCount;
        CustomerCount = customerCount;
        ContactCount = contactCount;
        ActivityCount = activityCount;
        CommitmentCount = commitmentCount;
        ActivityTypeCountsJson = activityTypeCountsJson;
    }

    public string Version { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public Guid SeededByUserId { get; private set; }
    public DateTime SeededAtUtc { get; private set; }
    public int GroupCount { get; private set; }
    public int CustomerCount { get; private set; }
    public int ContactCount { get; private set; }
    public int ActivityCount { get; private set; }
    public int CommitmentCount { get; private set; }
    public string ActivityTypeCountsJson { get; private set; } = "{}";
}
