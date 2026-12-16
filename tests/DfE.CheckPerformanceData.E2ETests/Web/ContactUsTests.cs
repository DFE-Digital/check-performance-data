using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Web;

// The E2E stack runs with Zendesk__UseFake=true, so a submission writes to the dev outbox and
// creates no real Zendesk ticket.
[Trait("Category", "Smoke")]
[Collection("E2E")]
public sealed class ContactUsTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    [Fact]
    public async Task Anonymous_sees_an_empty_form_with_the_contact_fields()
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/contact");

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Contact us", Level = 1 })).ToBeVisibleAsync();
        await Expect(Page.GetByLabel("Your email address")).ToHaveValueAsync("");
        await Expect(Page.GetByLabel("Your name")).ToHaveValueAsync("");
        await Expect(Page.GetByLabel("Subject")).ToBeVisibleAsync();
        await Expect(Page.Locator("#website")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task An_empty_submission_shows_the_error_summary()
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/contact");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Send message" }).ClickAsync();
        await Page.StabiliseAsync();

        var summary = Page.Locator(".govuk-error-summary");
        await Expect(summary).ToContainTextAsync("There is a problem");
        await Expect(summary).ToContainTextAsync("Enter your email address");
        await Expect(Page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex("^Error: "));
    }

    [Fact]
    public async Task A_valid_submission_shows_the_confirmation_with_a_reference()
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/contact");
        await Page.GetByLabel("Your email address").FillAsync("e2e@example.com");
        await Page.GetByLabel("Your name").FillAsync("E2E Tester");
        await Page.GetByLabel("I want to sign up to receive CYPMD email updates").CheckAsync();
        await Page.GetByLabel("KS4", new() { Exact = true }).First.CheckAsync();
        await Page.GetByLabel("Subject").FillAsync("E2E sign up");
        await Page.GetByLabel("Description").FillAsync("Made-up message from the E2E suite.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Send message" }).ClickAsync();
        await Page.StabiliseAsync();

        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/contact/sent$"));
        await Expect(Page.Locator(".govuk-panel")).ToContainTextAsync("Message sent");
        await Expect(Page.Locator(".govuk-panel")).ToContainTextAsync("Your reference number");
    }

    [Fact]
    public async Task The_DfE_Sign_in_option_blocks_the_form()
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/contact");
        await Page.GetByLabel("Technical issue", new() { Exact = true }).CheckAsync();
        await Page.GetByLabel("I am unable to create a DfE Sign-in account, or have forgotten my login details").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Send message" }).ClickAsync();
        await Page.StabiliseAsync();

        await Expect(Page.Locator(".govuk-error-summary"))
            .ToContainTextAsync("You cannot send this form about a DfE Sign-in account");
    }

    [Fact]
    public async Task SignedIn_is_told_that_their_details_are_filled_in()
    {
        // Impersonate as editor (an authenticated principal) so the signed-in variant renders,
        // then attach the cookie to the browser context before navigating.
        var cookie = await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        Assert.NotNull(cookie);
        var kv = cookie!.Split('=', 2);
        await Page.Context.AddCookiesAsync([new Cookie { Name = kv[0], Value = kv[1], Url = _fixture.BaseUrl }]);

        await Page.GotoAsync($"{_fixture.BaseUrl}/contact");

        await Expect(Page.GetByText("We have filled in some of your details")).ToBeVisibleAsync();
    }
}
