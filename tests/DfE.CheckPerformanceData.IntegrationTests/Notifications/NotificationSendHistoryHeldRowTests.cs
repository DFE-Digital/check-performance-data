using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// A held row goes in a summary email. It is not a failure, so the "Not sent" filter does not
// show it, and the send history and the statistics page count it the same way.
public sealed partial class NotificationSendHistoryTests
{
    private Task<Guid> SeedSendWithHeldRowsAsync(DateTime createdAtUtc) =>
        SeedSendAsync(createdAtUtc, "Held rows", [
            new SeededRow("Sent"),
            new SeededRow("Skipped", SkipReason: "Suppressed"),
            new SeededRow("Skipped"),
            new SeededRow("Skipped", SkipReason: NotificationRecipientStates.HeldForDigest),
            new SeededRow("Skipped", SkipReason: NotificationRecipientStates.HeldForDigest)
        ]);

    [Theory]
    [InlineData(RecipientStateFilter.NotSent, 2)]
    [InlineData(RecipientStateFilter.Sent, 1)]
    [InlineData(RecipientStateFilter.All, 5)]
    public async Task Recipients_FilterByState_WithHeldRows(RecipientStateFilter filter, int expectedCount)
    {
        var sendId = await SeedSendWithHeldRowsAsync(DateTime.UtcNow.AddYears(5));
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).GetRecipientsAsync(sendId, filter, 1, 50);

        Assert.Equal(expectedCount, page.Total);
        Assert.DoesNotContain(page.Rows, r => filter == RecipientStateFilter.NotSent
            && r.SkipReason == NotificationRecipientStates.HeldForDigest);
    }

    [Fact]
    public async Task TheNotSentFilter_MatchesTheNotSentCount_WhenRowsAreHeld()
    {
        var sendId = await SeedSendWithHeldRowsAsync(DateTime.UtcNow.AddYears(5));
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);
        var notSent = await Sut(ctx).GetRecipientsAsync(sendId, RecipientStateFilter.NotSent, 1, 50);

        Assert.Equal(2, summary!.Counts.Held);
        Assert.Equal(summary.Counts.Skipped, notSent.Total);
    }

    [Fact]
    public async Task TheStatisticsPage_CountsHeldRowsLikeTheSendHistory()
    {
        var baseline = DateTime.UtcNow.AddYears(5);
        var sendId = await SeedSendWithHeldRowsAsync(baseline);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);
        var statsRows = await new NotificationStatsService(ctx).GetRecentSendsAsync(
            NotificationStatsWindow.Resolve("90d", null, null, baseline.AddDays(1)), limit: 50);
        var statsRow = Assert.Single(statsRows, r => r.SendId == sendId);

        Assert.Equal(summary!.Counts.Held, statsRow.Held);
        Assert.Equal(summary.Counts.Skipped, statsRow.Skipped);
    }
}
