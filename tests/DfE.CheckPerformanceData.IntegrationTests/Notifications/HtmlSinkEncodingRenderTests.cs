using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// Every sign-up and preferences view that echoes text a visitor typed, or a name an editor chose,
// through the real Razor view engine. Each test proves both sides: the encoded text is present and
// the raw markup is absent. Checking only that the raw markup is absent would also pass if the
// value were dropped from the page.
public sealed class HtmlSinkEncodingRenderTests
{
    private const string Raw = "<b>x</b>";
    private const string Encoded = "&lt;b&gt;x&lt;/b&gt;";
    private static readonly Guid PageId = new("dddddddd-0000-0000-0000-000000000009");

    private static void AssertEncoded(string html, string expectedEncodedFragment)
    {
        Assert.Contains(expectedEncodedFragment, html);
        Assert.DoesNotContain(Raw, html);
    }

    [Fact]
    public async Task TheJoinPage_EncodesATypedNameAndAddress_InTheOpenForm()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", NameCollection = NameCollection.Optional,
            FirstName = Raw, LastName = Raw, Email = Raw
        });

        AssertEncoded(html, $"autocomplete=\"given-name\" value=\"{Encoded}\"");
        Assert.Contains($"autocomplete=\"given-name\" value=\"{Encoded}\"", html);
        Assert.Contains($"autocomplete=\"family-name\" value=\"{Encoded}\"", html);
        Assert.Contains($"autocomplete=\"email\" value=\"{Encoded}\"", html);
    }

    [Fact]
    public async Task TheJoinPage_EncodesTheListName_InTheHeading()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = "ks4", ListName = Raw
        });

        AssertEncoded(html, $"Get emails about {Encoded}</h1>");
    }

    [Fact]
    public async Task TheJoinPage_EncodesTheAddress_ForASignedInVisitorWhoMustConfirm()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", IsSignedIn = true, ConfirmJoin = true, Email = Raw
        });

        AssertEncoded(html, $"We will send these emails to {Encoded}, the address");
    }

    [Fact]
    public async Task TheNamesForm_ForASignedInVisitor_EncodesTheTypedNames()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = "ks4", ListName = "KS4 updates", IsSignedIn = true,
            NameCollection = NameCollection.Optional, FirstName = Raw, LastName = Raw
        });

        Assert.Contains("action=\"/notifications/lists/ks4/join-names\"", html);
        Assert.Contains($"autocomplete=\"given-name\" value=\"{Encoded}\"", html);
        AssertEncoded(html, $"autocomplete=\"family-name\" value=\"{Encoded}\"");
    }

    [Fact]
    public async Task TheFollowPage_EncodesATypedNameAndAddress_AndThePageTitle()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = PageId, PageTitle = Raw, AskName = true, FirstName = Raw, LastName = Raw, Email = Raw
        });

        Assert.Contains($"Get emails about {Encoded}</h1>", html);
        Assert.Contains($"autocomplete=\"given-name\" value=\"{Encoded}\"", html);
        Assert.Contains($"autocomplete=\"family-name\" value=\"{Encoded}\"", html);
        AssertEncoded(html, $"autocomplete=\"email\" value=\"{Encoded}\"");
    }

    [Fact]
    public async Task TheConfirmPage_EncodesTheListName_AndTheTypedNames()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
        {
            Token = "tok", Valid = true, ListName = Raw, NameCollection = NameCollection.Optional,
            FirstName = Raw, LastName = Raw
        });

        Assert.Contains($"<strong>{Encoded}</strong>", html);
        Assert.Contains($"autocomplete=\"given-name\" value=\"{Encoded}\"", html);
        AssertEncoded(html, $"autocomplete=\"family-name\" value=\"{Encoded}\"");
    }

    [Fact]
    public async Task TheConfirmPage_ForAPage_EncodesThePageTitle()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
        {
            Token = "tok", Valid = true, ListName = Raw, ForPage = true
        });

        AssertEncoded(html, $"this page changes: <strong>{Encoded}</strong>");
    }

    [Fact]
    public async Task TheConfirmedPage_EncodesTheListName()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/SignupConfirmed.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty, ListName = Raw, Confirmed = true
        });

        AssertEncoded(html, $"<div class=\"govuk-panel__body\">{Encoded}</div>");
    }

    [Fact]
    public async Task ThePreferencesPage_EncodesAPageTitleAndAListName()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/TokenPreferences.cshtml", new TokenPreferencesViewModel
        {
            Token = "abc",
            Preferences = new TokenPreferences(
                [new TokenPreferencesPage(PageId, Raw, "guidance/ks4")],
                [new TokenPreferencesList(Guid.Empty, Raw)])
        });

        Assert.Contains($">{Encoded}</a>", html);
        Assert.Contains($"getting emails about {Encoded}</span>", html);
        Assert.Contains($"<td class=\"govuk-table__cell\">{Encoded}</td>", html);
        AssertEncoded(html, $"<span class=\"govuk-visually-hidden\"> {Encoded}</span>");
    }
}
