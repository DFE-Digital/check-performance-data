using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>One address's outcome from a batch send: <see cref="WasAttempted"/> is true when the
/// send delegate ran and <see cref="Result"/> holds what it returned, or false when a rate limit
/// refused the address before any send was attempted and <see cref="Refusal"/> says which one.
/// </summary>
public sealed record TestSendBatchOutcome<TResult>(string Address, TResult? Result, TestSendRateLimitRefusal? Refusal)
{
    public bool WasAttempted => Refusal is null;
}

/// <summary>
/// The batch logic shared by every form that sends to more than one address at once: the admin
/// test-email form and the multi-address template test send. Each address is checked against
/// <see cref="TestSendRateLimits"/> in turn, in the order given, and only when it is allowed does
/// the caller's own send delegate run for it.
///
/// A per-address refusal (the address has had too many test emails today) skips only that address
/// — every other address still gets its own turn. A user- or environment-level refusal would
/// refuse every remaining address identically, so the run stops there and marks the rest refused
/// without attempting them — spending no more of that limit's allowance for no purpose.
/// </summary>
public sealed class TestSendBatchRunner(TestSendRateLimits rateLimits, IRecipientHasher hasher)
{
    public async Task<IReadOnlyList<TestSendBatchOutcome<TResult>>> RunAsync<TResult>(
        IReadOnlyList<string> addresses,
        string userId,
        Func<string, CancellationToken, Task<TResult>> sendOne,
        CancellationToken cancellationToken = default)
    {
        var outcomes = new List<TestSendBatchOutcome<TResult>>(addresses.Count);

        for (var i = 0; i < addresses.Count; i++)
        {
            var address = addresses[i];
            var hash = await hasher.HashAsync(address, cancellationToken);
            var refusal = await rateLimits.CheckAsync(userId, isSelf: false, hash, cancellationToken);

            if (refusal is null)
            {
                var result = await sendOne(address, cancellationToken);
                outcomes.Add(new TestSendBatchOutcome<TResult>(address, result, null));
                continue;
            }

            outcomes.Add(new TestSendBatchOutcome<TResult>(address, default, refusal));

            if (refusal.Limit == TemplateTestLimit.Address)
            {
                continue;
            }

            for (var j = i + 1; j < addresses.Count; j++)
            {
                outcomes.Add(new TestSendBatchOutcome<TResult>(addresses[j], default, refusal));
            }

            break;
        }

        return outcomes;
    }
}
