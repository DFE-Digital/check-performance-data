using System.Net;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

[Trait("Category", "FullRegression")]
[Collection("Http")]
public sealed class AdminSettingsTests(PlaywrightFixture fixture)
{
    private readonly PlaywrightFixture _fixture = fixture;

    // --- Settings_AsAdmin_Returns_200_WithKnownSettings ---

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task Settings_AsAdmin_Returns_200_WithKnownSettings()
    {
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_fixture.BaseUrl}/admin/settings");

            var response = await _fixture.SeedClient.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("System settings", body);
            Assert.Contains("CMS:PageLength", body);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // --- Settings_AsUnprivileged_IsRefused ---

    [Fact]
    public async Task Settings_AsUnprivileged_IsRefused()
    {
        // Users with no section grants go to the no access page (#931).
        try
        {
            await AuthHelpers.ImpersonateAsUnprivilegedUserAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_fixture.BaseUrl}/admin/settings");

            var response = await _fixture.SeedClient.SendAsync(request);

            AccessAssert.IsRefused(response);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // --- Settings_Save_AsUnprivileged_IsRefused ---

    [Fact]
    public async Task Settings_Save_AsUnprivileged_IsRefused()
    {
        try
        {
            await AuthHelpers.ImpersonateAsUnprivilegedUserAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_fixture.BaseUrl}/admin/settings/save");

            var response = await _fixture.SeedClient.SendAsync(request);

            AccessAssert.IsRefused(response);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
