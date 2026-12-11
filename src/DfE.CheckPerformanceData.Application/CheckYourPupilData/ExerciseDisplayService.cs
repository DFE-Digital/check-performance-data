using System.Text.Json;
using DfE.CheckPerformanceData.Application.CheckYourPupilData.Columns;

namespace DfE.CheckPerformanceData.Application.CheckYourPupilData;

/// <summary>Builds table and download definitions from the schemas uploaded for this exercise.
/// Source rows can be a flat ingress array or a grouped envelope.</summary>
public sealed class ExerciseDisplayService : IExerciseDisplayService
{
    public IReadOnlyList<ExerciseDataset> Define(IReadOnlyList<Dictionary<string, string>> rows,
        IReadOnlyList<ExerciseDataset> definitions)
    {
        // Several slots may share one schema — a results enquiry has a slot per supplier file
        // (main, late, revised...) and every file has the same shape and lands in the same
        // per-school blob. They present as one dataset, keyed by the schema's collection.
        // The schemas say where each dataset is listed, so included files come before
        // non-included ones whatever order an admin added them (#841). OrderBy is stable:
        // datasets with the same order keep the order they were added.
        definitions = definitions.DistinctBy(d => d.Key).OrderBy(d => d.SelectorOrder).ToList();
        var grouped = definitions.ToDictionary(d => d.Key,
            d => new List<Dictionary<string, string>>());
        foreach (var row in rows)
        {
            var key = DatasetFor(row, definitions);
            if (key is not null && grouped.TryGetValue(key, out var list)) list.Add(row);
        }
        return definitions.Select(d => d with { Rows = grouped[d.Key] }).ToList();
    }

    public ExerciseTableView BuildTable(IReadOnlyList<Dictionary<string, string>> rows,
        IReadOnlyList<ExerciseDataset> definitions, string? dataset, string? search, int page, int pageSize)
    {
        var datasets = Define(rows, definitions).Select(Sorted).ToList();
        var selected = datasets.FirstOrDefault(d => d.Key == dataset) ?? datasets[0];
        var searchable = selected.Columns.Where(c => c.Searchable).Select(c => c.Field).ToArray();
        var terms = PupilSearchTerms.Parse(search);
        var values = new string?[searchable.Length];
        var filtered = terms.IsEmpty ? selected.Rows : selected.Rows
            .Where(row =>
            {
                for (var i = 0; i < searchable.Length; i++)
                    values[i] = row.GetValueOrDefault(searchable[i], "");
                return terms.Matches(values);
            }).ToList();
        var totalPages = (int)Math.Ceiling(filtered.Count / (double)pageSize);
        page = Math.Clamp(page, 0, Math.Max(0, totalPages - 1));
        return new ExerciseTableView(datasets, selected,
            filtered.Skip(page * pageSize).Take(pageSize).Select(Displayed).ToList(), search, page, totalPages);
    }

    // A table lists its rows by its visible columns, in the order the schema shows them (the pupil
    // schemas show last name, then first name), so the code names no field. The page and the CSV
    // download share the order, because the download is built from the dataset's rows.
    private static ExerciseDataset Sorted(ExerciseDataset dataset)
    {
        if (dataset.Columns.Count == 0 || dataset.Rows.Count < 2) return dataset;
        IOrderedEnumerable<Dictionary<string, string>> sorted = dataset.Rows
            .OrderBy(r => r.GetValueOrDefault(dataset.Columns[0].Field, ""), StringComparer.OrdinalIgnoreCase);
        foreach (var column in dataset.Columns.Skip(1))
            sorted = sorted.ThenBy(r => r.GetValueOrDefault(column.Field, ""), StringComparer.OrdinalIgnoreCase);
        return dataset with { Rows = sorted.ToList() };
    }

