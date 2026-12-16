using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// A signed-in visitor signs up for emails from the Email sign-up test page: following the page,
// joining a mailing list, managing both from Email settings, and the unsubscribe link that works
// without signing in. Every test leaves the suite's signed-in user with nothing followed or
// joined, so the run can be repeated and does not disturb other tests.
[Collection("E2E")]
public sealed class EmailSignUpE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string TestPagePath = "email-sign-up-test-page";
    private const string TestPageTitle = "Email sign-up test page";

    private ILocator Content => Page.Locator(".cpb-content");

    private ILocator SuccessBanner => Page.Locator(".govuk-notification-banner--success[role=alert]");

    private ILocator FollowForms => Content.Locator("form[action='/notifications/page/follow']");

    private ILocator UnfollowForms => Content.Locator("form[action='/notifications/page/unfollow']");

    private ILocator ListForm(string action) =>
        Content.Locator($"form[action='/notifications/list/{action}']:has(input[name=listKey][value='development-testing'])");

    private Task OpenTestPageAsync() =>
        Page.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{TestPagePath}");

    // Puts the signed-in user back to following nothing, whatever state a failed run left them in.
    private async Task StopEverythingAsync()
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/notifications/stop-all");
        var stop = Page.Locator("form[action='/notifications/stop-all'] button");
        if (await stop.CountAsync() > 0)
        {
            await stop.ClickAsync();
            await Page.WaitForURLAsync(new Regex("/notifications/?$"));
        }
    }

    // Checklist step 1.
    [SkippableFact]
    public async Task FollowingAPage_ShowsTheStopButton_AndStoppingPutsTheFollowButtonBack()
    {
        try
        {
            await StopEverythingAsync();
            await OpenTestPageAsync();

            await Expect(UnfollowForms).ToHaveCountAsync(0);
            var firstFollow = FollowForms.First.Locator("button");
            await Expect(firstFollow).ToContainTextAsync("Get emails about this page");
            await firstFollow.ClickAsync();

            await Expect(SuccessBanner).ToContainTextAsync("You will get an email when this page changes.");
            await Expect(SuccessBanner).ToHaveCountAsync(1);

            // Every widget on the page reflects the one follow, so no follow button is left.
            await Expect(FollowForms).ToHaveCountAsync(0);
            await Expect(UnfollowForms.First.Locator("button")).ToContainTextAsync("Stop getting emails about this page");

            await UnfollowForms.First.Locator("button").ClickAsync();

            await Expect(SuccessBanner).ToContainTextAsync("You will no longer get emails about this page.");
            await Expect(UnfollowForms).ToHaveCountAsync(0);
            await Expect(FollowForms.First.Locator("button")).ToContainTextAsync("Get emails about this page");
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // The list widget is a link to the join page for everyone. The button on that page joins.
    private async Task JoinFromTheWidgetAsync()
    {
        await Content.Locator("a[href*='/notifications/lists/development-testing/join']").First.ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Join this list" }).ClickAsync();
    }

    // Checklist step 4.
    [SkippableFact]
    public async Task AListWidgetWithItsOwnWording_OffersToJoin_ThenToLeave()
    {
        const string join = "Join the development testing list";
        const string leave = "Leave the development testing list";

        try
        {
            await StopEverythingAsync();
            await OpenTestPageAsync();

            // The widget links to the join page for everyone; only the button there joins.
            var joinLink = Content.Locator("a", new() { HasTextString = join });
            await Expect(joinLink).ToHaveCountAsync(1);
            await Expect(ListForm("join")).ToHaveCountAsync(0);
            await joinLink.ClickAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Join this list" }).ClickAsync();

            // Joining a list returns to the page, which shows the new wording.
            await Page.WaitForURLAsync(new Regex("/email-sign-up-test-page$"));
            await Expect(SuccessBanner).ToContainTextAsync("You have been added to the mailing list.");

            var leaveButton = ListForm("leave").Locator("button", new() { HasTextString = leave });
            await Expect(leaveButton).ToHaveCountAsync(1);
            await Expect(Content.GetByRole(AriaRole.Button, new() { Name = join })).ToHaveCountAsync(0);

            await leaveButton.ClickAsync();
            await Page.WaitForURLAsync(new Regex("/email-sign-up-test-page$"));
            await Expect(SuccessBanner).ToContainTextAsync("You have been removed from the mailing list.");

            await Expect(Content.Locator("a", new() { HasTextString = join })).ToHaveCountAsync(1);
            await Expect(Content.GetByRole(AriaRole.Button, new() { Name = leave })).ToHaveCountAsync(0);
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // Checklist steps 7 and 8.
    [SkippableFact]
    public async Task EmailSettings_ListsWhatIsFollowedAndJoined_LetsOneBeLeft_AndStopAllEmailsClearsTheRest()
    {
        try
        {
            await StopEverythingAsync();
            await OpenTestPageAsync();
            await FollowForms.First.Locator("button").ClickAsync();
            await Expect(UnfollowForms.First).ToBeVisibleAsync();
            await JoinFromTheWidgetAsync();
            // Joining returns to the page; open Email settings to see the result.
            await Expect(ListForm("leave").First).ToBeVisibleAsync();
            await Page.GotoAsync($"{Fixture.BaseUrl}/notifications");

            var main = Page.Locator("main");
            var pageRow = main.Locator("tr", new() { HasTextString = TestPageTitle });
            var listRow = main.Locator("tr:has(form[action='/notifications/list/leave'])");
            await Expect(main.GetByRole(AriaRole.Heading, new() { Name = "Pages you are following" })).ToBeVisibleAsync();
            await Expect(pageRow).ToHaveCountAsync(1);
            await Expect(main.GetByRole(AriaRole.Heading, new() { Name = "Mailing lists you have joined" })).ToBeVisibleAsync();
            await Expect(listRow).ToHaveCountAsync(1);

            // Leave the list from here: the page stays followed.
            await listRow.GetByRole(AriaRole.Button, new() { Name = "Leave" }).ClickAsync();
            await Expect(listRow).ToHaveCountAsync(0);
            await Expect(main.GetByRole(AriaRole.Heading, new() { Name = "Mailing lists you have joined" })).ToHaveCountAsync(0);
            await Expect(pageRow).ToHaveCountAsync(1);

            // Join again so Stop all emails has both kinds to remove.
            await OpenTestPageAsync();
            await JoinFromTheWidgetAsync();
            // Joining returns to the page; open Email settings to see the result.
            await Expect(ListForm("leave").First).ToBeVisibleAsync();
            await Page.GotoAsync($"{Fixture.BaseUrl}/notifications");
            await Expect(listRow).ToHaveCountAsync(1);

            await main.GetByRole(AriaRole.Button, new() { Name = "Stop all email notifications" }).ClickAsync();
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Stop all email notifications");
            await Expect(main).ToContainTextAsync("1 page and 1 mailing list");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Stop all email notifications" }).ClickAsync();

            await Expect(main).ToContainTextAsync("You are not signed up to any email notifications");
            await Expect(pageRow).ToHaveCountAsync(0);
            await Expect(listRow).ToHaveCountAsync(0);

            await OpenTestPageAsync();
            await Expect(UnfollowForms).ToHaveCountAsync(0);
            await Expect(ListForm("leave")).ToHaveCountAsync(0);
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // ---- a visitor who is not signed in, and the "Only people signed in" setting --------------
    //
    // These open the page in a fresh context, which has no cookies, so nobody is signed in. They
    // stop at the join page and never submit an address, so the run sends no email.

    private async Task<IPage> SignedOutVisitorAsync(IBrowserContext context)
    {
        var visitor = await context.NewPageAsync();
        visitor.SetDefaultNavigationTimeout(60000);
        return visitor;
    }

    private static async Task ExpectSignInOnlyAsync(IPage visitor)
    {
        await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Get emails about Development testing list");
        // The sign-in is a POST button, so a link on another site cannot start it. The page, when
        // there is one, goes in a hidden field. The one-time value is issued by the POST.
        await Assertions.Expect(visitor.Locator("form[action='/notifications/lists/development-testing/sign-in']"))
            .ToHaveCountAsync(1);
        await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = "Sign in to join this list" }))
            .ToHaveCountAsync(1);
        await Assertions.Expect(visitor.Locator("a[href*='/sign-in']")).ToHaveCountAsync(0);
        await Assertions.Expect(visitor.Locator("input[name=email]")).ToHaveCountAsync(0);
        await Assertions.Expect(visitor.Locator("form[action='/notifications/lists/development-testing/join']")).ToHaveCountAsync(0);
    }

    [SkippableFact]
    public async Task SignedOut_AListWidgetThatNeedsASignIn_LeadsToSignInOnly()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);
        await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{TestPagePath}");

        await visitor.Locator(".cpb-content a", new() { HasTextString = "Get list emails after you sign in" }).ClickAsync();

        await Assertions.Expect(visitor).ToHaveURLAsync(
            new Regex(@"/notifications/lists/development-testing/join\?from=[0-9a-f-]{36}&signIn=true$"));
        await ExpectSignInOnlyAsync(visitor);
    }

    [SkippableFact]
    public async Task SignedOut_AListWidgetOpenToEveryone_LeadsToTheAddressForm()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);
        await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{TestPagePath}");

        await visitor.Locator(".cpb-content a", new() { HasTextString = "Join the development testing list" }).ClickAsync();

        await Assertions.Expect(visitor).ToHaveURLAsync(new Regex(@"/notifications/lists/development-testing/join\?from=[0-9a-f-]{36}$"));
        await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Get emails about Development testing list");
        await Assertions.Expect(visitor.Locator("label[for=email]")).ToHaveTextAsync("Email address");
        await Assertions.Expect(visitor.Locator("form input[type=hidden][name=from]")).ToHaveCountAsync(1);
        await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/lists/{key}/join?from={page}");
        await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = "Sign in instead" }))
            .ToHaveAttributeAsync("formaction", "/notifications/lists/development-testing/sign-in");
    }

    // The join page is a URL anyone can type. Without a published page that offers the list, it
    // says the list is not available, with no list name, no form and no sign-in: no source, an
    // unknown page, or a value that is not a page id.
    [SkippableTheory]
    [InlineData("")]
    [InlineData("?from=00000000-0000-0000-0000-000000000000")]
    [InlineData("?from=7d1c2a0e-5b7f-4c8e-9d3a-1f2e3d4c5b6a")]
    [InlineData("?from=not-a-page")]
    public async Task SignedOut_TheJoinPage_WithoutAPageThatOffersIt_SaysItIsNotAvailable(string query)
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/lists/development-testing/join{query}");

        await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This mailing list is not available");
        await Assertions.Expect(visitor.Locator("form[action*='/join']")).ToHaveCountAsync(0);
        await Assertions.Expect(visitor.Locator("form[action*='/sign-in']")).ToHaveCountAsync(0);
    }

    // Checklist step 9: the link in an email is opened by someone who is not signed in. The token
    // is minted the way the app does (random, stored only as a SHA-256 hash) for a seeded follower.
    [SkippableFact]
    public async Task TheUnsubscribeLink_WorksWithoutSigningIn_AfterAConfirmStep()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E unsubscribe link", 1);
        try
        {
            var token = await SeedUnsubscribeTokenAsync(conn, seeded.Followers[0].Id, seeded.PageId);

            // A fresh context has no cookies, so nobody is signed in.
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await anonymous.NewPageAsync();
            visitor.SetDefaultNavigationTimeout(60000);
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/unsubscribe/{token}");

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Stop these emails");
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync(seeded.Title);
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/unsubscribe/{token}");
            Assert.Equal(1, await FollowCountAsync(conn, seeded.PageId));

            await visitor.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe" }).ClickAsync();

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You have unsubscribed");
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/unsubscribe/{token} (done)");
            Assert.Equal(0, await FollowCountAsync(conn, seeded.PageId));

            // The link has been used, so opening it again shows the same page as an unknown link.
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/unsubscribe/{token}");
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This link has already been used or is no longer valid");
        }
        finally
        {
            await DeleteTokensAsync(conn, seeded.Followers[0].Id);
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    // The button that a mail client shows from the List-Unsubscribe header. The client sends a POST
    // with no cookies and no antiforgery token. The body is empty or "List-Unsubscribe=One-Click".
    [SkippableFact]
    public async Task TheOneClickUnsubscribePost_FromAMailClient_UnsubscribesWithNoConfirmStep()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E one-click unsubscribe", 2);
        var mailClient = await Playwright.APIRequest.NewContextAsync(new() { BaseURL = Fixture.BaseUrl });
        try
        {
            var emptyToken = await SeedUnsubscribeTokenAsync(conn, seeded.Followers[0].Id, seeded.PageId);
            var formToken = await SeedUnsubscribeTokenAsync(conn, seeded.Followers[1].Id, seeded.PageId);
            Assert.Equal(2, await FollowCountAsync(conn, seeded.PageId));

            // An empty POST, as RFC 8058 allows.
            var empty = await mailClient.PostAsync($"/notifications/unsubscribe/{emptyToken}");
            Assert.Equal(200, empty.Status);
            Assert.Equal(1, await FollowCountAsync(conn, seeded.PageId));

            // The same POST again. The subscription is already gone, so this is still a success.
            var repeat = await mailClient.PostAsync($"/notifications/unsubscribe/{emptyToken}");
            Assert.Equal(200, repeat.Status);

            // The body that RFC 8058 tells a mail client to send.
            var form = await mailClient.PostAsync($"/notifications/unsubscribe/{formToken}", new()
            {
                Headers = new Dictionary<string, string>
                {
                    ["Content-Type"] = "application/x-www-form-urlencoded"
                },
                Data = "List-Unsubscribe=One-Click"
            });
            Assert.Equal(200, form.Status);
            Assert.Equal(0, await FollowCountAsync(conn, seeded.PageId));

            // A token that the service never issued.
            var unknown = await mailClient.PostAsync("/notifications/unsubscribe/not-a-real-token");
            Assert.Equal(404, unknown.Status);
        }
        finally
        {
            await mailClient.DisposeAsync();
            foreach (var follower in seeded.Followers)
            {
                await DeleteTokensAsync(conn, follower.Id);
            }

            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    // Mints a token the way the app does: random, stored only as a SHA-256 hash.
    private static async Task<string> SeedUnsubscribeTokenAsync(NpgsqlConnection conn, Guid subscriberId, Guid pageId)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO subscriber_tokens
                (id, subscriber_id, email_normalised, token_hash, scope, page_node_id, created_at_utc)
            VALUES (@id, @subscriberId, (SELECT email_normalised FROM subscribers WHERE id = @subscriberId),
                    @hash, 'UnsubscribePage', @pageId, @now)
            """;
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("subscriberId", subscriberId);
        cmd.Parameters.AddWithValue("hash", hash);
        cmd.Parameters.AddWithValue("pageId", pageId);
        cmd.Parameters.AddWithValue("now", DateTime.UtcNow);
        await cmd.ExecuteNonQueryAsync();
        return token;
    }

    private static async Task DeleteTokensAsync(NpgsqlConnection conn, Guid subscriberId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM subscriber_tokens WHERE subscriber_id = @id";
        cmd.Parameters.AddWithValue("id", subscriberId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> FollowCountAsync(NpgsqlConnection conn, Guid pageId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM page_subscriptions WHERE page_node_id = @id";
        cmd.Parameters.AddWithValue("id", pageId);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
