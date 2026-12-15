using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NotifyService = DfE.CheckPerformanceData.Infrastructure.Notify.NotifyService;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// Issue 975, US4: the single-request email is untouched by the bulk work. FR-006 pins the
// count key and the references list to the bulk template only — the single-request template
// does not declare them, and a missing placeholder fails the whole Notify send. FR-008
// (SC-006) pins the single path: one SubmissionConfirmed email, no reference list.
public sealed class SubmissionConfirmedEmailTests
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

    public SubmissionConfirmedEmailTests()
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

    // ── FR-006: the count key belongs to the bulk template only ─────────────

    [Fact]
    public async Task SendNotifications_BulkSubmissionConfirmed_CountKeyCarriesTheSubmittedCount()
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
            references: [Reference("R1"), Reference("R2")]);

        await client.Received(1).SendEmailAsync(
            "a@x.gov.uk",
            "bulk-template-id",
            Arg.Is<Dictionary<string, object>>(p =>
                p.ContainsKey("number of requests") &&
                (string)p["number of requests"] == "2"));
    }

    [Fact]
    public async Task SendNotifications_SubmissionConfirmed_NeverSendsTheBulkKeys()
    {
        var client = Substitute.For<INotifyEmailClient>();
        var sut = new NotifyService(
            client,
            Options.Create(new NotifySettings
            {
                ApiKey = "x",
                SubmissionNotificationTemplateId = "single-template-id"
            }),
            Substitute.For<ILogger<NotifyService>>(),
            Substitute.For<DfE.CheckPerformanceData.Application.Notifications.IEmailLog>());

        // The bulk payload is handed to a single-type send on purpose: the per-type gates must
        // hold both bulk keys back, not a caller happening to pass null (FR-006).
        await sut.SendNotificationsAsync(
            referenceNumber: "R1",
            deadline: "5pm on Friday 26 June 2026",
            recipientEmails: new[] { "a@x.gov.uk" },
            notificationType: NotificationType.SubmissionConfirmed,
            substitutions: Substitutions,
            url: "https://link",
            references: [Reference("R1")]);

        await client.Received(1).SendEmailAsync(
            "a@x.gov.uk",
            "single-template-id",
            Arg.Is<Dictionary<string, object>>(p =>
                !p.ContainsKey("number of requests") &&
                !p.ContainsKey("references")));
    }

    // ── FR-008 / SC-006: the single path still sends one unchanged email ────

    [Fact]
    public async Task NotifySubmissionConfirmed_EnqueuesOneSingleRequestEmailWithNoReferences()
    {
        await _requestSut.NotifySubmissionConfirmedAsync(WindowId, EndDate, "R1", Substitutions);

        var all = AllCaptured();
        Assert.Single(all);
        Assert.Equal(NotificationType.SubmissionConfirmed, all[0].Type);
        Assert.Equal("R1", all[0].ReferenceNumber);
        Assert.Null(all[0].References);
    }
}