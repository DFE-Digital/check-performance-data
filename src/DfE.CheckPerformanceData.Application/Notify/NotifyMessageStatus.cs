using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// One notification GOV.UK Notify is tracking under a given client reference.
/// <paramref name="EmailAddress"/> is the address Notify sent to, when Notify gives it.
/// </summary>
public sealed record NotifyMessageStatus(
    string Id, string Status, DateTime? CompletedAtUtc, string? EmailAddress = null);
