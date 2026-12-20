using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications.Statistics;

public sealed class CumulativeSeriesTests
{
    [Fact]
    public void WithNoEvents_EveryBucketEqualsTheCurrentTotal()
    {
        var result = CumulativeSeries.Reconstruct(currentTotal: 5, netAfterWindow: 0, netPerBucket: [0, 0, 0]);

        Assert.Equal([5, 5, 5], result);
    }

    [Fact]
    public void WalksBackwardsFromNow()
    {
        // Total is 10 now. 2 more were added after the window closed, so the level at the end of
        // the window was 10 - 2 = 8. Walking each bucket's own net back from there:
        //   bucket 2 (last):  end-of-bucket level = 10 - netAfter(2)              = 10 - 2 = 8
        //   bucket 1:         end-of-bucket level = bucket2's level - net[2]      = 8 - (-1) = 9
        //   bucket 0:         end-of-bucket level = bucket1's level - net[1]      = 9 - 1    = 8
        var result = CumulativeSeries.Reconstruct(currentTotal: 10, netAfterWindow: 2, netPerBucket: [3, 1, -1]);

        Assert.Equal([8, 9, 8], result);
    }

    [Fact]
    public void NeverGoesNegative()
    {
        var result = CumulativeSeries.Reconstruct(currentTotal: 0, netAfterWindow: 0, netPerBucket: [5, 5]);

        Assert.All(result, v => Assert.True(v >= 0));
    }

    [Fact]
    public void EmptyNets_ReturnsEmpty()
    {
        var result = CumulativeSeries.Reconstruct(currentTotal: 5, netAfterWindow: 0, netPerBucket: []);

        Assert.Empty(result);
    }
}
