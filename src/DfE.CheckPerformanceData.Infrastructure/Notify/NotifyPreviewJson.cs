using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Parses GOV.UK Notify's raw template-preview response. Read directly with System.Text.Json,
// rather than through the SDK's own TemplatePreviewResponse model, because the installed SDK
// version's model does not expose the response's "html" field even though the API returns one.
internal static class NotifyPreviewJson
{
    public static NotifyPreviewResult Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        return new NotifyPreviewResult
        {
            Subject = StringOrNull(root, "subject"),
            Body = StringOrNull(root, "body"),
            Html = StringOrNull(root, "html")
        };
    }

    private static string? StringOrNull(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
