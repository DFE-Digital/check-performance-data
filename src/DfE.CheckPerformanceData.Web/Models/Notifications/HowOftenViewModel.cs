using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>The "How often" form on a preferences page.</summary>
public sealed record HowOftenViewModel(string Action, string Cadence, DigestSendTimeText SendTime);
