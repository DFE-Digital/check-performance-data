using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the subscriber admin pages through the real view engine. The address is shown in full
/// on these pages (an administrator needs it), but it must never appear in a link target, and the
/// erase controls must follow the viewer's grant.
/// </summary>
public sealed class SubscriberAdminViewRenderTests
{
    private const string Email = "zebedee.quennell@school.test";
    private static readonly Guid ListId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid LivePageId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid DeletedPageId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    private static readonly Guid EmailId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");
    private static readonly Guid PersonId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000005");

    private static string VisibleText(string html) =>
        Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ").Trim();

    private static SubscriberPerson PersonWith(
        SubscriberStatus status = SubscriberStatus.CanBeEmailed, string? reason = null,
        DateTime? suppressedAt = null) => new(
        Email,
        [new SubscriberAccountRow(Guid.NewGuid(), true, false, DateTime.UtcNow, DateTime.UtcNow, null,
            "Zebedee Quennell", "Test School", null, null, null, null)],
        OnePage(new SubscriberListRow("KS4 updates", "Zebedee", "Quennell", DateTime.UtcNow, ListId, "ks4-updates")),
        OnePage(new SubscriberPageRow("Attainment 8", LivePageId, DateTime.UtcNow, false),
            new SubscriberPageRow("Old page", DeletedPageId, DateTime.UtcNow, true)),
        [new SubscriberRecentEmailRow(EmailId, new DateTime(2026, 11, 2, 14, 30, 0, DateTimeKind.Utc),
            "Confirm your subscription", "ListSignupConfirmation", EmailLogOutcome.NotSent)],
        status, reason, suppressedAt, LiveTokenCount: 3);

    private static AdminListPage<T> OnePage<T>(params T[] items) => new(items, items.Length, 1, 20);

