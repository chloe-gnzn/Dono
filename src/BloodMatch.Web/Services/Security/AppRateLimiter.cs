using System.Collections.Concurrent;

namespace BloodMatch.Web.Services.Security;

/// <summary>
/// Thread-safe sliding-window rate limiter used for auth attempts and blood request creation.
/// </summary>
public sealed class AppRateLimiter
{
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _buckets = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

    public AppRateLimiter(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryConsume(string bucketKey, int maxRequests, TimeSpan window, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        if (maxRequests <= 0 || window <= TimeSpan.Zero)
        {
            return true;
        }

        var now = _timeProvider.GetUtcNow();
        var cutoff = now - window;
        var queue = _buckets.GetOrAdd(bucketKey, _ => new Queue<DateTimeOffset>());

        lock (queue)
        {
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= maxRequests)
            {
                var oldest = queue.Peek();
                retryAfter = oldest + window - now;
                if (retryAfter < TimeSpan.Zero)
                {
                    retryAfter = TimeSpan.Zero;
                }

                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }
}
