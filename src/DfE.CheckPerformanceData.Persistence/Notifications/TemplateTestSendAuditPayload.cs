using System.Text.Json;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The audit payload of one template test send. <see cref="TemplateTestSendService"/> writes it and
/// reads it back for the recent test sends, through this one type. The stored property names are
/// camelCase. Do not change them: older audit rows are read with this type.
/// </summary>
public sealed record TemplateTestSendAuditPayload(
    string? TemplateKey, Guid TemplateId, int VersionId, string? Environment, string? ServiceLabel,
    string? RecipientKind, string? RecipientHash, string? RecipientMasked, string? SentBy, string? Outcome)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    /// <summary>Reads a stored payload. Throws <see cref="JsonException"/> for text that is not
    /// JSON.</summary>
    public static TemplateTestSendAuditPayload? Parse(string json) =>
        JsonSerializer.Deserialize<TemplateTestSendAuditPayload>(json, Options);
}
