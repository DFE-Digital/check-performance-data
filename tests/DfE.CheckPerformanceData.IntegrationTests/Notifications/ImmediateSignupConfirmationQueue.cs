using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A sign-up confirmation queue for tests. It starts the send through the real
/// <see cref="SignupConfirmationSender"/> as soon as an email is queued, and does not wait for it,
/// as the real queue does not. A mailer substitute that returns a completed task has therefore
/// received the call before the request returns, so tests can read the link from it. A test with
/// a real mailer awaits <see cref="DrainAsync"/> before it reads what the send wrote.
/// </summary>
internal sealed class ImmediateSignupConfirmationQueue(
    INotificationMailer mailer, bool accept = true, ISignupConfirmationGate? gate = null)
    : ISignupConfirmationQueue
{
    private readonly SignupConfirmationSender _sender =
        new(mailer, gate ?? new AllowAllGate(), NullLogger<SignupConfirmationSender>.Instance);

    private readonly List<Task> _sends = [];

    // These tests drive the sign-up service on one shared context, so the real gate is left out.
    // SignupConfirmationGateTests covers it against the database.
    private sealed class AllowAllGate : ISignupConfirmationGate
    {
        public Task<bool> IsStillWantedAsync(SignupConfirmationEmail email, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    public List<SignupConfirmationEmail> Queued { get; } = [];

    public Task DrainAsync() => Task.WhenAll(_sends);

    public bool TryEnqueue(SignupConfirmationEmail email)
    {
        if (!accept) return false;
        Queued.Add(email);
        _sends.Add(_sender.SendAsync(email, CancellationToken.None));
        return true;
    }
}
