using System.Text.Json;
using DfE.CheckPerformanceData.Application.WindowManagement;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.CheckYourPupilData;

public interface IExerciseTabBuilder
{
    /// <param name="summaryCsv">
    /// The key of the summary CSV for the school's establishment type, from
    /// <see cref="SummaryCsv.For"/>. A vertical tab whose schema declares summary CSVs shows only
    /// the fields of that summary CSV, and its download follows. <see cref="SummaryCsv.None"/>
    /// shows no field. Null keeps every field. A schema that declares no summary CSVs keeps every
    /// field for every key. A table tab ignores it: a summary CSV shapes a school's summary, not a
    /// list of pupils.
    /// </param>
    /// <param name="activeTab">
    /// The <see cref="ExerciseTab.Key"/> the dataset, search and page belong to. Every other tab
    /// starts on its first dataset, with no search, on its first page. Null applies them to every
    /// tab, which is how a link from before tab keys existed still works.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// A published dataset's schema cannot be read. Validation read it, so this is an error. The
    /// page does not show the school's file without its schema.
    /// </exception>
    Task<IReadOnlyList<ExerciseTab>> BuildAsync(CheckingWindowDto window, string? laestab, string? summaryCsv,
        string? activeTab, string? selectedDataset, string? search, int page, int pageSize,
        CancellationToken cancellationToken);
}

