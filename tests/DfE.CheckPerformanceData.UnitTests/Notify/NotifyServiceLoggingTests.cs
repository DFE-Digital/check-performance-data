using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Notify error text can repeat the address the email was sent to, and the application log has a
// wider audience than the email log. Whatever the journey sender logs, the address must not appear
// in the message and must not ride along on an attached exception.
public sealed class NotifyServiceLoggingTests
{
    private const string Address = "head.teacher@school.example";

    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly RecordingLogger<NotifyService> _logger = new();

    private NotifyService Sut() =>
        new(_client,
            Options.Create(new NotifySettings
            {
                ApiKey = "key",
                SubmissionNotificationTemplateId = "sub-template",
                DlqThresholdTemplateId = "dlq-template"
            }),
            _logger, Substitute.For<IEmailLog>());

    private void ClientThrows(Exception ex) =>
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(ex);

    private void AssertNothingLoggedHoldsTheAddress()
    {
        Assert.NotEmpty(_logger.Entries);
        foreach (var entry in _logger.Entries)
        {
            Assert.DoesNotContain(Address, entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(entry.Exception);
        }
    }

    [Fact]
    public async Task SendNotificationsAsync_AFailure_IsLoggedWithoutTheAddress()
    {
        ClientThrows(new InvalidOperationException($"Status code 400. bad address {Address}"));

        await Sut().SendNotificationsAsync(
            "REF001", "1 March", [Address], NotificationType.SubmissionConfirmed,
            new EmailSubstitutions("KS4 June", "Pupil", ""));

        AssertNothingLoggedHoldsTheAddress();
        Assert.Contains(_logger.Entries, e => e.Message.Contains(nameof(InvalidOperationException)));
    }

    [Fact]
    public async Task SendDlqThresholdEmailAsync_IsLoggedWithoutTheAddress_WhetherItWorksOrFails()
    {
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new NotifySendResult { Id = "message-1" });
        await Sut().SendDlqThresholdEmailAsync(Address, 12, 10);

        ClientThrows(new InvalidOperationException($"could not reach {Address}"));
        await Sut().SendDlqThresholdEmailAsync(Address, 12, 10);

        AssertNothingLoggedHoldsTheAddress();
    }

    [Fact]
    public async Task ResendAsync_AFailure_IsLoggedWithoutTheAddress()
    {
        ClientThrows(new InvalidOperationException($"Status code 400. bad address {Address}"));

        await Sut().ResendAsync(Address, "SubmissionConfirmed", new Dictionary<string, string?>
        {
            ["ref number"] = "REF001"
        });

        AssertNothingLoggedHoldsTheAddress();
        Assert.Contains(_logger.Entries, e => e.Message.Contains(nameof(InvalidOperationException)));
    }
}
