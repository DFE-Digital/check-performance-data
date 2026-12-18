using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;

/// <summary>
/// The result of a test send that goes from the POST to the next GET in TempData. A send answers
/// with a redirect, so a refresh or a second submit cannot send again. The rows hold masked
/// addresses only, never the addresses that were typed in.
/// </summary>
public sealed record TestSendResultSummary(
    string Heading, string? Body, bool IsSuccess, IReadOnlyList<NotifyTestEmailRow> Rows)
{
    public void SaveTo(ITempDataDictionary tempData, string key) =>
        tempData[key] = JsonSerializer.Serialize(this);

    /// <summary>Reads the result and removes it, so a refresh of the page shows no result.</summary>
    public static TestSendResultSummary? TakeFrom(ITempDataDictionary tempData, string key)
    {
        var stored = tempData[key] as string;
        tempData.Remove(key);
        if (stored is not string json) return null;

        try
        {
            return JsonSerializer.Deserialize<TestSendResultSummary>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
