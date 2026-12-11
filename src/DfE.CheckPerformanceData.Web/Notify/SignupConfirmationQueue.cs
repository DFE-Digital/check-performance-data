using System.Threading.Channels;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Notify;

/// <summary>
/// In-process <see cref="ISignupConfirmationQueue"/> on a bounded <see cref="Channel{T}"/>. A
/// singleton, so the open sign-up form and <see cref="SignupConfirmationBackgroundService"/> share
/// one channel.
///
/// Bounded, because the form is public: a flood must not hold unbounded addresses in memory. When
/// the channel is full, <see cref="TryEnqueue"/> refuses the email at once instead of waiting, so
/// the request time does not change. An email lost on a full queue or a pod restart costs the
/// visitor one more sign-up, because the subscriber and the token are already written.
/// </summary>
public sealed class SignupConfirmationQueue : ISignupConfirmationQueue
{
    public const int DefaultCapacity = 1000;

    private readonly Channel<SignupConfirmationEmail> _channel;

    public SignupConfirmationQueue() : this(DefaultCapacity)
    {
    }

    public SignupConfirmationQueue(int capacity)
    {
        _channel = Channel.CreateBounded<SignupConfirmationEmail>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    /// <summary>The reader that the background service drains.</summary>
    public ChannelReader<SignupConfirmationEmail> Reader => _channel.Reader;

    public bool TryEnqueue(SignupConfirmationEmail email) => _channel.Writer.TryWrite(email);

    /// <summary>Stops new emails, so a draining reader finishes when the channel is empty.</summary>
    public void Complete() => _channel.Writer.TryComplete();
}
