using DfE.CheckPerformanceData.Application.ContactForm;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

public sealed class ContactTicketBuilderTests
{
    private static ContactSubmission Submission(bool signedIn = false, params ContactAnswer[] answers) => new()
    {
        RequesterEmail = "name@example.com",
        RequesterName = "Sam Example",
        Subject = "A subject",
        Description = "A description",
        QueryType = "other_enquiry",
        IsSignedIn = signedIn,
        Answers = answers,
    };

    private static ContactTicketBuilder Builder(ContactFormSettings? settings = null) =>
        new(Options.Create(settings ?? ContactFormTestDefinitions.Settings()));

    [Fact]
    public void The_ticket_has_the_brand_form_requester_and_subject()
    {
        var ticket = Builder().Build(Submission()).Ticket;

        Assert.Equal(11, ticket.BrandId);
        Assert.Equal(22, ticket.TicketFormId);
        Assert.Equal("Sam Example", ticket.Requester!.Name);
        Assert.Equal("name@example.com", ticket.Requester.Email);
        Assert.Null(ticket.RequesterId);
        Assert.Equal("A subject", ticket.Subject);
        Assert.Null(ticket.Status);
        Assert.Null(ticket.Type);
        Assert.Null(ticket.Priority);
    }

    [Theory]
    [InlineData(true, "The sender was signed in.")]
    [InlineData(false, "The sender was not signed in.")]
    public void The_public_comment_is_the_description_and_says_if_the_sender_was_signed_in(bool signedIn, string expected)
    {
        var comment = Builder().Build(Submission(signedIn)).Ticket.Comment!;

        Assert.True(comment.Public);
        Assert.StartsWith("A description", comment.Body);
        Assert.Contains(expected, comment.Body);
    }

    [Fact]
    public void Each_answer_goes_to_its_configured_ticket_field()
    {
        var ticket = Builder().Build(Submission(false,
            new ContactAnswer("queryType", "other_enquiry"),
            new ContactAnswer("uln", 1234567890L),
            new ContactAnswer("keyStages", new[] { "ks2_cypmd" }),
            new ContactAnswer("typeOfOrganisation", "training_provider"))).Ticket;

        Assert.Equal(
            [(102L, (object)"other_enquiry"), (109L, 1234567890L), (104L, new[] { "ks2_cypmd" }), (111L, "training_provider")],
            ticket.CustomFields.Select(f => (f.Id!.Value, f.Value!)));
    }

    [Fact]
    public void An_answer_with_no_configured_field_id_throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Builder().Build(Submission(false, new ContactAnswer("unknownField", "x"))));

        Assert.Contains("ContactForm:ZendeskFieldIds:unknownField", error.Message);
    }

    [Fact]
    public void An_unset_brand_or_form_is_left_out()
    {
        var settings = ContactFormTestDefinitions.Settings();
        settings.BrandId = 0;
        settings.TicketFormId = null;

        var ticket = Builder(settings).Build(Submission()).Ticket;

        Assert.Null(ticket.BrandId);
        Assert.Null(ticket.TicketFormId);
    }
}
