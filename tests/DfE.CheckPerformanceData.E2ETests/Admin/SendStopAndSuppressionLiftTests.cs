using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// Two admin actions that each go through a confirmation page: stopping a send that is still going,
// and lifting the suppression on an address. Both use rows seeded straight into Postgres. The
// seeded send's waiting rows are not due for 30 days and the people on it use a reserved .test
// address, so nothing can be handed to Notify. The seeded rows are deleted afterwards.
[Collection("E2E")]
public sealed class SendStopAndSuppressionLiftTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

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

    // The banner shows the address masked: the first character of each part, then three dots, and
    // the last label of the domain in full. For example a.b@school.test becomes a•••@s•••.test.
    private static string MaskedForm(string address)
    {
        var at = address.IndexOf('@');
        var domain = address[(at + 1)..];
        return $"{address[0]}•••@{domain[0]}•••{domain[domain.LastIndexOf('.')..]}";
    }

    [SkippableFact]
    public async Task StoppingASendThatIsStillGoing_AsksFirst_ThenStopsTheWaitingEmails()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var send = await SendStopAndSuppressionSeedHelper.SeedWaitingSendAsync(conn, "E2E stop send", waiting: 3);
        try
        {
            await SignInAsAdminAsync();

            // The send is still going, so it offers a stop.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends/{send.SendId}");
            await Expect(Page.Locator("main.admin-main strong.govuk-tag").First).ToContainTextAsync("Sending");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("3 emails are still waiting to be sent.");

            // The confirmation page repeats the figures and does nothing until it is confirmed.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends/{send.SendId}/stop");
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Stop sending this email?");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Email" }).First)
                .ToContainTextAsync(send.Subject);
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Still waiting" }))
                .ToContainTextAsync("3");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Already sent" }))
                .ToContainTextAsync("1");
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/notifications/sends/{id}/stop");
            Assert.Equal((false, 3L), await SendStopAndSuppressionSeedHelper.SendStateAsync(conn, send.SendId));

            await Page.GetByRole(AriaRole.Button, new() { Name = "Yes, stop sending" }).ClickAsync();

            // Back on the send, which says it stopped, and the waiting emails will not go.
            await Page.WaitForURLAsync(new Regex($"/admin/notifications/sends/{send.SendId}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("Sending stopped. 3 emails will not be sent.");
            await Expect(Page.Locator("main.admin-main strong.govuk-tag").First).ToContainTextAsync("Stopped");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Stopped" }).First).ToBeVisibleAsync();
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Stop this send" })).ToHaveCountAsync(0);
            Assert.Equal((true, 0L), await SendStopAndSuppressionSeedHelper.SendStateAsync(conn, send.SendId));

            // A stopped send cannot be stopped again: its confirmation page goes back to the send.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends/{send.SendId}/stop");
            await Expect(Page).ToHaveURLAsync(new Regex($"/admin/notifications/sends/{send.SendId}$"));
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSendAsync(conn, send);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task RetryingFailedEmails_PutsThemBackInTheQueue_AndSaysSo()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var send = await SendStopAndSuppressionSeedHelper.SeedFailedSendAsync(conn, "E2E retry send", failed: 2);
        try
        {
            await SignInAsAdminAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends/{send.SendId}");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("2 emails failed.");
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/notifications/sends/{id} with failed emails");
            Assert.Equal((2L, false), await SendStopAndSuppressionSeedHelper.RetryStateAsync(conn, send.SendId));

            await Page.GetByRole(AriaRole.Button, new() { Name = "Retry failed emails" }).ClickAsync();

            await Page.WaitForURLAsync(new Regex($"/admin/notifications/sends/{send.SendId}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("2 failed emails are back in the queue.");
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Retry failed emails" })).ToHaveCountAsync(0);
            Assert.Equal((0L, true), await SendStopAndSuppressionSeedHelper.RetryStateAsync(conn, send.SendId));
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSendAsync(conn, send);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // A post without the form's antiforgery token is refused and changes nothing. The refusal is a
    // 400, or a 404 once the status-code page re-executes it. The test above signs in the same way
    // and retries through the same route, so a 404 here is not a missing permission.
    [SkippableFact]
    public async Task RetryingFailedEmails_WithoutTheFormToken_IsRefused()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var send = await SendStopAndSuppressionSeedHelper.SeedFailedSendAsync(conn, "E2E retry no token", failed: 1);
        try
        {
            await SignInAsAdminAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends/{send.SendId}");

            var response = await Page.APIRequest.PostAsync(
                $"{_fixture.BaseUrl}/admin/notifications/sends/{send.SendId}/retry-failed",
                new() { MaxRedirects = 0 });

            Assert.True(response.Status is 400 or 404,
                $"Expected the antiforgery check to refuse the retry; got {response.Status}.");
            Assert.Equal((1L, false), await SendStopAndSuppressionSeedHelper.RetryStateAsync(conn, send.SendId));
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSendAsync(conn, send);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task LiftingASuppression_AsksFirst_ThenEmailsTheAddressAgain()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var (subscriberId, email) = await SendStopAndSuppressionSeedHelper.SeedSuppressedSubscriberAsync(conn);
        try
        {
            await SignInAsAdminAsync();

            // The address is listed as suppressed, with a link to lift it.
            // The list is paged, newest first, so the row is not always on page one.
            var row = Page.Locator("table.govuk-table tbody tr", new() { HasText = email });
            await AdminListPager.GotoPageWithAsync(
                Page, $"{_fixture.BaseUrl}/admin/notifications/suppressions", row, "the suppressed address");
            await Expect(row).ToHaveCountAsync(1);
            await row.GetByRole(AriaRole.Link, new() { Name = "Lift" }).ClickAsync();

            // The confirmation page names the address and the reason.
            await Page.WaitForURLAsync(new Regex($"/admin/notifications/suppressions/{subscriberId}/lift$"));
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Lift suppression?");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { Has = Page.GetByText("Email address", new() { Exact = true }) }))
                .ToContainTextAsync(email);
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Reason" }))
                .ToContainTextAsync("Email address does not exist (permanent failure)");
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/notifications/suppressions/{id}/lift");
            Assert.True(await SendStopAndSuppressionSeedHelper.IsSuppressedAsync(conn, subscriberId));

            await Page.GetByRole(AriaRole.Button, new() { Name = "Lift suppression" }).ClickAsync();

            // The list says it is lifted, the address has gone from it, and sending will include it.
            await Page.WaitForURLAsync(new Regex("/admin/notifications/suppressions$"));
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync($"Suppression lifted for {MaskedForm(email)}. They will be included in the next send.");
            await Expect(Page.Locator("table.govuk-table tbody tr", new() { HasText = email })).ToHaveCountAsync(0);
            Assert.False(await SendStopAndSuppressionSeedHelper.IsSuppressedAsync(conn, subscriberId));

            // Nothing is left to lift, so its confirmation page is gone.
            var again = await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/suppressions/{subscriberId}/lift");
            Assert.Equal(404, again!.Status);
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSubscriberAsync(conn, subscriberId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
