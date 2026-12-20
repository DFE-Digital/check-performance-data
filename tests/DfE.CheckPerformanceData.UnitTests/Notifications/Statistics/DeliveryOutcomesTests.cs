using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications.Statistics;

public sealed class DeliveryOutcomesTests
{
    [Theory]
    [InlineData("Sent", "delivered", DeliveryOutcome.Delivered)]
    [InlineData("Sent", "temporary-failure", DeliveryOutcome.TemporaryFailure)]
    [InlineData("Sent", "permanent-failure", DeliveryOutcome.PermanentFailure)]
    [InlineData("Sent", "technical-failure", DeliveryOutcome.TechnicalFailure)]
    [InlineData("Failed", null, DeliveryOutcome.NotAccepted)]
    [InlineData("Failed", "permanent-failure", DeliveryOutcome.PermanentFailure)]
    [InlineData("Sent", null, DeliveryOutcome.Unknown)]
    [InlineData("Sent", "sending", DeliveryOutcome.Unknown)]
    [InlineData("Sent", "created", DeliveryOutcome.Unknown)]
    [InlineData("Sent", "unknown-after-retention", DeliveryOutcome.Unknown)]
    [InlineData("Sent", "something-new", DeliveryOutcome.Unknown)]
    [InlineData("SENT", "DELIVERED", DeliveryOutcome.Delivered)]
    public void Classify_MapsTheExpectedOutcome(string status, string? deliveryStatus, DeliveryOutcome expected)
    {
        Assert.Equal(expected, DeliveryOutcomes.Classify(status, deliveryStatus));
    }

    [Fact]
    public void Breakdown_SumsToAttempted()
    {
        var breakdown = DeliveryBreakdown.From(new[]
        {
            (DeliveryOutcome.Delivered, 10),
            (DeliveryOutcome.TemporaryFailure, 2),
            (DeliveryOutcome.PermanentFailure, 1),
            (DeliveryOutcome.TechnicalFailure, 1),
            (DeliveryOutcome.NotAccepted, 1),
            (DeliveryOutcome.Unknown, 3),
        });

        Assert.Equal(10, breakdown.Delivered);
        Assert.Equal(5, breakdown.Failed);
        Assert.Equal(3, breakdown.Unknown);
        Assert.Equal(18, breakdown.Attempted);
        Assert.Equal(18, breakdown.Delivered + breakdown.Failed + breakdown.Unknown);
    }

    [Fact]
    public void Breakdown_WithNothingAttempted_HasAZeroRate_NotNaN()
    {
        var breakdown = DeliveryBreakdown.From([]);

        Assert.Equal(0, breakdown.Attempted);
        Assert.Equal(0d, breakdown.RatePercent);
        Assert.False(double.IsNaN(breakdown.RatePercent));
    }
}
