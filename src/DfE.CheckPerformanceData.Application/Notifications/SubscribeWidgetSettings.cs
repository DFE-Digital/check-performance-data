using System.Text.Json;
using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.ContentPages;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Settings on an Email sign-up (<c>subscribe</c>) widget that decide who can use it.
/// </summary>
public static class SubscribeWidgetSettings
{
    /// <summary>
    /// The editor's "Only people signed in with DfE Sign-in can sign up" checkbox. New widgets start
    /// with it ticked.
    /// </summary>
    public const string RequireSignInProp = "requireSignIn";

    /// <summary>
    /// True unless the widget clearly says false. A missing setting, a blank value or a value that
    /// cannot be read requires a sign-in, so a widget saved before the setting existed stays
    /// closed to visitors who are not signed in.
    /// </summary>
    public static bool RequiresSignIn(WidgetNode widget)
    {
        if (widget.Props is not { } props
            || !props.TryGetPropertyValue(RequireSignInProp, out var node)
            || node is not JsonValue value)
            return true;

        return value.GetValueKind() switch
        {
            JsonValueKind.False => false,
            JsonValueKind.String => !string.Equals(
                value.GetValue<string>().Trim(), "false", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }
}
