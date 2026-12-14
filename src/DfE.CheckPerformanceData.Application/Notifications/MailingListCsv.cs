using System.Globalization;
using DfE.CheckPerformanceData.Application.Common;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The one place that turns a <see cref="MailingListMember"/> into a CSV row. The screen's export
/// button and the streamed download both write through this, so they can never disagree about a
/// column order or a date format — only about which rows they were given.
/// </summary>
public static class MailingListCsv
{
    public static readonly string[] Header =
    [
        "Email", "First name", "Last name", "Sign-in name", "Organisation", "URN", "LAESTAB",
        "Organisation type", "UKPRN", "Joined", "Last signed in", "Confirmed", "Suppressed", "Source page"
    ];

    public static string?[] Fields(MailingListMember member) =>
    [
        member.Email,
        member.FirstName,
        member.LastName,
        member.DisplayName,
        member.OrganisationName,
        member.OrganisationUrn,
        member.Laestab,
        member.OrganisationTypeId,
        member.Ukprn,
        member.JoinedAtUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        member.LastSeenAtUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        member.Confirmed ? "Yes" : "No",
        member.Suppressed ? "Yes" : "No",
        member.SourcePagePath
    ];

    /// <summary>Writes the header and one row per member, every field through <see
    /// cref="CsvField.Escape"/>, CRLF-terminated as RFC 4180 specifies.</summary>
    public static async Task WriteAsync(
        TextWriter writer, IAsyncEnumerable<MailingListMember> members, CancellationToken cancellationToken)
    {
        await writer.WriteAsync(CsvField.Row(Header));
        await writer.WriteAsync("\r\n");

        await foreach (var member in members.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(CsvField.Row(Fields(member)));
            await writer.WriteAsync("\r\n");
        }
    }
}
