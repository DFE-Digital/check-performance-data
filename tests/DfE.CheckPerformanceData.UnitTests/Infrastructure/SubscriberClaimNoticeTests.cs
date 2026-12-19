using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

public sealed class SubscriberClaimNoticeTests
{
    private const string Address = "Head@School.test";

    // Stands in for the server: keeps the callbacks the pipeline registers to run just before the
    // response headers go out, so a test can run them.
    private sealed class CapturingResponseFeature : HttpResponseFeature
    {
        public List<(Func<object, Task> Callback, object State)> Starting { get; } = [];

        public override void OnStarting(Func<object, Task> callback, object state) =>
            Starting.Add((callback, state));

        public async Task StartAsync()
        {
            foreach (var (callback, state) in Starting) await callback(state);
        }
    }

    private static (DefaultHttpContext Context, CapturingResponseFeature Response) NewContext()
    {
        var services = new ServiceCollection().AddDataProtection().Services.BuildServiceProvider();
        var response = new CapturingResponseFeature();
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(response);
        context.RequestServices = services;
        return (context, response);
    }

    private static string SetCookie(HttpContext context) =>
        context.Response.Headers.SetCookie.Single(h => h!.StartsWith(SubscriberClaimNotice.CookieName + "=")) ?? "";

    // A second request that carries the cookie the first response set.
    private static (DefaultHttpContext Context, CapturingResponseFeature Response) NextRequest(HttpContext previous)
    {
        var (next, response) = NewContext();
        // Same key ring: the services must be shared, or the second request cannot read the cookie.
        next.RequestServices = previous.RequestServices;
        var pair = SetCookie(previous).Split(';')[0];
        next.Request.Headers.Cookie = pair;
        return (next, response);
    }

    [Fact]
    public void Remember_ForAClaim_SetsAProtectedHttpOnlyLaxCookie_AndTouchesNoSession()
    {
        var (context, _) = NewContext();
        // No session feature and no TempData factory are registered: a session write would throw.

        SubscriberClaimNotice.Remember(context, ReconcileOutcome.Claimed, Address);

        var cookie = SetCookie(context);
        Assert.DoesNotContain("School.test", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Head", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(ReconcileOutcome.NothingToDo)]
    [InlineData(ReconcileOutcome.Refreshed)]
    [InlineData(ReconcileOutcome.Merged)]
    [InlineData(ReconcileOutcome.AmbiguousLeftAlone)]
    public void Remember_ForAnyOtherOutcome_SetsNoCookie(ReconcileOutcome outcome)
    {
        var (context, _) = NewContext();

        SubscriberClaimNotice.Remember(context, outcome, "head@school.test");

        Assert.False(context.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public void Remember_WithNoAddress_SetsNoCookie()
    {
        var (context, _) = NewContext();

        SubscriberClaimNotice.Remember(context, ReconcileOutcome.Claimed, " ");

        Assert.False(context.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public async Task TheNextPage_ReadsTheAddress_AndTheCookieIsClearedWhenTheResponseStarts()
    {
        var (first, _) = NewContext();
        SubscriberClaimNotice.Remember(first, ReconcileOutcome.Claimed, Address);
        var (next, response) = NextRequest(first);

        await SubscriberClaimNotice.LoadAsync(next);
        var taken = SubscriberClaimNotice.Take(next);

        Assert.Equal(Address, taken);
        await response.StartAsync();
        Assert.Contains(next.Response.Headers.SetCookie,
            h => h!.StartsWith(SubscriberClaimNotice.CookieName + "=;", StringComparison.Ordinal)
                 || h.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ARequestThatNeverRendersTheBanner_LeavesTheCookieForTheNextPage()
    {
        var (first, _) = NewContext();
        SubscriberClaimNotice.Remember(first, ReconcileOutcome.Claimed, Address);
        var (next, response) = NextRequest(first);

        await SubscriberClaimNotice.LoadAsync(next);
        await response.StartAsync();

        Assert.DoesNotContain(next.Response.Headers.SetCookie,
            h => h!.StartsWith(SubscriberClaimNotice.CookieName + "="));
    }

    [Fact]
    public async Task ATamperedCookie_ShowsNothing_AndIsCleared()
    {
        var (context, response) = NewContext();
        context.Request.Headers.Cookie = $"{SubscriberClaimNotice.CookieName}=not-a-protected-value";

        await SubscriberClaimNotice.LoadAsync(context);

        Assert.Null(SubscriberClaimNotice.Take(context));
        Assert.Contains(context.Response.Headers.SetCookie,
            h => h!.StartsWith(SubscriberClaimNotice.CookieName + "="));
    }

    [Fact]
    public void Remember_ForAController_StoresTheAddressInTempData_WithoutSaving()
    {
        var tempData = Substitute.For<ITempDataDictionary>();

        SubscriberClaimNotice.Remember(tempData, ReconcileOutcome.Claimed, Address);

        tempData.Received(1)[SubscriberClaimNotice.TempDataKey] = Address;
    }
}
