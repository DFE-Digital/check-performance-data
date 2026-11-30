using System.Net;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

[Trait("Category", "FullRegression")]
[Collection("Http")]
public sealed class AdminRulesAuthTests(PlaywrightFixture fixture)
{
    private readonly PlaywrightFixture _fixture = fixture;

    // --- Rules_AsAnon_Redirects_To_Signin ---

    [Fact]
    public async Task Rules_AsAnon_Redirects_To_Signin()
    {
        try
        {
            await AuthHelpers.ClearImpersonationAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_fixture.BaseUrl}/admin/rules");

            var response = await _fixture.SeedClient.SendAsync(request);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var location = response.Headers.Location?.ToString() ?? string.Empty;
            Assert.False(string.IsNullOrEmpty(location));
            Assert.DoesNotContain("AccessDenied", location);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // --- Rules_AsNonAdmin_IsRefused ---

    [Fact]
    public async Task Rules_AsNonAdmin_IsRefused()
    {
        // Users with no section grants go to the no access page (#931).
        try
        {
            await AuthHelpers.ImpersonateAsUnprivilegedUserAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_fixture.BaseUrl}/admin/rules");

            var response = await _fixture.SeedClient.SendAsync(request);

            AccessAssert.IsRefused(response);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // --- Rules_AsEditorOnly_IsRefused ---

    [Fact]
    public async Task Rules_AsEditorOnly_IsRefused()
    {
        // The rules-config section is admin-only in DefaultAdminAccessSeeder, so an editor
        // without the extra grant goes to the no access page, like any other ungranted role.
        try
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_fixture.BaseUrl}/admin/rules");

            var response = await _fixture.SeedClient.SendAsync(request);

            AccessAssert.IsRefused(response);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // --- Rules_AsAdmin_Returns_200_With_Both_Cards ---

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task Rules_AsAdmin_Returns_200_With_Both_Cards()
    {
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_fixture.BaseUrl}/admin/rules");

            var response = await _fixture.SeedClient.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("Rules engine configuration", body);
            Assert.Contains("Decision rules", body);
            Assert.Contains("Country languages", body);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
