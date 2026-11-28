using Microsoft.Extensions.Caching.Memory;

namespace Dictatia.Api.Identity.Application;

public sealed class AuthRateLimiter(IMemoryCache cache)
{
    private static readonly TimeSpan AdministrativeWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TechnicalWindow = TimeSpan.FromMinutes(1);

    public RateLimitDecision TryConsume(
        string operation,
        string remoteIp,
        string? normalizedIdentity,
        int ipLimit = 30,
        int identityLimit = 5)
        => TryConsumeWindow(
            $"auth:{operation}",
            remoteIp,
            normalizedIdentity,
            AdministrativeWindow,
            ipLimit,
            identityLimit);

    /// <summary>
    /// Administrative management limits use separate buckets for the active
    /// administrator and source IP. The operation name keeps creation,
    /// listing, revocation and deactivation scopes independent.
    /// </summary>
    public RateLimitDecision TryConsumeAdministrative(
        string operation,
        string remoteIp,
        string administratorIdentity)
        => TryConsumeWindow(
            $"admin:{operation}",
            remoteIp,
            administratorIdentity,
            AdministrativeWindow,
            ipLimit: 200,
            identityLimit: 60);

    /// <summary>
    /// Consume the bounded source-IP bucket before looking up a technical
    /// credential. Unknown and malformed credentials must never create a
    /// cache bucket keyed by attacker-controlled key ids.
    /// </summary>
    public RateLimitDecision TryConsumeIntegrationIp(string operation, string remoteIp)
        => TryConsumeWindow(
            $"integration:{operation}",
            remoteIp,
            normalizedIdentity: null,
            TechnicalWindow,
            ipLimit: 120,
            identityLimit: 0);

    /// <summary>
    /// Consume the credential bucket only after the credential has been
    /// resolved successfully. The key id is therefore an existing bounded
    /// resource identifier, never an arbitrary failed token value.
    /// </summary>
    public RateLimitDecision TryConsumeIntegrationCredential(string operation, string credentialKeyId)
    {
        var bucket = GetBucket($"integration:{operation}:credential:{credentialKeyId}", TechnicalWindow);
        lock (bucket)
        {
            return ConsumeIfAvailable([(bucket, 60)], TechnicalWindow);
        }
    }

    /// <summary>
    /// Activity Summary generation has its own bounded in-memory buckets. The
    /// authenticated identity is supplied only after cookie membership or
    /// Bearer permission validation, so rejected principals cannot create
    /// attacker-controlled identity buckets.
    /// </summary>
    public RateLimitDecision TryConsumeActivitySummary(
        string remoteIp,
        string identity,
        int ipLimit = 30,
        int identityLimit = 5,
        TimeSpan? window = null)
        => TryConsumeWindow(
            "activity-summary",
            remoteIp,
            identity,
            window ?? TimeSpan.FromMinutes(1),
            ipLimit,
            identityLimit);

    /// <summary>
    /// Assistant text and voice queries share the same per-identity minute
    /// and hour quotas, in addition to the existing source-IP abuse limit.
    /// The authenticated identity is resolved before this method is called.
    /// </summary>
    public RateLimitDecision TryConsumeAssistantQuery(string remoteIp, string identity)
    {
        var ipBucket = GetBucket($"auth:assistant-query:ip:{remoteIp}", TechnicalWindow);
        var minuteIdentityBucket = GetBucket($"auth:assistant-query:identity:{identity}", TechnicalWindow);
        var hourIdentityBucket = GetBucket($"auth:assistant-query:identity-hour:{identity}", TimeSpan.FromHours(1));

        lock (ipBucket)
        {
            lock (minuteIdentityBucket)
            {
                lock (hourIdentityBucket)
                {
                    return ConsumeIfAvailable(
                    [
                        (ipBucket, 30, TechnicalWindow),
                        (minuteIdentityBucket, 30, TechnicalWindow),
                        (hourIdentityBucket, 600, TimeSpan.FromHours(1))
                    ]);
                }
            }
        }
    }
    public RateLimitDecision TryConsumeAiJobCreation(string remoteIp, string identity) =>
        TryConsumeWindow(
            "ai-job-create",
            remoteIp,
            identity,
            TimeSpan.FromMinutes(1),
            ipLimit: 30,
            identityLimit: 5);

