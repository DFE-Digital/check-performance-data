using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.CheckYourPupilData.Columns;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.ResultsEnquiry;

namespace DfE.CheckPerformanceData.Application.CheckYourPupilData;

public interface ICheckYourPupilDataService
{
    /// <summary>One page of a population, already projected to the window type's column set.</summary>
    Task<(PupilTable Table, int TotalCount)> GetPupilTableAsync(Guid windowId, bool included, string? search, int page, int pageSize);

    /// <summary>Every pupil in a population, projected to the window type's CSV column set.</summary>
    Task<PupilTable> GetPupilCsvAsync(Guid windowId, bool included);

    /// <summary>
    /// One page of the Results tab: main-file results joined to the pupil file on CYPMD ID, sorted
    /// by surname, first name then subject, and filtered by <paramref name="search"/>. Null when
    /// the window runs no results enquiry, or its type has no main results slot (KS2) — then there
    /// is no tab to render.
    /// </summary>
    Task<(PupilTable Table, int TotalCount)?> GetResultsTableAsync(Guid windowId, string? search, int page, int pageSize);

    /// <summary>Every main-file result projected to the CSV column set. Null under the same rule as <see cref="GetResultsTableAsync"/>.</summary>
    Task<PupilTable?> GetResultsCsvAsync(Guid windowId);

    Task<CheckingWindowDto> GetCheckingWindowAsync(Guid windowId);
    /// <summary>
    /// Autocomplete suggestions for the pupil search.
    ///
    /// <paramref name="requireResults"/> limits the search to students the school holds a result
    /// for — a results enquiry has nothing to correct otherwise. It costs a read of the school's
    /// (cached) results file, so it is opt-in rather than the default.
    ///
    /// <paramref name="searchField"/> narrows what a query is compared against. It is opt-in per
    /// page for the same reason: a page whose label names a specific identifier should not also match
    /// on names (see <see cref="PupilSearchField"/>).
    ///
    /// <paramref name="style"/> chooses the layout of the text of each row. It does not change
    /// which pupils return (see <see cref="PupilSuggestionStyle"/>).
    /// </summary>
    Task<IReadOnlyList<PupilSuggestionDto>> GetPupilSuggestionsAsync(Guid windowId, string query,
        PupilFilter filter, Guid? excludeId = null, bool requireResults = false,
        PupilSearchField searchField = PupilSearchField.All,
        PupilSuggestionStyle style = PupilSuggestionStyle.Standard);

    Task<PupilDto> GetPupilAsync(Guid windowId, Guid pupilId);

    /// <summary>
    /// Finds pupils in a school-window's population (included and non-included) whose first
    /// name, surname and date of birth match the learner details submitted in the Add journey.
    /// Read-only; reuses the cached school population. Result rows carry PII for display only —
    /// never for logging. A query failure is surfaced as a no-match result so the journey
    /// continues (see <see cref="PupilDuplicateCheckResult.None"/>).
    /// </summary>
    Task<PupilDuplicateCheckResult> DuplicateCheckAsync(Guid windowId, string firstname, string surname, string dateOfBirth);
}

// public sealed class GetCheckYourPupilDataResult
// {
//     public required CheckingWindowDto Window { get; init; }
//     public required List<PupilDto> IncludedPupils { get; init; }
//     public required List<PupilDto> NonIncludedPupils { get; init; }
// }

public sealed class PupilDto
{
    public required string Firstname { get; init; }
    public required string Surname { get; init; }
    public required Guid Id { get; init; }
    public required string Sex { get; init; }
    public required string DateOfBirth { get; init; }
    public required int Age { get; init; }
    public required string Cypmd_Id { get; init; }

    /// <summary>UPN for KS4, ULN for Post16. The serialised name stays "Upn" so session state,
    /// the requests blob, ChangeRequest.PupilUpn and RequestDocument.PupilDetails.Upn are
    /// unaffected by the model-side rename.</summary>
    [JsonPropertyName("Upn")]
    public required string Identifier { get; init; }

    /// <summary>Inclusion status code from the pupil record (e.g. 401). Not required so
    /// sessions serialised before this field existed still deserialise; 0 = not supplied.</summary>
    public int Pincl { get; set; }

    /// <summary>LDS match reference (MATCHREF) from the pupil record. An opaque identifier
    /// string; empty = not supplied. The converter reads older sessions that carried a number.</summary>
    [JsonConverter(typeof(TolerantStringJsonConverter))]
    public string MatchRef { get; set; } = string.Empty;

    /// <summary>DfE establishment number (LAESTAB) from the pupil record. Not required so
    /// sessions serialised before this field existed still deserialise; empty = not supplied.</summary>
    public string Laestab { get; set; } = string.Empty;

    /// <summary>School admission date (ENTRYDAT) from the pupil record, the source of the
    /// Admission date ticket field (FR-012). Raw string whose format is supplier-defined;
    /// empty = not supplied.</summary>
    public string EntryDate { get; set; } = string.Empty;
}

/// <summary>
/// A single autocomplete suggestion. <see cref="Label"/> is the user-visible text shown in the
/// pupil-search dropdown and served to the autocomplete endpoint. The typed identity fields are
/// carried alongside it so consumers can render a name/date without reverse-engineering the label
/// (whose shape differs between KS4 and Post16) — see the "already included" page.
/// </summary>
public sealed record PupilSuggestionDto(
    Guid Id,
    string Label,
    string Firstname,
    string Surname,
    string DateOfBirth);
