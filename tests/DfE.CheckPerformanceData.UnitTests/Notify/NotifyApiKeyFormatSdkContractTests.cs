using System.Net;
using DfE.CheckPerformanceData.Application.Notify;
using Notify.Client;
using Notify.Exceptions;
using Notify.Interfaces;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

/// <summary>
/// Proves NotifyApiKeyFormat.TryParse agrees with what the real GOV.UK Notify SDK
/// (Notify.Client.NotificationClient) will actually authenticate with, so a future SDK upgrade
/// that changes the rule fails here rather than silently letting an admin save a key that can
/// never send. Every candidate is built at run time from Guid.NewGuid() — no literal key-shaped
/// string appears in this file. FakeHttpClient stands in for the network: this SDK authenticates
/// a request (by signing it with the service id and secret) before ever calling SendAsync, so a
/// candidate that can't authenticate never reaches the fake, and one that can gets a canned
/// success response instead of a real GOV.UK Notify call.
/// </summary>
public sealed class NotifyApiKeyFormatSdkContractTests
{
    public static TheoryData<string> Candidates()
    {
        var valid = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        return new TheoryData<string>
        {
            valid,
            valid[1..], // one character shorter — the two GUID segments at the end are unaffected
            valid.Insert(valid.Length / 2, " "), // an internal space
            $"my service-{Guid.NewGuid()}-{Guid.NewGuid()}", // a space in the name
            $"-{new string('a', 36)}-{new string('b', 36)}", // 74 chars, empty name, no GUIDs
            $"{Guid.NewGuid()}-{Guid.NewGuid()}", // 73 chars — one short of the minimum length
            $"my-service-{new string('a', 36)}-{new string('b', 36)}", // non-GUID service id and secret
            $"my-service-{Guid.NewGuid()}-{new string('b', 36)}", // GUID service id, non-GUID secret
            $"my-service-{new string('a', 36)}-{Guid.NewGuid()}", // non-GUID service id, GUID secret
            $"my-really-long-hyphenated-service-name-{Guid.NewGuid()}-{Guid.NewGuid()}",
        };
    }

    [Theory]
    [MemberData(nameof(Candidates))]
    public async Task OurVerdictMatchesWhetherTheSdkCanAuthenticateWithIt(string candidate)
    {
        var ourVerdict = NotifyApiKeyFormat.TryParse(candidate, out _);

        var sdkAuthenticates = await SdkAuthenticatesAsync(candidate);

        Assert.Equal(sdkAuthenticates, ourVerdict);
    }

    [Fact]
    public void AcceptedKeys_AlwaysConstructAClientWithoutThrowing()
    {
        // TryParse is stricter than the SDK constructor alone (it also requires both segments to
        // be GUIDs), so the constructor-level relationship only holds in one direction: nothing
        // this method accepts should ever fail to even construct a client.
        var valid = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        Assert.True(NotifyApiKeyFormat.TryParse(valid, out _));

        var client = new NotificationClient(valid);

        Assert.NotNull(client);
    }

    [Fact]
    public void Blank_IsRejectedWithoutCallingTheSdk()
    {
        // The SDK constructor throws for null/blank too, but TryParse short-circuits before ever
        // reaching it — this just documents that both agree without needing a theory row for it.
        Assert.False(NotifyApiKeyFormat.TryParse("", out _));

        Assert.Throws<NotifyAuthException>(() => new NotificationClient(""));
    }

    private static async Task<bool> SdkAuthenticatesAsync(string candidate)
    {
        try
        {
            var client = new NotificationClient(new FakeHttpClient(), candidate.Trim());
            await client.GetTemplateByIdAsync(Guid.NewGuid().ToString());
            return true;
        }
        catch (NotifyAuthException)
        {
            // Some malformed shapes (an internal space, blank) are rejected at construction,
            // before any authentication is attempted.
            return false;
        }
        catch (AggregateException ex) when (ex.InnerException is NotifyAuthException)
        {
            // A key whose service id or secret isn't a GUID constructs a client fine, but the
            // SDK's own signing step fails the moment a call actually needs it.
            return false;
        }
    }

    private sealed class FakeHttpClient : IHttpClient
    {
        public Uri BaseAddress { get; set; } = new("https://notify.example.test");

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""
                    {"id":"{{Guid.NewGuid()}}","name":"x","type":"email","created_at":"2020-01-01T00:00:00Z","version":1,"body":"hi"}
                    """)
            });

        public void SetClientBaseAddress() { }
        public void AddContentHeader(string header) { }
        public void AddUserAgent(string userAgent) { }
        public void Dispose() { }
    }
}
