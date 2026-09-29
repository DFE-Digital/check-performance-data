using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

/// <summary>Which of the two renderings of the Notify status the caller wants.</summary>
public enum NotifyStatusDisplay { Banner, ServiceLine }

// Single async source of truth for "what's the state of outbound email right now". Banner mode is
// the GDS important notification banner named in _NotificationsAdminLayout; ServiceLine mode is
// the one-line "GOV.UK Notify service: {label}" strip shown on the pages that don't carry the
// full banner.
public sealed class NotifyStatusViewComponent(
    INotifyRuntime notifyRuntime,
    IAdminAccessPolicy adminAccessPolicy) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(NotifyStatusDisplay display)
    {
        var state = await notifyRuntime.GetStateAsync(HttpContext.RequestAborted);

        if (display == NotifyStatusDisplay.ServiceLine)
        {
            return View("ServiceLine", new NotifyStatusViewModel
            {
                IsLive = state.IsLive,
                ServiceLabel = state.ServiceLabel,
                Reasons = [],
                CanManageSettings = false
            });
        }

        if (state.IsLive)
        {
            // The layout invokes this component unconditionally on every notifications admin
            // page, so a Live render still has to produce a (here, empty) Banner view rather
            // than the call site branching on IsLive itself.
            return View("Banner", new NotifyStatusViewModel
            {
                IsLive = true,
                ServiceLabel = state.ServiceLabel,
                Reasons = [],
                CanManageSettings = false
            });
        }

        // The "…" change link in each reason's body is gated to holders of notification-settings
        // access — someone without that grant sees the same warning with no link to a page they
        // can't reach.
        var canManage = await adminAccessPolicy.CanAccessAsync(
            HttpContext.User, AdminNavKeys.NotificationSettings);
        return View("Banner", new NotifyStatusViewModel
        {
            IsLive = false,
            ServiceLabel = state.ServiceLabel,
            Reasons = ApplicableReasons(state),
            CanManageSettings = canManage
        });
    }

    // The resolved Mode collapses several simultaneously-true conditions into the one precedence
    // picks (SendingOff beats NoKey beats KeyUnreadable beats NoTemplate beats NoLinkBase), but
    // the banner has to name every applicable reason at once — e.g. both "no key" and "sending
    // off" together. Each check below is independent of the others and of which Mode won, using
    // the fields NotifyRuntimeState carries for exactly that (KeySource, TemplateIdSource,
    // LinkBaseValid, SendingEnabled), so fixing one reason reveals the next rather than jumping
    // straight to Live. The one exception is KeyUnreadable vs. NoKey: NotifyRuntimeState doesn't
    // carry the raw AdminKeyState the resolver saw (only the winning Mode), so when another
    // reason wins over a masked KeyUnreadable, this reports the key problem as NoKey rather than
    // the more specific KeyUnreadable — both leave KeySource at None, the guidance is the same
    // ("add the key again"), and telling them apart in that masked case would mean extending
    // NotifyModeResolver's inputs. Recorded as a deliberate, minimal approximation.
    internal static IReadOnlyList<NotifyMockReason> ApplicableReasons(NotifyRuntimeState state)
    {
        var reasons = new List<NotifyMockReason>();

        if (!state.SendingEnabled)
        {
            reasons.Add(NotifyMockReason.SendingOff);
        }

        if (state.KeySource == ValueSource.None)
        {
            reasons.Add(state.Mode == NotifyMode.KeyUnreadable
                ? NotifyMockReason.KeyUnreadable
                : NotifyMockReason.NoKey);
        }

        if (state.TemplateIdSource == ValueSource.None)
        {
            reasons.Add(NotifyMockReason.NoTemplate);
        }

        if (!state.LinkBaseValid)
        {
            reasons.Add(NotifyMockReason.NoLinkBase);
        }

        // Defensive fallback: if some future mode isn't one of the conditions checked above,
        // still surface something rather than silently rendering "not Live" with an empty list.
        if (reasons.Count == 0 && state.MockReason is { } fallback)
        {
            reasons.Add(fallback);
        }

        return reasons;
    }
}
