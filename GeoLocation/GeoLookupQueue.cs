using System.Net;
using System.Threading.Channels;

namespace GeoLocation;

/// <summary>
/// Bounded fire-and-forget queue of attempts that still need IP geolocation.
/// Writes never block; when the queue is full the item is dropped (location stays unknown).
/// </summary>
public class GeoLookupQueue
{
    public readonly record struct Item(Guid AttemptId, IPAddress Ip);

    private readonly Channel<Item> _channel =
        Channel.CreateBounded<Item>(new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
        });

    public ChannelReader<Item> Reader => _channel.Reader;

    public void Enqueue(Guid attemptId, IPAddress ip) => _channel.Writer.TryWrite(new Item(attemptId, ip));

    public void Complete() => _channel.Writer.TryComplete();
}
