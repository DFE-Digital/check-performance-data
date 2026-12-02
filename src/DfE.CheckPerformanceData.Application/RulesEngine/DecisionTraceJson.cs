using System.Text.Json;
using System.Text.Json.Serialization;

namespace DfE.CheckPerformanceData.Application.RulesEngine;

/// <summary>
/// Reads and writes a <see cref="DecisionTrace"/> as JSON. The worker stores this JSON in
/// ChangeRequest.DecisionTrace, and the admin request details page reads it back (#882).
/// </summary>
public static class DecisionTraceJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string Serialize(DecisionTrace trace) => JsonSerializer.Serialize(trace, Options);

    /// <summary>
    /// Returns null when <paramref name="json"/> is empty or is not a trace in this format.
    /// The caller shows that the trace cannot be read. It does not guess.
    /// </summary>
    public static DecisionTrace? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            var trace = JsonSerializer.Deserialize<DecisionTrace>(json, Options);
            return trace?.Branches is null ? null : trace;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
