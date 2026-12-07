using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContentPages;

// The registry entry and the props contract for the subscribe widget. These are the bits an import
// or an export round-trip depends on, and the bits a later widget addition can silently break.
public class SubscribeWidgetRegistrationTests
{
    [Fact]
    public void Registry_ContainsSubscribe_WithItsDefaultProps()
    {
        var definition = WidgetRegistry.Get("subscribe");

        Assert.NotNull(definition);
        Assert.Equal("Email sign-up", definition!.PaletteLabel);
        Assert.False(definition.ContributesToNav);

        var props = WidgetRegistry.CreateDefaultProps("subscribe");
        Assert.Equal("page", props["mode"]!.GetValue<string>());
        Assert.Equal(string.Empty, props["listKey"]!.GetValue<string>());
        Assert.Equal(string.Empty, props["text"]!.GetValue<string>());
        Assert.Equal(string.Empty, props["textSubscribed"]!.GetValue<string>());
        Assert.Equal("bell", props["icon"]!.GetValue<string>());
    }

    [Fact]
    public void CreateDefaultProps_ReturnsAFreshObjectEachCall()
    {
        // A JsonObject can only be parented into one tree, so a shared instance would throw the
        // second time a widget of this type was placed.
        var first = WidgetRegistry.CreateDefaultProps("subscribe");
        var second = WidgetRegistry.CreateDefaultProps("subscribe");

        Assert.NotSame(first, second);
        first["mode"] = "list";
        Assert.Equal("page", second["mode"]!.GetValue<string>());
    }

    [Fact]
    public void Subscribe_IsKnown_SoTheImporterDoesNotRejectIt()
    {
        Assert.True(WidgetRegistry.IsKnown("subscribe"));
    }

    [Theory]
    [InlineData("list", SubscribeMode.List)]
    [InlineData("List", SubscribeMode.List)]
    [InlineData("  list  ", SubscribeMode.List)]
    [InlineData("page", SubscribeMode.Page)]
    [InlineData("", SubscribeMode.Page)]
    [InlineData(null, SubscribeMode.Page)]
    // Props are free-form JSON that an import or a hand-edited bundle can put anything in, so an
    // unrecognised value has to resolve rather than throw on a visitor's page render.
    [InlineData("something-else", SubscribeMode.Page)]
    public void ModeParsing_IsForgiving(string? raw, SubscribeMode expected)
    {
        Assert.Equal(expected, SubscribeModes.Parse(raw));
    }

    // ── Search indexing ──────────────────────────────────────────────────────

    [Fact]
    public void PlainText_IncludesBothLabels_AndNeverTheListKey()
    {
        // The labels are prose a visitor might search for. listKey is an internal identifier, and
        // indexing it would make a search for a list's name match every page carrying its control.
        IReadOnlyList<ContentNode> tree =
        [
            new WidgetNode
            {
                Type = "subscribe",
                Props = new JsonObject
                {
                    ["mode"] = "list",
                    ["listKey"] = "ks4-updates-internal-key",
                    ["text"] = "Get KS4 emails",
                    ["textSubscribed"] = "Stop KS4 emails"
                }
            }
        ];

        var plain = ContentPagePlainText.Extract(tree, new StubHtmlRenderer());

        Assert.Contains("Get KS4 emails", plain);
        Assert.Contains("Stop KS4 emails", plain);
        Assert.DoesNotContain("ks4-updates-internal-key", plain);
    }

    [Fact]
    public void PlainText_WithNoAuthoredLabels_ContributesNothing()
    {
        // The rendered fallback wording is not the author's content, so indexing it would make every
        // page carrying an unlabelled control match "get emails about this page".
        IReadOnlyList<ContentNode> tree =
            [new WidgetNode { Type = "subscribe", Props = WidgetRegistry.CreateDefaultProps("subscribe") }];

        var plain = ContentPagePlainText.Extract(tree, new StubHtmlRenderer());

        Assert.Equal(string.Empty, plain);
    }

    [Fact]
    public void Props_SurviveASerialisationRoundTrip()
    {
        IReadOnlyList<ContentNode> tree =
        [
            new WidgetNode
            {
                Type = "subscribe",
                Props = new JsonObject
                {
                    ["mode"] = "list",
                    ["listKey"] = "ks4-updates",
                    ["text"] = "Join",
                    ["textSubscribed"] = "Leave",
                    ["icon"] = "none"
                }
            }
        ];

        var restored = ContentPageJson.Deserialize(ContentPageJson.Serialize(tree));

        var widget = Assert.IsType<WidgetNode>(Assert.Single(restored!));
        Assert.Equal("subscribe", widget.Type);
        Assert.Equal("list", widget.GetString("mode"));
        Assert.Equal("ks4-updates", widget.GetString("listKey"));
        Assert.Equal("Join", widget.GetString("text"));
        Assert.Equal("Leave", widget.GetString("textSubscribed"));
        Assert.Equal("none", widget.GetString("icon"));
    }

    private sealed class StubHtmlRenderer : IHtmlRenderingService
    {
        public string? RenderHtml(string? content) => content;
        public string StripTagsToPlainText(string? html) => html ?? string.Empty;
        public bool ContainsMarkup(string content) => content.Contains('<');
    }
}
