using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the template edit page through the real Razor view engine to pin the status tags and
/// the draft line an administrator reads first.
/// </summary>
public sealed class EmailTemplateEditViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/Edit.cshtml";

    private static EmailTemplateEditViewModel Model(
        int? published = null,
        int? scheduled = null,
        int? draft = null,
        string? draftSavedBy = null) => new()
        {
            Id = Guid.NewGuid(),
            Name = "Page published",
            Key = "page-published",
            TriggerLabel = "A page is published",
            Placeholders = [],
            Subject = "Subject",
            Body = "Body",
            PublishedVersion = published,
            LiveFromUtc = published is null ? null : new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc),
            NextScheduledVersion = scheduled,
            NextScheduledFromUtc = scheduled is null ? null : new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc),
            DraftVersion = draft,
            DraftSavedAtUtc = draft is null ? null : new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc),
            DraftSavedBy = draftSavedBy,
            CanPublish = true
        };

    private static ITemplateTestSendService NoRecentTestSends()
    {
        var service = Substitute.For<ITemplateTestSendService>();
        service.RecentAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TemplateTestSendRecord>>([]));
        return service;
    }

    private static async Task<string> RenderAsync(EmailTemplateEditViewModel model)
    {
        var html = await RazorPartialRenderer.RenderAsync(
            ViewPath, model, configureServices: services => services.AddSingleton(NoRecentTestSends()));
        Assert.DoesNotContain("else if", html);
        Assert.DoesNotContain("NextScheduledVersion", html);
        return html;
    }

    // The name and description form posts the template's row version, so a rename made by someone
    // else in between is refused rather than overwritten.
    [Fact]
    public async Task TheDetailsForm_PostsTheTemplateVersion()
    {
        var html = await RazorPartialRenderer.RenderAsync(
            "/Views/EmailTemplatesAdmin/Details.cshtml",
            new EmailTemplateDetailsViewModel
            {
                Id = Guid.NewGuid(), Name = "Page published", Key = "page-published",
                TriggerLabel = "A page is published", Version = 19
            });

        Assert.Contains("<input type=\"hidden\" name=\"version\" value=\"19\" />", html);
    }

    // The form posts back the revision it showed, so a save from a stale page can be refused.
    [Fact]
    public async Task TheFormCarriesTheRevisionOfTheWordsItShows()
    {
        var html = await RenderAsync(Model(draft: 3) with { RevisionVersion = 3, RevisionMinor = 7 });

        Assert.Contains("<input type=\"hidden\" name=\"RevisionVersion\" value=\"3\" />", html);
        Assert.Contains("<input type=\"hidden\" name=\"RevisionMinor\" value=\"7\" />", html);
    }

    [Fact]
    public async Task NothingPublishedOrScheduled_ShowsNotInUse()
    {
        var html = await RenderAsync(Model());

        Assert.Contains("govuk-tag--red\">Not in use", html);
        Assert.DoesNotContain("govuk-tag--green", html);
        Assert.DoesNotContain("govuk-tag--blue", html);
        Assert.DoesNotContain("Unpublished changes", html);
    }

    [Fact]
    public async Task NothingPublishedWithADraft_ShowsNotInUseAndUnpublishedChanges()
    {
        var html = await RenderAsync(Model(draft: 1));

        Assert.Contains("govuk-tag--red\">Not in use", html);
        Assert.Contains("govuk-tag--yellow\">Unpublished changes", html);
    }

    [Fact]
    public async Task NothingPublishedButScheduled_ShowsScheduledNotNotInUse()
    {
        var html = await RenderAsync(Model(scheduled: 2));

        Assert.Contains("govuk-tag--blue\">Scheduled", html);
        Assert.Contains("version 2 from", html);
        Assert.DoesNotContain("Not in use</strong>", html);
        Assert.DoesNotContain("govuk-tag--green", html);
    }

    [Fact]
    public async Task ScheduledWithADraft_AlsoShowsUnpublishedChanges()
    {
        var html = await RenderAsync(Model(scheduled: 2, draft: 3));

        Assert.Contains("govuk-tag--blue\">Scheduled", html);
        Assert.Contains("govuk-tag--yellow\">Unpublished changes", html);
    }

    [Fact]
    public async Task Published_ShowsInUse()
    {
        var html = await RenderAsync(Model(published: 1));

        Assert.Contains("govuk-tag--green\">In use", html);
        Assert.Contains("version 1", html);
        Assert.DoesNotContain("govuk-tag--red", html);
    }

    [Fact]
    public async Task PublishedWithScheduledAndDraft_ShowsAllThree()
    {
        var html = await RenderAsync(Model(published: 1, scheduled: 2, draft: 3));

        Assert.Contains("govuk-tag--green\">In use", html);
        Assert.Contains("govuk-tag--blue\">Version 2 scheduled", html);
        Assert.Contains("govuk-tag--yellow\">Unpublished changes", html);
    }

    [Fact]
    public async Task TheDraftLine_ShowsAReadableSavedBy_NotTheRawUserId()
    {
        var subject = "8f14e45f-ceea-467a-9575-1b2c3d4e5f60";

        var html = await RenderAsync(Model(draft: 1, draftSavedBy: subject));

        Assert.DoesNotContain(subject, html);
        Assert.Contains("by An administrator", html);
    }

    [Fact]
    public async Task TheDraftLine_ForASystemSave_UsesTheSameWordingAsVersionHistory()
    {
        var html = await RenderAsync(Model(draft: 1, draftSavedBy: "system"));

        Assert.Contains("by Automatically, when the service started", html);
    }

    // ── Archive a whole template ──────────────────────────────────────────────

    [Fact]
    public async Task WhenTheTemplateCanBeArchived_ShowsAnArchiveButtonAndAConfirmationDialog()
    {
        var model = Model() with { CanArchiveTemplate = true };

        var html = await RenderAsync(model);

        Assert.Contains("data-testid=\"archive-template-button\"", html);
        Assert.Contains($"/admin/notifications/templates/{model.Id}/archive\"", html);
        Assert.DoesNotContain("You cannot archive this template", html);

        // The modal: a native dialog, labelled, with the wording agreed for the confirmation.
        Assert.Contains("<dialog id=\"archive-template-modal\"", html);
        Assert.Contains("aria-labelledby=\"archive-template-modal-title\"", html);
        Assert.Contains("Archive 'Page published'?", html);
        Assert.Contains("People will no longer get emails from it, and it will be hidden from the template list and email rules. Past emails in the email log keep the template name.", html);
        Assert.Contains("data-testid=\"archive-template-confirm\"", html);
        Assert.Contains("Yes, archive template", html);
        Assert.Contains("data-testid=\"archive-template-cancel\"", html);
        Assert.Contains("data-modal-close", html);
        Assert.Contains($"action=\"/admin/notifications/templates/{model.Id}/archive\"", html);
        Assert.Contains("__RequestVerificationToken", html);
    }

    [Fact]
    public async Task WhenTheTemplateIsInUse_ShowsTheReasonsAndNoButtonOrDialog()
    {
        var model = Model() with { CannotArchiveReasons = ["It is built in", "The email rule 'Site-wide' uses it"] };

        var html = await RenderAsync(model);

        Assert.Contains("You cannot archive this template because:", html);
        Assert.Contains("It is built in", html);
        Assert.Contains("The email rule &#x27;Site-wide&#x27; uses it", html);
        Assert.DoesNotContain("archive-template-button", html);
        Assert.DoesNotContain("archive-template-modal", html);
    }

    [Fact]
    public async Task ForSomeoneWhoCannotPublish_ShowsNothingAboutArchiving()
    {
        var html = await RenderAsync(Model() with { CanPublish = false });

        Assert.DoesNotContain("archive-template", html);
        Assert.DoesNotContain("You cannot archive this template", html);
    }

    // ── Archived templates are read-only and can be restored ──────────────────

    private static EmailTemplateEditViewModel Archived(bool canPublish = true) => Model(published: 1, draft: 2) with
    {
        ArchivedAtUtc = new DateTime(2026, 12, 3, 14, 0, 0, DateTimeKind.Utc),
        ArchivedBy = "someone",
        CanPublish = canPublish
    };

    [Fact]
    public async Task ArchivedTemplate_ShowsTheNoticeNearTheTop_AndTheArchivedTagInsteadOfInUse()
    {
        var html = await RenderAsync(Archived());

        Assert.Contains("This template was archived on 3 Dec 2026 UTC by An administrator. Restore it to make changes.", html);
        Assert.Contains("govuk-tag--grey\">Archived", html);
        Assert.DoesNotContain("govuk-tag--green", html);
    }

    [Fact]
    public async Task ArchivedTemplate_DisablesEveryField_AndOffersNoWayToChangeIt()
    {
        var model = Archived();

        var html = await RenderAsync(model);

        Assert.Matches("<fieldset[^>]*disabled", html);
        Assert.Matches("<input[^>]*id=\"Subject\"[^>]*disabled", html);
        Assert.Matches("<textarea[^>]*id=\"Body\"[^>]*disabled", html);
        Assert.DoesNotContain("Save draft", html);
        Assert.DoesNotContain("Save and preview", html);
        Assert.DoesNotContain("Publish now", html);
        Assert.DoesNotContain(">Schedule</button>", html);
        Assert.DoesNotContain("Change name and description", html);
        Assert.DoesNotContain("Send a test email", html);
        Assert.DoesNotContain($"/admin/notifications/templates/{model.Id}/save", html);
        Assert.DoesNotContain($"/admin/notifications/templates/{model.Id}/publish", html);
        Assert.Contains($"/admin/notifications/templates/{model.Id}/versions\"", html);
    }

    [Fact]
    public async Task ArchivedTemplate_ReplacesArchiveWithARestoreButtonAndDialog()
    {
        var model = Archived();

        var html = await RenderAsync(model);

        Assert.DoesNotContain("Archive this template", html);
        Assert.DoesNotContain("archive-template", html);
        Assert.Contains("Restore this template", html);
        Assert.Contains("data-testid=\"restore-template-button\"", html);
        Assert.Contains($"/admin/notifications/templates/{model.Id}/restore\"", html);
        Assert.Contains("<dialog id=\"restore-template-modal\"", html);
        Assert.Contains("aria-labelledby=\"restore-template-modal-title\"", html);
        Assert.Contains("Restore 'Page published'?", html);
        Assert.Contains("It will be back in the template list and can be used in email rules again.", html);
        Assert.Contains("data-testid=\"restore-template-confirm\"", html);
        Assert.Contains("Yes, restore template", html);
        Assert.Contains("data-testid=\"restore-template-cancel\"", html);
        Assert.Contains($"action=\"/admin/notifications/templates/{model.Id}/restore\"", html);
        Assert.Contains("__RequestVerificationToken", html);
    }

    [Fact]
    public async Task ArchivedTemplate_ForSomeoneWhoCannotPublish_ShowsNoRestoreButton()
    {
        var html = await RenderAsync(Archived(canPublish: false));

        Assert.Contains("This template was archived on", html);
        Assert.DoesNotContain("restore-template", html);
    }

    [Fact]
    public async Task ActiveTemplate_ShowsNoArchivedNoticeAndNoRestore()
    {
        var html = await RenderAsync(Model(published: 1));

        Assert.DoesNotContain("This template was archived", html);
        Assert.DoesNotContain("restore-template", html);
        Assert.DoesNotMatch("<fieldset[^>]*disabled", html);
    }
}
