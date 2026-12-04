using DfE.CheckPerformanceData.Application.Queue;

namespace DfE.CheckPerformanceData.Application.UnitTests.Queue;

public sealed class QueueBacklogTrackerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static readonly QueueBacklogOptions Options = new()
    {
        DepthThreshold = 50,
        SustainedFor = TimeSpan.FromMinutes(15),
    };

    private static IReadOnlyList<QueueDepth> Depth(string queue, int depth) =>
        [new QueueDepth(queue, depth, null)];

    [Fact]
    public void A_queue_at_the_threshold_is_not_a_backlog()
    {
        var tracker = new QueueBacklogTracker();

        tracker.Observe(Depth("zendesk", 50), Options, Start);
        var sustained = tracker.Observe(Depth("zendesk", 50), Options, Start.AddHours(1));

        Assert.Empty(sustained);
    }

    [Fact]
    public void A_queue_over_the_threshold_for_less_than_the_time_is_not_reported()
    {
        var tracker = new QueueBacklogTracker();

        tracker.Observe(Depth("zendesk", 51), Options, Start);
        var sustained = tracker.Observe(Depth("zendesk", 80), Options, Start.AddMinutes(14));

        Assert.Empty(sustained);
    }

    [Fact]
    public void A_queue_over_the_threshold_for_the_whole_time_is_reported_with_its_depth()
    {
        var tracker = new QueueBacklogTracker();

        tracker.Observe(Depth("zendesk", 51), Options, Start);
        var sustained = tracker.Observe(Depth("zendesk", 80), Options, Start.AddMinutes(15));

        var backlog = Assert.Single(sustained);
        Assert.Equal(new SustainedBacklog("zendesk", 80, TimeSpan.FromMinutes(15)), backlog);
    }

    [Fact]
    public void A_queue_that_drops_to_the_threshold_starts_its_time_again()
    {
        var tracker = new QueueBacklogTracker();

        tracker.Observe(Depth("zendesk", 60), Options, Start);
        tracker.Observe(Depth("zendesk", 50), Options, Start.AddMinutes(10));
        tracker.Observe(Depth("zendesk", 60), Options, Start.AddMinutes(11));
        var sustained = tracker.Observe(Depth("zendesk", 60), Options, Start.AddMinutes(20));

        Assert.Empty(sustained);
    }

    [Fact]
    public void An_empty_queue_is_absent_from_the_sample_and_starts_its_time_again()
    {
        var tracker = new QueueBacklogTracker();

        tracker.Observe(Depth("zendesk", 60), Options, Start);
        tracker.Observe([], Options, Start.AddMinutes(10));
        var sustained = tracker.Observe(Depth("zendesk", 60), Options, Start.AddMinutes(20));

        Assert.Empty(sustained);
    }

    [Fact]
    public void Each_queue_has_its_own_time()
    {
        var tracker = new QueueBacklogTracker();

        tracker.Observe(Depth("rules-engine", 60), Options, Start);
        IReadOnlyList<QueueDepth> both = [new("rules-engine", 60, null), new("zendesk", 60, null)];
        var sustained = tracker.Observe(both, Options, Start.AddMinutes(15));

        var backlog = Assert.Single(sustained);
        Assert.Equal("rules-engine", backlog.QueueName);
    }
}
