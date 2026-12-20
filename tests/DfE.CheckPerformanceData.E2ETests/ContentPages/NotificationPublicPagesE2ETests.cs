using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// The public notification pages, in the browser: the page an old or unknown link opens, a list that
// asks for names (join page, confirm page and the signed-in join), a follow of a page that is not
// published, the preferences page acting on the whole address, the privacy notice, the no-store
// header and no third-party analytics. Each test uses its own addresses and removes the rows it made.
[Collection("E2E")]
public sealed class NotificationPublicPagesE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string SignUpPageId = "00000000-cd94-4a01-8f01-0000000e010a";
    private const string SignUpPagePath = "email-sign-up-test-page";
    private const string NamesListKey = "development-testing-with-names";
    private const string NamesListName = "Development testing list that asks for a name";

    private async Task<IPage> SignedOutVisitorAsync(IBrowserContext context)
    {
        var visitor = await context.NewPageAsync();
        visitor.SetDefaultNavigationTimeout(60000);
        return visitor;
    }

    private static void ExpectNoStore(IResponse? response)
    {
        Assert.NotNull(response);
        var cacheControl = response!.Headers.TryGetValue("cache-control", out var value) ? value : "";
        Assert.Contains("no-store", cacheControl);
    }

    // ---- links that no longer work --------------------------------------------------------------

    // Unknown, revoked and expired links all open the same page, so the page cannot be used to
    // test whether a guessed token is real.
    [SkippableTheory]
    [InlineData("/notifications/unsubscribe/not-a-real-token", "This link has already been used or is no longer valid", "If you used this link to unsubscribe")]
    [InlineData("/notifications/preferences/not-a-real-token", "This link has expired", "No changes have been made.")]
    public async Task AnUnknownEmailLink_SaysTheLinkIsDead_AndHowToManageEmails(string path, string heading, string explanation)
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        var response = await visitor.GotoAsync($"{Fixture.BaseUrl}{path}");

        Assert.Equal(200, response!.Status);
        ExpectNoStore(response);
        await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync(heading);
        await Assertions.Expect(visitor).ToHaveTitleAsync(new Regex("^" + Regex.Escape(heading)));
        var main = visitor.Locator("main");
        await Assertions.Expect(main).ToContainTextAsync(explanation);
        await Assertions.Expect(main).ToContainTextAsync("To manage your emails:");
        await Assertions.Expect(main.GetByRole(AriaRole.Link, new() { Name = "sign in to manage your email notifications" }))
            .ToHaveAttributeAsync("href", "/notifications");
        await Assertions.Expect(main.Locator("ul.govuk-list--bullet li").Nth(1))
            .ToHaveTextAsync("or use the link in a newer email from Check performance data");
        await AxeChecks.ExpectNoViolationsAsync(visitor, $"{path} (expired)");
    }

    [SkippableFact]
    public async Task AnExpiredUnsubscribeLink_OpensTheExpiredPage_AndUnsubscribesNobody()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E expired unsubscribe", 1);
        try
        {
            var token = await SeedTokenAsync(
                conn, seeded.Followers[0].Id, "UnsubscribePage", seeded.PageId, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1));

            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/unsubscribe/{token}");

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This link has already been used or is no longer valid");
            await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe" })).ToHaveCountAsync(0);
            Assert.Equal(1, await CountAsync(conn, "SELECT count(*) FROM page_subscriptions WHERE page_node_id = @id", seeded.PageId));
        }
        finally
        {
            await ExecuteAsync(conn, "DELETE FROM subscriber_tokens WHERE subscriber_id = @id", seeded.Followers[0].Id);
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    // ---- a list that asks for names ---------------------------------------------------------------

    [SkippableFact]
    public async Task SignedOut_AListThatRequiresNames_AsksForThemWithoutOptional_AndTheConfirmPageLetsThemBeChanged()
    {
        var address = $"e2e-names-{Guid.NewGuid():N}@example.test";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await ExecuteAsync(conn, "DELETE FROM notification_rate_limits");
        try
        {
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{SignUpPagePath}");

            await visitor.Locator($".cpb-content a[href='/notifications/lists/{NamesListKey}/join?from={SignUpPageId}']").ClickAsync();

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync($"Get emails about {NamesListName}");
            await Assertions.Expect(visitor.Locator("label[for=firstName]")).ToHaveTextAsync("First name");
            await Assertions.Expect(visitor.Locator("label[for=lastName]")).ToHaveTextAsync("Last name");

            await visitor.Locator("#firstName").FillAsync("Ada");
            await visitor.Locator("#lastName").FillAsync("Lovelace");
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Continue" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");
            await Assertions.Expect(visitor).ToHaveURLAsync($"{Fixture.BaseUrl}/notifications/lists/{NamesListKey}/check-your-email");

            var confirmPath = await ConfirmPathFromTheEmailLogAsync(conn, address, "list-signup-confirmation");
            var confirm = await visitor.GotoAsync($"{Fixture.BaseUrl}{confirmPath}");

            ExpectNoStore(confirm);
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Confirm your email address");
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync("You can change the name below before it is stored.");
            await Assertions.Expect(visitor.Locator("main")).Not.ToContainTextAsync("change or remove the name");
            await Assertions.Expect(visitor.Locator("label[for=firstName]")).ToHaveTextAsync("First name");
            await Assertions.Expect(visitor.Locator("label[for=lastName]")).ToHaveTextAsync("Last name");
            await Assertions.Expect(visitor.Locator("#firstName")).ToHaveValueAsync("Ada");
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/confirm/{token} (names required)");

            await visitor.Locator("#firstName").FillAsync("Augusta");
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");
            Assert.Equal("Augusta", await ScalarAsync(conn, """
                SELECT ls.first_name FROM list_subscriptions ls
                JOIN subscribers s ON s.id = ls.subscriber_id
                JOIN mailing_lists l ON l.id = ls.mailing_list_id
                WHERE s.email_normalised = @id AND l.key = 'development-testing-with-names'
                """, address));
        }
        finally
        {
            await CleanUpAddressAsync(conn, address);
        }
    }

    // The seeded list requires names. For the duration of this test it asks for them as optional,
    // and the finally block puts it back.
    [SkippableFact]
    public async Task SignedOut_AListWithOptionalNames_LabelsBothFieldsOptional()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var original = (string)(await ScalarAsync(conn, "SELECT name_collection FROM mailing_lists WHERE key = @id", NamesListKey))!;
        try
        {
            await ExecuteAsync(conn, "UPDATE mailing_lists SET name_collection = 'Optional' WHERE key = @id", NamesListKey);

            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{SignUpPagePath}");
            await visitor.Locator($".cpb-content a[href='/notifications/lists/{NamesListKey}/join?from={SignUpPageId}']").ClickAsync();

            await Assertions.Expect(visitor.Locator("label[for=firstName]")).ToHaveTextAsync("First name (optional)");
            await Assertions.Expect(visitor.Locator("label[for=lastName]")).ToHaveTextAsync("Last name (optional)");
        }
        finally
        {
            await using var restore = conn.CreateCommand();
            restore.CommandText = "UPDATE mailing_lists SET name_collection = @value WHERE key = @key";
            restore.Parameters.AddWithValue("value", original);
            restore.Parameters.AddWithValue("key", NamesListKey);
            await restore.ExecuteNonQueryAsync();
        }
    }

    // The suite's signed-in user has no first or last name on the sign-in. A list that requires
    // names cannot join them silently: both ways in show the name form, store nothing and show no
    // "added" banner.
    [SkippableFact]
    public async Task SignedIn_JoiningAListThatRequiresNames_WithNoNamesOnTheSignIn_ShowsTheNameForm_AndNoBanner()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await StopEverythingAsync();
        try
        {
            // The widget links to the join page. Its "Join this list" button posts the join, which
            // answers with the names form.
            await Page.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{SignUpPagePath}");
            await Page.Locator($".cpb-content a.gem-c-single-page-notification-button__submit[href*='/notifications/lists/{NamesListKey}/join']").ClickAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Join this list" }).ClickAsync();
            await ExpectTheSignedInNameFormAsync();

            // The join form on the join page for another list, posted for the names list.
            await Page.GotoAsync($"{Fixture.BaseUrl}/notifications/lists/development-testing/join?from={SignUpPageId}");
            var form = Page.Locator("form[action='/notifications/list/join']:has(input[name=listKey][value='development-testing'])").First;
            var response = await Page.RunAndWaitForResponseAsync(
                () => form.EvaluateAsync(
                    $"f => {{ f.querySelector('input[name=listKey]').value = '{NamesListKey}'; f.requestSubmit(); }}"),
                r => r.Url.EndsWith("/notifications/list/join") && r.Request.Method == "POST");

            Assert.Equal(200, response.Status);
            ExpectNoStore(response);
            await ExpectTheSignedInNameFormAsync();
            Assert.Equal(0L, await CountAsync(conn, """
                SELECT count(*) FROM list_subscriptions ls
                JOIN subscribers s ON s.id = ls.subscriber_id
                JOIN mailing_lists l ON l.id = ls.mailing_list_id
                WHERE s.user_sub = @id AND l.key = 'development-testing-with-names'
                """, "00000000-0000-0000-0000-000000000001"));
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // ---- a signed-in visitor joins a list only when they ask to ----------------------------------

    private const string SuiteUserSub = "00000000-0000-0000-0000-000000000001";

    private const string DevelopmentListMembershipSql = """
        SELECT count(*) FROM list_subscriptions ls
        JOIN subscribers s ON s.id = ls.subscriber_id
        JOIN mailing_lists l ON l.id = ls.mailing_list_id
        WHERE s.user_sub = @id AND l.key = 'development-testing'
        """;

    // A direct visit to the join page shows a page that asks. Only its button, a POST with an
    // antiforgery token, joins.
    [SkippableFact]
    public async Task ChoosingDailySummary_IsSavedAndShownAfterReload()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await StopEverythingAsync();
        try
        {
            // Joining a list gives the signed-in user a subscriber row, so the choice is offered.
            await Page.GotoAsync($"{Fixture.BaseUrl}/notifications/lists/development-testing/join?from={SignUpPageId}");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Join this list" }).ClickAsync();
            await Page.WaitForURLAsync($"**{FixtureContent.WidgetsPath}/{SignUpPagePath}");

            await Page.GotoAsync($"{Fixture.BaseUrl}/notifications");
            await Expect(Page.GetByLabel("Immediately each time a page changes")).ToBeCheckedAsync();
            await Page.GetByLabel("Daily summary").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save how often" }).ClickAsync();

            await Expect(Page.Locator(".govuk-notification-banner"))
                .ToContainTextAsync("Your email preference has been saved.");
            await Page.ReloadAsync();
            await Expect(Page.GetByLabel("Daily summary")).ToBeCheckedAsync();
            await AxeChecks.ExpectNoViolationsAsync(Page, "/notifications (how often)");
        }
        finally
        {
            await StopEverythingAsync();
            await ExecuteAsync(conn, "UPDATE subscribers SET digest_cadence = 'Immediate' WHERE user_sub = @sub",
                ("sub", SuiteUserSub));
        }
    }

    [SkippableFact]
    public async Task SignedIn_ADirectVisitToTheJoinPage_AsksFirst_AndOnlyTheButtonJoins()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await StopEverythingAsync();
        try
        {
            var response = await Page.GotoAsync(
                $"{Fixture.BaseUrl}/notifications/lists/development-testing/join?from={SignUpPageId}");

            Assert.Equal(200, response!.Status);
            ExpectNoStore(response);
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Get emails about Development testing list");
            var join = Page.GetByRole(AriaRole.Button, new() { Name = "Join this list" });
            await Expect(join).ToBeVisibleAsync();
            await Expect(Page.Locator("form[action='/notifications/list/join'] input[name=__RequestVerificationToken]")).ToHaveCountAsync(1);
            await Expect(Page.Locator("input[name=email]")).ToHaveCountAsync(0);
            await AxeChecks.ExpectNoViolationsAsync(Page, "/notifications/lists/{key}/join (signed in)");
            Assert.Equal(0L, await CountAsync(conn, DevelopmentListMembershipSql, SuiteUserSub));

            await join.ClickAsync();

            await Page.WaitForURLAsync($"**{FixtureContent.WidgetsPath}/{SignUpPagePath}");
            // The join returns the visitor to the page named by from, which shows the banner and the
            // Leave button.
            await Expect(Page.Locator(".govuk-notification-banner--success[role=alert]"))
                .ToContainTextAsync("You have been added to the mailing list.");
            await Expect(Page.Locator(".cpb-content form[action='/notifications/list/leave']").First).ToBeVisibleAsync();

            Assert.Equal(1L, await CountAsync(conn, DevelopmentListMembershipSql, SuiteUserSub));
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // A page on another site links to the join page and to the sign-in route, with and without a
    // made-up one-time value. None of these joins the signed-in visitor.
    [SkippableFact]
    public async Task SignedIn_AGetFromAnotherSite_JoinsNothing()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await StopEverythingAsync();
        const string otherSite = "https://another-site.test";
        try
        {
            foreach (var path in new[]
                     {
                         $"/notifications/lists/development-testing/join?from={SignUpPageId}",
                         $"/notifications/lists/development-testing/join?from={SignUpPageId}&intent=0123456789ABCDEF",
                         $"/notifications/lists/development-testing/sign-in?from={SignUpPageId}&intent=0123456789ABCDEF"
                     })
            {
                await Page.RouteAsync($"{otherSite}/**", route => route.FulfillAsync(new RouteFulfillOptions
                {
                    ContentType = "text/html",
                    Body = $"<!DOCTYPE html><title>Elsewhere</title><a id=\"go\" href=\"{Fixture.BaseUrl}{path}\">Free prize</a>"
                }));
                await Page.GotoAsync($"{otherSite}/");
                await Page.Locator("#go").ClickAsync();
                await Page.WaitForURLAsync(new Regex("/notifications/lists/development-testing/join"));
                await Page.UnrouteAsync($"{otherSite}/**");

                await Expect(Page.Locator("h1")).ToHaveTextAsync("Get emails about Development testing list");
                await Expect(Page.Locator(".govuk-notification-banner")).ToHaveCountAsync(0);
                Assert.Equal(0L, await CountAsync(conn, DevelopmentListMembershipSql, SuiteUserSub));
            }
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // A link on another site to the page-follow sign-in route follows nothing. The route asks
    // first, and the button on that page is the click that follows the page.
    [SkippableFact]
    public async Task SignedIn_AGetOfThePageFollowSignIn_AsksFirst_AndFollowsOnlyOnTheClick()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await StopEverythingAsync();
        const string followSql = """
            SELECT count(*) FROM page_subscriptions ps
            JOIN subscribers s ON s.id = ps.subscriber_id
            WHERE s.user_sub = @id AND ps.page_node_id = '00000000-cd94-4a01-8f01-0000000e010a'
            """;
        try
        {
            foreach (var query in new[] { "", "&intent=0123456789ABCDEF" })
            {
                await Page.GotoAsync($"{Fixture.BaseUrl}/notifications/sign-in?page={SignUpPageId}{query}");

                await Expect(Page.Locator("h1")).ToHaveTextAsync("Get emails about this page");
                await Expect(Page.Locator(".govuk-notification-banner")).ToHaveCountAsync(0);
                Assert.Equal(0L, await CountAsync(conn, followSql, SuiteUserSub));
            }

            await Page.GetByRole(AriaRole.Button, new() { Name = "Get emails about this page" }).ClickAsync();

            await Expect(Page.Locator(".govuk-notification-banner")).ToContainTextAsync("You will get an email when this page changes.");
            Assert.Equal(1L, await CountAsync(conn, followSql, SuiteUserSub));
        }
        finally
        {
            await StopEverythingAsync();
        }
    }

    // A list that no published page offers cannot be joined by a signed-in visitor.
    [SkippableFact]
    public async Task SignedIn_TheJoinPage_WithoutAPageThatOffersTheList_SaysItIsNotAvailable()
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/notifications/lists/development-testing/join");

        await Expect(Page.Locator("h1")).ToHaveTextAsync("This mailing list is not available");
        await Expect(Page.Locator("main")).ToContainTextAsync("Use the sign-up button on the page that offers this mailing list.");
        await Expect(Page.Locator("form[action*='/join']")).ToHaveCountAsync(0);
    }

    private async Task ExpectTheSignedInNameFormAsync()
    {
        await Expect(Page.Locator("h1")).ToHaveTextAsync($"Get emails about {NamesListName}");
        await Expect(Page.Locator($"form[action='/notifications/lists/{NamesListKey}/join-names']")).ToHaveCountAsync(1);
        await Expect(Page.Locator("label[for=firstName]")).ToHaveTextAsync("First name");
        await Expect(Page.Locator("label[for=lastName]")).ToHaveTextAsync("Last name");
        await Expect(Page.Locator("input[name=email]")).ToHaveCountAsync(0);
        await Expect(Page.Locator(".govuk-notification-banner")).ToHaveCountAsync(0);
    }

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

    // ---- a page that is not there -------------------------------------------------------------

    [SkippableFact]
    public async Task FollowingAPageThatIsNotPublished_Is404_FromTheFollowButton_AndFromTheSignInLink()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var unpublished = await PageFollowerSeedHelper.SeedAsync(conn, "E2E unpublished follow", 0);
        await StopEverythingAsync();
        try
        {
            foreach (var pageId in new[] { unpublished.PageId, Guid.NewGuid() })
            {
                // A follow button posted for the page, as a widget on it would post.
                await Page.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{SignUpPagePath}");
                var form = Page.Locator(".cpb-content form[action='/notifications/page/follow']").First;
                await Expect(form).ToHaveCountAsync(1);
                var follow = await Page.RunAndWaitForResponseAsync(
                    () => form.EvaluateAsync(
                        $"f => {{ f.querySelector('input[name=pageNodeId]').value = '{pageId}'; f.requestSubmit(); }}"),
                    r => r.Url.EndsWith("/notifications/page/follow") && r.Request.Method == "POST");
                Assert.Equal(404, follow.Status);
                await Page.WaitForURLAsync("**/notifications/page/follow");

                var signIn = await Page.GotoAsync($"{Fixture.BaseUrl}/notifications/sign-in?page={pageId}");
                Assert.Equal(404, signIn!.Status);

                Assert.Equal(0L, await CountAsync(conn, "SELECT count(*) FROM page_subscriptions WHERE page_node_id = @id", pageId));
            }

            // Signed out, the sign-in link is refused before any trip to the sign-in service.
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            var anonymousSignIn = await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/sign-in?page={unpublished.PageId}");
            Assert.Equal(404, anonymousSignIn!.Status);
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, unpublished);
        }
    }

    // ---- the preferences page acts on the whole address -------------------------------------------

    [SkippableFact]
    public async Task ThePreferencesPage_StopAndLeave_AlsoStopTheSignedInAccountOnTheSameAddress()
    {
        var address = $"e2e-prefs-{Guid.NewGuid():N}@example.test";
        var listKey = $"e2e-prefs-{Guid.NewGuid():N}"[..24];
        var listName = $"E2E preferences list {listKey}";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var page = await PageFollowerSeedHelper.SeedAsync(conn, "E2E preferences page", 0);
        var listId = Guid.NewGuid();
        var anonymousId = Guid.NewGuid();
        var signedInId = Guid.NewGuid();
        try
        {
            await ExecuteAsync(conn, """
                INSERT INTO mailing_lists (id, key, name, is_active, name_collection, created_at_utc)
                VALUES (@id, @key, @name, true, 'None', now())
                """, ("id", listId), ("key", listKey), ("name", listName));
            foreach (var (id, sub) in new[] { (anonymousId, (string?)null), (signedInId, $"dsi-{signedInId:N}") })
            {
                await ExecuteAsync(conn, """
                    INSERT INTO subscribers (id, user_sub, email_normalised, origin, confirmed_at_utc, digest_cadence, created_at_utc)
                    VALUES (@id, @sub, @email, @origin, now(), 'Immediate', now())
                    """, ("id", id), ("sub", (object?)sub ?? DBNull.Value), ("email", address),
                    ("origin", sub is null ? "Anonymous" : "SignedIn"));
                await ExecuteAsync(conn, """
                    INSERT INTO page_subscriptions (id, subscriber_id, page_node_id, created_at_utc)
                    VALUES (@id, @sub, @page, now())
                    """, ("id", Guid.NewGuid()), ("sub", id), ("page", page.PageId));
                await ExecuteAsync(conn, """
                    INSERT INTO list_subscriptions (id, subscriber_id, mailing_list_id, created_at_utc)
                    VALUES (@id, @sub, @list, now())
                    """, ("id", Guid.NewGuid()), ("sub", id), ("list", listId));
            }

            var token = await SeedTokenAsync(conn, anonymousId, "ManagePreferences", pageId: null, expiresAtUtc: null);

            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            var response = await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/preferences/{token}");
            ExpectNoStore(response);
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Your email notifications");

            await visitor.GetByRole(AriaRole.Button, new() { Name = $"Stop getting emails about {page.Title}" }).ClickAsync();
            await Assertions.Expect(visitor.Locator(".govuk-notification-banner"))
                .ToContainTextAsync("You will no longer get emails about this page.");
            Assert.Equal(0L, await CountAsync(conn, "SELECT count(*) FROM page_subscriptions WHERE page_node_id = @id", page.PageId));
            Assert.Equal(2L, await CountAsync(conn, "SELECT count(*) FROM list_subscriptions WHERE mailing_list_id = @id", listId));

            await visitor.GetByRole(AriaRole.Button, new() { Name = $"Leave {listName}" }).ClickAsync();
            await Assertions.Expect(visitor.Locator(".govuk-notification-banner")).ToContainTextAsync("You have left the mailing list.");
            Assert.Equal(0L, await CountAsync(conn, "SELECT count(*) FROM list_subscriptions WHERE mailing_list_id = @id", listId));
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync("You are not getting any email notifications.");
        }
        finally
        {
            await CleanUpAddressAsync(conn, address);
            await ExecuteAsync(conn, "DELETE FROM mailing_lists WHERE id = @id", listId);
            await PageFollowerSeedHelper.CleanupAsync(conn, page);
        }
    }

    // ---- what every visitor is told, and what the browser keeps -----------------------------------

    [SkippableFact]
    public async Task ThePrivacyNotice_SaysEmailLinksStopWorking12MonthsAfterTheEmailIsSent()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        await visitor.GotoAsync($"{Fixture.BaseUrl}/privacy");

        await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync(
            "The unsubscribe and preferences links in an email stop working 12 months after we send the email.");
        await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync(
            "You can still stop emails from your preferences page or by using the link in a newer email.");
    }

    [SkippableFact]
    public async Task ThePrivacyNotice_SaysTheRecordOfEachEmailIsDeleted400DaysAfterTheSendFinishes()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        await visitor.GotoAsync($"{Fixture.BaseUrl}/privacy");

        await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync(
            "We keep a record of each email update we send you for 400 days after the send finishes. We then delete it.");
    }

    // Pages that can show an address or a token tell the browser and any proxy not to keep a copy.
    [SkippableTheory]
    [InlineData("/contact")]
    [InlineData("/Search/Feedback")]
    [InlineData("/notifications/preview-link")]
    [InlineData("/notifications/lists/development-testing/join")]
    [InlineData("/notifications/pages/00000000-cd94-4a01-8f01-0000000e010b/follow")]
    [InlineData("/notifications/confirm/not-a-real-token")]
    public async Task APageThatCanShowAnAddressOrAToken_IsSentNoStore(string path)
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        var response = await visitor.GotoAsync($"{Fixture.BaseUrl}{path}");

        Assert.Equal(200, response!.Status);
        ExpectNoStore(response);
    }

    // A visitor who accepted analytics cookies gets the tag manager and session recording scripts
    // on an ordinary page, and on no notifications page.
    [SkippableFact]
    public async Task AVisitorWhoAcceptedAnalytics_GetsNoAnalyticsScriptsOnTheNotificationsPages()
    {
        await using var consenting = await Browser.NewContextAsync();
        await consenting.AddCookiesAsync([new Cookie
        {
            Name = "cookies_policy",
            Value = Uri.EscapeDataString("{\"analytics\":true}"),
            Url = Fixture.BaseUrl
        }]);
        var visitor = await SignedOutVisitorAsync(consenting);

        // The control: an ordinary page has both scripts for this visitor.
        await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{SignUpPagePath}");
        var ordinary = await visitor.ContentAsync();
        Assert.Contains("googletagmanager.com/gtm.js", ordinary);
        Assert.Contains("clarity.ms/tag", ordinary);

        foreach (var path in new[]
                 {
                     $"/notifications/lists/{NamesListKey}/join?from={SignUpPageId}",
                     "/notifications/lists/development-testing/join",
                     "/notifications/pages/00000000-cd94-4a01-8f01-0000000e010b/follow",
                     "/notifications/preview-link",
                     "/notifications/unsubscribe/not-a-real-token",
                     "/notifications/preferences/not-a-real-token",
                     "/notifications/confirm/not-a-real-token"
                 })
        {
            var response = await visitor.GotoAsync($"{Fixture.BaseUrl}{path}");
            Assert.Equal(200, response!.Status);
            var html = await visitor.ContentAsync();
            Assert.False(html.Contains("googletagmanager.com", StringComparison.Ordinal), $"Tag manager script on {path}");
            Assert.False(html.Contains("clarity.ms", StringComparison.Ordinal), $"Session recording script on {path}");
            Assert.Equal("no-referrer", response.Headers.TryGetValue("referrer-policy", out var policy) ? policy : null);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------

    // The email log masks the token in the confirmation link. The test checks that the logged email
    // holds the masked link, then gives the newest confirm token of the address a value it knows,
    // stored as a SHA-256 hash like the app does. The email is sent after the response, so the test
    // waits for the row.
    private static async Task<string> ConfirmPathFromTheEmailLogAsync(NpgsqlConnection conn, string address, string clientReference)
    {
        string? body = null;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (body is null && DateTime.UtcNow < deadline)
        {
            await using var logged = conn.CreateCommand();
            logged.CommandText = """
                SELECT COALESCE(personalisation ->> 'body', personalisation ->> 'ConfirmUrl') FROM email_log_entries
                WHERE recipient = @address AND client_reference = @reference
                ORDER BY created_at_utc DESC LIMIT 1
                """;
            logged.Parameters.AddWithValue("address", address);
            logged.Parameters.AddWithValue("reference", clientReference);
            body = (string?)await logged.ExecuteScalarAsync();
            if (body is null) await Task.Delay(200);
        }
        Assert.NotNull(body);
        Assert.Contains("/notifications/confirm/[redacted]", body);

        var token = NewToken();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE subscriber_tokens SET token_hash = @hash
            WHERE id = (
                SELECT t.id FROM subscriber_tokens t
                JOIN subscribers s ON s.id = t.subscriber_id
                WHERE s.email_normalised = @address AND t.scope = 'ConfirmAddress'
                ORDER BY t.created_at_utc DESC LIMIT 1)
            """;
        cmd.Parameters.AddWithValue("address", address);
        cmd.Parameters.AddWithValue("hash", Hash(token));
        Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        return $"/notifications/confirm/{token}";
    }

    private static async Task<string> SeedTokenAsync(
        NpgsqlConnection conn, Guid subscriberId, string scope, Guid? pageId, DateTime? expiresAtUtc)
    {
        var token = NewToken();
        await ExecuteAsync(conn, """
            INSERT INTO subscriber_tokens (id, subscriber_id, email_normalised, token_hash, scope, page_node_id, created_at_utc, expires_at_utc)
            VALUES (@id, @sub, (SELECT email_normalised FROM subscribers WHERE id = @sub),
                    @hash, @scope, @page, now(), @expires)
            """, ("id", Guid.NewGuid()), ("sub", subscriberId), ("hash", Hash(token)), ("scope", scope),
            ("page", (object?)pageId ?? DBNull.Value), ("expires", (object?)expiresAtUtc ?? DBNull.Value));
        return token;
    }

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static async Task CleanUpAddressAsync(NpgsqlConnection conn, string address)
    {
        await ExecuteAsync(conn, """
            DELETE FROM list_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @id);
            DELETE FROM page_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @id);
            DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @id);
            DELETE FROM subscription_events WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @id);
            DELETE FROM subscribers WHERE email_normalised = @id;
            DELETE FROM email_log_entries WHERE recipient = @id;
            """, address);
    }

    private static async Task<long> CountAsync(NpgsqlConnection conn, string sql, object id) =>
        (long)(await ScalarAsync(conn, sql, id))!;

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, object id)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync();
    }

    private static Task ExecuteAsync(NpgsqlConnection conn, string sql) =>
        ExecuteAsync(conn, sql, Array.Empty<(string Name, object Value)>());

    private static Task ExecuteAsync(NpgsqlConnection conn, string sql, object id) => ExecuteAsync(conn, sql, ("id", id));

    private static async Task ExecuteAsync(NpgsqlConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync();
    }
}
