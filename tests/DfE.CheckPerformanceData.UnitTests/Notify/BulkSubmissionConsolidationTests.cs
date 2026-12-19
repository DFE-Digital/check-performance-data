using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NotifyService = DfE.CheckPerformanceData.Infrastructure.Notify.NotifyService;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// Issue 975, US1: the consolidation boundary (FR-001, SC-001) and the count line
// (FR-005, SC-004). The settings deliberately leave BulkConsolidationThreshold unset,
// so these tests pin the code default in NotifySettings, not a configured value.
public sealed class BulkSubmissionConsolidationTests
{
    private static readonly Guid WindowId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly DateTime EndDate = new(2026, 6, 26, 17, 0, 0);
    private const string CurrentUserEmail = "current.user@education.gov.uk";
    private const string Ukprn = "10000000";

    private static readonly EmailSubstitutions Substitutions =
        new("KS4 June", "Student", "updated in the Autumn");

    private readonly INotificationDispatcher _dispatcher = Substitute.For<INotificationDispatcher>();
    private readonly ICurrentUserService _currentUserService = Substitute.For<ICurrentUserService>();
    private readonly IEmailLinkGenerator _emailLinkGenerator = Substitute.For<IEmailLinkGenerator>();
    private readonly RequestNotificationService _requestSut;

    public BulkSubmissionConsolidationTests()
    {
        _currentUserService.Email.Returns(CurrentUserEmail);
        _currentUserService.Ukprn.Returns(Ukprn);
        _requestSut = new RequestNotificationService(
            _currentUserService, _emailLinkGenerator, _dispatcher,
            Options.Create(new NotifySettings { ApiKey = "x" }));
    }

    private static BulkSubmissionReference Reference(string number) =>
        new() { ReferenceNumber = number, PupilName = "Ann Alpha", RequestType = "Remove pupil" };

    private IReadOnlyList<EmailNotification> AllCaptured() =>
        _dispatcher.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(INotificationDispatcher.EnqueueAsync))
            .Select(c => (EmailNotification)c.GetArguments()[0]!)
            .ToList();

    // ── The boundary at the code default ─────────────────────────────────────

    [Fact]
    public async Task NotifyBulk_TwoReferences_AtCodeDefault_SendsOneConsolidatedEmail()
    {
        await _requestSut.NotifyBulkSubmissionConfirmedAsync(
            WindowId, EndDate, [Reference("R1"), Reference("R2")], Substitutions);

        var all = AllCaptured();
        Assert.Single(all);
        Assert.Equal(NotificationType.BulkSubmissionConfirmed, all[0].Type);
        Assert.Equal(new[] { "R1", "R2" }, all[0].References!.Select(r => r.ReferenceNumber));
    }

    [Fact]
    public async Task NotifyBulk_ThreeReferences_AtCodeDefault_SendsOneConsolidatedEmail()
    {
        await _requestSut.NotifyBulkSubmissionConfirmedAsync(
            WindowId, EndDate, [Reference("R1"), Reference("R2"), Reference("R3")], Substitutions);

        var all = AllCaptured();
        Assert.Single(all);
        Assert.Equal(NotificationType.BulkSubmissionConfirmed, all[0].Type);
        Assert.Equal(3, all[0].References!.Count);
    }

    [Fact]
    public async Task NotifyBulk_OneReference_AtCodeDefault_SendsTheSingleRequestEmail()
    {
        await _requestSut.NotifyBulkSubmissionConfirmedAsync(
            WindowId, EndDate, [Reference("R1")], Substitutions);

        var all = AllCaptured();
        Assert.Single(all);
        Assert.Equal(NotificationType.SubmissionConfirmed, all[0].Type);
        Assert.Equal("R1", all[0].ReferenceNumber);
        Assert.Null(all[0].References);
    }

    // ── The count line ───────────────────────────────────────────────────────

    [Fact]
    public async Task SendNotifications_BulkSubmissionWithThreeReferences_CountLineReadsThree()
    {
        var client = Substitute.For<INotifyEmailClient>();
        var sut = new NotifyService(
            client,
            Options.Create(new NotifySettings
            {
                ApiKey = "x",
                BulkSubmissionNotificationTemplateId = "bulk-template-id"
            }),
            Substitute.For<ILogger<NotifyService>>(),
            Substitute.For<DfE.CheckPerformanceData.Application.Notifications.IEmailLog>());

        await sut.SendNotificationsAsync(
            referenceNumber: "",
            deadline: "5pm on Friday 26 June 2026",
            recipientEmails: new[] { "a@x.gov.uk" },
            notificationType: NotificationType.BulkSubmissionConfirmed,
            substitutions: Substitutions,
            url: "https://link",
            references: [Reference("R1"), Reference("R2"), Reference("R3")]);

        await client.Received(1).SendEmailAsync(
            "a@x.gov.uk",
            "bulk-template-id",
            Arg.Is<Dictionary<string, object>>(p =>
                p.ContainsKey("number of requests") &&
                (string)p["number of requests"] == "3"));
    }
}