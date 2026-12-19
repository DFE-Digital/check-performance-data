using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// A visitor who is not signed in may give an address to join a list only when a published page
// carries an Email sign-up widget for that list with "Only people signed in" unticked. Each case
// that cannot show this must refuse.
public sealed class OpenSignupSourceCheckTests
{
    private static readonly Guid PageId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();

    private OpenSignupSourceCheck Sut() => new(_pageNodes, new FakeTimeProvider(Now));

    private static string Widget(string mode, string listKey, string? requireSignIn) =>
        requireSignIn is null
            ? $$$"""{"kind":"widget","type":"subscribe","props":{"mode":"{{{mode}}}","listKey":"{{{listKey}}}"}}"""
            : $$$"""{"kind":"widget","type":"subscribe","props":{"mode":"{{{mode}}}","listKey":"{{{listKey}}}","requireSignIn":"{{{requireSignIn}}}"}}""";

    private void LivePage(string content, string pageType = "content", Guid? liveNodeId = null, DateTime? deleted = null)
    {
        var node = new PageNodeDto
        {
            Id = PageId, Segment = "p", Path = "dev/p", Title = "P", PageType = pageType, DeletedDate = deleted
        };
        _pageNodes.GetNodeByIdAsync(PageId).Returns(node);
        _pageNodes.GetLivePageAsync("dev/p", Now.UtcDateTime).Returns(new LivePageResult
        {
            Node = new PageNodeDto
            {
                Id = liveNodeId ?? PageId, Segment = "p", Path = "dev/p", Title = "P", PageType = pageType
            },
            Version = new PageNodeVersionDto { Content = content }
        });
    }

    [Fact]
    public async Task IsPublishedPage_ForALivePage_IsTrue()
    {
        LivePage("[]");

        Assert.True(await Sut().IsPublishedPageAsync(PageId));
    }

