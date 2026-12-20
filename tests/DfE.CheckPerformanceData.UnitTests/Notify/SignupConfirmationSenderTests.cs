using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

/// <summary>
/// What the sender records on the link after each way a confirmation send can end. The record is
/// what lets a repeat request send a fresh link, so every ending but "sent" must write it, and it
/// must be written even when the caller's token has been cancelled.
/// </summary>
public sealed class SignupConfirmationSenderTests
{
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private readonly ISignupConfirmationGate _gate = Substitute.For<ISignupConfirmationGate>();

    public SignupConfirmationSenderTests()
    {
        _gate.IsStillWantedAsync(Arg.Any<SignupConfirmationEmail>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    private SignupConfirmationSender Sut() => new(_mailer, _gate, NullLogger<SignupConfirmationSender>.Instance);

    private static SignupConfirmationEmail Email() => new()
    {
        Kind = SignupConfirmationKind.List, Email = "head@school.test", Title = "News",
        ConfirmUrl = "/notifications/confirm/x", Target = "list news", TokenHash = "hash"
    };

    private void MailerAnswers(DirectSendResult result) =>
        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(result);

    [Fact]
    public async Task ASentEmail_IsRecordedAsSent()
    {
        MailerAnswers(DirectSendResult.Sent);

        await Sut().SendAsync(Email(), CancellationToken.None);

        await _gate.Received(1).RecordSentAsync(Arg.Any<SignupConfirmationEmail>(), CancellationToken.None);
        await _gate.DidNotReceiveWithAnyArgs().RecordNotSentAsync(default!, default);
    }

    [Theory]
    [InlineData(DirectSendResult.NotSent)]
    [InlineData(DirectSendResult.MayHaveGone)]
    [InlineData(DirectSendResult.Mocked)]
    public async Task AnEmailThatIsNotConfirmedSent_IsRecordedAsNotSent(DirectSendResult result)
    {
        MailerAnswers(result);

        await Sut().SendAsync(Email(), CancellationToken.None);

        await _gate.Received(1).RecordNotSentAsync(Arg.Any<SignupConfirmationEmail>(), CancellationToken.None);
        await _gate.DidNotReceiveWithAnyArgs().RecordSentAsync(default!, default);
    }

    [Fact]
    public async Task AFailedSend_IsRecordedAsNotSent_AndRethrown()
    {
        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut().SendAsync(Email(), CancellationToken.None));

        await _gate.Received(1).RecordNotSentAsync(Arg.Any<SignupConfirmationEmail>(), CancellationToken.None);
    }

    // The service is stopping, or the request ended. The email may have gone, so the link is
    // marked failed, and the mark is written with a token that is not cancelled.
    [Fact]
    public async Task ACancelledSend_IsRecordedAsNotSent_WithAnUncancelledToken_AndRethrown()
    {
        using var cts = new CancellationTokenSource();
        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns<Task<DirectSendResult>>(_ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut().SendAsync(Email(), cts.Token));

        await _gate.Received(1).RecordNotSentAsync(Arg.Any<SignupConfirmationEmail>(), CancellationToken.None);
    }

    [Fact]
    public async Task AnEmailThatIsNoLongerWanted_IsNotSent_AndNothingIsRecorded()
    {
        _gate.IsStillWantedAsync(Arg.Any<SignupConfirmationEmail>(), Arg.Any<CancellationToken>()).Returns(false);

        await Sut().SendAsync(Email(), CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendListConfirmationAsync(default!, default!, default!, default, default);
        await _gate.DidNotReceiveWithAnyArgs().RecordSentAsync(default!, default);
        await _gate.DidNotReceiveWithAnyArgs().RecordNotSentAsync(default!, default);
    }
}
