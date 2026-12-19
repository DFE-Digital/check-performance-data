using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriptionEventSourcesTests
{
    [Fact]
    public void ExcludedFromLeaves_NamesMergeErasureAndListDeleted() =>
        Assert.Equal("source NOT IN ('merge', 'erasure', 'list-deleted')", SubscriptionEventSql.ExcludedFromLeaves);

    // The SQL text lives with the queries in Persistence. Application keeps only the values.
    [Fact]
    public void TheApplicationType_HoldsNoSql() =>
        Assert.DoesNotContain(
            typeof(SubscriptionEventSources).GetFields(),
            f => f.IsLiteral && f.GetRawConstantValue() is string text && text.Contains("NOT IN", StringComparison.Ordinal));
}
