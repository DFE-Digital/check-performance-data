using DfE.CheckPerformanceData.Application.Queue;

namespace DfE.CheckPerformanceData.Application.UnitTests.Queue;

public sealed class DeadLetterRetentionTests
{
    private static readonly DateTime Oldest = new(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NextDeletionUtc_IsTheOldestMessagePlusTheRetention() =>
        Assert.Equal(
            Oldest.AddDays(90),
            DeadLetterRetention.NextDeletionUtc([Oldest.AddDays(5), Oldest, Oldest.AddDays(1)], 90));

    [Fact]
    public void NextDeletionUtc_WithNoMessages_IsNull() =>
        Assert.Null(DeadLetterRetention.NextDeletionUtc([], 90));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MaxValue)]
    public void NextDeletionUtc_WhenTheSettingNeverDeletes_IsNull(int retentionDays) =>
        Assert.Null(DeadLetterRetention.NextDeletionUtc([Oldest], retentionDays));
}
