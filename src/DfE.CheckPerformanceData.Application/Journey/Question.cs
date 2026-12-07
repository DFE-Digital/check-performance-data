using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.Journey.DateRules;

namespace DfE.CheckPerformanceData.Application.Journey;

public sealed class Question
{
    public required string Id { get; init; }
    public required QuestionType Type { get; init; }
    public required string Title { get; init; }
    public string? SummaryTitle { get; init; }
    public bool Optional { get; init; }
    public string? Hint { get; init; }
    public bool ContentKey { get; init; }
    public bool UseAsRequestType { get; init; }
    public int? CharacterLimit { get; init; }
    public List<QuestionOption>? Options { get; init; }
    public string? DataSource { get; init; }
    public string? QuestionHelpTitle { get; init; }
    public string? QuestionHelpText { get; init; }
    public string? ValidationFailure { get; init; }

    /// <summary>
    /// What the question means, for code that reads the answer (for example the Zendesk ticket).
    /// Null for a question that no code reads. Submission copies it onto the
    /// <c>AnswerRecord</c>. See docs/technical/journeys/journey-config-first.md, pattern 4.
    /// </summary>
    public QuestionRole? Role { get; init; }

    /// <summary>
    /// The placeholder option text for a select-based question (GradeSelect / SyllabusSelect).
    /// Null keeps each partial's historical default ("Select revised grade" for the grade picker),
    /// so the shipped incorrect-grade markup is unchanged. AB#297848 sets "Select" to match Figma.
    /// </summary>
    public string? SelectPlaceholder { get; init; }

    /// <summary>
    /// Optional name of an <c>IFormatValidator</c> applied to this question's
    /// answer once it is non-empty (e.g. <c>"DfeNumber"</c>). An unregistered
    /// name is ignored.
    /// </summary>
    public string? Validator { get; init; }

    /// <summary>
    /// The error for an answer that fails <see cref="Validator"/>. Null gives the validator's own
    /// message.
    /// </summary>
    public string? FormatFailure { get; init; }

    /// <summary>
    /// <c>Date</c> questions only: the rules that the answer must meet, in the order that they
    /// run. The first rule that fails gives the message. See docs/technical/journeys/question-flows.md.
    /// </summary>
    public IReadOnlyList<DateRule>? DateRules { get; init; }

    /// <summary>
    /// Conditions (names or answer tests, <see cref="JourneyConditionRef"/>) that must ALL hold
    /// for this question's answer to become optional (overriding <see cref="Optional"/>
    /// = false). An undecided entry leaves the question mandatory (fail closed).
    /// JSON accepts one entry or an array, like <see cref="QuestionOption.VisibleWhen"/>.
    /// </summary>
    [JsonConverter(typeof(VisibleWhenJsonConverter))]
    public IReadOnlyList<JourneyConditionRef>? OptionalWhen { get; init; }

    /// <summary>
    /// Conditions (names or answer tests, <see cref="JourneyConditionRef"/>) that must ALL hold
    /// for this question to be shown. When null or empty, the question is shown.
    /// An undecided entry hides the question (fail closed), matching the option
    /// visibility behaviour. JSON accepts one entry or an array.
    /// </summary>
    [JsonConverter(typeof(VisibleWhenJsonConverter))]
    public IReadOnlyList<JourneyConditionRef>? VisibleWhen { get; init; }
}
