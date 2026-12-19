using System.Threading.Channels;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Notify;

/// <summary>
/// In-process <see cref="IPageFollowWelcomeQueue"/> on a bounded <see cref="Channel{T}"/>. A
/// singleton, so the follow request and <see cref="PageFollowWelcomeBackgroundService"/> share one
/// channel. When the channel is full, <see cref="TryEnqueue"/> refuses the welcome at once instead
/// of waiting. A welcome lost to a full queue or a pod restart is not sent again: it is optional.
/// </summary>
public sealed class PageFollowWelcomeQueue : IPageFollowWelcomeQueue
{
    public const int DefaultCapacity = 1000;

    private readonly Channel<PageFollowWelcome> _channel;

    public PageFollowWelcomeQueue() : this(DefaultCapacity)
    {
    }

    public PageFollowWelcomeQueue(int capacity)
    {
        _channel = Channel.CreateBounded<PageFollowWelcome>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    /// <summary>The reader that the background service drains.</summary>
    public ChannelReader<PageFollowWelcome> Reader => _channel.Reader;

    public bool TryEnqueue(PageFollowWelcome welcome) => _channel.Writer.TryWrite(welcome);

    /// <summary>
    /// Stops new welcomes. The reader is cancelled at shutdown too, so welcomes still queued are
    /// dropped. A welcome is optional.
    /// </summary>
    public void Complete() => _channel.Writer.TryComplete();
}
