using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Notify error text can repeat the address the email was sent to. Whatever the mailer logs, the
// address must not appear in the message and must not ride along on an attached exception.
public sealed class NotificationMailerLoggingTests
{
    private const string Address = "someone@example.test";

    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly RecordingLogger<NotificationMailer> _logger = new();

    private NotificationMailer Sut()
    {
        var templateId = Guid.NewGuid().ToString();
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(_client, null, false, null, templateId, null));
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.Configuration,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "Live", ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));
        var templates = Substitute.For<IEmailTemplateService>();
        templates.RenderPublishedAsync(
                Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
        var settings = new NotifySettings
        {
            ApiKey = "key", GenericEmailTemplateId = templateId, ListSignupConfirmTemplateId = templateId
        };
        return new NotificationMailer(
            runtime, Options.Create(settings), templates, Substitute.For<IEmailLog>(), _logger);
    }

    private void ClientThrows(Exception ex) =>
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw ex);

    private void AssertNothingLoggedHoldsTheAddress()
    {
        Assert.NotEmpty(_logger.Entries);
        foreach (var entry in _logger.Entries)
        {
            Assert.DoesNotContain(Address, entry.Message);
            Assert.Null(entry.Exception);
        }
    }

    [Fact]
    public async Task SendRenderedAsync_AnUnexpectedException_IsLoggedWithoutTheAddress()
    {
        ClientThrows(new InvalidOperationException($"could not reach {Address}"));

        var outcome = await Sut().SendRenderedAsync(Address, "Subject", "Body", null, "ref-1");

        Assert.False(outcome.Succeeded);
        AssertNothingLoggedHoldsTheAddress();
        Assert.Contains(_logger.Entries, e => e.Message.Contains(nameof(InvalidOperationException)));
    }

    [Fact]
    public async Task SendRenderedAsync_ANotifyClientException_IsLoggedWithoutTheAddress()
    {
        ClientThrows(new global::Notify.Exceptions.NotifyClientException(
            $"Status code 400. Error: bad address {Address}"));

        var outcome = await Sut().SendRenderedAsync(Address, "Subject", "Body", null, "ref-1");

        Assert.False(outcome.Succeeded);
        AssertNothingLoggedHoldsTheAddress();
    }

    [Fact]
    public async Task SendListConfirmationAsync_AnException_IsLoggedWithoutTheAddress()
    {
        ClientThrows(new InvalidOperationException($"could not reach {Address}"));

        var sent = await Sut().SendListConfirmationAsync(Address, "Weekly digest", "/confirm");

        Assert.Equal(DirectSendResult.MayHaveGone, sent);
        AssertNothingLoggedHoldsTheAddress();
    }
}
