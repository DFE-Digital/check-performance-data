using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Infrastructure.ContactForm;
using Microsoft.Extensions.Configuration;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

/// <summary>
/// Checks that the shipped Contact us form file is valid and that appsettings.json has an id for
/// each Zendesk field that it names. It does not pin the questions or wording of the form.
/// </summary>
public sealed class ContactFormDefinitionFileTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string WebRoot =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "src", "DfE.CheckPerformanceData.Web"));

    private static ContactFormSettings ShippedSettings() =>
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(WebRoot, "appsettings.json"))
            .Build()
            .GetSection(ContactFormSettings.SectionName)
            .Get<ContactFormSettings>()
        ?? throw new InvalidOperationException("appsettings.json has no ContactForm section.");

    [Fact]
    public void The_shipped_form_definition_is_valid()
    {
        var definition = FileSystemContactFormDefinitionSource.Load(WebRoot);

        var problems = ContactFormDefinitionValidator.Validate(definition, ShippedSettings());

        Assert.Empty(problems);
    }

    [Fact]
    public void The_shipped_settings_name_the_brand_and_the_ticket_form()
    {
        var settings = ShippedSettings();

        Assert.True(settings.BrandId > 0);
        Assert.True(settings.TicketFormId > 0);
    }

    [Fact]
    public void The_validator_reports_a_Zendesk_field_with_no_id()
    {
        var settings = ContactFormTestDefinitions.Settings();
        settings.ZendeskFieldIds.Remove("queryDetail");

        var problems = ContactFormDefinitionValidator.Validate(ContactFormTestDefinitions.Simple(), settings);

        Assert.Contains(problems, p => p.Contains("'query-detail'") && p.Contains("queryDetail"));
    }

    [Fact]
    public void The_validator_reports_a_duplicate_id_and_a_missing_maxLength()
    {
        var definition = ContactFormTestDefinitions.Simple();
        definition.Fields.Insert(0, new ContactFormField
        {
            Id = "subject", Type = ContactFieldType.Text, ZendeskField = "yourName", Label = "x", ErrorLabel = "x",
        });

        var problems = ContactFormDefinitionValidator.Validate(definition, ContactFormTestDefinitions.Settings());

        Assert.Contains(problems, p => p.Contains("'subject' is not unique"));
        Assert.Contains(problems, p => p.Contains("needs a maxLength"));
    }

    [Fact]
    public void The_test_definition_is_valid()
    {
        Assert.Empty(ContactFormDefinitionValidator.Validate(
            ContactFormTestDefinitions.Simple(), ContactFormTestDefinitions.Settings()));
    }
}
