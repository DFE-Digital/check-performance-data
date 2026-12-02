using System.Text.Json.Nodes;

namespace DfE.CheckPerformanceData.Application.ContentPages;

// The single catalogue of placeable content widgets. The editor reads it to build its palette and to
// seed a new widget's props; the renderer and import path read it to reject unknown types. Adding a
// widget = one entry here plus its render/edit partials (Web), no schema change.
public static class WidgetRegistry
{
    public static IReadOnlyList<WidgetDefinition> All { get; } =
    [
        new("heading", "Heading", ContributesToNav: true, """{"level":2,"text":""}"""),
        new("richtext", "Rich text", ContributesToNav: false, """{"html":""}"""),
        new("divider", "Divider", ContributesToNav: false, "{}"),
        new("card", "Card", ContributesToNav: false, """{"title":"","body":"","href":""}"""),
        new("summarylist", "Summary list", ContributesToNav: false, """{"rows":[]}"""),
        new("published", "Published callout", ContributesToNav: false, """{"text":""}"""),
        new("search",    "Search",            ContributesToNav: false, """{"label":"Search","placeholder":"","action":"/search","buttonText":"Search","scope":"","scopePageIds":"","searchIn":"site","instant":"false","showButton":"true","buttonBelow":"false","clearButton":"false","noResultsText":"No results found"}"""),
        new("results",   "Search results",    ContributesToNav: false, """{"scope":"","scopePageIds":"","emptyText":"No results found."}"""),
        new("pagenav",   "Page navigation",   ContributesToNav: false, """{"mode":"headings","childrenParentPath":"","showSearch":false,"searchPath":"","searchLabel":"Search","h1":"false","h2":"true","h3":"true","h4":"false","h5":"false","h6":"false"}"""),
        // Email sign-up. One widget with a mode rather than two types, following pagenav above: the
        // control, its GOV.UK chrome and its subscribed/not-subscribed handling are identical and
        // only the target differs. Deliberately not a prop on "button" — a button is a stateless
        // link that caches, whereas this renders differently for every visitor.
        new("subscribe", "Email sign-up",     ContributesToNav: false, """{"mode":"page","listKey":"","text":"","textSubscribed":"","icon":"bell","requireSignIn":"true","askName":"false"}"""),
        // Image: a media library image by id. The version shown is chosen when the page renders.
        new("image",     "Image",             ContributesToNav: false, """{"mediaId":"","alt":"","decorative":"false","caption":"","credit":"","width":"full","align":"","href":"","crop":"","aspect":"","focal":""}""")
    ];

    private static readonly Dictionary<string, WidgetDefinition> ByType =
        All.ToDictionary(w => w.Type, StringComparer.Ordinal);

    public static bool IsKnown(string type) => ByType.ContainsKey(type);

    public static WidgetDefinition? Get(string type) => ByType.GetValueOrDefault(type);

    // A freshly parsed props object — never a shared instance, since a JsonObject can only be parented
    // into one tree.
    public static JsonObject CreateDefaultProps(string type) =>
        JsonNode.Parse(Get(type)?.DefaultPropsJson ?? "{}")!.AsObject();
}
