namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The rules for the name and description of an email template. The service enforces them
/// on create and on a details change. A form asks the service for the same errors through
/// <see cref="IEmailTemplateService.ValidateDetails"/>.</summary>
public static class EmailTemplateDetailsRules
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;

    public static IReadOnlyList<TemplateValidationError> Validate(string? name, string? description)
    {
        var errors = new List<TemplateValidationError>();
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(new TemplateValidationError("Name", "Enter a name"));
        }
        else if (name.Trim().Length > NameMaxLength)
        {
            errors.Add(new TemplateValidationError("Name", "Name must be 200 characters or fewer"));
        }

        if (description is { Length: > DescriptionMaxLength })
        {
            errors.Add(new TemplateValidationError("Description", "Description must be 1,000 characters or fewer"));
        }

        return errors;
    }
}
