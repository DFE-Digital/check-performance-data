using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>One page of statuses, newest first.</summary>
public sealed record NotifyStatusPage(IReadOnlyList<NotifyMessageStatus> Messages, bool HasMore);
