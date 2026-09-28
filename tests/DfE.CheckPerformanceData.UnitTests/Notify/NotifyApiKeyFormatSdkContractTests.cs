using DfE.CheckPerformanceData.Application.Notify;
using Notify.Client;
using Notify.Exceptions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

/// <summary>
/// Proves NotifyApiKeyFormat.TryParse agrees with what the real GOV.UK Notify SDK
/// (Notify.Client.NotificationClient) will actually accept, so a future SDK upgrade that changes
/// the rule fails here rather than silently letting an admin save a key the SDK rejects the
/// moment anything tries to send with it. Every candidate is built at run time from
/// Guid.NewGuid() — no literal key-shaped string appears in this file.
/// </summary>
public sealed class NotifyApiKeyFormatSdkContractTests
{
    public static TheoryData<string> Candidates()
    {
        var valid = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        return new TheoryData<string>
        {
            valid,
            valid[1..], // one short of the minimum length
            valid.Insert(valid.Length / 2, " "), // an internal space
            $"my service-{Guid.NewGuid()}-{Guid.NewGuid()}", // a space in the name
            $"-{new string('a', 36)}-{new string('b', 36)}", // 74 chars, empty name
            $"my-service-{new string('a', 36)}-{new string('b', 36)}", // non-GUID service id/secret
            $"my-really-long-hyphenated-service-name-{Guid.NewGuid()}-{Guid.NewGuid()}",
        };
    }

    [Theory]
    [MemberData(nameof(Candidates))]
    public void OurVerdictMatchesTheSdks(string candidate)
    {
        var ourVerdict = NotifyApiKeyFormat.TryParse(candidate, out _);

        bool sdkAccepts;
        try
        {
            _ = new NotificationClient(candidate.Trim());
            sdkAccepts = true;
        }
        catch (NotifyAuthException)
        {
            sdkAccepts = false;
        }

        Assert.Equal(sdkAccepts, ourVerdict);
    }

    [Fact]
    public void Blank_IsRejectedWithoutCallingTheSdk()
    {
        // The SDK constructor throws for null/blank too, but TryParse short-circuits before ever
        // reaching it — this just documents that both agree without needing a theory row for it.
        Assert.False(NotifyApiKeyFormat.TryParse("", out _));

        Assert.Throws<NotifyAuthException>(() => new NotificationClient(""));
    }
}
