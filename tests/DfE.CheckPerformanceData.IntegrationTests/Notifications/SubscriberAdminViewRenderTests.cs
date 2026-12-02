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

    private static string VisibleText(string html) =>
        Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ").Trim();

    private static SubscriberPerson PersonWith(
        SubscriberStatus status = SubscriberStatus.CanBeEmailed, string? reason = null,
        DateTime? suppressedAt = null) => new(
        Email,
        [new SubscriberAccountRow(Guid.NewGuid(), true, false, DateTime.UtcNow, DateTime.UtcNow, null,
            "Zebedee Quennell", "Test School", null, null, null, null)],
        [new SubscriberListRow("KS4 updates", "Zebedee", "Quennell", DateTime.UtcNow)],
        [new SubscriberPageRow("Attainment 8", Guid.NewGuid(), DateTime.UtcNow, false),
         new SubscriberPageRow("Old page", Guid.NewGuid(), DateTime.UtcNow, true)],
        [],
        status, reason, suppressedAt, LiveTokenCount: 3);

    private static Task<string> RenderPersonAsync(SubscriberPerson person, bool canErase = false) =>
        RazorPartialRenderer.RenderAsync("/Views/SubscriberAdmin/Person.cshtml",
            new SubscriberPersonViewModel { Id = Guid.NewGuid(), Person = person, CanErase = canErase });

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
