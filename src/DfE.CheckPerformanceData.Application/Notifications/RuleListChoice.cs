namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One mailing list a rule form may offer. A rule can outlive its list; the stored key is
/// then kept as a deleted choice so the form keeps it selected.</summary>
public sealed record RuleListChoice(string Key, string Label, bool Deleted);
