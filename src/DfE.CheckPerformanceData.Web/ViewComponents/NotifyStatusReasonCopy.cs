using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

/// <summary>One reason's exact GDS copy: a heading sentence, a body sentence, and — for
/// every reason but NoLinkBase, which has nothing to click — a change link gated to holders of
/// notification-settings.</summary>
public sealed record NotifyStatusReasonCopy(string Heading, string Body, string? LinkText, string? LinkHref);
