using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// Notifications > Subscribers: find a person, open them, turn their emails off and on, and erase
// them. People are seeded straight into Postgres with addresses on the reserved
// e2e-subscribers.test domain, and removed afterwards by exact address. The 25 seeded
// dev-follower addresses and any real or dev-impersonation subscriber are never touched.
[Collection("E2E")]
public sealed class SubscribersAdminTests(PlaywrightFixture fixture) : PageTest
{
    private const string IndexPath = "/admin/notifications/subscribers";

    private readonly PlaywrightFixture _fixture = fixture;

    private static string NewToken() => Guid.NewGuid().ToString("N")[..10];

    private async Task SignInAsAdminAsync()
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

    private async Task SearchAsync(string term)
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}{IndexPath}");
        await Page.GetByLabel("Filter by email address, name or organisation").FillAsync(term);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Search" }).ClickAsync();
    }

    private ILocator ResultRows => Page.Locator("table.govuk-table tbody tr");

    // Checklist step 64.
    [SkippableFact]
    public async Task SearchingFindsAPersonByAddressNameOrOrganisation_AndTheirPageShowsEverythingAboutThem()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var person = await SubscriberAdminSeedHelper.SeedPersonAsync(conn, NewToken());
        try
        {
            await SignInAsAdminAsync();

            // Part of the address, the name on the account, the name given on a list and the
            // organisation all find them, and the row shows the organisation.
            foreach (var term in new[] { person.Email[..person.Email.IndexOf('@')].ToUpperInvariant(), person.DisplayName, person.LastName, person.Organisation })
            {
                await SearchAsync(term);
                await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync("1 person found");
                await Expect(ResultRows).ToHaveCountAsync(1);
                await Expect(ResultRows.First).ToContainTextAsync(person.Email);
                await Expect(ResultRows.First).ToContainTextAsync("Can be emailed");
                await Expect(ResultRows.First).ToContainTextAsync(person.Organisation);
            }

            await Expect(ResultRows.First).ToContainTextAsync($"{person.FirstName} {person.LastName}");
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath + "?q=...");

            // A search that matches nobody says so.
            await SearchAsync($"nobody-{NewToken()}");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("No one matches your search.");

            // Their page: address, organisation, mailing list with the name given, page followed, last email.
            await SearchAsync(person.Email);
            await ResultRows.First.GetByRole(AriaRole.Link, new() { Name = person.Email }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{IndexPath}/{person.Id}$"));
            await Expect(Page.Locator("h1")).ToHaveTextAsync(person.Email);
            var main = Page.Locator("main.admin-main");
            await Expect(main).ToContainTextAsync(person.Organisation);
            await Expect(main).ToContainTextAsync(person.DisplayName);
            await Expect(main.Locator("table", new() { HasText = person.ListName })).ToContainTextAsync($"{person.FirstName} {person.LastName}");
            await Expect(main.Locator("table", new() { HasText = person.PageTitle })).ToHaveCountAsync(1);
            await Expect(main.Locator("table", new() { HasText = person.EmailSubject })).ToHaveCountAsync(1);
            await Expect(main.Locator("h2", new() { HasText = "Emails sent to this address" })).ToHaveCountAsync(1);
            await Expect(main.GetByRole(AriaRole.Link, new() { Name = person.ListName }))
                .ToHaveAttributeAsync("href", new Regex("^/admin/notifications/lists/"));
            await Expect(main.GetByRole(AriaRole.Link, new() { Name = person.PageTitle }))
                .ToHaveAttributeAsync("href", new Regex($"^/admin/pages/{person.PageId}/edit#subscribers$"));
            await Expect(main.GetByRole(AriaRole.Link, new() { Name = person.EmailSubject }))
                .ToHaveAttributeAsync("href", new Regex("^/admin/notifications/email-log/"));
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath + "/{id}");
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, [], [person]);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task RemovingAPersonFromAListAndStoppingAPageFollow_TakeEffectAndShowABanner()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var person = await SubscriberAdminSeedHelper.SeedPersonAsync(conn, NewToken());
        var personPath = $"{IndexPath}/{person.Id}";
        try
        {
            await SignInAsAdminAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{personPath}");

            await Page.GetByRole(AriaRole.Button, new() { Name = $"Remove from list {person.ListName}" }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{personPath}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("Removed from the mailing list");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("Not a member of any mailing list.");

            await Page.GetByRole(AriaRole.Button, new() { Name = $"Stop following {person.PageTitle}" }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{personPath}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("Stopped following the page");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("Not following any pages.");
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath + "/{id}");
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, [], [person]);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task TheEmailLogAndTheMailingListLinkAPersonThroughToTheirPage()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var person = await SubscriberAdminSeedHelper.SeedPersonAsync(conn, NewToken());
        try
        {
            await SignInAsAdminAsync();

            // The email log row for this person links to their page, by id.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/email-log?q={Uri.EscapeDataString(person.Email)}");
            var row = Page.Locator("table.govuk-table tbody tr", new() { HasText = person.EmailSubject });
            // The row's View and Delete links name the address in their hidden suffix, so find the
            // subscriber link by where it goes.
            await row.Locator($"a[href='{IndexPath}/{person.Id}']").ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{IndexPath}/{person.Id}$"));
            await Expect(Page.Locator("h1")).ToHaveTextAsync(person.Email);

            // The mailing list page links each member to their page.
            await Page.GetByRole(AriaRole.Link, new() { Name = person.ListName }).ClickAsync();
            await Page.Locator($"main a[href='{IndexPath}/{person.Id}']").ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{IndexPath}/{person.Id}$"));
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, [], [person]);
        }
    }

    // Checklist step 65.
    [SkippableFact]
    public async Task TurningEmailsOffThenOn_AsksFirst_AndShowsTheStatusEachTime()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var person = await SubscriberAdminSeedHelper.SeedPersonAsync(conn, NewToken());
        var personPath = $"{IndexPath}/{person.Id}";
        try
        {
            await SignInAsAdminAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{personPath}");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Turn off emails" }).ClickAsync();

            await Expect(Page.Locator("h1")).ToHaveTextAsync($"Stop emailing {person.Email}?");
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath + "/{id}/turn-off");
            Assert.False(await SubscriberAdminSeedHelper.IsSuppressedAsync(conn, person.Email));

            await Page.GetByRole(AriaRole.Button, new() { Name = "Turn off emails" }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{personPath}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("Emails to this address have been turned off");
            await Expect(Page.Locator("main.admin-main strong.govuk-tag").First).ToHaveTextAsync("Emails turned off");
            Assert.True(await SubscriberAdminSeedHelper.IsSuppressedAsync(conn, person.Email));

            // The search list shows the same status.
            await SearchAsync(person.Email);
            await Expect(ResultRows.First).ToContainTextAsync("Emails turned off");

            await Page.GotoAsync($"{_fixture.BaseUrl}{personPath}");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Turn emails back on" }).ClickAsync();
            await Expect(Page.Locator("h1")).ToHaveTextAsync($"Turn emails back on for {person.Email}?");
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath + "/{id}/turn-on");
            Assert.True(await SubscriberAdminSeedHelper.IsSuppressedAsync(conn, person.Email));

            await Page.GetByRole(AriaRole.Button, new() { Name = "Turn emails back on" }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{personPath}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("Emails to this address have been turned back on");
            await Expect(Page.Locator("main.admin-main strong.govuk-tag").First).ToHaveTextAsync("Can be emailed");
            Assert.False(await SubscriberAdminSeedHelper.IsSuppressedAsync(conn, person.Email));
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, [], [person]);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // Checklist step 66, the "keep it so it is never emailed again" choice.
    [SkippableFact]
    public async Task ErasingAPersonAndKeepingTheAddress_RemovesTheirDetails_AndTheAddressCannotBeTurnedBackOn()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var person = await SubscriberAdminSeedHelper.SeedPersonAsync(conn, NewToken());
        try
        {
            await SignInAsAdminAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{IndexPath}/{person.Id}");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Erase this person's data" }).ClickAsync();

            // The confirmation page says what will go.
            await Expect(Page.Locator("h1")).ToHaveTextAsync($"Erase all data about {person.Email}?");
            var main = Page.Locator("main.admin-main");
            await Expect(main).ToContainTextAsync("1 account and sign-up record");
            await Expect(main).ToContainTextAsync("1 mailing list membership");
            await Expect(main).ToContainTextAsync("1 followed page");
            await Expect(main).ToContainTextAsync("a record of the emails we sent (1)");
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath + "/{id}/erase");

            // Pressing the button with nothing chosen changes nothing and says why.
            await Page.GetByRole(AriaRole.Button, new() { Name = "Erase data" }).ClickAsync();
            await Expect(Page.Locator(".govuk-error-summary")).ToContainTextAsync("Select what should happen to the email address");
            await Expect(Page.Locator(".govuk-error-summary")).ToContainTextAsync("Confirm that you understand this cannot be undone");
            Assert.True(await SubscriberAdminSeedHelper.ExistsAsync(conn, person.Email));

            await Page.GetByLabel("Keep it so it is never emailed again").CheckAsync();
            await Page.GetByLabel("I understand this cannot be undone").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Erase data" }).ClickAsync();

            await Page.WaitForURLAsync(new Regex($"{IndexPath}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync("Data for that person has been erased");

            // Their old page has gone, and what is left is a bare row for the address.
            var old = await Page.GotoAsync($"{_fixture.BaseUrl}{IndexPath}/{person.Id}");
            Assert.Equal(404, old!.Status);

            await SearchAsync(person.DisplayName);
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("No one matches your search.");
            await SearchAsync(person.Email);
            await Expect(ResultRows).ToHaveCountAsync(1);
            await Expect(ResultRows.First).ToContainTextAsync("Not given");
            await Expect(ResultRows.First).ToContainTextAsync("Emails turned off");
            await ResultRows.First.GetByRole(AriaRole.Link, new() { Name = person.Email }).ClickAsync();
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("Kept so it is never emailed");
            await Expect(Page.Locator("main.admin-main")).Not.ToContainTextAsync(person.Organisation);
            await Expect(Page.Locator("main.admin-main")).Not.ToContainTextAsync(person.PageTitle);
            await Expect(Page.Locator("main.admin-main")).Not.ToContainTextAsync(person.EmailSubject);

            // Turning emails back on is refused, with the reason, and offers no button.
            await Page.GetByRole(AriaRole.Button, new() { Name = "Turn emails back on" }).ClickAsync();
            await Expect(Page.Locator(".govuk-warning-text")).ToContainTextAsync("asked never to be contacted again");
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Turn emails back on" })).ToHaveCountAsync(0);
            Assert.True(await SubscriberAdminSeedHelper.IsSuppressedAsync(conn, person.Email));
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, [], [person]);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // Checklist step 66, the "forget it completely" choice.
    [SkippableFact]
    public async Task ErasingAPersonAndForgettingTheAddress_RemovesThemFromEverySearch()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var person = await SubscriberAdminSeedHelper.SeedPersonAsync(conn, NewToken());
        try
        {
            await SignInAsAdminAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{IndexPath}/{person.Id}/erase");
            await Page.GetByLabel("Forget it completely").CheckAsync();
            await Page.GetByLabel("I understand this cannot be undone").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Erase data" }).ClickAsync();

            await Page.WaitForURLAsync(new Regex($"{IndexPath}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync("Data for that person has been erased");
            Assert.False(await SubscriberAdminSeedHelper.ExistsAsync(conn, person.Email));

            foreach (var term in new[] { person.Email, person.DisplayName, person.LastName, person.Organisation })
            {
                await SearchAsync(term);
                await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("No one matches your search.");
            }

            var gone = await Page.GotoAsync($"{_fixture.BaseUrl}{IndexPath}/{person.Id}");
            Assert.Equal(404, gone!.Status);
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, [], [person]);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // Checklist step 80.
    [SkippableFact]
    public async Task WithNoSearch_ListsEveryone_PagedByThePageLengthSetting_AndAPartOfAnAddressFilters()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var pageLength = await SubscriberAdminSeedHelper.PageLengthAsync(conn);
        Assert.InRange(pageLength, 1, 200);
        var token = NewToken();
        // One more than a page, so the list is certain to need a second page.
        var emails = await SubscriberAdminSeedHelper.SeedPlainAsync(conn, token, pageLength + 1);
        try
        {
            await SignInAsAdminAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{IndexPath}");

            await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync(new Regex(@"^[1-9]\d* subscribers$"));
            var total = int.Parse((await Page.Locator("main h2.govuk-heading-m").First.TextContentAsync())!.Trim().Split(' ')[0]);
            Assert.True(total > pageLength, $"The heading counts {total} subscribers. The test seeded {pageLength + 1}.");
            await Expect(Page.Locator("main.admin-main")).Not.ToContainTextAsync("people found");
            await Expect(ResultRows).ToHaveCountAsync(pageLength);
            await AxeChecks.ExpectNoViolationsAsync(Page, IndexPath);

            var second = Page.Locator(".govuk-pagination a[href*='page=2']").First;
            await second.ClickAsync();
            await Page.WaitForURLAsync(new Regex(@"page=2"));
            Assert.InRange(await ResultRows.CountAsync(), 1, pageLength);

            // Part of an address narrows the list to the one person.
            await SearchAsync($"pg-{token}-0@");
            await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync("1 person found");
            await Expect(ResultRows).ToHaveCountAsync(1);
            await Expect(ResultRows.First).ToContainTextAsync(emails[0]);

            // A filter that matches everyone seeded pages as well, and keeps the filter on page 2.
            await SearchAsync($"pg-{token}");
            await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync($"{pageLength + 1} people found");
            await Expect(ResultRows).ToHaveCountAsync(pageLength);
            await Page.Locator(".govuk-pagination a[href*='page=2']").First.ClickAsync();
            await Expect(ResultRows).ToHaveCountAsync(1);
            await Expect(Page.GetByLabel("Filter by email address, name or organisation")).ToHaveValueAsync($"pg-{token}");
        }
        finally
        {
            await SubscriberAdminSeedHelper.CleanupAsync(conn, emails, []);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
