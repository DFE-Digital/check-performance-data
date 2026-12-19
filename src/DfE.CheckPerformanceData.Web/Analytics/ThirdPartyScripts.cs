using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace DfE.CheckPerformanceData.Web.Analytics;

/// <summary>
/// Decides, for one response, whether third-party scripts (the tag manager, session recording and
/// the site-wide custom JavaScript) must stay off. They stay off on the paths that
/// <see cref="QueryRedaction.SuppressesThirdPartyAnalytics"/> names. They also stay off on a
/// response that shows the subscriber claim notice, because that notice shows the person's address.
/// The layouts and the site-assets view component all call this, so they cannot disagree.
/// </summary>
public static class ThirdPartyScripts
{
    public static bool Suppressed(HttpContext context, ITempDataDictionary? tempData) =>
        QueryRedaction.SuppressesThirdPartyAnalytics(context.Request.Path.Value)
        || SubscriberClaimNotice.IsPending(context)
        // Peek does not mark the value as read, so the banner still shows it on this response.
        || tempData?.Peek(SubscriberClaimNotice.TempDataKey) is string { Length: > 0 };
}