    /// <summary>Pivots a school's single record into label/value rows. A file with more than one
    /// record is a data fault; the first is shown so the caller can log it rather than lose the tab.</summary>
    /// <remarks>When the schema groups its fields, the rows are also split into one section per
    /// group, in the schema's group order. The fields with no group come first, with no title. A
    /// group that declares sub-groups is split into one sub-section per sub-group, in the schema's
    /// sub-group order. A group or sub-group with no field is left out.</remarks>
    /// <remarks>When <paramref name="summaryCsv"/> names a summary CSV, only the fields it
    /// declares, and the fields that declare no summary CSVs, are shown and exported.
    /// <see cref="SummaryCsv.None"/> shows and exports no field. A null summary CSV, or a schema
    /// that declares no summary CSVs, keeps every field.</remarks>
    public VerticalExerciseView BuildVertical(IReadOnlyList<Dictionary<string, string>> rows,
        ExerciseDataset definition, string? summaryCsv = null)
    {
        // Only a schema that declares x-summary-csv has a summary CSV to filter. A schema without
        // one keeps every field, so its page and its download always agree.
        var hasReport = definition.FieldSummaryCsvs.Count > 0;
        // A summary CSV key keeps the fields the summary CSV declares, and the fields that declare
        // no summary CSVs. The None key fails closed: no report type means no fields, even for a
        // field that declares no CSVs.
        var noReport = summaryCsv == SummaryCsv.None;
        var columns = summaryCsv is null || !hasReport
            ? definition.Columns.ToList()
            : noReport
                ? []
                : definition.Columns.Where(c => c.SummaryCsvs is null || c.SummaryCsvs.Contains(summaryCsv)).ToList();
        // The download keeps a field when the summary CSV declares it, or the schema declares
        // nothing.
        var csvColumns = summaryCsv is null || !hasReport
            ? definition.CsvColumns
            : noReport
                ? []
                : definition.CsvColumns.Where(c =>
                    !definition.FieldSummaryCsvs.TryGetValue(c.Field, out var declared) ||
                    declared.Contains(summaryCsv)).ToList();
        var dataset = definition with
        {
            Rows = rows,
            Columns = columns,
            CsvColumns = csvColumns
        };
        var record = rows.Count > 0 ? rows[0] : null;
        var fields = record is null ? [] : columns
            .Select(c => new VerticalField(c.Label, Value(record, c.Field))).ToList();
        var view = new VerticalExerciseView(dataset, fields);
        if (record is null || dataset.Groups.Count == 0) return view;

        // The first entry is the fields with no group. They show with no title.
        var sections = new List<VerticalSection>
        {
            new(null, SectionFields(record, dataset.Columns.Where(c => c.Group is null).ToList()))
        };
        foreach (var group in dataset.Groups)
        {
            var groupColumns = dataset.Columns.Where(c => c.Group == group.Key).ToList();
            if (group.Subgroups.Count == 0)
            {
                sections.Add(new VerticalSection(group.Title, SectionFields(record, groupColumns)));
                continue;
            }
            // A group that declares sub-groups splits into one sub-section per sub-group, in the
            // order the schema lists them. A sub-group with no field is left out.
            var subSections = group.Subgroups
                .Select(sub => new VerticalSection(sub.Title,
                    SectionFields(record, groupColumns.Where(c => c.SubGroup == sub.Key).ToList())))
                .Where(s => s.Fields.Count > 0)
                .ToList();
            // A group left with no field at either level is left out.
            if (subSections.Count > 0)
                sections.Add(new VerticalSection(group.Title, []) { SubSections = subSections });
        }
        return view with
        {
            Sections = sections.Where(s => s.Fields.Count > 0 || s.SubSections.Count > 0).ToList()
        };
    }

    private static IReadOnlyList<VerticalField> SectionFields(Dictionary<string, string> record,
        List<DisplayColumn> columns) =>
        columns.Select(c => new VerticalField(c.Label, Value(record, c.Field))).ToList();

    // The supplier sends dates as YYYY-MM-DD; schools read them, on screen and in a download, as
    // DD/MM/YYYY.
    private static readonly HashSet<string> DateFields = new(StringComparer.OrdinalIgnoreCase)
        { "DOB", "DOB_0", "ENTRYDAT" };

    private static string Value(Dictionary<string, string> row, string field)
    {
        var value = row.GetValueOrDefault(field, "");
        return DateFields.Contains(field) ? PupilDateFormatter.ToDisplayDate(value) : value;
    }

    // A copy, so the page's rows are not changed for the next search or download.
    private static Dictionary<string, string> Displayed(Dictionary<string, string> row) =>
        row.ToDictionary(p => p.Key, p => DateFields.Contains(p.Key) ? PupilDateFormatter.ToDisplayDate(p.Value) : p.Value,
            StringComparer.OrdinalIgnoreCase);

    public byte[] Csv(ExerciseDataset dataset)
    {
        var table = new PupilTable(
            dataset.CsvColumns.Select(c => c.Heading).ToList(),
            dataset.Rows.Select(row => (IReadOnlyList<string>)dataset.CsvColumns
                .Select(c => Value(row, c.Field)).ToList()).ToList());
        return PupilCsvGenerator.Generate(table);
    }