    [Fact]
    public async Task IsPublishedPage_ForAnUnknownPage_IsFalse()
    {
        Assert.False(await Sut().IsPublishedPageAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task IsPublishedPage_ForAnEmptyId_IsFalse()
    {
        Assert.False(await Sut().IsPublishedPageAsync(Guid.Empty));
    }

    [Fact]
    public async Task IsPublishedPage_ForADeletedPage_IsFalse()
    {
        LivePage("[]", deleted: Now.UtcDateTime);

        Assert.False(await Sut().IsPublishedPageAsync(PageId));
    }

    [Fact]
    public async Task IsPublishedPage_ForAPageWithNoLiveVersion_IsFalse()
    {
        _pageNodes.GetNodeByIdAsync(PageId).Returns(new PageNodeDto
        {
            Id = PageId, Segment = "p", Path = "dev/p", Title = "P", PageType = "content"
        });
        _pageNodes.GetLivePageAsync("dev/p", Now.UtcDateTime).Returns((LivePageResult?)null);

        Assert.False(await Sut().IsPublishedPageAsync(PageId));
    }

    [Fact]
    public async Task IsPublishedPage_WhenItsPathServesAnotherPage_IsFalse()
    {
        LivePage("[]", liveNodeId: Guid.NewGuid());

        Assert.False(await Sut().IsPublishedPageAsync(PageId));
    }

    [Fact]
    public async Task AnUntickedWidgetForTheList_OnThePublishedPage_Allows()
    {
        LivePage($"[{Widget("list", "ks4", "false")}]");

        Assert.True(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task TheListKey_IsMatchedIgnoringCaseAndSpaces()
    {
        LivePage($"[{Widget("list", " KS4 ", "false")}]");

        Assert.True(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task AWidgetInsideARegion_Counts()
    {
        LivePage($$"""[{"kind":"region","layout":"single","columns":[[{{Widget("list", "ks4", "false")}}]]}]""");

        Assert.True(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Theory]
    [InlineData("true")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no")]
    public async Task ATickedOrUnclearWidget_Refuses(string? requireSignIn)
    {
        LivePage($"[{Widget("list", "ks4", requireSignIn)}]");

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task AnUntickedWidgetForADifferentList_Refuses()
    {
        LivePage($"[{Widget("list", "other", "false")}]");

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task AnUntickedPageModeWidget_DoesNotOpenAList()
    {
        LivePage($"[{Widget("page", "ks4", "false")}]");

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task OneUntickedWidget_AllowsEvenBesideATickedOne()
    {
        LivePage($"[{Widget("list", "ks4", "true")},{Widget("list", "ks4", "false")}]");

        Assert.True(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task NoSourcePage_Refuses()
    {
        Assert.False(await Sut().AllowsOpenListSignupAsync(null, "ks4"));
        Assert.False(await Sut().AllowsOpenListSignupAsync(Guid.Empty, "ks4"));
    }

    [Fact]
    public async Task AnUnknownPage_Refuses()
    {
        Assert.False(await Sut().AllowsOpenListSignupAsync(Guid.NewGuid(), "ks4"));
    }

    [Fact]
    public async Task APageWithNoLiveVersion_Refuses()
    {
        // A draft can carry an unticked widget that nobody has published.
        _pageNodes.GetNodeByIdAsync(PageId).Returns(new PageNodeDto
        {
            Id = PageId, Segment = "p", Path = "dev/p", Title = "P", PageType = "content"
        });

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task ADeletedPage_Refuses()
    {
        LivePage($"[{Widget("list", "ks4", "false")}]", deleted: Now.UtcDateTime);

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task APageThatIsNotAContentPage_Refuses()
    {
        LivePage($"[{Widget("list", "ks4", "false")}]", pageType: "folder");

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task ALivePageAtThePathThatIsADifferentNode_Refuses()
    {
        LivePage($"[{Widget("list", "ks4", "false")}]", liveNodeId: Guid.NewGuid());

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""[{"kind":"widget","type":"subscribe","props":{"mode":"list","listKey":7,"requireSignIn":"false"}}]""")]
    public async Task ContentThatCannotBeRead_Refuses(string content)
    {
        LivePage(content);

        Assert.False(await Sut().AllowsOpenListSignupAsync(PageId, "ks4"));
    }

    // ── Page mode: following the page without a DfE Sign-in account ─────────

    private static string PageWidget(string? requireSignIn, string? askName = null)
    {
        var props = new JsonObject { ["mode"] = "page" };
        if (requireSignIn is not null) props["requireSignIn"] = requireSignIn;
        if (askName is not null) props["askName"] = askName;
        return new JsonObject { ["kind"] = "widget", ["type"] = "subscribe", ["props"] = props }.ToJsonString();
    }

    [Fact]
    public async Task AnUntickedPageModeWidget_OnThePublishedPage_OpensTheFollowForm()
    {
        LivePage($"[{PageWidget("false")}]");

        var source = await Sut().GetOpenPageFollowAsync(PageId);

        Assert.NotNull(source);
        Assert.Equal(PageId, source.PageId);
        Assert.Equal("P", source.Title);
        Assert.False(source.AskName);
    }

    [Fact]
    public async Task AnUntickedPageModeWidget_ThatAsksForAName_SaysSo()
    {
        LivePage($"[{PageWidget("true")},{PageWidget("false", askName: "true")}]");

        var source = await Sut().GetOpenPageFollowAsync(PageId);

        Assert.True(source!.AskName);
    }

    // "Ask for a name" on a ticked widget does not count: that widget never shows the form.
    [Fact]
    public async Task AskName_OnATickedWidget_IsIgnored()
    {
        LivePage($"[{PageWidget("true", askName: "true")},{PageWidget("false")}]");

        Assert.False((await Sut().GetOpenPageFollowAsync(PageId))!.AskName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public async Task ATickedOrUnclearPageModeWidget_KeepsTheSignInRoute(string? requireSignIn)
    {
        LivePage($"[{PageWidget(requireSignIn)}]");

        Assert.Null(await Sut().GetOpenPageFollowAsync(PageId));
    }

    [Fact]
    public async Task AnUntickedListModeWidget_DoesNotOpenThePageFollowForm()
    {
        LivePage($"[{Widget("list", "ks4", "false")}]");

        Assert.Null(await Sut().GetOpenPageFollowAsync(PageId));
    }

    [Fact]
    public async Task ThePageFollowForm_NeedsAPublishedContentPage()
    {
        Assert.Null(await Sut().GetOpenPageFollowAsync(null));
        Assert.Null(await Sut().GetOpenPageFollowAsync(Guid.Empty));
        Assert.Null(await Sut().GetOpenPageFollowAsync(PageId));

        LivePage($"[{PageWidget("false")}]", deleted: DateTime.UtcNow);
        Assert.Null(await Sut().GetOpenPageFollowAsync(PageId));

        LivePage($"[{PageWidget("false")}]", pageType: "folder");
        Assert.Null(await Sut().GetOpenPageFollowAsync(PageId));

        LivePage("not json");
        Assert.Null(await Sut().GetOpenPageFollowAsync(PageId));
    }

    // ── A list offered to a signed-in visitor ───────────────────────────────
    //
    // A signed-in visitor joins only a list that a published page offers. The sign-in setting does
    // not matter here: a ticked widget offers the list to signed-in people too.

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData(null)]
    public async Task OffersList_AListWidgetForTheKey_OnThePublishedPage_IsTrue(string? requireSignIn)
    {
        LivePage($"[{Widget("list", " KS4 ", requireSignIn)}]");

        Assert.True(await Sut().OffersListAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task OffersList_AWidgetForADifferentList_IsFalse()
    {
        LivePage($"[{Widget("list", "other", "true")}]");

        Assert.False(await Sut().OffersListAsync(PageId, "ks4"));
    }

    [Fact]
    public async Task OffersList_APageModeWidget_IsFalse()
    {
        LivePage($"[{Widget("page", "ks4", "true")}]");

        Assert.False(await Sut().OffersListAsync(PageId, "ks4"));
    }

    // A signed-in visitor follows only a page whose published version has a page-mode widget. The
    // sign-in setting does not matter: a ticked widget offers the follow to signed-in people too.

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData(null)]
    public async Task OffersPageFollow_APageModeWidget_OnThePublishedPage_IsTrue(string? requireSignIn)
    {
        LivePage($"[{Widget("page", "", requireSignIn)}]");

        Assert.True(await Sut().OffersPageFollowAsync(PageId));
    }

    [Fact]
    public async Task OffersPageFollow_APublishedPageWithNoWidget_IsFalse()
    {
        LivePage("[]");

        Assert.False(await Sut().OffersPageFollowAsync(PageId));
    }

    [Fact]
    public async Task OffersPageFollow_AListModeWidgetOnly_IsFalse()
    {
        LivePage($"[{Widget("list", "ks4", "false")}]");

        Assert.False(await Sut().OffersPageFollowAsync(PageId));
    }

    [Fact]
    public async Task OffersPageFollow_APageThatIsNotAContentPage_IsFalse()
    {
        LivePage($"[{Widget("page", "", "true")}]", pageType: "landing");

        Assert.False(await Sut().OffersPageFollowAsync(PageId));
    }

    [Fact]
    public async Task OffersPageFollow_ADeletedOrUnknownPage_IsFalse()
    {
        Assert.False(await Sut().OffersPageFollowAsync(Guid.NewGuid()));
        Assert.False(await Sut().OffersPageFollowAsync(Guid.Empty));

        LivePage($"[{Widget("page", "", "true")}]", deleted: Now.UtcDateTime);
        Assert.False(await Sut().OffersPageFollowAsync(PageId));
    }

    [Fact]
    public async Task OffersPageFollow_APageWithNoLiveVersion_IsFalse()
    {
        _pageNodes.GetNodeByIdAsync(PageId).Returns(new PageNodeDto
        {
            Id = PageId, Segment = "p", Path = "dev/p", Title = "P", PageType = "content"
        });
        _pageNodes.GetLivePageAsync("dev/p", Now.UtcDateTime).Returns((LivePageResult?)null);

        Assert.False(await Sut().OffersPageFollowAsync(PageId));
    }

    [Fact]
    public async Task OffersList_NoSourcePageOrNoKey_IsFalse()
    {
        LivePage($"[{Widget("list", "ks4", "true")}]");

        Assert.False(await Sut().OffersListAsync(null, "ks4"));
        Assert.False(await Sut().OffersListAsync(Guid.Empty, "ks4"));
        Assert.False(await Sut().OffersListAsync(PageId, " "));
    }

    [Fact]
    public async Task OffersList_APageWithNoLiveVersion_IsFalse()
    {
        _pageNodes.GetNodeByIdAsync(PageId).Returns(new PageNodeDto
        {
            Id = PageId, Segment = "p", Path = "dev/p", Title = "P", PageType = "content"
        });
        _pageNodes.GetLivePageAsync("dev/p", Now.UtcDateTime).Returns((LivePageResult?)null);

        Assert.False(await Sut().OffersListAsync(PageId, "ks4"));
    }

}

public sealed class SubscribeWidgetSettingsTests
{
    private static WidgetNode With(JsonNode? value)
    {
        var props = new JsonObject { ["mode"] = "list" };
        if (value is not null) props[SubscribeWidgetSettings.RequireSignInProp] = value;
        return new WidgetNode { Type = "subscribe", Props = props };
    }

    [Fact]
    public void AMissingSetting_RequiresSignIn() =>
        Assert.True(SubscribeWidgetSettings.RequiresSignIn(With(null)));

    [Fact]
    public void AWidgetWithNoProps_RequiresSignIn() =>
        Assert.True(SubscribeWidgetSettings.RequiresSignIn(new WidgetNode { Type = "subscribe" }));

    [Theory]
    [InlineData("true")]
    [InlineData("")]
    [InlineData("no")]
    [InlineData("0")]
    public void AnyStringButFalse_RequiresSignIn(string value) =>
        Assert.True(SubscribeWidgetSettings.RequiresSignIn(With(JsonValue.Create(value))));

    [Theory]
    [InlineData("false")]
    [InlineData("FALSE")]
    [InlineData(" false ")]
    public void TheStringFalse_DoesNotRequireSignIn(string value) =>
        Assert.False(SubscribeWidgetSettings.RequiresSignIn(With(JsonValue.Create(value))));

    [Fact]
    public void ABooleanFalse_DoesNotRequireSignIn() =>
        Assert.False(SubscribeWidgetSettings.RequiresSignIn(With(JsonValue.Create(false))));

    [Fact]
    public void ABooleanTrue_OrANumber_RequiresSignIn()
    {
        Assert.True(SubscribeWidgetSettings.RequiresSignIn(With(JsonValue.Create(true))));
        Assert.True(SubscribeWidgetSettings.RequiresSignIn(With(JsonValue.Create(0))));
    }

    // A new widget starts ticked: the editor has to choose to open a list to strangers.
    [Fact]
    public void ANewWidget_RequiresSignInByDefault()
    {
        var props = WidgetRegistry.CreateDefaultProps("subscribe");

        Assert.True(props.ContainsKey(SubscribeWidgetSettings.RequireSignInProp));
        Assert.True(SubscribeWidgetSettings.RequiresSignIn(new WidgetNode { Type = "subscribe", Props = props }));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData("yes", false)]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    public void AsksName_IsOnlyTrueWhenTheWidgetSaysTrue(string? value, bool expected)
    {
        var props = new JsonObject { ["mode"] = "page" };
        if (value is not null) props[SubscribeWidgetSettings.AskNameProp] = value;

        Assert.Equal(expected, SubscribeWidgetSettings.AsksName(new WidgetNode { Type = "subscribe", Props = props }));
    }

    [Fact]
    public void AsksName_AcceptsABooleanTrue() =>
        Assert.True(SubscribeWidgetSettings.AsksName(new WidgetNode
        {
            Type = "subscribe", Props = new JsonObject { [SubscribeWidgetSettings.AskNameProp] = true }
        }));

    // A new widget does not ask for a name: the editor has to choose to collect one.
    [Fact]
    public void ANewWidget_DoesNotAskForAName()
    {
        var props = WidgetRegistry.CreateDefaultProps("subscribe");

        Assert.True(props.ContainsKey(SubscribeWidgetSettings.AskNameProp));
        Assert.False(SubscribeWidgetSettings.AsksName(new WidgetNode { Type = "subscribe", Props = props }));
    }
}
