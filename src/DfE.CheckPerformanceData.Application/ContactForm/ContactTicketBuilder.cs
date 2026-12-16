using DfE.CheckPerformanceData.Application.ZendeskClient;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.ContactForm;

public interface IContactTicketBuilder
{
    CreateTicketRequestDto Build(ContactSubmission submission);
}

/// <summary>
/// Makes the Zendesk ticket for a Contact us submission. The ticket matches a ticket from the
/// help centre form: the same brand, ticket form and option values. Then the Zendesk triggers,
/// views and macros work on it.
/// </summary>
public sealed class ContactTicketBuilder(IOptions<ContactFormSettings> options) : IContactTicketBuilder
{
    public CreateTicketRequestDto Build(ContactSubmission submission)
    {
        var settings = options.Value;

        return new CreateTicketRequestDto
        {
            Ticket = new CreateTicketDto
            {
                Subject = submission.Subject,
                // Null leaves these out of the request, as for a help centre ticket.
                Status = null,
                Type = null,
                Priority = null,
                BrandId = settings.BrandId is > 0 ? settings.BrandId : null,
                TicketFormId = settings.TicketFormId is > 0 ? settings.TicketFormId : null,
                Requester = new CreateTicketRequesterDto
                {
                    Name = submission.RequesterName,
                    Email = submission.RequesterEmail,
                },
                // A public comment: it is the requester's own message.
                Comment = new CreateTicketCommentDto
                {
                    Body = CommentBody(submission),
                    Public = true,
                },
                CustomFields = CustomFields(submission.Answers, settings),
            },
        };
    }

    private static string CommentBody(ContactSubmission submission) =>
        $"""
        {submission.Description}

        ---
        Sent from the Contact us form in the Check performance data service. The sender was {(submission.IsSignedIn ? "signed in" : "not signed in")}. A signed-in sender's details are not proof of identity: the sender can change them.
        """;

    private static List<CustomFieldDto> CustomFields(IReadOnlyList<ContactAnswer> answers, ContactFormSettings settings)
    {
        var fields = new List<CustomFieldDto>();
        var used = new HashSet<long>();

        foreach (var answer in answers)
        {
            if (!settings.ZendeskFieldIds.TryGetValue(answer.ZendeskField, out var id) || id <= 0)
                throw new InvalidOperationException(
                    $"{ContactFormSettings.SectionName}:ZendeskFieldIds:{answer.ZendeskField} is not set.");

            // One value for each ticket field. Only one branch of the form shows at a time, so
            // a second value does not occur with a valid definition.
            if (used.Add(id))
                fields.Add(new CustomFieldDto { Id = id, Value = answer.Value });
        }

        return fields;
    }
}
