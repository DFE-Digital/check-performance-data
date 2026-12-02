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
}
