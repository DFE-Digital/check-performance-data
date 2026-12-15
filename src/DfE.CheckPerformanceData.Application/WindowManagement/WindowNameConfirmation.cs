namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <summary>The result of <see cref="WindowNameConfirmation.Check"/>.</summary>
public enum WindowNameCheck
{
    Matches,
    Missing,
    Mismatch
}

/// <summary>
/// The rule for an admin who types a window's name to confirm an action that is difficult to
/// undo, such as Close exercise and Delete window. Both pages use this one rule.
/// </summary>
public static class WindowNameConfirmation
{
    /// <summary>
    /// Compares the typed name with the window title. White space at each end is removed from
    /// both: a copy and paste adds it, and the admin cannot see it. The compare is case-sensitive,
    /// because the page asks for the name "exactly".
    /// </summary>
    public static WindowNameCheck Check(string? typed, string windowTitle)
    {
        var trimmed = typed?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return WindowNameCheck.Missing;

        return string.Equals(trimmed, windowTitle.Trim(), StringComparison.Ordinal)
            ? WindowNameCheck.Matches
            : WindowNameCheck.Mismatch;
    }
}
