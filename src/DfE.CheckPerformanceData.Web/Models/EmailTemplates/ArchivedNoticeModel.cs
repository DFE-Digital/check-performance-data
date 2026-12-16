using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

/// <summary>What the shared notice at the top of an archived template's pages needs.</summary>
public sealed record ArchivedNoticeModel(DateTime? ArchivedAtUtc, string? ArchivedBy);
