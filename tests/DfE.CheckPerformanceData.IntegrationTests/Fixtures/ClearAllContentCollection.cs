namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

// "Clear all content" truncates every content table, so its tests cannot share PostgresCollection's
// database with the other test classes. A separate collection definition gives them their own
// PostgresFixture instance.
[CollectionDefinition(nameof(ClearAllContentCollection))]
public sealed class ClearAllContentCollection : ICollectionFixture<PostgresFixture> { }
