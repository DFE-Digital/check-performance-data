namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

// Statistics are global aggregates, so they cannot share PostgresCollection's database with every
// other notification test class — an exact-zero assertion would be untestable, and exact counts
// would flake against rows other classes leave. A separate collection definition gives xUnit its
// own PostgresFixture instance (one per collection definition), at the cost of one extra container
// start.
[CollectionDefinition(nameof(NotificationStatsCollection))]
public sealed class NotificationStatsCollection : ICollectionFixture<PostgresFixture> { }
