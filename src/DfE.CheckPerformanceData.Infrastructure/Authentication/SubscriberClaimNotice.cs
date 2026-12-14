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

    // For a caller that has no MVC TempData of its own, such as the sign-in callback. Saves at once,
    // because the callback ends in a redirect that nothing else will save for it.
    public static void Remember(HttpContext context, ReconcileOutcome outcome, string? email)
    {
        if (!Applies(outcome, email)) return;

        var tempData = context.RequestServices
            .GetRequiredService<ITempDataDictionaryFactory>()
            .GetTempData(context);
        Remember(tempData, outcome, email);
        tempData.Save();
    }

    // For a controller: MVC saves its own TempData after the action.
    public static void Remember(ITempDataDictionary tempData, ReconcileOutcome outcome, string? email)
    {
        if (!Applies(outcome, email)) return;
        tempData[TempDataKey] = email;
    }

    private static bool Applies(ReconcileOutcome outcome, string? email) =>
        outcome == ReconcileOutcome.Claimed && !string.IsNullOrWhiteSpace(email);
}
