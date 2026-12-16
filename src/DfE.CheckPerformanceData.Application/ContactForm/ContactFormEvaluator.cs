using System.Globalization;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>One validation error. <see cref="FieldId"/> is the id of the input to link to.</summary>
public sealed record ContactFormError(string FieldId, string Message);

/// <summary>One ticket field value. The value is a string, a long, a bool or a string array.</summary>
public sealed record ContactAnswer(string ZendeskField, object Value);

/// <summary>One answered question, as the user saw it: the question label and a readable answer.
/// The admin page shows these. They do not change when the form definition changes.</summary>
public sealed record ContactAnsweredQuestion(string Question, string Answer);

/// <summary>A valid Contact us submission. It holds only the fields that the user could see.</summary>
public sealed class ContactSubmission
{
    public required string RequesterEmail { get; init; }
    public required string RequesterName { get; init; }
    public required string Subject { get; init; }
    public required string Description { get; init; }

    /// <summary>The query type option value. Analytics and logs record it. It is not personal data.</summary>
    public string? QueryType { get; init; }

    public required bool IsSignedIn { get; init; }

    public IReadOnlyList<ContactAnswer> Answers { get; init; } = [];

    /// <summary>The answered questions, in page order.</summary>
    public IReadOnlyList<ContactAnsweredQuestion> Questions { get; init; } = [];
}

public sealed class ContactFormResult
{
    public IReadOnlyList<ContactFormError> Errors { get; init; } = [];
    public ContactSubmission? Submission { get; init; }
    public bool IsValid => Errors.Count == 0 && Submission is not null;
}

/// <summary>
/// Decides which fields of the Contact us form the user could see, and validates them. A field
/// shows when the option above it is selected. The evaluator reads only the fields that show,
/// so a value that a hidden field posts (for example, from a browser without JavaScript) does
/// not go to the ticket.
/// </summary>
public static partial class ContactFormEvaluator
{
    public const string DaySuffix = "-day";
    public const string MonthSuffix = "-month";
    public const string YearSuffix = "-year";

    public static ContactFormResult Evaluate(
        ContactFormDefinition definition,
        IReadOnlyDictionary<string, string[]> input,
        bool isSignedIn)
    {
        var walk = new Walk(input);
        walk.Fields(definition.Fields, parent: null);

        if (walk.Errors.Count > 0)
            return new ContactFormResult { Errors = walk.Errors };

        var answers = walk.Answers
            .Concat(definition.FixedAnswers.Select(a => new ContactAnswer(a.ZendeskField, a.Value)))
            .ToList();

        return new ContactFormResult
        {
            Submission = new ContactSubmission
            {
                RequesterEmail = walk.RoleValue(ContactFieldRole.RequesterEmail),
                RequesterName = walk.RoleValue(ContactFieldRole.RequesterName),
                Subject = walk.RoleValue(ContactFieldRole.Subject),
                Description = walk.RoleValue(ContactFieldRole.Description),
                QueryType = walk.RoleValueOrNull(ContactFieldRole.QueryType),
                IsSignedIn = isSignedIn,
                Answers = answers,
                Questions = walk.Questions,
            },
        };
    }

    /// <summary>The ids of the fields that show for the given input, in page order.</summary>
    public static IReadOnlySet<string> VisibleFieldIds(
        ContactFormDefinition definition, IReadOnlyDictionary<string, string[]> input)
    {
        var walk = new Walk(input);
        walk.Fields(definition.Fields, parent: null);
        return walk.Visible;
    }

    private sealed class Walk(IReadOnlyDictionary<string, string[]> input)
    {
        public List<ContactFormError> Errors { get; } = [];
        public List<ContactAnswer> Answers { get; } = [];
        public List<ContactAnsweredQuestion> Questions { get; } = [];
        public HashSet<string> Visible { get; } = new(StringComparer.Ordinal);
        private readonly Dictionary<ContactFieldRole, string> _roles = [];

        public string RoleValue(ContactFieldRole role) =>
            _roles.TryGetValue(role, out var value)
                ? value
                : throw new InvalidOperationException($"The contact form has no visible field with the role {role}.");

        public string? RoleValueOrNull(ContactFieldRole role) => _roles.GetValueOrDefault(role);

        public void Fields(IEnumerable<ContactFormField> fields, ContactFormField? parent)
        {
            foreach (var field in fields)
            {
                if (IsHidden(field))
                    continue;

                Visible.Add(field.Id);
                Field(field, parent);
            }
        }

        private void Field(ContactFormField field, ContactFormField? parent)
        {
            switch (field.Type)
            {
                case ContactFieldType.Message:
                    if (field.BlocksSubmission)
                        Errors.Add(new(parent?.Id ?? field.Id, field.BlockedError ?? field.Text ?? string.Empty));
                    return;
                case ContactFieldType.Radios:
                    Radios(field);
                    return;
                case ContactFieldType.Checkboxes:
                    Checkboxes(field);
                    return;
                case ContactFieldType.Checkbox:
                    Checkbox(field);
                    return;
                case ContactFieldType.Date:
                    Date(field);
                    return;
                case ContactFieldType.Integer:
                    Integer(field);
                    return;
                case ContactFieldType.Email:
                    Email(field);
                    return;
                default:
                    Text(field);
                    return;
            }
        }

