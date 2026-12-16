using System.ComponentModel.DataAnnotations;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class AppLogRetentionOptionsTests
{
    private static bool IsValid(AppLogRetentionOptions options) =>
        Validator.TryValidateObject(options, new ValidationContext(options), null, validateAllProperties: true);

    [Fact]
    public void Defaults_AreValid()
    {
        var options = new AppLogRetentionOptions();

        Assert.Equal(5000, options.BatchSize);
        Assert.Equal(20, options.MaxBatchesPerRun);
        Assert.True(IsValid(options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(50_001)]
    public void ABatchSizeOutsideTheRange_IsRefused(int batchSize)
    {
        Assert.False(IsValid(new AppLogRetentionOptions { BatchSize = batchSize }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50_000)]
    public void ABatchSizeOnTheLimit_IsAccepted(int batchSize)
    {
        Assert.True(IsValid(new AppLogRetentionOptions { BatchSize = batchSize }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void AMaxBatchesPerRunOutsideTheRange_IsRefused(int maxBatches)
    {
        Assert.False(IsValid(new AppLogRetentionOptions { MaxBatchesPerRun = maxBatches }));
    }

    [Fact]
    public void TheSectionNameIsAppLogRetention()
    {
        Assert.Equal("AppLogRetention", AppLogRetentionOptions.SectionName);
    }
}
