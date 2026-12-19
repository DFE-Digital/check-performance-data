using System.Globalization;
using System.Text;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One change that a digest reports: a page, and when it last changed.</summary>
public sealed record DigestPageItem(Guid PageNodeId, string Title, string PagePath, DateTime ChangedAtUtc);
