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
        var keys = new[]
        {
            $"auth:{operation}:ip:{remoteIp}",
            normalizedIdentity is null ? null : $"auth:{operation}:identity:{normalizedIdentity}"
        }.Where(key => key is not null).Cast<string>().ToArray();

        var retryAfter = 0;
        foreach (var key in keys)
        {
            var limit = key.Contains(":ip:", StringComparison.Ordinal) ? ipLimit : identityLimit;
            var bucket = cache.GetOrCreate(key, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = Window;
                entry.Size = 1;
                return new Bucket();
            })!;

            lock (bucket)
            {
                if (bucket.Count >= limit)
                {
                    retryAfter = Math.Max(retryAfter, Math.Max(1, (int)Math.Ceiling((bucket.ExpiresAtUtc - DateTime.UtcNow).TotalSeconds)));
                    continue;
                }

                bucket.Count++;
                bucket.ExpiresAtUtc = bucket.ExpiresAtUtc == default ? DateTime.UtcNow.Add(Window) : bucket.ExpiresAtUtc;
            }
        }

        return retryAfter > 0 ? new RateLimitDecision(false, retryAfter) : new RateLimitDecision(true, 0);
    }

    private sealed class Bucket
    {
        public int Count { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
    }
}

public readonly record struct RateLimitDecision(bool Allowed, int RetryAfterSeconds);
