using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

// Puts the notice cookie where the banner can read it.
public sealed class SubscriberClaimNoticeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        await SubscriberClaimNotice.LoadAsync(context);
        await next(context);
    }
}
