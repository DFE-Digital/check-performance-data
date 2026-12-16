using DfE.CheckPerformanceData.Application.ContactForm;

namespace DfE.CheckPerformanceData.Application.UnitTests;

/// <summary>A small Contact us form definition for tests. It is not the shipped form.</summary>
internal static class ContactFormTestDefinitions
{
    public static ContactFormSettings Settings() => new()
    {
        BrandId = 11,
        TicketFormId = 22,
        ZendeskFieldIds = new(StringComparer.OrdinalIgnoreCase)
        {
            ["yourName"] = 101,
            ["queryType"] = 102,
            ["queryDetail"] = 103,
            ["keyStages"] = 104,
            ["issue"] = 105,
            ["dateOfError"] = 106,
            ["dfeNumber"] = 107,
            ["phase"] = 108,
            ["uln"] = 109,
            ["usePortal"] = 110,
            ["typeOfOrganisation"] = 111,
        },
    };

    public static ContactFormDefinition Simple() => new()
    {
        FixedAnswers = [new ContactFixedAnswer { ZendeskField = "typeOfOrganisation", Value = "training_provider" }],
        Fields =
        [
            new() { Id = "email", Type = ContactFieldType.Email, Role = ContactFieldRole.RequesterEmail, Prefill = ContactPrefill.UserEmail, Label = "Email", ErrorLabel = "your email address", Required = true, MaxLength = 254 },
            new() { Id = "your-name", Type = ContactFieldType.Text, Role = ContactFieldRole.RequesterName, Prefill = ContactPrefill.UserName, ZendeskField = "yourName", Label = "Name", ErrorLabel = "your name", Required = true, MaxLength = 20 },
            new()
            {
                Id = "query-type", Type = ContactFieldType.Radios, Role = ContactFieldRole.QueryType, ZendeskField = "queryType",
                Label = "Query type", ErrorLabel = "a query type", Required = true,
                Options =
                [
                    new()
                    {
                        Value = "other_enquiry", Label = "Other",
                        Fields =
                        [
                            new() { Id = "query-detail", Type = ContactFieldType.TextArea, ZendeskField = "queryDetail", Label = "Detail", ErrorLabel = "the query detail", Required = true, MaxLength = 100 },
                            new()
                            {
                                Id = "phase", Type = ContactFieldType.Radios, ZendeskField = "phase", Label = "Phase", ErrorLabel = "the phase", Required = false,
                                Options = [new() { Value = "ks2", Label = "KS2" }, new() { Value = "ks4", Label = "KS4" }],
                            },
                            new() { Id = "uln", Type = ContactFieldType.Integer, ZendeskField = "uln", Label = "ULN", ErrorLabel = "the ULN", Required = false, MaxLength = 10, HiddenWhen = new() { Field = "phase", Value = "ks2" } },
                        ],
                    },
                    new()
                    {
                        Value = "sign_up", Label = "Sign up",
                        Fields =
                        [
                            new()
                            {
                                Id = "key-stages", Type = ContactFieldType.Checkboxes, ZendeskField = "keyStages", Label = "Key stages", ErrorLabel = "at least one key stage", Required = true,
                                Options = [new() { Value = "ks2_cypmd", Label = "KS2" }, new() { Value = "ks4_cypmd", Label = "KS4" }],
                            },
                        ],
                    },
                    new()
                    {
                        Value = "technical", Label = "Technical",
                        Fields =
                        [
                            new()
                            {
                                Id = "issue", Type = ContactFieldType.Radios, ZendeskField = "issue", Label = "Issue", ErrorLabel = "the issue", Required = false,
                                Options =
                                [
                                    new()
                                    {
                                        Value = "portal", Label = "Portal",
                                        Fields = [new() { Id = "date-of-error", Type = ContactFieldType.Date, ZendeskField = "dateOfError", Label = "Date", ErrorLabel = "the date of the error", Required = true }],
                                    },
                                    new()
                                    {
                                        Value = "sign_in", Label = "Sign-in",
                                        Fields = [new() { Id = "sign-in-message", Type = ContactFieldType.Message, Text = "Do not use this form.", BlocksSubmission = true, BlockedError = "Use the DfE Sign-in form" }],
                                    },
                                ],
                            },
                            new() { Id = "dfe-number", Type = ContactFieldType.Integer, ZendeskField = "dfeNumber", Prefill = ContactPrefill.OrganisationLaestab, Label = "DfE number", ErrorLabel = "the DfE number", Required = true, MaxLength = 7 },
                            new() { Id = "use-portal", Type = ContactFieldType.Checkbox, ZendeskField = "usePortal", Label = "Use the portal", ErrorLabel = "the checkbox", Required = false },
                        ],
                    },
                    new() { Value = "", Label = "Value to come" },
                ],
            },
            new() { Id = "subject", Type = ContactFieldType.Text, Role = ContactFieldRole.Subject, Label = "Subject", ErrorLabel = "a subject", Required = true, MaxLength = 150 },
            new() { Id = "description", Type = ContactFieldType.TextArea, Role = ContactFieldRole.Description, Label = "Description", ErrorLabel = "a description", Required = true, MaxLength = 5000 },
        ],
    };

    /// <summary>A valid "other" submission. Change or remove a key to test one rule.</summary>
    public static Dictionary<string, string[]> OtherEnquiry() => new(StringComparer.Ordinal)
    {
        ["email"] = ["name@example.com"],
        ["your-name"] = ["Sam Example"],
        ["query-type"] = ["other_enquiry"],
        ["query-detail"] = ["Some detail"],
        ["subject"] = ["A subject"],
        ["description"] = ["A description"],
    };
}
