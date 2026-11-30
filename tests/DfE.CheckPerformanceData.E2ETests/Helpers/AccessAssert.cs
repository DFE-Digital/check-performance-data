using System.Net;

namespace DfE.CheckPerformanceData.E2ETests.Helpers;

// #931: a signed-in user who opens an admin page that their role cannot use goes to the no access
// page. The test clients do not follow redirects, so the response is the redirect itself.
public static class AccessAssert
{
    public const string NoAccessPath = "/Account/NoAccess";

    public static void IsRefused(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location;
        Assert.NotNull(location);
        var path = location!.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        Assert.Equal(NoAccessPath, path);
    }
}
