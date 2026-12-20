using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// A visitor who is not signed in follows a page by email, from the "Email sign-up without signing
// in" test page. The email log records the email whether GOV.UK Notify sends it or only logs it,
// with the token in the confirmation link masked. The test gives the confirm token a value it
// knows. Each test uses a new address and removes the rows it made.
[Collection("E2E")]
public sealed class FollowPageWithoutSigningInE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string TestPagePath = "email-sign-up-test-page/follow-without-signing-in";
    internal const string TestPageId = "00000000-cd94-4a01-8f01-0000000e010b";
    private const string TestPageTitle = "Email sign-up without signing in test page";

    private async Task<IPage> SignedOutVisitorAsync(IBrowserContext context)
    {
        var visitor = await context.NewPageAsync();
        visitor.SetDefaultNavigationTimeout(60000);
        await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/{TestPagePath}");
        return visitor;
    }

    [SkippableFact]
    public async Task AnUntickedWidget_LeadsToTheAddressForm_AndSubmittingSaysCheckYourEmail()
    {
        var address = $"e2e-follow-{Guid.NewGuid():N}@example.test";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await ClearRateLimitsAsync(conn);
        try
        {
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);

            await visitor.Locator(".cpb-content a", new() { HasTextString = "Get emails about this page without signing in" }).ClickAsync();

            await Assertions.Expect(visitor).ToHaveURLAsync(new Regex($"/notifications/pages/{TestPageId}/follow$"));
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync($"Get emails about {TestPageTitle}");
            await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = "Sign in instead" }))
                .ToHaveAttributeAsync("formaction", $"/notifications/sign-in?page={TestPageId}");
            await Assertions.Expect(visitor.Locator("#firstName")).ToHaveCountAsync(0);
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/pages/{id}/follow");

            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Submit" }).ClickAsync();

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/pages/{id}/follow (check your email)");

            // The form redirects to a page of its own, so a reload asks for the page and does not
            // post the form again. The address is not in the URL.
            await Assertions.Expect(visitor).ToHaveURLAsync($"{Fixture.BaseUrl}/notifications/pages/{TestPageId}/follow/check-your-email");
            await visitor.ReloadAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync($"If we can send emails about {TestPageTitle} to that address");
            Assert.Equal(0, await FollowCountAsync(conn, address));
        }
        finally
        {
            await CleanUpAsync(conn, address);
        }
    }

    [SkippableFact]
    public async Task ChoosingDailySummary_OnThePreferencesLinkPage_IsSaved()
    {
        var address = $"e2e-follow-{Guid.NewGuid():N}@example.test";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await ClearRateLimitsAsync(conn);
        try
        {
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/pages/{TestPageId}/follow");
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Submit" }).ClickAsync();
            var confirmPath = await ConfirmPathFromTheEmailLogAsync(conn, address);
            await visitor.GotoAsync($"{Fixture.BaseUrl}{confirmPath}");
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
            await visitor.GetByRole(AriaRole.Link, new() { Name = "your email notifications page" }).ClickAsync();
            await Assertions.Expect(visitor).ToHaveURLAsync(new Regex("/notifications/preferences/[A-Za-z0-9_-]+$"));

            await visitor.GetByLabel("Daily summary").CheckAsync();
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Save how often" }).ClickAsync();

            await Assertions.Expect(visitor.Locator(".govuk-notification-banner"))
                .ToContainTextAsync("Your email preference has been saved.");
            await visitor.ReloadAsync();
            await Assertions.Expect(visitor.GetByLabel("Daily summary")).ToBeCheckedAsync();
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/preferences/{token} (how often)");
        }
        finally
        {
            await CleanUpAsync(conn, address);
        }
    }

    [SkippableFact]
    public async Task ThePreviewLinkPage_OpensSignedOut_AndExplainsTheLinkOnlyWorksInARealEmail()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await anonymous.NewPageAsync();
        visitor.SetDefaultNavigationTimeout(60000);

        var response = await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/preview-link");

        Assert.Equal(200, response!.Status);
        await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This link only works in a real email");
        await Assertions.Expect(visitor.Locator("main"))
            .ToContainTextAsync("nobody can be unsubscribed by mistake");
    }

    [SkippableFact]
    public async Task AWidgetThatAsksForAName_ShowsOptionalNameFields()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        await visitor.Locator(".cpb-content a", new() { HasTextString = "Get emails about this page and give your name" }).ClickAsync();

        await Assertions.Expect(visitor.Locator("label[for=firstName]")).ToHaveTextAsync("First name (optional)");
        await Assertions.Expect(visitor.Locator("label[for=lastName]")).ToHaveTextAsync("Last name (optional)");
    }

    [SkippableFact]
    public async Task ATickedWidget_OnTheSamePage_StillLeadsToTheSignInRoute()
    {
        await using var anonymous = await Browser.NewContextAsync();
        var visitor = await SignedOutVisitorAsync(anonymous);

        // A POST form, so a link on another site cannot start the sign-in.
        var form = visitor.Locator(".cpb-content form[action='/notifications/sign-in']",
            new() { HasText = "Sign in to get emails about this page" });

        await Assertions.Expect(form).ToHaveCountAsync(1);
        await Assertions.Expect(form.Locator("input[name=page]")).ToHaveValueAsync(TestPageId);
        await Assertions.Expect(visitor.Locator(".cpb-content a[href*='/notifications/sign-in']")).ToHaveCountAsync(0);
    }

    [SkippableFact]
    public async Task TheLinkInTheConfirmationEmail_FollowsThePage_AndThePreferencesLinkCanStopIt()
    {
        var address = $"e2e-follow-{Guid.NewGuid():N}@example.test";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await ClearRateLimitsAsync(conn);
        try
        {
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await SignedOutVisitorAsync(anonymous);
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/pages/{TestPageId}/follow");
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Submit" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");

            var confirmPath = await ConfirmPathFromTheEmailLogAsync(conn, address);
            await visitor.GotoAsync($"{Fixture.BaseUrl}{confirmPath}");

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Confirm your email address");
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync(TestPageTitle);
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/confirm/{token}");
            Assert.Equal(0, await FollowCountAsync(conn, address));

            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();

            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");
            await Assertions.Expect(visitor.GetByRole(AriaRole.Link, new() { Name = "Go back to the page" }))
                .ToHaveAttributeAsync("href", $"{FixtureContent.WidgetsPath}/{TestPagePath}");
            Assert.Equal(1, await FollowCountAsync(conn, address));

            // The visitor has no DfE Sign-in account, so the confirmed page links to a preferences
            // page of their own. It lists the page with a Stop button.
            await visitor.GetByRole(AriaRole.Link, new() { Name = "your email notifications page" }).ClickAsync();
            await Assertions.Expect(visitor).ToHaveURLAsync(new Regex("/notifications/preferences/[A-Za-z0-9_-]+$"));
            await Assertions.Expect(visitor.Locator("main table")).ToContainTextAsync(TestPageTitle);
            await AxeChecks.ExpectNoViolationsAsync(visitor, "/notifications/preferences/{token}");
            var preferencesUrl = visitor.Url;

            await visitor.GetByRole(AriaRole.Button, new() { Name = $"Stop getting emails about {TestPageTitle}" }).ClickAsync();
            await Assertions.Expect(visitor.Locator(".govuk-notification-banner"))
                .ToContainTextAsync("You will no longer get emails about this page.");
            Assert.Equal(0, await FollowCountAsync(conn, address));

            // The confirmation link works once only.
            await visitor.GotoAsync($"{Fixture.BaseUrl}{confirmPath}");
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This link is no longer valid");

            // The preferences link keeps working, and now lists nothing.
            await visitor.GotoAsync(preferencesUrl);
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync("You are not getting any email notifications.");
        }
        finally
        {
            await CleanUpAsync(conn, address);
        }
    }

    // The email log masks the token in the confirmation link, so the test cannot read a live link
    // there. It checks that the logged email holds the masked link. Then it gives the newest
    // confirm token of the address a token it knows, stored as a SHA-256 hash like the app does.
    // A background service sends the email after the response, so the test waits for the row.
    internal static async Task<string> ConfirmPathFromTheEmailLogAsync(NpgsqlConnection conn, string address)
    {
        string? body = null;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (body is null && DateTime.UtcNow < deadline)
        {
            await using var logged = conn.CreateCommand();
            logged.CommandText = """
                SELECT COALESCE(personalisation ->> 'body', personalisation ->> 'ConfirmUrl') FROM email_log_entries
                WHERE recipient = @address AND client_reference = 'page-follow-confirmation'
                ORDER BY created_at_utc DESC LIMIT 1
                """;
            logged.Parameters.AddWithValue("address", address);
            body = (string?)await logged.ExecuteScalarAsync();
            if (body is null) await Task.Delay(200);
        }
        Assert.NotNull(body);
        Assert.Contains("/notifications/confirm/[redacted]", body);

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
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
        cmd.Parameters.AddWithValue("hash", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
        Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        return $"/notifications/confirm/{token}";
    }

    private static async Task<long> FollowCountAsync(NpgsqlConnection conn, string address)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT count(*) FROM page_subscriptions ps
            JOIN subscribers s ON s.id = ps.subscriber_id
            WHERE s.email_normalised = @address AND ps.page_node_id = @page
            """;
        cmd.Parameters.AddWithValue("address", address);
        cmd.Parameters.AddWithValue("page", Guid.Parse(TestPageId));
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    // The sign-up limit is 10 requests for each client in an hour, and every request from the
    // browser tests comes from one address. The counters are cleared before each test that submits
    // the form, so running the suite again within the hour does not reach the limit. Only sign-up
    // and test-send counters live in this table.
    internal static async Task ClearRateLimitsAsync(NpgsqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM notification_rate_limits";
        await cmd.ExecuteNonQueryAsync();
    }

    internal static async Task CleanUpAsync(NpgsqlConnection conn, string address)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM page_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscribers WHERE email_normalised = @address;
            DELETE FROM email_log_entries WHERE recipient = @address;
            """;
        cmd.Parameters.AddWithValue("address", address);
        await cmd.ExecuteNonQueryAsync();
    }
}
