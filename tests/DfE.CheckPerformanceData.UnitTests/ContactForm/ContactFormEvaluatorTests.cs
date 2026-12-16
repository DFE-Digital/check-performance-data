using DfE.CheckPerformanceData.Application.ContactForm;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

public sealed class ContactFormEvaluatorTests
{
    private static readonly ContactFormDefinition Definition = ContactFormTestDefinitions.Simple();

    private static ContactFormResult Evaluate(Dictionary<string, string[]> input, bool signedIn = false) =>
        ContactFormEvaluator.Evaluate(Definition, input, signedIn);

    private static object? Answer(ContactFormResult result, string zendeskField) =>
        result.Submission!.Answers.SingleOrDefault(a => a.ZendeskField == zendeskField)?.Value;

    [Fact]
    public void A_valid_submission_has_the_requester_subject_description_and_answers()
    {
        var result = Evaluate(ContactFormTestDefinitions.OtherEnquiry(), signedIn: true);

        Assert.True(result.IsValid);
        var submission = result.Submission!;
        Assert.Equal("name@example.com", submission.RequesterEmail);
        Assert.Equal("Sam Example", submission.RequesterName);
        Assert.Equal("A subject", submission.Subject);
        Assert.Equal("A description", submission.Description);
        Assert.Equal("other_enquiry", submission.QueryType);
        Assert.True(submission.IsSignedIn);
        Assert.Equal("Sam Example", Answer(result, "yourName"));
        Assert.Equal("other_enquiry", Answer(result, "queryType"));
        Assert.Equal("Some detail", Answer(result, "queryDetail"));
    }

    [Fact]
    public void Every_ticket_gets_the_fixed_answers()
    {
        var result = Evaluate(ContactFormTestDefinitions.OtherEnquiry());

        Assert.Equal("training_provider", Answer(result, "typeOfOrganisation"));
    }

    [Fact]
    public void A_field_under_an_option_that_is_not_selected_is_not_sent()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["dfe-number"] = ["1234567"];
        input["key-stages"] = ["ks2_cypmd"];

        var result = Evaluate(input);