    public IReadOnlyList<Dictionary<string, string>> ReadRows(JsonElement root)
    {
        var rows = new List<Dictionary<string, string>>();
        if (root.ValueKind == JsonValueKind.Array)
            Add(root, null);
        else if (root.ValueKind == JsonValueKind.Object)
            foreach (var collection in root.EnumerateObject())
                if (collection.Value.ValueKind == JsonValueKind.Array) Add(collection.Value, collection.Name);
        return rows;

        void Add(JsonElement array, string? dataset)
        {
            foreach (var element in array.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                var row = element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(),
                    StringComparer.OrdinalIgnoreCase);
                if (dataset is not null) row["DATASET"] = dataset;
                rows.Add(row);
            }
        }
    }

    private static string? DatasetFor(Dictionary<string, string> row, IReadOnlyList<ExerciseDataset> definitions)
    {
        if (row.TryGetValue("DATASET", out var dataset))
            return definitions.FirstOrDefault(d => d.Key.Equals(dataset, StringComparison.OrdinalIgnoreCase))?.Key;
        if (row.TryGetValue("INCLUDED", out var included))
        {
            var matching = definitions.FirstOrDefault(d => d.Included ==
                included.Equals("True", StringComparison.OrdinalIgnoreCase));
            if (matching is not null) return matching.Key;
        }
        if (definitions.Count == 1) return definitions[0].Key;
        // Legacy flat records may lack a dataset marker. Prefer the schema with the most
        // populated fields, but never guess if two definitions score equally.
        var scored = definitions.Select(d => new
            { d.Key, Count = d.Fields.Count(field => row.TryGetValue(field, out var value) && value.Length > 0) })
            .OrderByDescending(d => d.Count).ToList();
        return scored.Count > 0 && scored[0].Count > 0 &&
               (scored.Count == 1 || scored[0].Count > scored[1].Count) ? scored[0].Key : null;
    }

    public ExerciseDataset ParseDefinition(string datasetName, bool? included, JsonElement root)
    {
        var properties = root.GetProperty("properties").EnumerateObject().ToList();
        var key = Text(root, "x-ingress", "collection") ?? datasetName;
        var label = Text(root, "x-display", "section") ?? Text(root, "x-download", "label") ?? datasetName;
        var fileName = Path.GetFileName(Text(root, "x-download", "fileName") ?? $"{key}.csv");
        var selectorOrder = root.TryGetProperty("x-display", out var rootDisplay)
            && rootDisplay.ValueKind == JsonValueKind.Object
            && rootDisplay.TryGetProperty("selectorOrder", out var selector)
            && selector.ValueKind == JsonValueKind.Number && selector.TryGetInt32(out var listed)
                ? listed : int.MaxValue;
        var columns = properties.Select((property, index) =>
        {
            var display = property.Value.TryGetProperty("x-display", out var value) ? value : default;
            if (display.ValueKind == JsonValueKind.Object && display.TryGetProperty("visible", out var visible) &&
                visible.ValueKind == JsonValueKind.False) return null;
            var order = display.ValueKind == JsonValueKind.Object && display.TryGetProperty("order", out var position)
                ? position.GetInt32() : index;
            var searchable = display.ValueKind == JsonValueKind.Object &&
                display.TryGetProperty("searchable", out var search) && search.GetBoolean();
            return new DisplayColumn(property.Name,
                Text(display, "label") ?? property.Name, order, searchable, Text(display, "group"),
                Text(display, "subgroup"), SummaryCsvs(property.Value));
        }).Where(c => c is not null).Select(c => c!).OrderBy(c => c.Order).ToList();
        // A sheet with more than one column set (the 16-18 pupil sheet: provisional/revised and
        // retention) has one schema, and the schema says which set its file uses. A field with no
        // letter in that set is not in the file (#841).
        var columnVariant = Text(root, "x-download", "columnVariant");
        var csvColumns = properties.Select((property, index) =>
        {
            if (!property.Value.TryGetProperty("x-csv", out var csv))
                return columnVariant is null ? new CsvColumn(property.Name, property.Name, index) : null;
            if (!csv.TryGetProperty("columns", out var positions)) return null;
            // Variant keys are the workbook's, and differ by sheet ("provisional-revised" on the
            // students sheets, "autumn" on the summary). Prefer the named ones, then whatever the
            // property has; an empty map means the field is not exported. A schema that names its
            // variant (x-download.columnVariant) gets that variant only.
            var variant = columnVariant is not null
                ? positions.ValueKind == JsonValueKind.Object && positions.TryGetProperty(columnVariant, out var named)
                    ? named : default
                : positions.TryGetProperty("default", out var standard) ? standard :
                positions.TryGetProperty("provisional-revised", out var provisional) ? provisional :
                positions.ValueKind == JsonValueKind.Object
                    ? positions.EnumerateObject().Select(v => v.Value).FirstOrDefault() : default;
            return variant.ValueKind == JsonValueKind.String
                ? new CsvColumn(property.Name, Text(csv, "heading") ?? property.Name,
                    ExcelOrder(variant.GetString()!)) : null;
        }).Where(c => c is not null).Select(c => c!).OrderBy(c => c.Order).ToList();
        // x-display.layout in a schema is ignored: the exercise sets the layout (see ExerciseLayout).
        var fieldSummaryCsvs = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in properties)
            if (SummaryCsvs(property.Value) is { } summaryCsvs)
                fieldSummaryCsvs[property.Name] = summaryCsvs;
        return new ExerciseDataset(key, label, fileName, columns, csvColumns, [], included,
            new HashSet<string>(properties.Select(p => p.Name), StringComparer.OrdinalIgnoreCase), selectorOrder)
        {
            Groups = Groups(root, columns),
            FieldSummaryCsvs = fieldSummaryCsvs
        };
    }

    // x-display.groups lists each group's key and title, in the order they show. A group may
    // declare subgroups, each a key and title, in the order they show; a field then names its
    // sub-group with x-display.subgroup. Fields with no group may come first (the school's
    // identifiers), and show above the first group. The schema shows ungrouped when a field names
    // an undeclared group, a field with no group comes after a grouped one, or a field's
    // sub-group breaks the group's sub-groups. Then a typo cannot hide a field.
    // ShippedSchemaGroupTests checks shipped schemas.
    private static IReadOnlyList<DisplayGroup> Groups(JsonElement root, IReadOnlyList<DisplayColumn> columns)
    {
        if (!root.TryGetProperty("x-display", out var display) || display.ValueKind != JsonValueKind.Object ||
            !display.TryGetProperty("groups", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var groups = list.EnumerateArray()
            .Select(g => (Key: Text(g, "key"), Title: Text(g, "title"), Subgroups: Subgroups(g)))
            .Where(g => !string.IsNullOrWhiteSpace(g.Key) && !string.IsNullOrWhiteSpace(g.Title))
            .Select(g => new DisplayGroup(g.Key!, g.Title!) { Subgroups = g.Subgroups })
            .DistinctBy(g => g.Key)
            .ToList();
        var keys = groups.Select(g => g.Key).ToHashSet();
        // A field with a sub-group and no group is not part of the lead-in: it breaks the
        // lead-in rule, so the schema shows ungrouped.
        var ungroupedLead = columns.TakeWhile(c => c.Group is null && c.SubGroup is null).Count();
        var valid = columns.Skip(ungroupedLead).All(c =>
            c.Group is not null && keys.Contains(c.Group) && SubGroupIsDeclared(groups, c));
        return groups.Count > 0 && valid ? groups : [];
    }

    // A group's subgroups, in the order they show. A key is scoped to its group, so two groups
    // may reuse a key for sub-groups with different fields.
    private static IReadOnlyList<DisplaySubGroup> Subgroups(JsonElement group)
    {
        if (group.ValueKind != JsonValueKind.Object ||
            !group.TryGetProperty("subgroups", out var subs) || subs.ValueKind != JsonValueKind.Array) return [];
        return subs.EnumerateArray()
            .Select(s => (Key: Text(s, "key"), Title: Text(s, "title")))
            .Where(s => !string.IsNullOrWhiteSpace(s.Key) && !string.IsNullOrWhiteSpace(s.Title))
            .Select(s => new DisplaySubGroup(s.Key!, s.Title!))
            .DistinctBy(s => s.Key)
            .ToList();
    }

    // A field's sub-group must be declared by its group: a group that declares sub-groups needs
    // every field to name one, and a group that declares none needs none to.
    private static bool SubGroupIsDeclared(IReadOnlyList<DisplayGroup> groups, DisplayColumn column)
    {
        var group = groups.First(g => g.Key == column.Group);
        return group.Subgroups.Count == 0 ? column.SubGroup is null
            : column.SubGroup is not null && group.Subgroups.Any(s => s.Key == column.SubGroup);
    }

    // x-summary-csv lists the keys of the summary CSVs the field is in. A field with no
    // x-summary-csv is in every summary CSV. A key that is not a string, and a list that names no
    // key, give the field to every summary CSV: a typo cannot hide a field.
    private static IReadOnlySet<string>? SummaryCsvs(JsonElement property)
    {
        if (!property.TryGetProperty("x-summary-csv", out var list) || list.ValueKind != JsonValueKind.Array)
            return null;
        var summaryCsvs = list.EnumerateArray()
            .Where(v => v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 })
            .Select(v => v.GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return summaryCsvs.Count > 0 ? summaryCsvs : null;
    }

    private static string? Text(JsonElement element, params string[] path)
    {
        foreach (var part in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out element)) return null;
        }
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static int ExcelOrder(string column)
    {
        var order = 0;
        foreach (var letter in column) order = order * 26 + letter - 'A' + 1;
        return order;
    }
}
