using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriptionEventSourcesTests
{
    [Fact]
    public void ExcludedFromLeaves_NamesMergeAndErasure() =>
        Assert.Equal("source NOT IN ('merge', 'erasure')", SubscriptionEventSources.ExcludedFromLeavesSql);
}
