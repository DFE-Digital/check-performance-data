namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The rules for the name and description of a mailing list. The service enforces them on
/// create and update. A form asks the service for the same errors through
/// <see cref="IMailingListAdminService.ValidateDetails"/>.</summary>
public static class MailingListDetailsRules
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;

    public const string NameField = "Name";
    public const string DescriptionField = "Description";

    public const string NameRequiredMessage = "Enter a name for the list";
    public const string NameTooLongMessage = "Name must be 200 characters or fewer";
    public const string DescriptionTooLongMessage = "Description must be 1,000 characters or fewer";

    public static IReadOnlyList<TemplateValidationError> Validate(string? name, string? description)
    {
        var errors = new List<TemplateValidationError>();
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(new TemplateValidationError(NameField, NameRequiredMessage));
        }
        else if (name.Trim().Length > NameMaxLength)
        {
            errors.Add(new TemplateValidationError(NameField, NameTooLongMessage));
        }

        if (description is { Length: > DescriptionMaxLength })
        {
            errors.Add(new TemplateValidationError(DescriptionField, DescriptionTooLongMessage));
        }

        return errors;
    }
}
