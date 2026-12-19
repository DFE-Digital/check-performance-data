namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A parsed, comma/semicolon-separated list of addresses typed into a form. Validation is
/// all-or-nothing: a caller checks <see cref="IsEmpty"/>, <see cref="Invalid"/> and
/// <see cref="TooMany"/> together and, if any is set, re-renders the form with no send and no
/// limiter slot spent — see RecipientList.Parse.</summary>
public sealed record RecipientListResult(
    IReadOnlyList<string> Addresses, IReadOnlyList<string> Invalid, bool IsEmpty, bool TooMany)
{
    /// <summary>The one error message for a list that fails validation, or null when the list is
    /// fine. Both forms show this exact text.</summary>
    public string? ErrorMessage(int max)
    {
        if (IsEmpty) return "Enter at least one email address";
        if (TooMany) return $"Enter no more than {max} email addresses";
        if (Invalid.Count > 0)
        {
            return "Enter email addresses in the correct format, like name@example.com. Check: " +
                string.Join(", ", Invalid);
        }

        return null;
    }
}
