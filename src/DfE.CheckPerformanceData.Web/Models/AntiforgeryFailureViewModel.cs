namespace DfE.CheckPerformanceData.Web.Models;

/// <summary>The page shown when a form's antiforgery check fails. <see cref="ReturnUrl"/> is a local path.</summary>
public sealed record AntiforgeryFailureViewModel(string ReturnUrl);
