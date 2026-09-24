namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>
/// Reconstructs a cumulative level per bucket by walking backwards from the current live total,
/// rather than forwards from some historical baseline. Anchoring to present truth means the latest
/// point is always exact — a merge, or a subscription deleted before the ledger existed, can only
/// affect history, never "now".
/// </summary>
public static class CumulativeSeries
{
    /// <param name="currentTotal">The live count right now.</param>
    /// <param name="netAfterWindow">The net change (adds minus removes) from the end of the window
    /// through to now — subtracted first to land on the level at the end of the window.</param>
    /// <param name="netPerBucket">Each bucket's own net change, oldest first.</param>
    /// <returns>The end-of-bucket level for each bucket, oldest first, clamped at 0.</returns>
    public static int[] Reconstruct(int currentTotal, int netAfterWindow, IReadOnlyList<int> netPerBucket)
    {
        if (netPerBucket.Count == 0) return [];

        var result = new int[netPerBucket.Count];
        var level = currentTotal - netAfterWindow;

        for (var i = netPerBucket.Count - 1; i >= 0; i--)
        {
            result[i] = Math.Max(0, level);
            level -= netPerBucket[i];
        }

        return result;
    }
}