/// <summary>
/// Builds the Check Your Pupil Data tabs for one window and one school: which exercises are
/// visible, what each holds for this school, and how its schemas ask to be shown.
/// </summary>
/// <remarks>
/// An empty result means no exercise of this window is visible now. The page then falls back to
/// its inclusion tabs.
/// </remarks>
public sealed class ExerciseTabBuilder(ICheckingDataReader reader, IExerciseDisplayService display,
    TimeProvider clock, ILogger<ExerciseTabBuilder> logger) : IExerciseTabBuilder
{
    public async Task<IReadOnlyList<ExerciseTab>> BuildAsync(CheckingWindowDto window, string? laestab,
        string? summaryCsv, string? activeTab, string? selectedDataset, string? search, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        var now = clock.GetLocalNow().DateTime;
        var noun = LearnerNoun.For(window.CheckingWindowType);

        var visible = window.Exercises
            .Select(e => new CheckingDataExercise(e.Id, window.Id,
                e.Name ?? e.TabName, e.TabName, e.TabOrder, e.ExerciseType, window.KeyStage,
                e.IsEnabled, e.VisibleFrom, e.VisibleUntil, window.StartDate, window.EndDate,
                e.StartDate, e.EndDate, e.ReplacesCheckingExerciseId, e.UsesExerciseStorage, e.DisplayOnly,
                e.CurrentReleaseId))
            .Where(e => e.IsVisible(now))
            .OrderBy(e => e.TabOrder).ThenBy(e => e.Id)
            .ToList();

        var tabs = new List<ExerciseTab>();
        foreach (var exercise in visible)
        {
            var source = window.Exercises.Single(e => e.Id == exercise.Id);
            var published = source.PublishedDatasets;
            var shapes = ShapesFor(exercise, source.Layout);

            // With no published dataset, no schema can shape the file, so the tab is empty.
            if (string.IsNullOrWhiteSpace(laestab) || published.Count == 0)
            {
                tabs.AddRange(shapes.Select(shape => Empty(exercise, shape, noun)));
                continue;
            }

            // With a release, each dataset has its own file, so every row's dataset is known.
            // Without one, the exercise has one merged file, and the display service works out
            // each row's dataset from the row itself. A release whose merged file is its one
            // dataset's file is read from the merged file, and every row belongs to that dataset.
            var files = new List<(CheckingWindowDatasetDto? Dataset, IReadOnlyList<Dictionary<string, string>> Rows)>();
            if (!HasDatasetFiles(exercise, published))
            {
                var bytes = await reader.ReadAsync(exercise, laestab, cancellationToken);
                if (bytes is { Length: > 0 })
                {
                    using var json = JsonDocument.Parse(bytes);
                    files.Add((MergedFileDataset(exercise, published), display.ReadRows(json.RootElement)));
                }
            }
            else
            {
                foreach (var dataset in published)
                {
                    var bytes = await reader.ReadDatasetAsync(exercise, dataset.Id, laestab, cancellationToken);
                    if (bytes is not { Length: > 0 }) continue;
                    using var json = JsonDocument.Parse(bytes);
                    files.Add((dataset, display.ReadRows(json.RootElement)));
                }
            }

            if (files.Count == 0)
            {
                // The tab stays. A school seeing an empty tab knows the exercise exists and holds
                // nothing for them yet; a missing tab tells them nothing at all.
                tabs.AddRange(shapes.Select(shape => Empty(exercise, shape, noun)));
                continue;
            }

            var definitions = new List<ExerciseDataset>();
            var keys = new Dictionary<Guid, string>();
            foreach (var dataset in published)
            {
                var schemaBytes = await reader.ReadSchemaAsync(window.Id, dataset.SchemaFile, cancellationToken);
                if (schemaBytes is not { Length: > 0 })
                {
                    throw new InvalidOperationException(
                        $"Exercise {exercise.Id}: the schema of dataset {dataset.Id} cannot be read.");
                }
                using var schema = JsonDocument.Parse(schemaBytes);
                var definition = display.ParseDefinition(dataset.Name, dataset.Included, schema.RootElement);
                definitions.Add(definition);
                keys[dataset.Id] = definition.Key;
            }

            // A row from a dataset's own file is marked with that dataset's key, which the display
            // service matches before anything else. No row is ever shown under a dataset it did not
            // come from.
            var rows = new List<Dictionary<string, string>>();
            foreach (var (dataset, fileRows) in files)
            {
                if (dataset is not null && keys.TryGetValue(dataset.Id, out var key))
                {
                    foreach (var row in fileRows) row["DATASET"] = key;
                }
                rows.AddRange(fileRows);
            }

            // The exercise decides the layout, not its schemas.
            var vertical = source.Layout == ExerciseLayout.Vertical;

            // A vertical exercise shows one record: its first dataset's. Rows with no dataset mark
            // come from a merged file written before releases, and are all candidates.
            var verticalRows = vertical
                ? rows.Where(r => !r.TryGetValue("DATASET", out var key) || key == definitions[0].Key).ToList()
                : [];
            if (vertical && verticalRows.Count > 1)
            {
                logger.LogWarning("Exercise {ExerciseId} holds {Count} records for {Laestab}; a vertical layout shows the first",
                    exercise.Id, verticalRows.Count, laestab);
            }

            foreach (var shape in shapes)
            {
                // An inclusion tab holds only its own pupils, and names its datasets for itself, so
                // its heading, its download and its file in the download-all zip are its own. It
                // keeps the names the pupil CSVs had before exercises: "pupil-include" and
                // "pupil-non-include". The controller adds the school and window to the name. The
                // table sorts the rows (by the schema's visible columns), not this tab.
                var tabRows = shape.Included is { } included
                    ? rows.Where(r => PupilInclusion.IsIncluded(r) == included).ToList()
                    : rows;
                var tabDefinitions = shape.Included is null
                    ? definitions
                    : definitions.Select(d => d with
                    {
                        Label = $"{d.Label} {shape.Suffix}",
                        FileName = definitions.Count == 1
                            ? $"pupil-{shape.FileSuffix}.csv"
                            : $"{Path.GetFileNameWithoutExtension(d.FileName)}-{shape.FileSuffix}{Path.GetExtension(d.FileName)}"
                    }).ToList();
                var active = activeTab is null || activeTab == shape.Key;

                tabs.Add(new ExerciseTab(exercise, tabRows, true)
                {
                    Key = shape.Key,
                    Label = shape.Label,
                    Included = shape.Included,
                    LearnerNoun = noun,
                    Table = !vertical
                        ? display.BuildTable(tabRows, tabDefinitions, active ? selectedDataset : null,
                            active ? search : null, active ? page : 0, pageSize)
                        : null,
                    Vertical = vertical ? display.BuildVertical(verticalRows, definitions[0], summaryCsv) : null
                });
            }
        }

        return tabs;
    }

    // One tab per exercise, except under InclusionTabs: an included tab and a non-included tab.
    private static IReadOnlyList<TabShape> ShapesFor(CheckingDataExercise exercise, ExerciseLayout layout) =>
        layout == ExerciseLayout.InclusionTabs
            ?
            [
                new TabShape($"exercise-{exercise.Id}-included", $"{exercise.TabName} included",
                    true, "included", "include"),
                new TabShape($"exercise-{exercise.Id}-nonincluded", $"{exercise.TabName} not included",
                    false, "not included", "non-include")
            ]
            : [new TabShape($"exercise-{exercise.Id}", exercise.TabName, null, "", "")];

    private static ExerciseTab Empty(CheckingDataExercise exercise, TabShape shape, LearnerNoun noun) =>
        new(exercise, [], false)
        {
            Key = shape.Key, Label = shape.Label, Included = shape.Included, LearnerNoun = noun
        };

    private sealed record TabShape(string Key, string Label, bool? Included, string Suffix, string FileSuffix);

    // Per-dataset files exist only in a release, and only in one published since they were
    // introduced: a release from before then records no dataset ids and wrote only the merged file.
    // A release whose merged file is its one dataset's file does not write a copy of it.
    private static bool HasDatasetFiles(CheckingDataExercise exercise, IReadOnlyList<CheckingWindowDatasetDto> published) =>
        exercise.CurrentReleaseId is not null && published.Count > 0 && published.All(d => d.Id != Guid.Empty)
        && !CheckingExerciseBlobPaths.MergedFileIsDatasetFile([.. published.Select(d => d.FeedsJourney)]);

    // The one dataset every row of the merged file came from, when the release says so.
    private static CheckingWindowDatasetDto? MergedFileDataset(CheckingDataExercise exercise,
        IReadOnlyList<CheckingWindowDatasetDto> published) =>
        exercise.CurrentReleaseId is not null && published is [{ Id: var id } only] && id != Guid.Empty
        && CheckingExerciseBlobPaths.MergedFileIsDatasetFile([only.FeedsJourney])
            ? only
            : null;
}