        Assert.True(result.IsValid);
        Assert.Null(Answer(result, "dfeNumber"));
        Assert.Null(Answer(result, "keyStages"));
    }

    [Fact]
    public void A_required_field_under_an_option_that_is_not_selected_is_not_required()
    {
        // dfe-number is required, but only under the technical option.
        Assert.True(Evaluate(ContactFormTestDefinitions.OtherEnquiry()).IsValid);
    }

    [Theory]
    [InlineData("email", "Enter your email address")]
    [InlineData("your-name", "Enter your name")]
    [InlineData("query-type", "Select a query type")]
    [InlineData("query-detail", "Enter the query detail")]
    [InlineData("subject", "Enter a subject")]
    [InlineData("description", "Enter a description")]
    public void A_missing_required_field_gives_an_error(string fieldId, string message)
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input.Remove(fieldId);

        var result = Evaluate(input);

        Assert.False(result.IsValid);
        Assert.Null(result.Submission);
        Assert.Contains(new ContactFormError(fieldId, message), result.Errors);
    }

    [Fact]
    public void Errors_are_in_page_order()
    {
        var result = Evaluate(new Dictionary<string, string[]>());

        Assert.Equal(["email", "your-name", "query-type", "subject", "description"], result.Errors.Select(e => e.FieldId));
    }

    [Fact]
    public void An_option_value_that_is_not_in_the_definition_gives_an_error()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["not_an_option"];

        Assert.Contains(new ContactFormError("query-type", "Select a query type"), Evaluate(input).Errors);
    }

    [Fact]
    public void An_option_without_a_value_cannot_be_selected()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = [""];

        Assert.Contains(new ContactFormError("query-type", "Select a query type"), Evaluate(input).Errors);
    }

    [Fact]
    public void A_message_that_blocks_the_form_gives_an_error_on_the_field_above_it()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["technical"];
        input["issue"] = ["sign_in"];
        input["dfe-number"] = ["1234567"];

        var result = Evaluate(input);

        Assert.False(result.IsValid);
        Assert.Contains(new ContactFormError("issue", "Use the DfE Sign-in form"), result.Errors);
    }

    [Fact]
    public void Text_longer_than_the_limit_gives_an_error()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["your-name"] = [new string('a', 21)];

        Assert.Contains(new ContactFormError("your-name", "Your name must be 20 characters or less"), Evaluate(input).Errors);
    }

    [Fact]
    public void An_email_address_in_the_wrong_format_gives_an_error()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["email"] = ["not-an-email"];

        Assert.Contains(
            new ContactFormError("email", "Enter an email address in the correct format, like name@example.com"),
            Evaluate(input).Errors);
    }

    [Theory]
    [InlineData("12a4567", "The DfE number must only include numbers")]
    [InlineData("12345678", "The DfE number must be 7 digits or fewer")]
    public void An_integer_field_must_have_digits_only_and_fit_its_limit(string value, string message)
    {
        var input = Technical();
        input["dfe-number"] = [value];

        Assert.Contains(new ContactFormError("dfe-number", message), Evaluate(input).Errors);
    }

    [Fact]
    public void An_integer_field_is_sent_as_a_number()
    {
        var input = Technical();
        input["dfe-number"] = [" 1234567 "];

        Assert.Equal(1234567L, Answer(Evaluate(input), "dfeNumber"));
    }

    [Fact]
    public void A_date_is_sent_in_Zendesk_date_format()
    {
        var input = Technical();
        input["issue"] = ["portal"];
        input["date-of-error-day"] = ["7"];
        input["date-of-error-month"] = ["3"];
        input["date-of-error-year"] = ["2026"];

        Assert.Equal("2026-03-07", Answer(Evaluate(input), "dateOfError"));
    }

    [Theory]
    [InlineData("31", "2", "2026")]
    [InlineData("1", "13", "2026")]
    [InlineData("1", "1", "26")]
    [InlineData("x", "1", "2026")]
    [InlineData("1", "1", "0000")]
    public void A_date_that_is_not_real_gives_an_error_on_the_day_input(string day, string month, string year)
    {
        var input = Technical();
        input["issue"] = ["portal"];
        input["date-of-error-day"] = [day];
        input["date-of-error-month"] = [month];
        input["date-of-error-year"] = [year];

        Assert.Contains(new ContactFormError("date-of-error-day", "The date of the error must be a real date"), Evaluate(input).Errors);
    }

    [Fact]
    public void A_missing_required_date_gives_an_error()
    {
        var input = Technical();
        input["issue"] = ["portal"];

        Assert.Contains(new ContactFormError("date-of-error-day", "Enter the date of the error"), Evaluate(input).Errors);
    }

    [Fact]
    public void A_checked_checkbox_is_sent_as_true_and_an_unchecked_one_is_not_sent()
    {
        var input = Technical();
        Assert.Null(Answer(Evaluate(input), "usePortal"));

        input["use-portal"] = ["true"];
        Assert.Equal(true, Answer(Evaluate(input), "usePortal"));
    }

    [Fact]
    public void Checkboxes_send_every_selected_value()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["sign_up"];
        input["key-stages"] = ["ks2_cypmd", "ks4_cypmd"];

        Assert.Equal(new[] { "ks2_cypmd", "ks4_cypmd" }, Answer(Evaluate(input), "keyStages"));
    }

    [Fact]
    public void Checkboxes_with_a_value_that_is_not_an_option_give_an_error()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["sign_up"];
        input["key-stages"] = ["ks2_cypmd", "ks5"];

        Assert.Contains(new ContactFormError("key-stages", "Select at least one key stage"), Evaluate(input).Errors);
    }

    [Fact]
    public void A_field_with_hiddenWhen_is_not_sent_when_its_condition_is_true()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["uln"] = ["1234567890"];

        input["phase"] = ["ks4"];
        Assert.Equal(1234567890L, Answer(Evaluate(input), "uln"));

        input["phase"] = ["ks2"];
        Assert.Null(Answer(Evaluate(input), "uln"));
    }

    [Fact]
    public void A_hidden_field_is_not_validated()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["phase"] = ["ks2"];
        input["uln"] = ["not a number"];

        Assert.True(Evaluate(input).IsValid);
    }

    [Fact]
    public void Prefill_gives_the_signed_in_values_to_the_fields_that_ask_for_them()
    {
        var values = ContactFormPrefill.Values(Definition, new Dictionary<ContactPrefill, string?>
        {
            [ContactPrefill.UserEmail] = "user@school.example",
            [ContactPrefill.UserName] = " ",
            [ContactPrefill.OrganisationLaestab] = "123/4567",
        });

        Assert.Equal(["user@school.example"], values["email"]);
        Assert.Equal(["1234567"], values["dfe-number"]);
        Assert.False(values.ContainsKey("your-name"));
    }

    private static Dictionary<string, string[]> Technical()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["technical"];
        input["dfe-number"] = ["1234567"];
        return input;
    }

    [Fact]
    public void Questions_list_each_shown_answer_with_its_label_in_page_order()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["phase"] = ["ks4"];
        input["uln"] = ["1234567890"];

        var result = ContactFormEvaluator.Evaluate(ContactFormTestDefinitions.Simple(), input, isSignedIn: false);

        Assert.Equal(
            [
                new ContactAnsweredQuestion("Email", "name@example.com"),
                new ContactAnsweredQuestion("Name", "Sam Example"),
                new ContactAnsweredQuestion("Query type", "Other"),
                new ContactAnsweredQuestion("Detail", "Some detail"),
                new ContactAnsweredQuestion("Phase", "KS4"),
                new ContactAnsweredQuestion("ULN", "1234567890"),
                new ContactAnsweredQuestion("Subject", "A subject"),
                new ContactAnsweredQuestion("Description", "A description"),
            ],
            result.Submission!.Questions);
    }

    [Fact]
    public void Questions_show_option_labels_a_readable_date_and_Yes_for_a_checkbox()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["technical"];
        input["issue"] = ["portal"];
        input["date-of-error"+ContactFormEvaluator.DaySuffix] = ["5"];
        input["date-of-error"+ContactFormEvaluator.MonthSuffix] = ["3"];
        input["date-of-error"+ContactFormEvaluator.YearSuffix] = ["2026"];
        input["dfe-number"] = ["1234567"];
        input["use-portal"] = ["true"];

        var result = ContactFormEvaluator.Evaluate(ContactFormTestDefinitions.Simple(), input, isSignedIn: false);

        var questions = result.Submission!.Questions;
        Assert.Contains(new ContactAnsweredQuestion("Issue", "Portal"), questions);
        Assert.Contains(new ContactAnsweredQuestion("Date", "5 March 2026"), questions);
        Assert.Contains(new ContactAnsweredQuestion("Use the portal", "Yes"), questions);
    }

    [Fact]
    public void Questions_join_the_labels_of_the_selected_checkboxes()
    {
        var input = ContactFormTestDefinitions.OtherEnquiry();
        input["query-type"] = ["sign_up"];
        input["key-stages"] = ["ks2_cypmd", "ks4_cypmd"];

        var result = ContactFormEvaluator.Evaluate(ContactFormTestDefinitions.Simple(), input, isSignedIn: false);

        Assert.Contains(new ContactAnsweredQuestion("Key stages", "KS2; KS4"), result.Submission!.Questions);
    }
}