    /// <summary>
    /// Manual AI job retries are bounded per authenticated owner and source IP.
    /// The identity is resolved only after active-membership authorization.
    /// </summary>
    public RateLimitDecision TryConsumeAiJobRetry(string remoteIp, string identity) =>
        TryConsumeWindow(
            "ai-job-retry",
            remoteIp,
            identity,
            TimeSpan.FromMinutes(1),
            ipLimit: 30,
            identityLimit: 5);

    public RateLimitDecision TryConsumeAiProposalCreation(string remoteIp, string identity) =>
        TryConsumeWindow("ai-proposal-create", remoteIp, identity, TimeSpan.FromMinutes(1), ipLimit: 30, identityLimit: 10);

    public RateLimitDecision TryConsumeAiProposalConfirmation(string remoteIp, string identity) =>
        TryConsumeWindow("ai-proposal-confirm", remoteIp, identity, TimeSpan.FromMinutes(1), ipLimit: 30, identityLimit: 5);

    /// <summary>Bounds paid external address lookups by authenticated identity and source IP.</summary>
    public RateLimitDecision TryConsumeAddressSuggestions(string remoteIp, string identity) =>
        TryConsumeWindow("customer-address-suggestions", remoteIp, identity, TechnicalWindow, ipLimit: 60, identityLimit: 20);

    private RateLimitDecision TryConsumeWindow(
        string operation,
        string remoteIp,
        string? normalizedIdentity,
        TimeSpan window,
        int ipLimit,
        int identityLimit)
    {
        var ipBucket = GetBucket($"auth:{operation}:ip:{remoteIp}", window);
        var identityBucket = normalizedIdentity is null
            ? null
            : GetBucket($"auth:{operation}:identity:{normalizedIdentity}", window);

        lock (ipBucket)
        {
            if (identityBucket is null)
            {
                return ConsumeIfAvailable([(ipBucket, ipLimit)], window);
            }

            lock (identityBucket)
            {
                return ConsumeIfAvailable([(ipBucket, ipLimit), (identityBucket, identityLimit)], window);
            }
        }
    }

    private Bucket GetBucket(string key, TimeSpan window) => cache.GetOrCreate(key, entry =>
    {
        entry.AbsoluteExpirationRelativeToNow = window;
        entry.Size = 1;
        return new Bucket();
    })!;

    private static RateLimitDecision ConsumeIfAvailable(
        (Bucket Bucket, int Limit)[] buckets,
        TimeSpan window = default)
    {
        if (window == default)
        {
            window = AdministrativeWindow;
        }

        return ConsumeIfAvailable(buckets.Select(bucket => (bucket.Bucket, bucket.Limit, window)).ToArray());
    }

    private static RateLimitDecision ConsumeIfAvailable(
        (Bucket Bucket, int Limit, TimeSpan Window)[] buckets)
    {
        var now = DateTime.UtcNow;
        var retryAfter = 0;
        foreach (var (bucket, limit, _) in buckets)
        {
            if (bucket.Count >= limit)
            {
                retryAfter = Math.Max(retryAfter, Math.Max(1, (int)Math.Ceiling((bucket.ExpiresAtUtc - now).TotalSeconds)));
            }
        }

        if (retryAfter > 0)
        {
            return new RateLimitDecision(false, retryAfter);
        }

        foreach (var (bucket, _, window) in buckets)
        {
            bucket.Count++;
            bucket.ExpiresAtUtc = bucket.ExpiresAtUtc == default ? now.Add(window) : bucket.ExpiresAtUtc;
        }

        return new RateLimitDecision(true, 0);
    }

    private sealed class Bucket
    {
        public int Count { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
    }
}

public readonly record struct RateLimitDecision(bool Allowed, int RetryAfterSeconds);
