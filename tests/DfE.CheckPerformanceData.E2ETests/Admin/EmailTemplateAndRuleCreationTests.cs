using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// Creating an email template, being refused when publishing one that leaves out the required
// unsubscribe link, and the email rules lifecycle (create, turn off, turn on, delete). Every test
// makes its own GUID-named template, so nothing here touches the two system templates or a
// template the real sending flow uses. Tests that do not delete their
// template leave it behind, uniquely named and never selected by any rule once the test ends.
// Rules are scoped to a path no page has and are deleted in a finally block.
[Collection("E2E")]
public sealed class EmailTemplateAndRuleCreationTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private const string ValidBody =
        "# {{PageTitle}} has been updated\n\n[Read the page]({{PageUrl}})\n\n[Stop these emails]({{UnsubscribeUrl}})";

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private async Task SignInAsAdminOnThePageAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        if (!string.IsNullOrEmpty(cookie))
        {
            var parts = cookie.Split('=', 2);
            await Page.Context.AddCookiesAsync(
                [new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
        }
    }

    private async Task CreateTemplateAsync(string name)
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/new");
        await Page.Locator("#Name").FillAsync(name);
        await Page.Locator("#trigger-PagePublished").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create template" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/admin/notifications/templates/[0-9a-f-]{36}$"));
    }

    private async Task FillDraftAsync(string subject, string body)
    {
        await Page.Locator("#Subject").FillAsync(subject);
        await Page.Locator("#Body").FillAsync(body);
    }

    private ILocator Banner => Page.Locator(".govuk-notification-banner--success .govuk-notification-banner__heading");

    private ILocator RuleRow(string ruleName) =>
        Page.Locator("tr.govuk-table__row", new() { HasText = ruleName });

    private string RulesUrl => $"{_fixture.BaseUrl}/admin/notifications/rules";
    private string TemplatesUrl => $"{_fixture.BaseUrl}/admin/notifications/templates";

    // The rules and templates indexes are paged, so a row is not always on page one.
    private Task GotoRuleAsync(string ruleName) =>
        AdminListPager.GotoPageWithAsync(Page, RulesUrl, RuleRow(ruleName), $"the rule '{ruleName}'");

    private ILocator TemplateLink(string name) => Page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

    [Fact]
    public async Task Admin_CreatesANewEmailTemplate_AndItAppearsInTheList()
    {
        try
        {
            await SignInAsAdminOnThePageAsync();
            var name = UniqueName("E2E template");

            await CreateTemplateAsync(name);

            await Expect(Banner).ToContainTextAsync($"Created {name}");
            await Expect(Page.Locator("#Body")).ToBeVisibleAsync();

            await AdminListPager.GotoPageWithAsync(Page, TemplatesUrl, TemplateLink(name), $"the template '{name}'");
            await Expect(TemplateLink(name)).ToBeVisibleAsync();
            // The two system templates are still listed alongside it.
            await AdminListPager.GotoPageWithAsync(Page, TemplatesUrl, TemplateLink("Page changed"), "the Page changed template");
            await AdminListPager.GotoPageWithAsync(
                Page, TemplatesUrl, TemplateLink("Mailing list confirmation"), "the Mailing list confirmation template");
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task PublishingWithoutTheUnsubscribeLink_Succeeds_BecauseTheFooterIsAddedAutomatically()
    {
        try
        {
            await SignInAsAdminOnThePageAsync();
            var name = UniqueName("E2E nolink");
            await CreateTemplateAsync(name);

            await FillDraftAsync("{{PageTitle}} changed", "# {{PageTitle}}\n\n[Read the page]({{PageUrl}})");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Publish now" }).ClickAsync();

            await Expect(Banner).ToContainTextAsync("is now in use");
            await Expect(Page.Locator(".govuk-error-summary")).ToHaveCountAsync(0);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task EmailRule_CanBeCreated_TurnedOff_TurnedOn_AndDeleted()
    {
        var ruleName = UniqueName("E2E rule");
        try
        {
            await SignInAsAdminOnThePageAsync();
            var templateName = UniqueName("E2E ruletpl");
            await CreateTemplateAsync(templateName);
            await FillDraftAsync("{{PageTitle}} changed", ValidBody);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Publish now" }).ClickAsync();
            await Expect(Banner).ToContainTextAsync("is now in use");

            // Create a rule scoped to a path no page has, using that template.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/rules/new");
            await Page.Locator("#Name").FillAsync(ruleName);
            await Page.Locator("#ScopePathPrefix").FillAsync($"e2e-no-such-page-{Guid.NewGuid():N}"[..28]);
            await Page.Locator("#EmailTemplateKey").SelectOptionAsync(new SelectOptionValue { Label = $"{templateName} (version 1)" });
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save rule" }).ClickAsync();

            await Page.WaitForURLAsync($"{_fixture.BaseUrl}/admin/notifications/rules");
            await Expect(Banner).ToContainTextAsync($"Rule '{ruleName}' added");
            await GotoRuleAsync(ruleName);
            await Expect(RuleRow(ruleName).Locator(".govuk-tag")).ToHaveTextAsync("On");

            await RuleRow(ruleName).GetByRole(AriaRole.Button, new() { Name = "Turn off" }).ClickAsync();
            await Expect(Banner).ToContainTextAsync($"Rule '{ruleName}' turned off");
            await GotoRuleAsync(ruleName);
            await Expect(RuleRow(ruleName).Locator(".govuk-tag")).ToHaveTextAsync("Off");

            await RuleRow(ruleName).GetByRole(AriaRole.Button, new() { Name = "Turn on" }).ClickAsync();
            await Expect(Banner).ToContainTextAsync($"Rule '{ruleName}' turned on");
            await GotoRuleAsync(ruleName);
            await Expect(RuleRow(ruleName).Locator(".govuk-tag")).ToHaveTextAsync("On");

            await DeleteRuleIfPresentAsync(ruleName);
            await Expect(Banner).ToContainTextAsync($"Rule '{ruleName}' deleted");
            Assert.False(await AdminListPager.TryGotoPageWithAsync(Page, RulesUrl, RuleRow(ruleName)),
                $"The rule '{ruleName}' is still on a page of the rules list.");
        }
        finally
        {
            try { await DeleteRuleIfPresentAsync(ruleName); } catch (PlaywrightException) { }
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task CreatingAListJoinedRule_ForOneList_ShowsItsSentence()
    {
        var ruleName = UniqueName("E2E list rule");
        try
        {
            await SignInAsAdminOnThePageAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/rules/new");
            await Page.Locator("#Name").FillAsync(ruleName);
            await Page.GetByLabel("Someone joins a mailing list").CheckAsync();
            await Page.Locator("#ScopeListKey").SelectOptionAsync(new SelectOptionValue { Value = "development-testing" });
            await Page.Locator("#EmailTemplateKey").SelectOptionAsync(new SelectOptionValue { Value = "list-welcome" });
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save rule" }).ClickAsync();

            await Page.WaitForURLAsync($"{_fixture.BaseUrl}/admin/notifications/rules");
            await Expect(Banner).ToContainTextAsync($"Rule '{ruleName}' added");
            await GotoRuleAsync(ruleName);
            await Expect(RuleRow(ruleName)).ToContainTextAsync(
                "When someone joins the Development testing list mailing list, email that person once using the List welcome template.");
        }
        finally
        {
            try { await DeleteRuleIfPresentAsync(ruleName); } catch (PlaywrightException) { }
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task TurningOnTheSeededListWelcomeRule_ShowsEnabled()
    {
        await SignInAsAdminOnThePageAsync();
        var row = Page.Locator("tr.govuk-table__row", new() { Has = Page.Locator("strong", new() { HasTextRegex = new Regex("^List welcome$") }) });
        try
        {
            await AdminListPager.GotoPageWithAsync(Page, RulesUrl, row, "the seeded List welcome rule");
            await Expect(row.First).ToBeVisibleAsync();
            // The banner must be the one this click causes. A rule that is already on is turned off
            // first, so the click that follows always runs and always says "turned on".
            if (await row.First.GetByRole(AriaRole.Button, new() { Name = "Turn on" }).CountAsync() == 0)
            {
                await row.First.GetByRole(AriaRole.Button, new() { Name = "Turn off" }).ClickAsync();
                await Expect(Banner).ToContainTextAsync("turned off");
                await AdminListPager.GotoPageWithAsync(Page, RulesUrl, row, "the seeded List welcome rule");
            }

            await row.First.GetByRole(AriaRole.Button, new() { Name = "Turn on" }).ClickAsync();
            await Expect(Banner).ToContainTextAsync("turned on");
            await AdminListPager.GotoPageWithAsync(Page, RulesUrl, row, "the seeded List welcome rule");
            await Expect(row.First.Locator(".govuk-tag")).ToHaveTextAsync("On");
        }
        finally
        {
            try
            {
                if (await AdminListPager.TryGotoPageWithAsync(Page, RulesUrl, row)
                    && await row.First.GetByRole(AriaRole.Button, new() { Name = "Turn off" }).CountAsync() > 0)
                {
                    await row.First.GetByRole(AriaRole.Button, new() { Name = "Turn off" }).ClickAsync();
                }
            }
            catch (PlaywrightException) { }
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    private async Task DeleteRuleIfPresentAsync(string ruleName)
    {
        if (!await AdminListPager.TryGotoPageWithAsync(Page, RulesUrl, RuleRow(ruleName))) return;
        await RuleRow(ruleName).GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Yes, delete rule" }).ClickAsync();
        await Page.WaitForURLAsync($"{_fixture.BaseUrl}/admin/notifications/rules");
    }

    [Fact]
    public async Task Admin_ArchivesAnUnusedTemplate_ViewsItReadOnly_AndRestoresIt()
    {
        await SignInAsAdminOnThePageAsync();
        var name = UniqueName("E2E archive");
        await CreateTemplateAsync(name);
        var editUrl = Page.Url;

        var archiveButton = Page.GetByTestId("archive-template-button");
        var dialog = Page.GetByTestId("archive-template-modal");
        await Expect(archiveButton).ToBeVisibleAsync();

        // Cancel closes the dialog, keeps the template and puts focus back on the button.
        await archiveButton.ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Heading)).ToContainTextAsync($"Archive '{name}'?");
        await Page.GetByTestId("archive-template-cancel").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(archiveButton).ToBeFocusedAsync();
        await Page.GotoAsync(editUrl);
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = name, Level = 1 })).ToBeVisibleAsync();

        // Esc also closes it.
        await archiveButton.ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();

        // Confirming archives it: the default list shows the banner and no longer lists it, the archived filter lists it with an Archived tag and a link.
        await archiveButton.ClickAsync();
        await Page.GetByTestId("archive-template-confirm").ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/admin/notifications/templates$"));
        await Expect(Banner).ToContainTextAsync($"Template '{name}' archived.");
        Assert.False(await AdminListPager.TryGotoPageWithAsync(Page, TemplatesUrl, TemplateLink(name)),
            $"The archived template '{name}' is still on a page of the active list.");

        var archivedRow = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = name });
        await AdminListPager.GotoPageWithAsync(
            Page, $"{TemplatesUrl}?show=archived", archivedRow, $"the archived template '{name}'");
        await Expect(archivedRow).ToContainTextAsync("Archived");

        // Opening it from the archived list shows a read-only page with the notice, disabled fields and Restore.
        await archivedRow.GetByRole(AriaRole.Link, new() { Name = name }).ClickAsync();
        await Expect(Page.GetByTestId("archived-template-notice")).ToContainTextAsync("This template was archived on");
        await Expect(Page.GetByTestId("archived-template-notice")).ToContainTextAsync("Restore it to make changes.");
        await Expect(Page.Locator("#Subject")).ToBeDisabledAsync();
        await Expect(Page.Locator("#Body")).ToBeDisabledAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Save draft" })).ToHaveCountAsync(0);
        await Expect(Page.GetByTestId("archive-template-button")).ToHaveCountAsync(0);
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Restore this template" })).ToBeVisibleAsync();

        // Restore with the dialog: Cancel keeps it archived, confirming brings it back to the edit page with a banner.
        var restoreButton = Page.GetByTestId("restore-template-button");
        var restoreDialog = Page.GetByTestId("restore-template-modal");
        await restoreButton.ClickAsync();
        await Expect(restoreDialog).ToBeVisibleAsync();
        await Expect(restoreDialog.GetByRole(AriaRole.Heading)).ToContainTextAsync($"Restore '{name}'?");
        await Page.GetByTestId("restore-template-cancel").ClickAsync();
        await Expect(restoreDialog).ToBeHiddenAsync();
        await Expect(restoreButton).ToBeFocusedAsync();
        await restoreButton.ClickAsync();
        await Page.GetByTestId("restore-template-confirm").ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/admin/notifications/templates/[0-9a-f-]{36}$"));
        await Expect(Banner).ToContainTextAsync($"Template '{name}' restored.");
        await Expect(Page.Locator("#Subject")).ToBeEnabledAsync();

        // It is back under Active, and the Version history lists Archived and Restored.
        await AdminListPager.GotoPageWithAsync(Page, TemplatesUrl, TemplateLink(name), $"the restored template '{name}'");
        await Expect(TemplateLink(name)).ToHaveCountAsync(1);
        await Page.GotoAsync($"{editUrl}/versions");
        var history = Page.GetByTestId("template-history");
        await Expect(history.GetByRole(AriaRole.Row).Filter(new() { HasText = "Archived" })).ToHaveCountAsync(1);
        await Expect(history.GetByRole(AriaRole.Row).Filter(new() { HasText = "Restored" })).ToHaveCountAsync(1);
        await Expect(history.GetByRole(AriaRole.Row).Filter(new() { HasText = "Created" })).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task ABuiltInTemplate_ShowsWhyItCannotBeArchived_AndHasNoArchiveButton()
    {
        await SignInAsAdminOnThePageAsync();
        await AdminListPager.GotoPageWithAsync(
            Page, TemplatesUrl, TemplateLink("Mailing list confirmation"), "the Mailing list confirmation template");
        await TemplateLink("Mailing list confirmation").First.ClickAsync();

        await Expect(Page.GetByTestId("archive-template-reasons")).ToContainTextAsync("You cannot archive this template because:");
        await Expect(Page.GetByTestId("archive-template-reasons")).ToContainTextAsync("It is built in");
        await Expect(Page.GetByTestId("archive-template-button")).ToHaveCountAsync(0);
    }
}
