using System.Text;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A name pair as it will be stored: trimmed, whitespace-collapsed, blank turned to null.</summary>
public sealed record SubscriberNames(string? First, string? Last)
{
    public static readonly SubscriberNames None = new(null, null);
}
