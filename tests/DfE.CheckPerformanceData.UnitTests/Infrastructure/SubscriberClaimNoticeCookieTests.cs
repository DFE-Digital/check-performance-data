using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

// The claim notice cookie holds the person's address in protected form. These pin how long it
// lives, that it is Secure over HTTPS, and that it goes away when it is not wanted.
public sealed class SubscriberClaimNoticeCookieTests
{
    private const string Address = "head@school.test";

    private static DefaultHttpContext NewContext(IServiceProvider? services = null) => new()
    {
        RequestServices = services ?? new ServiceCollection().AddDataProtection().Services.BuildServiceProvider()
    };

    private static string NoticeSetCookie(HttpContext context) =>
        context.Response.Headers.SetCookie.Single(h => h!.StartsWith(SubscriberClaimNotice.CookieName + "=", StringComparison.Ordinal))!;

    private static bool IsDeletion(string setCookie) =>
        setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Remember_OverHttps_SetsASecureCookie_ThatLastsTenMinutes()
    {
        var context = NewContext();
        context.Request.Scheme = "https";

        SubscriberClaimNotice.Remember(context, ReconcileOutcome.Claimed, Address);

        var cookie = NoticeSetCookie(context);
        Assert.Contains("; secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=600", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ATamperedCookie_IsDeleted_AndNothingIsPending()
    {
        var context = NewContext();
        context.Request.Headers.Cookie = $"{SubscriberClaimNotice.CookieName}=forged-value";

        await SubscriberClaimNotice.LoadAsync(context);

        Assert.False(SubscriberClaimNotice.IsPending(context));
        Assert.True(IsDeletion(NoticeSetCookie(context)));
    }

    [Fact]
    public async Task AValidCookie_MakesTheNoticePending_BeforeTheBannerTakesIt()
    {
        var first = NewContext();
        SubscriberClaimNotice.Remember(first, ReconcileOutcome.Claimed, Address);
        var next = NewContext(first.RequestServices);
        next.Request.Headers.Cookie = NoticeSetCookie(first).Split(';')[0];

        Assert.False(SubscriberClaimNotice.IsPending(next));
        await SubscriberClaimNotice.LoadAsync(next);

        Assert.True(SubscriberClaimNotice.IsPending(next));
    }

    [Fact]
    public void Forget_DeletesTheCookie()
    {
        var context = NewContext();

        SubscriberClaimNotice.Forget(context);

        Assert.True(IsDeletion(NoticeSetCookie(context)));
    }

    [Fact]
    public async Task SignOut_DeletesTheNoticeCookie()
    {
        var auth = Substitute.For<IAuthenticationService>();
        var services = new ServiceCollection().AddDataProtection().Services
            .AddSingleton(auth).BuildServiceProvider();
        var context = NewContext(services);
        var controller = new AccountController
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            Url = Substitute.For<IUrlHelper>()
        };

        await controller.DfeSignOut();

        Assert.True(IsDeletion(NoticeSetCookie(context)));
    }
}