        private void Radios(ContactFormField field)
        {
            var value = Single(field.Id);
            if (value.Length == 0)
            {
                if (field.Required)
                    Errors.Add(new(field.Id, $"Select {field.ErrorLabel}"));
                return;
            }

            var option = field.Options.FirstOrDefault(o => o.IsAvailable && o.Value == value);
            if (option is null)
            {
                Errors.Add(new(field.Id, $"Select {field.ErrorLabel}"));
                return;
            }

            Record(field, option.Value, option.Value, option.Label);
            Fields(option.Fields, field);
        }

        private void Checkboxes(ContactFormField field)
        {
            var values = All(field.Id);
            if (values.Count == 0)
            {
                if (field.Required)
                    Errors.Add(new(field.Id, $"Select {field.ErrorLabel}"));
                return;
            }

            var options = values
                .Select(v => field.Options.FirstOrDefault(o => o.IsAvailable && o.Value == v))
                .ToList();
            if (options.Any(o => o is null))
            {
                Errors.Add(new(field.Id, $"Select {field.ErrorLabel}"));
                return;
            }

            Record(field, options.Select(o => o!.Value).ToArray(), null,
                string.Join("; ", options.Select(o => o!.Label)));
            foreach (var option in options)
                Fields(option!.Fields, field);
        }

        private void Checkbox(ContactFormField field)
        {
            if (Single(field.Id) == "true")
                Record(field, true, null, "Yes");
            else if (field.Required)
                Errors.Add(new(field.Id, $"Select {field.ErrorLabel}"));
        }

        private void Date(ContactFormField field)
        {
            var day = Single(field.Id + DaySuffix);
            var month = Single(field.Id + MonthSuffix);
            var year = Single(field.Id + YearSuffix);
            var anchor = field.Id + DaySuffix;

            if (day.Length == 0 && month.Length == 0 && year.Length == 0)
            {
                if (field.Required)
                    Errors.Add(new(anchor, $"Enter {field.ErrorLabel}"));
                return;
            }

            if (year.Length != 4
                || !int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var d)
                || !int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
                || !int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var y)
                || y < 1
                || m is < 1 or > 12
                || d < 1 || d > DateTime.DaysInMonth(y, m))
            {
                Errors.Add(new(anchor, $"{Capitalise(field.ErrorLabel)} must be a real date"));
                return;
            }

            var date = new DateOnly(y, m, d);
            Record(field, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null,
                date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture));
        }

        private void Integer(ContactFormField field)
        {
            var value = Single(field.Id);
            if (value.Length == 0)
            {
                if (field.Required)
                    Errors.Add(new(field.Id, $"Enter {field.ErrorLabel}"));
                return;
            }

            if (!value.All(char.IsAsciiDigit))
            {
                Errors.Add(new(field.Id, $"{Capitalise(field.ErrorLabel)} must only include numbers"));
                return;
            }

            if (field.MaxLength is { } max && value.Length > max
                || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                Errors.Add(new(field.Id, $"{Capitalise(field.ErrorLabel)} must be {field.MaxLength} digits or fewer"));
                return;
            }

            Record(field, number, null, value);
        }

        private void Email(ContactFormField field)
        {
            var value = Single(field.Id);
            if (value.Length == 0)
            {
                if (field.Required)
                    Errors.Add(new(field.Id, $"Enter {field.ErrorLabel}"));
                return;
            }

            if (TooLong(field, value))
                return;

            if (!EmailPattern().IsMatch(value))
            {
                Errors.Add(new(field.Id, "Enter an email address in the correct format, like name@example.com"));
                return;
            }

            Record(field, value, value, value);
        }

        private void Text(ContactFormField field)
        {
            var value = Single(field.Id);
            if (value.Length == 0)
            {
                if (field.Required)
                    Errors.Add(new(field.Id, $"Enter {field.ErrorLabel}"));
                return;
            }

            if (TooLong(field, value))
                return;

            Record(field, value, value, value);
        }

        private bool TooLong(ContactFormField field, string value)
        {
            if (field.MaxLength is not { } max || value.Length <= max)
                return false;

            Errors.Add(new(field.Id, $"{Capitalise(field.ErrorLabel)} must be {max} characters or less"));
            return true;
        }

        private void Record(ContactFormField field, object value, string? roleValue, string answer)
        {
            Questions.Add(new ContactAnsweredQuestion(field.Label, answer));

            if (field.Role != ContactFieldRole.None && roleValue is not null)
                _roles[field.Role] = roleValue;

            if (!string.IsNullOrEmpty(field.ZendeskField))
                Answers.Add(new ContactAnswer(field.ZendeskField, value));
        }

        private bool IsHidden(ContactFormField field) =>
            field.HiddenWhen is { } condition
            && Visible.Contains(condition.Field)
            && Single(condition.Field) == condition.Value;

        private string Single(string key) =>
            input.TryGetValue(key, out var values) && values.Length > 0
                ? (values[0] ?? string.Empty).Trim()
                : string.Empty;

        private List<string> All(string key) =>
            input.TryGetValue(key, out var values)
                ? values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct().ToList()
                : [];
    }

    private static string Capitalise(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // A simple shape check. Zendesk does the full check when it creates the requester.
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();
}
