using System.Threading.RateLimiting;

namespace Ghost.Chat;

public sealed class ChatRateLimits : IDisposable
{
    private readonly PartitionedRateLimiter<string> _conversationsPerIp =
        PartitionedRateLimiter.Create<string, string>(ip => RateLimitPartition.GetFixedWindowLimiter(ip, _ =>
            new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(10) }));

    private readonly PartitionedRateLimiter<string> _messagesPerConnection =
        PartitionedRateLimiter.Create<string, string>(connectionId => RateLimitPartition.GetTokenBucketLimiter(connectionId, _ =>
            new TokenBucketRateLimiterOptions
            {
                TokenLimit = 10,
                TokensPerPeriod = 1,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            }));

    public bool TryCreateConversation(string ip)
    {
        using var lease = _conversationsPerIp.AttemptAcquire(ip);
        return lease.IsAcquired;
    }

    public bool TrySendMessage(string connectionId)
    {
        using var lease = _messagesPerConnection.AttemptAcquire(connectionId);
        return lease.IsAcquired;
    }

    public void Dispose()
    {
        _conversationsPerIp.Dispose();
        _messagesPerConnection.Dispose();
    }
}
