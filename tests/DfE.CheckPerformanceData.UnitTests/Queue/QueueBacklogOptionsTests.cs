using System.ComponentModel.DataAnnotations;
using DfE.CheckPerformanceData.Application.Queue;

namespace DfE.CheckPerformanceData.Application.UnitTests.Queue;

public sealed class QueueBacklogOptionsTests
{
    private static bool IsValid(QueueBacklogOptions options) =>
        Validator.TryValidateObject(options, new ValidationContext(options), null, validateAllProperties: true);

    [Fact]
    public void The_defaults_are_valid()
    {
        var options = new QueueBacklogOptions();

        Assert.True(IsValid(options));
        Assert.Equal(50, options.DepthThreshold);
        Assert.Equal(TimeSpan.FromMinutes(15), options.SustainedFor);
        Assert.Equal(TimeSpan.FromMinutes(1), options.SampleInterval);
    }

    [Fact]
    public void A_depth_threshold_below_one_is_refused() =>
        Assert.False(IsValid(new QueueBacklogOptions { DepthThreshold = 0 }));

    [Fact]
    public void A_zero_sample_interval_is_refused() =>
        Assert.False(IsValid(new QueueBacklogOptions { SampleInterval = TimeSpan.Zero }));

    [Fact]
    public void A_zero_sustained_time_is_refused() =>
        Assert.False(IsValid(new QueueBacklogOptions { SustainedFor = TimeSpan.Zero }));
}
