using System.Text.Json;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The test-send audit entry is written and read through one payload type. The stored property
// names must not change: older audit rows are read with the same type.
public sealed class TemplateTestSendAuditPayloadTests
{
    private static readonly TemplateTestSendAuditPayload Sample = new(
        TemplateKey: "page-changed", TemplateId: Guid.Parse("8a0e6c63-8bd5-4a34-9a40-1c0e5a1d2f11"),
        VersionId: 3, Environment: "Development", ServiceLabel: "Fake", RecipientKind: "Typed",
        RecipientHash: "abc123", RecipientMasked: "t•••@e•••.com",
        SentBy: "An Admin", Outcome: "Sent");

    [Fact]
    public void Serialize_WritesTheSameJsonAsTheStoredRows()
    {
        var stored = JsonSerializer.Serialize(new
        {
            templateKey = Sample.TemplateKey,
            templateId = Sample.TemplateId,
            versionId = Sample.VersionId,
            environment = Sample.Environment,
            serviceLabel = Sample.ServiceLabel,
            recipientKind = Sample.RecipientKind,
            recipientHash = Sample.RecipientHash,
            recipientMasked = Sample.RecipientMasked,
            sentBy = Sample.SentBy,
            outcome = Sample.Outcome
        });

        Assert.Equal(stored, Sample.Serialize());
    }

    [Fact]
    public void Parse_ReadsBackWhatSerializeWrote()
    {
        Assert.Equal(Sample, TemplateTestSendAuditPayload.Parse(Sample.Serialize()));
    }

    [Fact]
    public void Parse_ReadsARowWithMissingFields_AsNulls()
    {
        var parsed = TemplateTestSendAuditPayload.Parse("""{"versionId":2}""");

        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.VersionId);
        Assert.Null(parsed.SentBy);
        Assert.Null(parsed.Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    public void Parse_OfTextThatIsNotJson_Throws(string text)
    {
        Assert.ThrowsAny<JsonException>(() => TemplateTestSendAuditPayload.Parse(text));
    }
}
