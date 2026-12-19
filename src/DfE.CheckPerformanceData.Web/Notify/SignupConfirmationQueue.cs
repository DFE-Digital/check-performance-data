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
/// the request time does not change. A full queue revokes the new link at once. An email lost in a
/// pod restart leaves its link unmarked as emailed, so after <c>OpenSignupService.UnsentLinkGrace</c>
/// a repeat sign-up sends a fresh link.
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

    /// <summary>
    /// Stops new emails. The reader is cancelled at shutdown too, so emails still queued are
    /// dropped. The person can ask for the link again.
    /// </summary>
    public void Complete() => _channel.Writer.TryComplete();
}
