
namespace DfE.CheckPerformanceData.Application.Notifications;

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
///
/// An address the caller can answer without sending (a suppressed one) is answered by the
/// <c>answerWithoutSending</c> delegate before any allowance is taken, so a blocked address costs
/// nothing, as it does on the single-address path.
/// </summary>
public sealed class TestSendBatchRunner(TestSendRateLimits rateLimits, IRecipientHasher hasher)
{
    public Task<IReadOnlyList<TestSendBatchOutcome<TResult>>> RunAsync<TResult>(
        IReadOnlyList<string> addresses,
        string userId,
        Func<string, CancellationToken, Task<TResult>> sendOne,
        CancellationToken cancellationToken = default) where TResult : class =>
        RunAsync(addresses, userId, sendOne, (_, _) => Task.FromResult<TResult?>(null), cancellationToken);

    /// <param name="answerWithoutSending">Returns the result for an address that must not be sent
    /// to or counted, or null to carry on to the limits and the send.</param>
    public async Task<IReadOnlyList<TestSendBatchOutcome<TResult>>> RunAsync<TResult>(
        IReadOnlyList<string> addresses,
        string userId,
        Func<string, CancellationToken, Task<TResult>> sendOne,
        Func<string, CancellationToken, Task<TResult?>> answerWithoutSending,
        CancellationToken cancellationToken = default) where TResult : class
    {
        var outcomes = new List<TestSendBatchOutcome<TResult>>(addresses.Count);

        for (var i = 0; i < addresses.Count; i++)
        {
            var address = addresses[i];

            var answered = await answerWithoutSending(address, cancellationToken);
            if (answered is not null)
            {
                outcomes.Add(new TestSendBatchOutcome<TResult>(address, answered, null));
                continue;
            }

            // Keyed on the mailbox, so aliases of one inbox share one address allowance.
            var hash = await hasher.HashAsync(EmailAddressNormaliser.MailboxKey(address), cancellationToken);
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

            // The rest are not tried, but an address that is suppressed is still told so: it was
            // never going to be sent to, and "rate limited" would be the wrong reason.
            for (var j = i + 1; j < addresses.Count; j++)
            {
                var tailAnswer = await answerWithoutSending(addresses[j], cancellationToken);
                outcomes.Add(tailAnswer is not null
                    ? new TestSendBatchOutcome<TResult>(addresses[j], tailAnswer, null)
                    : new TestSendBatchOutcome<TResult>(addresses[j], default, refusal));
            }

            break;
        }

        return outcomes;
    }
}
