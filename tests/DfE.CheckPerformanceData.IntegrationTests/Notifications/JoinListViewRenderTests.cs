using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The join page for a visitor who is not signed in, through the real Razor view engine. The form
// must post the source page back, or every request would be refused as sign-in only.
public sealed class JoinListViewRenderTests
{
    private const string ViewPath = "/Views/Notifications/JoinList.cshtml";
    private static readonly Guid From = new("cccccccc-0000-0000-0000-000000000003");

    [Fact]
    public async Task OpenToEveryone_ShowsTheAddressForm_WithTheSourcePage_AndASignInLink()
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", From = From
        });

        Assert.Contains("action=\"/notifications/lists/ks4/join\"", html);
        Assert.Contains($"name=\"from\" value=\"{From}\"", html);
        Assert.Contains("id=\"email\"", html);
        // The sign-in is a POST from the same form, never a link, so a GET cannot start it.
        Assert.Contains("formaction=\"/notifications/lists/ks4/sign-in\"", html);
        Assert.DoesNotContain("href=\"/notifications/lists/ks4/sign-in", html);
        Assert.Contains("Sign in instead", html);
    }

    [Fact]
    public async Task SignInOnly_ShowsASignInButton_AndNoForm()
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", SignInOnly = true
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">Get emails about KS4 updates</h1>", html);
        Assert.Contains("action=\"/notifications/lists/ks4/sign-in\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("Sign in to join this list", html);
        Assert.DoesNotContain("href=\"/notifications/lists/ks4/sign-in", html);
        Assert.DoesNotContain("id=\"email\"", html);
    }

    [Fact]
    public async Task TheForm_HasAnOffScreenSpamTrap_ThatPeopleAndScreenReadersSkip()
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", From = From
        });

        Assert.Matches("<div class=\"app-spam-trap\" aria-hidden=\"true\">", html);
        Assert.Contains("Leave this blank", html);
        Assert.Matches("<input[^>]*name=\"website\"[^>]*tabindex=\"-1\"[^>]*autocomplete=\"off\"|<input[^>]*name=\"website\"[^>]*autocomplete=\"off\"[^>]*tabindex=\"-1\"", html);
    }

    // The labels say "(optional)" only when the list lets the visitor leave the names blank, and
    // never print the Razor variable name instead of its value.
    [Theory]
    [InlineData(NameCollection.Required, false)]
    [InlineData(NameCollection.Optional, true)]
    public async Task TheNameLabels_SayOptionalOnlyWhenTheListAllowsLeavingThemBlank(
        NameCollection collection, bool optional)
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", From = From, NameCollection = collection
        });

        Assert.Contains(optional ? "for=\"firstName\">First name (optional)</label>" : "for=\"firstName\">First name</label>", html);
        Assert.Contains(optional ? "for=\"lastName\">Last name (optional)</label>" : "for=\"lastName\">Last name</label>", html);
        Assert.DoesNotContain("optionalSuffix", html);
    }

    // ── A signed-in visitor ─────────────────────────────────────────────────

    // The page that asks before it joins. It names the list and the address, and the join is a
    // POST with an antiforgery token that carries the page that offers the list.
    [Fact]
    public async Task ConfirmJoin_AsksBeforeJoining_WithAnAntiforgeryProtectedPost()
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", From = From, ConfirmJoin = true,
            Email = "head@school.test"
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">Get emails about KS4 updates</h1>", html);
        Assert.Contains("head@school.test", html);
        Assert.Matches("<form method=\"post\" action=\"/notifications/list/join\"[^>]*>", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
        Assert.Contains("name=\"listKey\" value=\"ks4\"", html);
        Assert.Contains($"name=\"from\" value=\"{From}\"", html);
        Assert.Contains("Join this list", html);
        Assert.DoesNotContain("id=\"email\"", html);
        Assert.DoesNotContain("/sign-in", html);
    }

    // The notice that says what happens to the address, in every state that offers a join.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    public async Task EveryJoinState_LinksToThePrivacyNotice(bool confirmJoin, bool signInOnly, bool namesForm)
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", From = From, ConfirmJoin = confirmJoin,
            SignInOnly = signInOnly, IsSignedIn = namesForm, Email = "head@school.test",
            NameCollection = NameCollection.Required
        });

        Assert.Matches("<a class=\"govuk-link\" href=\"/privacy\">[^<]*privacy notice[^<]*</a>", html);
    }

    [Fact]
    public async Task TheNamesForm_CarriesThePageThatOffersTheList()
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", From = From, IsSignedIn = true,
            NameCollection = NameCollection.Required
        });

        Assert.Contains("action=\"/notifications/lists/ks4/join-names\"", html);
        Assert.Contains($"name=\"from\" value=\"{From}\"", html);
    }

    [Fact]
    public async Task NotOffered_SaysTheListIsNotAvailable_AndWhatToDo_WithNoForm()
    {
        var html = await MessagesInboxTests.RenderViewAsync(ViewPath, new JoinListViewModel
        {
            ListKey = "ks4", NotOffered = true
        });

        Assert.Contains("<h1 class=\"govuk-heading-xl\">This mailing list is not available</h1>", html);
        Assert.Contains("Use the sign-up button on the page that offers this mailing list.", html);
        Assert.DoesNotContain("does not exist", html);
        Assert.DoesNotContain("<form", html);
    }
}
