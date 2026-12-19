using System.Globalization;
using System.Text;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <param name="Markdown">The list of changed pages, one bullet each. Empty when there is nothing to list.</param>
/// <param name="Sendable">False when nothing is listed or a link failed the link check. An email with
/// a missing or unsafe link must not go out.</param>
public sealed record DigestItemsResult(string Markdown, bool Sendable);
