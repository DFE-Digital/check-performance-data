namespace DfE.CheckPerformanceData.Web.Models.PageTree;

/// <summary>
/// Everything the shared GOV.UK notification-button chrome needs, so the markup exists once and the
/// widgets that wear it differ only in the values they supply.
/// </summary>
public sealed record NotificationButtonChrome
{
    /// <summary>The visible label. Always required — a control with no label is not a control.</summary>
    public required string Label { get; init; }

    /// <summary>
    /// True renders a POST form with an antiforgery token; false renders an anchor. Subscribing is an
    /// action and must not be reachable by following a link, whereas a plain call-to-action button is
    /// a navigation and behaves better as one (middle-click, open-in-new-tab, the screen-reader
    /// announcement).
    /// </summary>
    public bool IsForm { get; init; }

    /// <summary>Form action, when <see cref="IsForm"/>.</summary>
    public string? Action { get; init; }

    /// <summary>
    /// Anchor destination, when not a form. Null rather than empty on purpose: Razor omits an
    /// attribute whose value is null, whereas href="" points at the current page and makes a
    /// half-configured control reload instead of doing nothing.
    /// </summary>
    public string? Href { get; init; }

    public IReadOnlyList<(string Name, string Value)> HiddenFields { get; init; } = [];

    public bool ShowBell { get; init; }

    /// <summary>Short explanatory text shown under the control, e.g. that a name will be asked for
    /// or used from a sign-in account. Null renders nothing.</summary>
    public string? Hint { get; init; }
}