    private static Task<string> RenderPersonAsync(
        SubscriberPerson person, bool canErase = false, bool canSeeLists = false, bool canSeeEmailLog = false,
        bool canSeePages = true, bool canManageFollows = true) =>
        RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Person.cshtml",
            new SubscriberPersonViewModel
            {
                Id = PersonId, Person = person, CanErase = canErase, CanSeeLists = canSeeLists,
                CanSeeEmailLog = canSeeEmailLog, CanSeePages = canSeePages, CanManageFollows = canManageFollows
            });

    [Fact]
    public async Task Person_ShowsTheFullAddress_TheNamesGivenAndEveryPageFollowed()
    {
        var text = VisibleText(await RenderPersonAsync(PersonWith()));

        Assert.Contains(Email, text);
        Assert.Contains("KS4 updates", text);
        Assert.Contains("Zebedee Quennell", text);
        Assert.Contains("Attainment 8", text);
        Assert.Contains("Old page (deleted page)", text);
        Assert.Contains("Links in emails that still work 3", text);
    }

    [Fact]
    public async Task Person_ShowsTheNameGivenOnAPageFollow_AndNotGivenWhenThereIsNone()
    {
        var person = PersonWith() with
        {
            Pages = OnePage(
                new SubscriberPageRow("Named follow page", LivePageId, DateTime.UtcNow, false, "Hepzibah", "Corbett"),
                new SubscriberPageRow("Unnamed follow page", DeletedPageId, DateTime.UtcNow, false))
        };

        var text = VisibleText(await RenderPersonAsync(person));

        Assert.Contains("Named follow page Hepzibah Corbett", text);
        Assert.Contains("Unnamed follow page Not given", text);
    }

    [Fact]
    public async Task Person_ListName_LinksToItsAdminPage_OnlyWithTheListsGrant()
    {
        var with = await RenderPersonAsync(PersonWith(), canSeeLists: true);
        var without = await RenderPersonAsync(PersonWith(), canSeeLists: false);

        Assert.Contains("href=\"/admin/notifications/lists/ks4-updates\"", with);
        Assert.DoesNotContain("/admin/notifications/lists/", without);
    }

    [Fact]
    public async Task Person_EachListHasARemoveButton_ThatNamesTheList()
    {
        var html = await RenderPersonAsync(PersonWith(), canSeeLists: true);

        Assert.Contains($"action=\"/admin/notifications/subscribers/{PersonId}/lists/{ListId}/remove\"", html);
        Assert.Matches(@"Remove from list\s*<span class=""govuk-visually-hidden"">\s*KS4 updates</span>", html);
    }

    // A form with its own action attribute gets no antiforgery token from the form tag helper.
    // Without one the POST fails validation, so each form must add the token itself.
    [Fact]
    public async Task Person_EveryPostForm_CarriesAnAntiforgeryToken()
    {
        var html = await RenderPersonAsync(PersonWith(), canSeeLists: true, canManageFollows: true);

        var forms = Regex.Matches(html, @"<form[^>]*method=""post""[^>]*>.*?</form>", RegexOptions.Singleline);
        Assert.True(forms.Count >= 3, $"Expected the remove and stop-following forms, found {forms.Count}.");
        foreach (Match form in forms)
        {
            Assert.Contains("name=\"__RequestVerificationToken\"", form.Value);
        }
    }

    [Fact]
    public async Task Person_RemoveFromListButton_ShowsOnlyWithTheMailingListsGrant()
    {
        var html = await RenderPersonAsync(PersonWith(), canSeeLists: false);

        Assert.DoesNotContain("/remove\"", html);
        Assert.DoesNotContain("Remove from list", html);
    }

    [Fact]
    public async Task Person_StopFollowingButton_ShowsOnlyWithThePagesGrant()
    {
        var html = await RenderPersonAsync(PersonWith(), canManageFollows: false);

        Assert.DoesNotContain("/stop-following\"", html);
        Assert.DoesNotContain("Stop following", html);
    }

    [Fact]
    public async Task Person_FollowedPage_LinksToTheEditor_OnlyWithTheContentPagesGrant()
    {
        var html = await RenderPersonAsync(PersonWith(), canSeePages: false);

        Assert.DoesNotContain($"/admin/pages/{LivePageId}", html);
        Assert.Contains("Attainment 8", VisibleText(html));
    }

    [Fact]
    public async Task Person_FollowedPage_LinksToTheEditorSubscribersTab_UnlessDeleted()
    {
        var html = await RenderPersonAsync(PersonWith());

        Assert.Contains($"href=\"/admin/pages/{LivePageId}/edit#subscribers\"", html);
        Assert.DoesNotContain($"/admin/pages/{DeletedPageId}", html);
    }

    [Fact]
    public async Task Person_EachFollowedPageHasAStopFollowingButton_ThatNamesThePage()
    {
        var html = await RenderPersonAsync(PersonWith());

        Assert.Contains($"action=\"/admin/notifications/subscribers/{PersonId}/pages/{LivePageId}/stop-following\"", html);
        Assert.Contains($"action=\"/admin/notifications/subscribers/{PersonId}/pages/{DeletedPageId}/stop-following\"", html);
        Assert.Matches(@"Stop following\s*<span class=""govuk-visually-hidden"">\s*Attainment 8</span>", html);
    }

    [Fact]
    public async Task Person_EmailsSection_ShowsTheEmailLogRows_WithKindOutcomeAndUtcTime()
    {
        var html = await RenderPersonAsync(PersonWith(), canSeeEmailLog: true);
        var text = VisibleText(html);

        Assert.Contains("Emails sent to this address", text);
        Assert.DoesNotContain("Recent emails", text);
        Assert.Contains("2 November 2026 14:30 UTC", text);
        Assert.Contains("Mailing list confirmation", text);
        Assert.Contains("Not sent", text);
        Assert.Contains($"href=\"/admin/notifications/email-log/{EmailId}\"", html);
    }

    [Fact]
    public async Task Person_EmailsSection_HasNoLogLinkWithoutTheEmailLogGrant()
    {
        var html = await RenderPersonAsync(PersonWith(), canSeeEmailLog: false);

        Assert.DoesNotContain("/admin/notifications/email-log", html);
        var text = VisibleText(html);
        Assert.DoesNotContain("Confirm your subscription", text);
        Assert.Contains("Mailing list confirmation", text);
        Assert.Contains("2 November 2026 14:30 UTC", text);
        Assert.Contains("Not sent", text);
        Assert.Contains("Subject hidden", text);
    }

    [Fact]
    public async Task Person_Status_SaysItIsAboutTheAddress_AndGivesTheSubscriptionCounts()
    {
        var text = VisibleText(await RenderPersonAsync(PersonWith()));

        Assert.Contains("Can be emailed", text);
        Assert.Contains("subscribed to 1 mailing list and 2 pages", text);
    }

    // The tables show one page of rows. The counts are of all rows, not of the rows on the page.
    [Fact]
    public async Task Person_SubscriptionCounts_AreOfAllRows_NotOfThePage()
    {
        var person = PersonWith() with
        {
            Lists = new AdminListPage<SubscriberListRow>(PersonWith().Lists.Items, 41, 3, 20),
            Pages = new AdminListPage<SubscriberPageRow>(PersonWith().Pages.Items, 22, 2, 20)
        };

        var text = VisibleText(await RenderPersonAsync(person));

        Assert.Contains("subscribed to 41 mailing lists and 22 pages", text);
    }

    // Each table has its own pager. Each pager has its own name, and its links keep the other table's page.
    [Fact]
    public async Task Person_TwoPagers_EachKeepTheOtherTablesPage_AndHaveTheirOwnName()
    {
        var person = PersonWith() with
        {
            Lists = new AdminListPage<SubscriberListRow>(PersonWith().Lists.Items, 41, 3, 20),
            Pages = new AdminListPage<SubscriberPageRow>(PersonWith().Pages.Items, 22, 2, 20)
        };

        var html = await RenderPersonAsync(person);

        Assert.Contains("aria-label=\"Mailing lists pagination\"", html);
        Assert.Contains("aria-label=\"Pages followed pagination\"", html);
        Assert.Contains($"/admin/notifications/subscribers/{PersonId}?listsPage=2&amp;pagesPage=2", html);
        Assert.Contains($"/admin/notifications/subscribers/{PersonId}?listsPage=3&amp;pagesPage=1", html);
    }

    [Fact]
    public async Task Person_ShowsSuppressionReasonAndDate_ForAManualTurnOff()
    {
        var html = await RenderPersonAsync(PersonWith(
            SubscriberStatus.Suppressed, SuppressionReasons.Manual, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)));

        var text = VisibleText(html);
        Assert.Contains("Emails turned off", text);
        Assert.Contains("Emails turned off on 1 September 2026", text);
        Assert.Contains("Turned off by an administrator", text);
    }

    [Fact]
    public async Task Person_ShowsSuppressionReasonAndDate_ForABounce()
    {
        var html = await RenderPersonAsync(PersonWith(
            SubscriberStatus.Suppressed, SuppressionReasons.PermanentFailure,
            new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)));

        var text = VisibleText(html);
        Assert.Contains("Emails stopped on 1 September 2026", text);
        Assert.Contains("Address stopped working", text);
    }

    [Fact]
    public async Task Person_EraseButton_OnlyWithTheEraseGrant()
    {
        var without = await RenderPersonAsync(PersonWith(), canErase: false);
        var with = await RenderPersonAsync(PersonWith(), canErase: true);

        Assert.DoesNotContain("/erase", without);
        Assert.DoesNotContain("Erase this person", without);
        Assert.Contains("/erase", with);
        Assert.Contains("govuk-button--warning", with);
    }

    [Fact]
    public async Task Person_OffersTurnOff_WhenEmailable_AndTurnOnWhenSuppressed()
    {
        var emailable = await RenderPersonAsync(PersonWith());
        var suppressed = await RenderPersonAsync(PersonWith(
            SubscriberStatus.Suppressed, SuppressionReasons.Manual, DateTime.UtcNow));

        Assert.Contains("/turn-off", emailable);
        Assert.DoesNotContain("/turn-on", emailable);
        Assert.Contains("/turn-on", suppressed);
        Assert.DoesNotContain("/turn-off", suppressed);
    }

    [Fact]
    public async Task Person_NeverPutsTheAddressInALinkTarget()
    {
        var html = await RenderPersonAsync(PersonWith(), canErase: true);

        Assert.NotEmpty(Regex.Matches(html, "href=\"([^\"]*)\""));
        foreach (Match href in Regex.Matches(html, "href=\"([^\"]*)\""))
        {
            Assert.DoesNotContain('@', href.Groups[1].Value);
        }
    }

    [Fact]
    public async Task Index_ResultsTable_LinksByIdNeverByAddress()
    {
        var firstId = Guid.NewGuid();
        var html = await RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel
            {
                Query = SubscriberSearchQuery.Parse("zebedee", null),
                Rows = [new SubscriberSearchRow(firstId, Email, ["Zebedee Quennell"], 1, 2,
                    SubscriberStatus.CanBeEmailed, null, [])],
                Total = 1
            });

        Assert.Contains($"/admin/notifications/subscribers/{firstId}\"", html);
        foreach (Match href in Regex.Matches(html, "href=\"([^\"]*)\""))
        {
            Assert.DoesNotContain('@', href.Groups[1].Value);
        }
        Assert.Contains(Email, VisibleText(html));
    }

    [Fact]
    public async Task Index_ShowsEachPersonsOrganisation_AndSaysAnOrganisationCanBeSearched()
    {
        var html = await RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel
            {
                Query = SubscriberSearchQuery.Parse("oakfield", null),
                Rows =
                [
                    new SubscriberSearchRow(Guid.NewGuid(), Email, [], 0, 1, SubscriberStatus.CanBeEmailed, null,
                        ["Oakfield Academy"]),
                    new SubscriberSearchRow(Guid.NewGuid(), "other@example.test", [], 0, 1,
                        SubscriberStatus.CanBeEmailed, null, [])
                ],
                Total = 2
            });

        var text = VisibleText(html);
        Assert.Contains(">Organisation</th>", html);
        Assert.Contains("Oakfield Academy", text);
        Assert.Contains("Filter by email address, name or organisation", text);
        Assert.Contains("an organisation name, URN, UKPRN or LAESTAB", text);
    }

    [Fact]
    public async Task Index_NoTerm_ListsEveryoneInATable_WithoutSearchWording()
    {
        var html = await RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel
            {
                Query = SubscriberSearchQuery.Parse(null, null),
                Rows = [new SubscriberSearchRow(Guid.NewGuid(), Email, [], 0, 0, SubscriberStatus.CanBeEmailed, null, [])],
                Total = 1
            });

        var text = VisibleText(html);
        Assert.Contains(Email, text);
        Assert.Contains("1 subscriber", text);
        Assert.DoesNotContain("people found", text);
        Assert.DoesNotContain("search to find", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Index_ManyPages_UsesAnEllipsis_AndKeepsTheFilterTermInEveryLink()
    {
        var html = await RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel
            {
                Query = SubscriberSearchQuery.Parse("smith", "10"),
                Rows = [new SubscriberSearchRow(Guid.NewGuid(), Email, [], 0, 0, SubscriberStatus.CanBeEmailed, null, [])],
                Total = 400, Page = 10, PageSize = 20
            });

        Assert.Contains("govuk-pagination__item--ellipsis", html);
        Assert.Contains("q=smith&amp;page=11", html);
        Assert.DoesNotContain("page=5\"", html);
    }

    [Fact]
    public async Task Index_NoResults_SaysSo()
    {
        var html = await RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel { Query = SubscriberSearchQuery.Parse("nobody", null), Total = 0 });

        Assert.Contains("No one matches your search.", VisibleText(html));
        Assert.DoesNotContain("<table", html);
    }

    private static SubscriberEraseViewModel EraseModel(
        string? choiceError = null, string? confirmError = null) => new()
    {
        Id = Guid.NewGuid(), Email = Email, AccountCount = 2, ListCount = 1, PageCount = 3, SentEmailCount = 7,
        ChoiceError = choiceError, ConfirmError = confirmError
    };

    private static Task<string> RenderEraseAsync(SubscriberEraseViewModel model) =>
        RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Erase.cshtml", model);

    [Fact]
    public async Task Erase_ListsWhatWillBeDeleted_WithCounts()
    {
        var text = VisibleText(await RenderEraseAsync(EraseModel()));

        Assert.Contains("2 account and sign-up records", text);
        Assert.Contains("1 mailing list membership, including any names they gave", text);
        Assert.Contains("3 followed pages", text);
        Assert.Contains("a record of the emails we sent (7)", text);
    }

    [Fact]
    public async Task Erase_CheckboxHiddenInputFollowsTheCheckbox()
    {
        // The unchecked value has to arrive after the checked one, so a ticked box binds true.
        var html = await RenderEraseAsync(EraseModel());

        var checkbox = html.IndexOf("id=\"confirmed\"", StringComparison.Ordinal);
        var hidden = html.IndexOf("type=\"hidden\" name=\"confirmed\"", StringComparison.Ordinal);
        Assert.True(checkbox > 0, "the checkbox is rendered");
        Assert.True(hidden > checkbox, "the hidden fallback follows the checkbox");
    }

    [Fact]
    public async Task Erase_ErrorSummaryLinksToTheRadiosAndTheCheckbox()
    {
        var html = await RenderEraseAsync(EraseModel("Choose what should happen to the address", "Confirm you understand"));

        Assert.Contains("href=\"#choice-forget\"", html);
        Assert.Contains("href=\"#confirmed\"", html);
        Assert.Contains("id=\"choice-forget\"", html);
        Assert.Contains("id=\"confirmed\"", html);
        Assert.Contains("There is a problem", html);
    }

    [Fact]
    public async Task Erase_WithoutErrors_ShowsNoErrorSummary()
    {
        Assert.DoesNotContain("There is a problem", await RenderEraseAsync(EraseModel()));
    }

    [Fact]
    public async Task Erase_UsesAWarningButton()
    {
        var html = await RenderEraseAsync(EraseModel());

        Assert.Matches(@"<button[^>]*govuk-button--warning[^>]*>\s*Erase data", html);
    }
}
