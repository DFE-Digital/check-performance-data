using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

// Carries one fact from the sign-in callback to the first page the person sees: their email
// updates were linked to their account. TempData lives in the server-side session, so the address
// is not written to a cookie, and it is read once.
public static class SubscriberClaimNotice
{
    public const string TempDataKey = "SubscriberClaimedEmail";

    public static void Remember(HttpContext context, ReconcileOutcome outcome, string? email)
    {
        if (outcome != ReconcileOutcome.Claimed || string.IsNullOrWhiteSpace(email)) return;

        var tempData = context.RequestServices
            .GetRequiredService<ITempDataDictionaryFactory>()
            .GetTempData(context);
        tempData[TempDataKey] = email;
        tempData.Save();
    }
}
