using DfE.CheckPerformanceData.Application.Notifications;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A rule service that matches nothing, for tests that build a subscription or sign-up service and
/// do not look at welcome emails. A join finds no rule, so it queues no welcome. Tests of the
/// welcome pass their own rule service.
/// </summary>
internal static class NoRules
{
    public static INotificationRuleService Service() => Substitute.For<INotificationRuleService>();
}
