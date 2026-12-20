using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Every email the module tries to send leaves exactly one row in the email log, whatever happened
// to it: sent, deliberately not sent (and why), or failed (and the error). These pin the row each
// path writes; NotificationMailerTests pins what reaches Notify.
public sealed class NotificationMailerEmailLogTests
{
    private const string LinkBase = "https://cpd.example.gov.uk/";
    private static readonly string TemplateId = Guid.NewGuid().ToString();
    private static readonly string ListTemplateId = Guid.NewGuid().ToString();

    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly IEmailTemplateService _templates = Substitute.For<IEmailTemplateService>();
    private readonly IEmailLog _log = Substitute.For<IEmailLog>();
    private readonly List<EmailLogRecord> _rows = [];

    public NotificationMailerEmailLogTests()
    {
        _templates.RenderPublishedAsync(
                Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
        _log.RecordAsync(Arg.Do<EmailLogRecord>(r => _rows.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
    }

    private NotificationMailer Sut(
        bool mocked = false, NotifyMockReason? mockReason = null, string? listTemplateId = null,
        ValueSource keySource = ValueSource.Configuration)
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.Live, KeySource: keySource, KeyName: null, KeyLast4: null,
            TemplateId: TemplateId, TemplateIdSource: keySource,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "Live", ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));
        _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(_client, null, mocked, mockReason, TemplateId, null));
        var settings = new NotifySettings
        {
            ApiKey = "key",
            GenericEmailTemplateId = TemplateId,
            ListSignupConfirmTemplateId = listTemplateId ?? ListTemplateId,
            LinkBaseUrl = LinkBase
        };
        return new NotificationMailer(
            _runtime, Options.Create(settings), _templates, _log, Substitute.For<ILogger<NotificationMailer>>());
    }

    private void ClientReturns(string id = "msg-1") =>
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new NotifySendResult { Id = id });

    private void ClientThrows(Exception ex) =>
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw ex);

    private void PublishedTemplate(IReadOnlyList<string>? rejectedLinks = null) =>
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate
            {
                Subject = "Confirm your list", Body = "Confirm here", RejectedLinks = rejectedLinks ?? []
            });

    // --- The generic template ---

    [Fact]
    public async Task Generic_Sent_RecordsOneSentRowWithEverythingThatWasSent()
    {
        ClientReturns("message-abc");

        await Sut().SendRenderedAsync("alice@example.org", "Page changed", "Body text", "/unsubscribe/x", "ref-1");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogSource.Module, row.Source);
        Assert.Equal("Generic", row.TemplateKey);
        Assert.Equal("alice@example.org", row.Recipient);
        Assert.Equal("Page changed", row.Subject);
        Assert.Equal(TemplateId, row.TemplateId);
        Assert.Equal("Page changed", row.Personalisation["subject"]);
        Assert.Equal("Body text", row.Personalisation["body"]);
        Assert.Equal("ref-1", row.ClientReference);
        Assert.Equal("https://cpd.example.gov.uk/unsubscribe/x", row.UnsubscribeUrl);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Null(row.OutcomeDetail);
        Assert.Equal("message-abc", row.NotifyMessageId);
    }

    [Fact]
    public async Task Generic_MockedChannel_RecordsNotSentWithTheReasonInWords()
    {
        ClientReturns("fake-id");

        await Sut(mocked: true, mockReason: NotifyMockReason.SendingOff)
            .SendRenderedAsync("alice@example.org", "s", "b", null, null);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal("Email sending is turned off.", row.OutcomeDetail);
        Assert.Null(row.NotifyMessageId);
        Assert.Null(row.UnsubscribeUrl);
    }

    [Fact]
    public async Task Generic_NotifyRejectsTheSend_RecordsFailedWithNotifysMessage()
    {
        ClientThrows(new global::Notify.Exceptions.NotifyClientException("Status code 400. ValidationError: bad"));

        await Sut().SendRenderedAsync("alice@example.org", "s", "b", null, null);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("Status code 400. ValidationError: bad", row.OutcomeDetail);
        Assert.Null(row.NotifyMessageId);
    }

    [Fact]
    public async Task Generic_TeamOnlyKeyRefusesTheAddress_RecordsWhyInWords()
    {
        ClientThrows(new global::Notify.Exceptions.NotifyClientException(
            "Status code 400. Error: {\"errors\":[{\"error\":\"BadRequestError\",\"message\":\"Can\u2019t send to this recipient using a team-only API key\"}],\"status_code\":400} , Exception: Status code 400."));

        await Sut().SendRenderedAsync("alice@example.org", "s", "b", null, null);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.StartsWith("GOV.UK Notify will not send to this address with a team-only API key.", row.OutcomeDetail);
    }

    [Fact]
    public async Task Generic_RejectedKey_RecordsFailedWithoutTheExceptionText()
    {
        ClientThrows(new AggregateException(
            new global::Notify.Exceptions.NotifyAuthException("Invalid secret or serviceId")));

        await Sut().SendRenderedAsync("alice@example.org", "s", "b", null, null);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("GOV.UK Notify rejected the API key.", row.OutcomeDetail);
    }

    [Fact]
    public async Task Generic_UnexpectedError_RecordsFailedWithTheErrorMessage()
    {
        ClientThrows(new HttpRequestException("connection reset"));

        await Sut().SendRenderedAsync("alice@example.org", "s", "b", null, null);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("connection reset", row.OutcomeDetail);
    }

    // An exception message can hold the address the send was for. Neither the log row nor the
    // outcome handed to the caller may keep it, and what is left must still say what went wrong.
    [Fact]
    public async Task Generic_UnexpectedErrorNamingTheAddress_KeepsTheAddressOutOfTheRowAndTheOutcome()
    {
        ClientThrows(new HttpRequestException("connection reset while sending to bob.smith@school.example.org"));

        var outcome = await Sut().SendRenderedAsync("alice@example.org", "s", "b", null, null);

        var row = Assert.Single(_rows);
        Assert.DoesNotContain("bob.smith@school.example.org", row.OutcomeDetail);
        Assert.Contains("connection reset while sending to", row.OutcomeDetail);
        Assert.DoesNotContain("bob.smith@school.example.org", outcome.Error);
        Assert.Contains("connection reset while sending to", outcome.Error);
        Assert.True(outcome.Retryable);
    }

    [Fact]
    public async Task Generic_ALogThatThrows_NeverBreaksTheSend()
    {
        ClientReturns("message-abc");
        _log.RecordAsync(Arg.Any<EmailLogRecord>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));

        var outcome = await Sut().SendRenderedAsync("alice@example.org", "s", "b", null, null);

        Assert.True(outcome.Succeeded);
        Assert.Equal("message-abc", outcome.MessageId);
    }

    // --- The list confirmation ---

    [Fact]
    public async Task ListConfirmation_PublishedTemplate_RecordsOnlyTheGenericRow()
    {
        PublishedTemplate();
        ClientReturns();

        await Sut().SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        var row = Assert.Single(_rows);
        Assert.Equal("Generic", row.TemplateKey);
        Assert.Equal("Confirm your list", row.Subject);
        Assert.Equal("list-signup-confirmation", row.ClientReference);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
    }

    [Fact]
    public async Task ListConfirmation_RejectedLink_RecordsNotSentNamingTheLink()
    {
        PublishedTemplate(rejectedLinks: ["http://evil.example/"]);

        await Sut().SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        var row = Assert.Single(_rows);
        Assert.Equal("ListSignupConfirmation", row.TemplateKey);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Contains("http://evil.example/", row.OutcomeDetail);
        Assert.Equal("Weekly digest", row.Personalisation["list name"]);
        Assert.Equal("https://cpd.example.gov.uk/confirm/abc", row.Personalisation["confirm url"]);
    }

    [Fact]
    public async Task ListConfirmationFallback_Sent_RecordsTheInterimTemplateAndPersonalisation()
    {
        ClientReturns("message-xyz");

        await Sut().SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogSource.Module, row.Source);
        Assert.Equal("ListSignupConfirmation", row.TemplateKey);
        Assert.Equal("Mailing list confirmation", row.Subject);
        Assert.Equal(ListTemplateId, row.TemplateId);
        Assert.Equal("Weekly digest", row.Personalisation["list name"]);
        Assert.Equal("https://cpd.example.gov.uk/confirm/abc", row.Personalisation["confirm url"]);
        Assert.Equal("list-signup-confirmation", row.ClientReference);
        Assert.Null(row.UnsubscribeUrl);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Equal("message-xyz", row.NotifyMessageId);
    }

    // An administrator types the list name. On the interim template it goes into a Markdown body,
    // so a name such as "[Click](https://evil.test)" must reach Notify escaped. The log keeps the
    // name as typed, because a resend rebuilds the email from it.
    private const string MarkdownListName = "[Click](https://evil.test)";

    [Fact]
    public async Task ListConfirmationFallback_SendsTheListNameEscaped_AndLogsItAsTyped()
    {
        ClientReturns();

        await Sut().SendListConfirmationAsync("alice@example.org", MarkdownListName, "/confirm/abc");

        await _client.Received(1).SendEmailAsync(
            "alice@example.org", ListTemplateId,
            Arg.Is<Dictionary<string, object>>(p =>
                (string)p["list name"] == NotifyMarkdownEscaper.Escape(MarkdownListName)),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
        Assert.Equal(MarkdownListName, Assert.Single(_rows).Personalisation["list name"]);
    }

    [Fact]
    public async Task ResendListConfirmation_Fallback_SendsTheStoredListNameEscaped_AndLogsItAsTyped()
    {
        ClientReturns();
        var stored = new Dictionary<string, string?>
        {
            ["list name"] = MarkdownListName,
            ["confirm url"] = "https://cpd.example.gov.uk/confirm/new"
        };

        await Sut().ResendListConfirmationAsync("alice@example.org", stored);

        await _client.Received(1).SendEmailAsync(
            "alice@example.org", ListTemplateId,
            Arg.Is<Dictionary<string, object>>(p =>
                (string)p["list name"] == NotifyMarkdownEscaper.Escape(MarkdownListName)),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
        Assert.Equal(MarkdownListName, Assert.Single(_rows).Personalisation["list name"]);
    }

    [Fact]
    public async Task ListConfirmationFallback_NoTemplateId_RecordsNotSentNamingTheSetting()
    {
        await Sut(listTemplateId: " ").SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Contains("Notify:ListSignupConfirmTemplateId", row.OutcomeDetail);
        Assert.Null(row.TemplateId);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default!);
    }

    [Fact]
    public async Task ListConfirmationFallback_MockedChannel_RecordsNotSentWithTheReasonInWords()
    {
        ClientReturns("fake-id");

        await Sut(mocked: true, mockReason: NotifyMockReason.NoKey)
            .SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal("There is no GOV.UK Notify API key.", row.OutcomeDetail);
        Assert.Null(row.NotifyMessageId);
    }

    [Fact]
    public async Task ListConfirmationFallback_ClientThrows_RecordsFailed()
    {
        ClientThrows(new InvalidOperationException("boom"));

        await Sut().SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("boom", row.OutcomeDetail);
    }

    [Fact]
    public async Task ListConfirmationFallback_ALogThatThrows_NeverBreaksTheSend()
    {
        ClientReturns();
        _log.RecordAsync(Arg.Any<EmailLogRecord>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));

        var result = await Sut().SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.Equal(DirectSendResult.Sent, result);
    }

    // --- Resending from the email log ---

    private static readonly IReadOnlyDictionary<string, string?> StoredListValues = new Dictionary<string, string?>
    {
        ["list name"] = "Weekly digest",
        ["confirm url"] = "https://cpd.example.gov.uk/confirm/abc"
    };

    [Fact]
    public async Task Generic_AnAbsoluteUnsubscribeUrl_IsKeptAsItIs()
    {
        // What a resend passes back in: the stored url, already made absolute by the first send.
        ClientReturns();

        await Sut().SendRenderedAsync(
            "alice@example.org", "Page changed", "Body text", "https://cpd.example.gov.uk/unsubscribe/x", "ref-1");

        Assert.Equal("https://cpd.example.gov.uk/unsubscribe/x", Assert.Single(_rows).UnsubscribeUrl);
    }

    private static readonly Dictionary<string, string?> StoredFollowValues = new()
    {
        ["PageTitle"] = "Check your data",
        ["ConfirmUrl"] = "https://cpd.example.gov.uk/notifications/confirm/abc"
    };

    private void PublishedFollowTemplate() =>
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowConfirmationKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm", Body = "Confirm here", RejectedLinks = [] });

    [Fact]
    public async Task ResendPageFollowConfirmation_Sent_RendersFromStoredValuesAndRecordsARow()
    {
        ClientReturns("message-f1");
        PublishedFollowTemplate();

        var result = await Sut().ResendPageFollowConfirmationAsync("alice@example.org", StoredFollowValues);

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        Assert.Equal("message-f1", result.NotifyMessageId);
        await _templates.Received(1).RenderPublishedAsync(
            EmailTemplateCatalogue.PageFollowConfirmationKey,
            Arg.Is<IReadOnlyDictionary<string, string?>>(v =>
                v["PageTitle"] == "Check your data"
                && v["ConfirmUrl"] == "https://cpd.example.gov.uk/notifications/confirm/abc"),
            Arg.Any<CancellationToken>());
        Assert.Equal(EmailLogOutcome.Sent, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendPageFollowConfirmation_NothingPublished_IsNotSentWithTheReason()
    {
        var result = await Sut().ResendPageFollowConfirmationAsync("alice@example.org", StoredFollowValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Contains("No page follow confirmation template is published", result.Detail);
        Assert.Equal(EmailLogOutcome.NotSent, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendPageFollowConfirmation_ClientThrows_IsFailed()
    {
        PublishedFollowTemplate();
        ClientThrows(new InvalidOperationException("boom"));

        var result = await Sut().ResendPageFollowConfirmationAsync("alice@example.org", StoredFollowValues);

        Assert.Equal(EmailLogOutcome.Failed, result.Outcome);
        Assert.Equal(EmailLogOutcome.Failed, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendPageFollowConfirmation_MockedChannel_IsNotSent()
    {
        ClientReturns();
        PublishedFollowTemplate();

        var result = await Sut(mocked: true, mockReason: NotifyMockReason.SendingOff)
            .ResendPageFollowConfirmationAsync("alice@example.org", StoredFollowValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
    }

    private static readonly Dictionary<string, string?> StoredWelcomeValues = new()
    {
        ["PageTitle"] = "Check your data",
        ["PageUrl"] = "https://cpd.example.gov.uk/guidance/ks4",
        ["UnsubscribeUrl"] = "https://cpd.example.gov.uk/notifications/unsubscribe/abc"
    };

    private void PublishedWelcomeTemplate() =>
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Following", Body = "You follow this page", RejectedLinks = [] });

    [Fact]
    public async Task PageFollowWelcome_NothingPublished_RecordsANotSentRowWithTheReason()
    {
        var sent = await Sut().SendPageFollowWelcomeAsync(
            "alice@example.org", "Check your data", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, sent);
        var row = Assert.Single(_rows);
        Assert.Equal("PageFollowWelcome", row.TemplateKey);
        Assert.Equal("Page follow welcome", row.Subject);
        Assert.Equal("alice@example.org", row.Recipient);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Contains("No page follow welcome template is published", row.OutcomeDetail);
        Assert.Equal("Check your data", row.Personalisation["PageTitle"]);
        Assert.Equal("https://cpd.example.gov.uk/guidance/ks4", row.Personalisation["PageUrl"]);
        Assert.Equal("https://cpd.example.gov.uk/notifications/unsubscribe/abc", row.Personalisation["UnsubscribeUrl"]);
    }

    // The welcome service skips the email while sending is off and mints no link. The skip still
    // leaves a row, as the sign-up confirmation does on a mocked channel, so an administrator can
    // see that the welcome was due and why it did not go.
    [Fact]
    public async Task LogPageFollowWelcomeNotSent_RecordsANotSentRowWithTheReasonAndNoLiveLink()
    {
        await Sut().LogPageFollowWelcomeNotSentAsync(
            "alice@example.org", "Check your data", "guidance/ks4", NotifyMockReason.SendingOff);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogSource.Module, row.Source);
        Assert.Equal("PageFollowWelcome", row.TemplateKey);
        Assert.Equal("Page follow welcome", row.Subject);
        Assert.Equal("alice@example.org", row.Recipient);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal(NotifyMockReasonSentence.For(NotifyMockReason.SendingOff), row.OutcomeDetail);
        Assert.Null(row.NotifyMessageId);
        Assert.Equal("Check your data", row.Personalisation["PageTitle"]);
        Assert.Equal("https://cpd.example.gov.uk/guidance/ks4", row.Personalisation["PageUrl"]);
        Assert.Contains(EmailLinkRedaction.Marker, row.Personalisation["UnsubscribeUrl"]?.ToString());
        Assert.Contains(EmailLinkRedaction.Marker, row.UnsubscribeUrl);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(
            default!, default!, default!, default, default, default, default);
    }

    [Fact]
    public async Task PageFollowWelcome_ALinkThatIsNotAllowed_RecordsANotSentRowNamingTheLink()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "s", Body = "b", RejectedLinks = ["https://elsewhere.example/"] });

        var sent = await Sut().SendPageFollowWelcomeAsync(
            "alice@example.org", "Check your data", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, sent);
        var row = Assert.Single(_rows);
        Assert.Equal("PageFollowWelcome", row.TemplateKey);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Contains("https://elsewhere.example/", row.OutcomeDetail);
    }

    [Fact]
    public async Task ResendPageFollowWelcome_Sent_RendersFromStoredValuesAndRecordsARow()
    {
        ClientReturns("message-w1");
        PublishedWelcomeTemplate();

        var result = await Sut().ResendPageFollowWelcomeAsync("alice@example.org", StoredWelcomeValues);

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        Assert.Equal("message-w1", result.NotifyMessageId);
        await _templates.Received(1).RenderPublishedAsync(
            EmailTemplateCatalogue.PageFollowWelcomeKey,
            Arg.Is<IReadOnlyDictionary<string, string?>>(v =>
                v["PageTitle"] == "Check your data"
                && v["PageUrl"] == "https://cpd.example.gov.uk/guidance/ks4"
                && v["UnsubscribeUrl"] == "https://cpd.example.gov.uk/notifications/unsubscribe/abc"),
            Arg.Any<CancellationToken>());
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Equal("https://cpd.example.gov.uk/notifications/unsubscribe/abc", row.UnsubscribeUrl);
    }

    [Fact]
    public async Task ResendPageFollowWelcome_NothingPublished_IsNotSentWithTheReason()
    {
        var result = await Sut().ResendPageFollowWelcomeAsync("alice@example.org", StoredWelcomeValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Contains("No page follow welcome template is published", result.Detail);
        Assert.Equal(EmailLogOutcome.NotSent, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendPageFollowWelcome_ClientThrows_IsFailed()
    {
        PublishedWelcomeTemplate();
        ClientThrows(new InvalidOperationException("boom"));

        var result = await Sut().ResendPageFollowWelcomeAsync("alice@example.org", StoredWelcomeValues);

        Assert.Equal(EmailLogOutcome.Failed, result.Outcome);
        Assert.Equal(EmailLogOutcome.Failed, Assert.Single(_rows).Outcome);
    }

    // An email that went is reported as Sent even when its log row cannot be written. The email log
    // resender relies on this: an exception that reaches it means nothing was sent, so it revokes the
    // fresh links. A resend that went must never throw.
    [Theory]
    [InlineData("list")]
    [InlineData("follow")]
    [InlineData("welcome")]
    public async Task AResendThatWent_IsSent_EvenWhenTheLogCannotBeWritten(string kind)
    {
        ClientReturns("message-went");
        PublishedFollowTemplate();
        PublishedWelcomeTemplate();
        _log.RecordAsync(Arg.Any<EmailLogRecord>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));
        var sut = Sut();

        var result = kind switch
        {
            "list" => await sut.ResendListConfirmationAsync("alice@example.org", StoredListValues),
            "follow" => await sut.ResendPageFollowConfirmationAsync("alice@example.org", StoredFollowValues),
            _ => await sut.ResendPageFollowWelcomeAsync("alice@example.org", StoredWelcomeValues)
        };

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        Assert.Equal("message-went", result.NotifyMessageId);
    }

    [Fact]
    public async Task ResendListConfirmation_Sent_UsesTheConfiguredTemplateAndTheStoredValues()
    {
        ClientReturns("message-xyz");

        var result = await Sut().ResendListConfirmationAsync("alice@example.org", StoredListValues);

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        Assert.Equal("message-xyz", result.NotifyMessageId);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org", ListTemplateId,
            Arg.Is<Dictionary<string, object>>(p =>
                (string)p["list name"] == "Weekly digest"
                && (string)p["confirm url"] == "https://cpd.example.gov.uk/confirm/abc"),
            "list-signup-confirmation", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
        var row = Assert.Single(_rows);
        Assert.Equal("ListSignupConfirmation", row.TemplateKey);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Equal("https://cpd.example.gov.uk/confirm/abc", row.Personalisation["confirm url"]);
    }

    [Fact]
    public async Task ResendListConfirmation_NoTemplateId_IsNotSentNamingTheSetting()
    {
        var result = await Sut(listTemplateId: " ").ResendListConfirmationAsync("alice@example.org", StoredListValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Contains("Notify:ListSignupConfirmTemplateId", result.Detail);
        Assert.Equal(EmailLogOutcome.NotSent, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendListConfirmation_MockedChannel_IsNotSentWithTheReasonInWords()
    {
        ClientReturns();

        var result = await Sut(mocked: true, mockReason: NotifyMockReason.SendingOff)
            .ResendListConfirmationAsync("alice@example.org", StoredListValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Equal(NotifyMockReasonSentence.For(NotifyMockReason.SendingOff), result.Detail);
        Assert.Null(result.NotifyMessageId);
    }

    [Fact]
    public async Task ResendListConfirmation_ClientThrows_IsFailedWithTheError()
    {
        ClientThrows(new HttpRequestException("connection reset"));

        var result = await Sut().ResendListConfirmationAsync("alice@example.org", StoredListValues);

        Assert.Equal(EmailLogOutcome.Failed, result.Outcome);
        Assert.Equal("connection reset", result.Detail);
        Assert.Equal(EmailLogOutcome.Failed, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendListConfirmation_AdminKeyInUse_IsRefusedAndNothingIsSent()
    {
        ClientReturns();

        var result = await Sut(keySource: ValueSource.Admin)
            .ResendListConfirmationAsync("alice@example.org", StoredListValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Contains("built-in template", result.Detail);
        Assert.Contains("different Notify key", result.Detail);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(
            default!, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task SendListConfirmation_FallbackWithAdminKeyInUse_IsNotSentWithTheReason()
    {
        ClientReturns();

        var sent = await Sut(keySource: ValueSource.Admin)
            .SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.Equal(DirectSendResult.NotSent, sent);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(
            default!, default!, default!, default!, default!, default!, default!);
        Assert.Equal(EmailLogOutcome.NotSent, Assert.Single(_rows).Outcome);
    }

    [Fact]
    public async Task ResendListConfirmation_TemplateNowPublished_GoesThroughTheCmsTemplate()
    {
        PublishedTemplate();
        ClientReturns("message-cms");

        var result = await Sut().ResendListConfirmationAsync("alice@example.org", StoredListValues);

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        Assert.Equal("message-cms", result.NotifyMessageId);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org", TemplateId,
            Arg.Is<Dictionary<string, object>>(p => (string)p["subject"] == "Confirm your list"),
            "list-signup-confirmation", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }
}
