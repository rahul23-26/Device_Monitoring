using System.Collections.Concurrent;
using System.Threading.Channels;

namespace EdgeAI.Application.Deployments;

/// <summary>Live campaign/target/health/rollback changes for SSE subscribers. In-process; one API instance per subscriber connection.</summary>
public interface ICampaignEventBus
{
    void Publish(CampaignEvent campaignEvent);

    /// <summary>Subscribes to one campaign (or all when null). Dispose to unsubscribe.</summary>
    CampaignSubscription Subscribe(Guid? campaignId);
}

public sealed class CampaignSubscription(Channel<CampaignEvent> channel, Action onDispose) : IDisposable
{
    public ChannelReader<CampaignEvent> Reader => channel.Reader;

    public void Dispose()
    {
        channel.Writer.TryComplete();
        onDispose();
    }
}

public sealed class CampaignEventBus : ICampaignEventBus
{
    private const int Capacity = 256;
    private readonly ConcurrentDictionary<Guid, (Guid? CampaignId, Channel<CampaignEvent> Channel)> _subscribers = new();

    public int SubscriberCount => _subscribers.Count;

    public void Publish(CampaignEvent campaignEvent)
    {
        ArgumentNullException.ThrowIfNull(campaignEvent);
        foreach (var (_, (campaignId, channel)) in _subscribers)
        {
            if (campaignId is null || campaignId == campaignEvent.CampaignId)
            {
                channel.Writer.TryWrite(campaignEvent); // DropOldest keeps slow consumers from blocking the orchestrator
            }
        }
    }

    public CampaignSubscription Subscribe(Guid? campaignId)
    {
        var key = Guid.NewGuid();
        var channel = Channel.CreateBounded<CampaignEvent>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        _subscribers[key] = (campaignId, channel);
        return new CampaignSubscription(channel, () => _subscribers.TryRemove(key, out _));
    }
}
