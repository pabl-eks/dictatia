using Microsoft.Extensions.Caching.Memory;

namespace Dictatia.Api.Identity.Application;

public sealed class AuthRateLimiter(IMemoryCache cache)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public RateLimitDecision TryConsume(
        string operation,
        string remoteIp,
        string? normalizedIdentity,
        int ipLimit = 30,
        int identityLimit = 5)
    {
        var ipBucket = GetBucket($"auth:{operation}:ip:{remoteIp}");
        var identityBucket = normalizedIdentity is null
            ? null
            : GetBucket($"auth:{operation}:identity:{normalizedIdentity}");

        lock (ipBucket)
        {
            if (identityBucket is null)
            {
                return ConsumeIfAvailable([(ipBucket, ipLimit)]);
            }

            lock (identityBucket)
            {
                return ConsumeIfAvailable([(ipBucket, ipLimit), (identityBucket, identityLimit)]);
            }
        }
    }

    private Bucket GetBucket(string key) => cache.GetOrCreate(key, entry =>
    {
        entry.AbsoluteExpirationRelativeToNow = Window;
        entry.Size = 1;
        return new Bucket();
    })!;

    private static RateLimitDecision ConsumeIfAvailable((Bucket Bucket, int Limit)[] buckets)
    {
        var retryAfter = 0;
        foreach (var (bucket, limit) in buckets)
        {
            if (bucket.Count >= limit)
            {
                retryAfter = Math.Max(retryAfter, Math.Max(1, (int)Math.Ceiling((bucket.ExpiresAtUtc - DateTime.UtcNow).TotalSeconds)));
            }
        }

        if (retryAfter > 0)
        {
            return new RateLimitDecision(false, retryAfter);
        }

        var expiresAtUtc = DateTime.UtcNow.Add(Window);
        foreach (var (bucket, _) in buckets)
        {
            bucket.Count++;
            bucket.ExpiresAtUtc = bucket.ExpiresAtUtc == default ? expiresAtUtc : bucket.ExpiresAtUtc;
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
