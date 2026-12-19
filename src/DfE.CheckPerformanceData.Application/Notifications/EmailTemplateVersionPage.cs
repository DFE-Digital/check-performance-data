namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of a template's versions, newest first. <see cref="HighestVersionId"/> is the
/// highest of all the template's versions, not only of this page. The draft is that version when it
/// has no dates. It is 0 when the template has no versions.</summary>
public sealed record EmailTemplateVersionPage(AdminListPage<EmailTemplateVersionDto> Versions, int HighestVersionId);
