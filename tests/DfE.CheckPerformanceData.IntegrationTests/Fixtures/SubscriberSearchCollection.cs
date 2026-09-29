namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

// The search-latency corpus (100k subscribers, 60k memberships) is seeded with a TRUNCATE, the same
// reason NotificationStatsCollection needs its own container rather than sharing PostgresCollection's.
[CollectionDefinition(nameof(SubscriberSearchCollection))]
public sealed class SubscriberSearchCollection : ICollectionFixture<PostgresFixture> { }
