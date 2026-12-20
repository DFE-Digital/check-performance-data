using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The pages a visitor who is not signed in sees when they follow a page by email, through the real
// Razor view engine.
public sealed class FollowPageViewRenderTests
{
    private static readonly Guid PageId = new("dddddddd-0000-0000-0000-000000000004");

    [Fact]
    public async Task ThePreviewLinkPage_ExplainsThatTheLinkOnlyWorksInARealEmail()
    {
        var html = System.Text.RegularExpressions.Regex.Replace(
            await MessagesInboxTests.RenderViewAsync("/Views/Notifications/PreviewLink.cshtml", new object()),
            @"\s+", " ");

        Assert.Contains("This link only works in a real email", html);
        Assert.Contains("Previews and test emails do not carry those links", html);
        Assert.Contains("nobody can be unsubscribed by mistake", html);
    }

    [Fact]
    public async Task TheForm_AsksForAnAddress_PostsToThisPage_AndOffersASignIn()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = PageId, PageTitle = "KS4 guidance"
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">Get emails about KS4 guidance</h1>", html);
        Assert.Contains($"action=\"/notifications/pages/{PageId}/follow\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("<label class=\"govuk-label\" for=\"email\">Email address</label>", html);
        Assert.Contains("Submit", html);
        Assert.Contains($"formaction=\"/notifications/sign-in?page={PageId}\"", html);
        Assert.DoesNotContain("href=\"/notifications/sign-in", html);
        Assert.Contains("Sign in instead", html);
        Assert.DoesNotContain("id=\"firstName\"", html);
    }

    [Fact]
    public async Task TheForm_WhenTheWidgetAsksForAName_HasOptionalNameFields()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = PageId, PageTitle = "KS4 guidance", AskName = true
        });

        Assert.Contains("for=\"firstName\">First name (optional)</label>", html);
        Assert.Contains("for=\"lastName\">Last name (optional)</label>", html);
    }

    [Fact]
    public async Task TheForm_AfterARefusedAddress_ShowsTheError_AndKeepsWhatWasTyped()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = PageId, PageTitle = "KS4 guidance", Email = "not-an-address",
            Outcome = OpenSignupOutcome.InvalidAddress
        });

        Assert.Contains("govuk-error-summary", html);
        Assert.Contains("value=\"not-an-address\"", html);
        Assert.Contains("id=\"email-error\"", html);
    }

    [Fact]
    public async Task SignInOnly_ShowsASignInButton_AndNoForm()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = PageId, SignInOnly = true
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">Sign in to get emails about this page</h1>", html);
        Assert.Contains($"action=\"/notifications/sign-in?page={PageId}\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.DoesNotContain("id=\"email\"", html);
        Assert.DoesNotContain("href=\"/notifications/sign-in", html);
    }

    [Fact]
    public async Task CheckYourEmail_ForAPage_NamesThePage()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/CheckYourEmail.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty, ListName = "KS4 guidance", ForPage = true
        });

        Assert.Contains("Check your email", html);
        Assert.Contains("If we can send emails about KS4 guidance to that address", html);
        Assert.DoesNotContain("mailing list", html);
    }

    // The service-wide limit is not the visitor's doing, and the page must not say which limit
    // refused, so the message blames nobody.
    [Fact]
    public async Task ALimitRefusal_BlamesNobody_OnEitherForm()
    {
        var list = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", Email = "a@example.test", Outcome = OpenSignupOutcome.RateLimited
        });
        var page = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = Guid.NewGuid(), PageTitle = "KS4 guidance", Email = "a@example.test", Outcome = OpenSignupOutcome.RateLimited
        });

        foreach (var html in new[] { list, page })
        {
            Assert.Contains("There have been too many requests. Try again later.", html);
            Assert.DoesNotContain("You have tried", html);
        }
    }

    [Fact]
    public async Task CheckYourEmail_ForAPageNoLongerOpen_SaysThatPage()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/CheckYourEmail.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty, ListName = null, ForPage = true
        });

        Assert.Contains("If we can send emails about that page to that address", html);
        Assert.DoesNotContain("about  to", html);
    }

    [Fact]
    public async Task TheConfirmPage_ForAPage_SaysItIsAboutThePage()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
        {
            Token = "tok", Valid = true, ListName = "KS4 guidance", ForPage = true
        });

        Assert.Contains("You are about to get emails when this page changes: <strong>KS4 guidance</strong>", html);
        Assert.DoesNotContain("You are about to join", html);
        Assert.Contains("action=\"/notifications/confirm/tok\"", html);
    }

    [Theory]
    [InlineData(NameCollection.Required, false)]
    [InlineData(NameCollection.Optional, true)]
    public async Task TheConfirmPage_LabelsTheNameFieldsOptionalOnlyWhenTheListAllowsLeavingThemBlank(
        NameCollection collection, bool optional)
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
        {
            Token = "tok", Valid = true, ListName = "KS4 updates", NameCollection = collection
        });

        Assert.Contains("First name", html);
        Assert.Equal(optional, html.Contains("First name (optional)"));
        Assert.Equal(optional, html.Contains("Last name (optional)"));
    }

    // A list that requires names does not invite the visitor to clear them.
    [Theory]
    [InlineData(NameCollection.Required, "You can change the name below before it is stored.")]
    [InlineData(NameCollection.Optional, "You can change or remove the name below before it is stored.")]
    public async Task TheConfirmPage_OffersToClearTheNameOnlyWhenTheListAllowsLeavingItBlank(
        NameCollection collection, string expected)
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
        {
            Token = "tok", Valid = true, ListName = "KS4 updates", NameCollection = collection
        });

        Assert.Contains(expected, html);
        if (collection == NameCollection.Required) Assert.DoesNotContain("change or remove", html);
    }

    [Fact]
    public async Task TheConfirmedPage_ForAPage_LinksBackToIt()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/SignupConfirmed.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty, ListName = "KS4 guidance", Confirmed = true, ForPage = true, PagePath = "/guidance/ks4"
        });

        Assert.Contains("You are signed up", html);
        Assert.Contains("href=\"/guidance/ks4\"", html);
    }

    [Fact]
    public async Task TheConfirmedPage_ForSomebodyNotSignedIn_LinksToTheirPreferences()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/SignupConfirmed.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty, ListName = "KS4 guidance", Confirmed = true, ForPage = true,
            PagePath = "/guidance/ks4", ManagePath = "/notifications/preferences/abc"
        });

        Assert.Contains("href=\"/notifications/preferences/abc\"", html);
    }

    [Fact]
    public async Task ThePreferencesByLinkPage_HasAStopButtonForEachPage_NamingIt()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/TokenPreferences.cshtml", new TokenPreferencesViewModel
        {
            Token = "abc",
            Preferences = new TokenPreferences(
                [new TokenPreferencesPage(PageId, "KS4 guidance", "guidance/ks4")],
                [new TokenPreferencesList(Guid.Empty, "KS4 updates")])
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">Your email notifications</h1>", html);
        Assert.Contains($"action=\"/notifications/preferences/abc/pages/{PageId}/stop\"", html);
        Assert.Contains("<span class=\"govuk-visually-hidden\"> getting emails about KS4 guidance</span>", html);
        Assert.Contains($"action=\"/notifications/preferences/abc/lists/{Guid.Empty}/leave\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("href=\"/guidance/ks4\"", html);
    }

    [Fact]
    public async Task ThePreferencesByLinkPage_ForABadLink_SaysItHasExpiredAndHowToManageEmails()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/TokenPreferences.cshtml", new TokenPreferencesViewModel
        {
            Token = "abc"
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">This link has expired</h1>", html);
        AssertExplainsHowToManageEmails(html);
        Assert.DoesNotContain("<form", html);
    }

    [Fact]
    public async Task TheUnsubscribePage_ForAnExpiredOrUnknownLink_SaysItWasUsedOrIsNoLongerValidAndHowToManageEmails()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/Unsubscribe.cshtml", new UnsubscribeViewModel
        {
            Token = "abc", Target = null
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">This link has already been used or is no longer valid</h1>", html);
        Assert.Contains("If you used this link to unsubscribe, you do not need to do anything else.", html);
        AssertExplainsHowToManageEmails(html);
        Assert.DoesNotContain("<form", html);
    }

    [Fact]
    public async Task TheUnsubscribeResult_ForAnExpiredOrUnknownLink_SaysItWasUsedOrIsNoLongerValidAndHowToManageEmails()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/Unsubscribed.cshtml", new UnsubscribedViewModel
        {
            Succeeded = false
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">This link has already been used or is no longer valid</h1>", html);
        Assert.Contains("If you used this link to unsubscribe, you do not need to do anything else.", html);
        AssertExplainsHowToManageEmails(html);
    }

    // One wording for an expired link and for one nobody recognises, so the page cannot be used to
    // find out which tokens exist.
    private static void AssertExplainsHowToManageEmails(string html)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(html, @"\s+", " ");
        Assert.Contains("sign in", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/notifications\"", text);
        Assert.Contains("link in a newer email", text);
    }

    [Fact]
    public async Task TheForm_HasAnOffScreenSpamTrap_ThatPeopleAndScreenReadersSkip()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = PageId, PageTitle = "KS4 guidance"
        });

        Assert.Matches("<div class=\"app-spam-trap\" aria-hidden=\"true\">", html);
        Assert.Contains("Leave this blank", html);
        Assert.Matches("<input[^>]*name=\"website\"[^>]*tabindex=\"-1\"[^>]*autocomplete=\"off\"|<input[^>]*name=\"website\"[^>]*autocomplete=\"off\"[^>]*tabindex=\"-1\"", html);
    }
}
