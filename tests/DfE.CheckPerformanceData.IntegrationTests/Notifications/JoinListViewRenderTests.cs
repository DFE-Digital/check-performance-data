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
        Assert.Contains("href=\"/notifications/lists/ks4/sign-in\"", html);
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
        Assert.Contains("href=\"/notifications/lists/ks4/sign-in\" role=\"button\"", html);
        Assert.Contains("Sign in to join this list", html);
        Assert.DoesNotContain("<form", html);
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
}
