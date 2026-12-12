using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriptionEventSourcesTests
{
    [Fact]
    public void ExcludedFromLeaves_NamesMergeErasureAndListDeleted() =>
        Assert.Equal("source NOT IN ('merge', 'erasure', 'list-deleted')", SubscriptionEventSources.ExcludedFromLeavesSql);
}
