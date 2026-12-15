using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using CsvHelper;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.Dashboard;
using DfE.CheckPerformanceData.Application.WindowManagement.Extensions;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Application.WindowManagement.SampleData;
using DfE.CheckPerformanceData.Infrastructure.Ingress.SampleData;
using DfE.CheckPerformanceData.Domain.Enums;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Schema;

namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

public class CsvSchemaFileProcessor(ILogger<CsvSchemaFileProcessor> logger, IReadOnlyDictionary<string, BlobServiceClient> blobClients,
    ISampleDataGenerators sampleGenerators) : ICsvSchemaFileProcessor
{
    public async IAsyncEnumerable<ValidationProgress> ProcessAsync(
        Guid checkingWindowId,
        CheckingExerciseType? exercise,
        IReadOnlyList<IngressDataset> datasets,
        bool validateOnly = false,
        bool clearExistingFiles = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        Guid? checkingExerciseId = null, CheckingDataType? dataType = null, Guid? releaseId = null,
        IngressSummaryCapture? summaryCapture = null,
        IReadOnlyList<SampleSchool>? sampleSchools = null)
    {
        if (releaseId is not null && checkingExerciseId is null)
            throw new ArgumentException("A release belongs to an exercise, so it needs the exercise id.", nameof(releaseId));

        // A release writes each dataset to a folder named by its slot id, so two datasets with no
        // id, or the same id, would write over each other.
        if (releaseId is not null
            && (datasets.Any(d => d.DatasetId == Guid.Empty) || datasets.Select(d => d.DatasetId).Distinct().Count() != datasets.Count))
            throw new ArgumentException("A release run needs a distinct dataset id for every dataset.", nameof(datasets));

        if (datasets.Count == 0)
        {
            summaryCapture?.SetFailure(IngressFailureStage.Configuration, IngressFailureCode.NoDatasets);
            yield return Failed("No ingress datasets are configured for this window.");
            yield break;
        }

        if (!blobClients.TryGetValue("app", out var sourceBlobClient))
        {
            summaryCapture?.SetFailure(IngressFailureStage.Configuration, IngressFailureCode.StorageNotConfigured);
            logger.LogWarning("Ingress storage client is not configured");
            yield return Failed("App storage is not configured.");
            yield break;
        }

        // Every output path this run touches is scoped to its exercise (#316). Two exercises share
        // one container, so an unscoped name would let one run overwrite or delete another's output.
        // Since #466 a run may instead be scoped to the exercise's own id, so several releases of
        // one kind can each own their output; when no id is given every path stays exactly as it
        // was before this task.
        string errorLogBlobName = checkingExerciseId is { } logId
            ? $"{CheckingExerciseBlobPaths.LogPrefix(logId)}error_log.txt"
            : CheckingExerciseBlobPaths.ErrorLogBlobName(exercise!.Value, checkingWindowId);
        BlobContainerClient container = sourceBlobClient.GetBlobContainerClient(checkingWindowId.ToString());
        bool multipleDatasets = datasets.Count > 1;

        // A release writes one file per dataset, unless the merged file already is that one
        // dataset's file. Writing both would store every record twice.
        bool writesDatasetFiles = releaseId is not null
            && !CheckingExerciseBlobPaths.MergedFileIsDatasetFile([.. datasets.Select(d => d.FeedsJourney)]);

        // Records from every dataset are merged per school, so one run produces the complete file.
        // On a release run only the datasets that feed the journey are merged, and every dataset
        // also gets its own per-school file (byDataset), which is what the display reads. The
        // exception is writesDatasetFiles, above.
        // The validated records of a school wait in spool files, not in memory. A school's merged
        // file lists its spool files in dataset order, and the dictionary keeps the order in which
        // schools first appear.
        Dictionary<string, List<string>> mergedSpool = new();
        List<(Guid DatasetId, string School, string Path)> datasetSpool = [];
        Dictionary<string, int> recordCountBySchool = new();
        StringBuilder errorLogBuilder = new StringBuilder();
        int totalErrors = 0;
        int recordsRead = 0;
        int recordsValidated = 0;

        // A fresh, timestamped summary file is written on every real run, so runs never overwrite
        // each other's summary.
        string summaryBlobName =
            $"{(checkingExerciseId is { } summaryId
                ? CheckingExerciseBlobPaths.LogPrefix(summaryId) + "summary_"
                : CheckingExerciseBlobPaths.SummaryPrefix(exercise!.Value, checkingWindowId))}{DateTime.UtcNow:yyyyMMdd_HHmmss_fffffff}.csv";

        // The input files go to a private temporary blob container, not to memory or to the host disk.
        // The workspace deletes it when the run ends, on success, failure or cancellation.
        // A crash can leave a container behind. A run takes far less than a day, so older ones are stale.
        IngressWorkspace.DeleteStale(sourceBlobClient, TimeSpan.FromDays(1));
        using IngressWorkspace workspace = new(sourceBlobClient);

        int datasetSlot = 0;
        foreach (IngressDataset dataset in datasets)
        {
            int currentDatasetSlot = datasetSlot++;
            cancellationToken.ThrowIfCancellationRequested();
            string label = multipleDatasets ? $" [{dataset.Name}]" : string.Empty;

            // re-validate the stored files against the checksums captured at upload time.
            DownloadedFile? csvFile = null;
            string? schemaJson = null;
            string? loadError = null;
            string? checksumError = null;
            bool readingSchema = false;
            try
            {
                csvFile = await DownloadToFileAsync(container, workspace,
                    CheckingExerciseBlobPaths.IngressBlobName(dataset.InputCsvFile), cancellationToken);
                readingSchema = true;
                byte[] schemaBytes = await DownloadBytesAsync(container,
                    CheckingExerciseBlobPaths.SchemaBlobName(dataset.SchemaFile), cancellationToken);

                if (!ChecksumMatches(csvFile.Checksum, dataset.InputCsvChecksum))
                {
                    checksumError = $"Checksum failed for ingress file '{dataset.InputCsvFile}'.";
                }
                else if (!ChecksumMatches(SHA256.HashData(schemaBytes), dataset.SchemaChecksum))
                {
                    checksumError = $"Checksum failed for schema file '{dataset.SchemaFile}'.";
                }
                else
                {
                    schemaJson = Encoding.UTF8.GetString(schemaBytes);
                }
            }
            catch (FileNotFoundException ex)
            {
                summaryCapture?.SetFailure(IngressFailureStage.InputRead, readingSchema ? IngressFailureCode.SchemaNotFound : IngressFailureCode.InputNotFound);
                logger.LogWarning(ex, "Failed to load ingress input for checking window {CheckingWindowId}", checkingWindowId);
                loadError = ex.Message;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                summaryCapture?.SetFailure(IngressFailureStage.InputRead, readingSchema ? IngressFailureCode.SchemaReadFailed : IngressFailureCode.InputReadFailed);
                logger.LogWarning(ex, "Failed to load files for checking window {CheckingWindowId}", checkingWindowId);
                loadError = ex.Message;
            }

            if (loadError is not null)
            {
                yield return Failed(loadError);
                yield break;
            }

            if (checksumError is not null)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Checksum, IngressFailureCode.ChecksumMismatch);
                yield return Failed(checksumError);
                yield break;
            }

            yield return new ValidationProgress("Checksums", $"Checksum passed{label}", recordsRead, recordsValidated, 0, totalErrors, false, false);

            JSchema? parsedSchema = null;
            try
            {
                parsedSchema = JSchema.Parse(schemaJson!);
            }
            catch (Exception)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.SchemaInvalid);
            }

            if (parsedSchema is null)
            {
                yield return Failed($"Schema '{dataset.SchemaFile}' is invalid.");
                yield break;
            }

            JSchema schema = parsedSchema;
            schema.AllowAdditionalProperties = false;

            // Newtonsoft.Json.Schema counts licensed validations per call, not per row, and caps an
            // unlicensed process at 1,000 an hour. A school's rows are therefore validated as one
            // array, one call per school per dataset, rather than one call per record. The messages
            // are the same, and each already carries its row index within the school
            // ("Path '[12].ULN'") because the record's path includes its parent array.
            JSchema schoolSchema = new() { Type = JSchemaType.Array, Items = { schema } };

            // The supplier's column names differ by file and key stage (GNUMBER is the QAN; the
            // session is EXAM_YEAR_SEASON in a 16-19 late file, SEASON_AND_YEAR in a KS4 one, and
            // SEASON + EXAMYEAR in the 16-18 results file). A property's x-ingress.source names the
            // CSV column, or the columns to join, it is read from, so every file writes the keys its
            // readers expect and the code holds no list of supplier names.
            IReadOnlyList<SourceColumn> sourceColumns = SourceColumns(schema);

            // A pupil file whose rows carry their own inclusion code (KS4 P_INCL, KS2 PINCL_Flag)
            // names its rule in the schema, so the code here holds no key stage's codes. A rule the
            // schema cannot honour fails the run by name rather than at every row's validation.
            InclusionRule? inclusion = InclusionRule.From(schema);
            if (inclusion?.ErrorFor(schema) is { } inclusionError)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.IdentifierMappingInvalid);
                yield return Failed($"Schema '{dataset.SchemaFile}': {inclusionError}");
                yield break;
            }

            // A rule that gives descriptions only stamps nothing, so the slot must stamp INCLUDED.
            // Without that, every row would fail validation with a type error that names no cause.
            if (inclusion is { DecidesInclusion: false } && dataset.Included is null
                && schema.Properties.ContainsKey("INCLUDED"))
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.IdentifierMappingInvalid);
                yield return Failed($"Schema '{dataset.SchemaFile}': {IngressSchemaKeys.InclusionPath} gives descriptions only, so the data file's slot must say whether its file is included.");
                yield break;
            }

            CodeDescriptions codeDescriptions = CodeDescriptions.From(schema, inclusion?.Description);
            if (codeDescriptions.ErrorFor(schema) is { } codeDescriptionError)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.IdentifierMappingInvalid);
                yield return Failed($"Schema '{dataset.SchemaFile}': {codeDescriptionError}");
                yield break;
            }

            // #711: who may be asked to be included. Validated like the inclusion rule, so a schema
            // that cannot be honoured fails by name before any row is read.
            IncludableRule? includable = IncludableRule.From(schema);
            if (includable?.ErrorFor(schema) is { } includableError)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.IdentifierMappingInvalid);
                yield return Failed($"Schema '{dataset.SchemaFile}': {includableError}");
                yield break;
            }

            // INCLUDABLE is derived from INCLUDED. A pupil file that declares only INCLUDED would
            // ingest cleanly and then offer nobody for inclusion, so the pair is required together.
            if (schema.Properties.ContainsKey("INCLUDED") && !schema.Properties.ContainsKey("INCLUDABLE"))
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.IncludableNotDeclared);
                yield return Failed($"Schema '{dataset.SchemaFile}': it declares INCLUDED but not INCLUDABLE, so it would offer nobody for inclusion.");
                yield break;
            }

            DatasetTransform datasetTransform = new(dataset, schema, schoolSchema, sourceColumns, inclusion,
                includable, codeDescriptions, checkingWindowId, exercise);

            // One pass splits the file into bucket files by school, with one row in memory. A quoted
            // field that holds line breaks is still one row, because CsvHelper counts CSV records.
            // The supplier rows of a sample school are left out here. See below.
            HashSet<string>? sampleKeys = sampleSchools is { Count: > 0 }
                ? sampleSchools.Select(school => school.Laestab).ToHashSet(StringComparer.Ordinal)
                : null;
            CsvPartition? partition = null;
            string? parseFailureCode = null;
            string? parseFailureMessage = null;
            try
            {
                using Stream csvStream = workspace.OpenRead(csvFile!.Name);
                using StreamReader reader = new(csvStream);
                using CsvReader csv = new(reader, CultureInfo.InvariantCulture);
                summaryCapture?.MarkFileStarted(currentDatasetSlot);
                partition = CsvSchoolPartitioner.Partition(csv, workspace, InstitutionKey(schema), UrnKey(schema),
                    summaryCapture, currentDatasetSlot,
                    skipSchool: sampleKeys is null
                        ? null
                        : school => sampleKeys.Contains(LaestabNormaliser.Normalise(school)));
            }
            catch (MalformedIngressCsvException ex)
            {
                parseFailureCode = ex.Code;
                parseFailureMessage = ex.Message;
            }
            catch (CsvHelperException)
            {
                parseFailureCode = IngressFailureCode.MalformedRow;
                parseFailureMessage = $"Ingress file '{dataset.InputCsvFile}' contains malformed CSV data.";
            }

            workspace.Delete(csvFile!.Name);

            if (parseFailureCode is not null)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Parsing, parseFailureCode);
                yield return Failed(parseFailureMessage!);
                yield break;
            }

            summaryCapture?.MarkFileRead(currentDatasetSlot);

            // Every feed keys its rows to a school by a DfE number column, which is what lets one
            // supplier file be split into one blob per school. The column is LAESTAB unless the
            // schema's x-ingress.institutionKey names another (the previously published file has
            // LAESTAB_0). A file without it cannot be split at all, so it fails the run by name
            // rather than throwing out of the group-by.
            string institutionKey = InstitutionKey(schema);
            bool fileHasRows = partition!.RowCount + partition.SkippedRows > 0;
            string? institutionColumn = fileHasRows ? partition.InstitutionColumn : null;
            if (fileHasRows && institutionColumn is null)
            {
                summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.IdentifierMappingInvalid);
                yield return Failed(
                    $"Ingress file '{dataset.InputCsvFile}' has no {institutionKey} column, so its records " +
                    "cannot be grouped by school.");
                yield break;
            }

            // #938: the schools of the window that see sample data. Their supplier rows go, and
            // generated rows take their place, also for a school that the file does not have.
            // The generated rows then go through the same steps as supplier rows. When the schema
            // names no generator that exists, the run fails: supplier rows must never pass through.
            List<KeyValuePair<string, List<IDictionary<string, object>>>> sampleGroups = [];
            if (sampleSchools is { Count: > 0 })
            {
                string? generatorName = SampleGeneratorName(schema);
                ISampleDataGenerator? generator = generatorName is null ? null : sampleGenerators.Find(generatorName);
                if (generator is null)
                {
                    summaryCapture?.SetFailure(IngressFailureStage.Schema, IngressFailureCode.SampleDataGeneratorMissing);
                    yield return Failed(generatorName is null
                        ? $"Schema '{dataset.SchemaFile}' names no sample data generator ({IngressSchemaKeys.SamplePath}). " +
                          $"{sampleSchools.Count} schools in this window use sample data, so the run cannot continue."
                        : $"Schema '{dataset.SchemaFile}' names the sample data generator '{generatorName}', which does not exist.");
                    yield break;
                }

                institutionColumn ??= institutionKey;
                List<IDictionary<string, object>> sampleRows = [];
                SampleRowSwap swap = SampleRows.Replace(sampleRows, institutionColumn, sampleSchools, generator, SampleSchemaShape.From(schema));
                sampleGroups = sampleRows
                    .GroupBy(row => row[institutionColumn].ToString() ?? CsvSchoolPartitioner.UnknownSchool)
                    .Select(group => new KeyValuePair<string, List<IDictionary<string, object>>>(group.Key, group.ToList()))
                    .ToList();

                // #1010: the summary shows what ingress imported, so it counts the generated rows.
                summaryCapture?.ReplaceSampleSchools(currentDatasetSlot,
                    swap.AddedBySchool.Select(added => (added.School.Laestab, added.School.Urn, added.Rows)));
                logger.LogInformation(
                    "Ingress gave sample data to {SchoolCount} schools in dataset {DatasetId}: {RowsRemoved} rows removed, {RowsAdded} rows added",
                    sampleSchools.Count, dataset.DatasetId, partition.SkippedRows, swap.Added);
            }

            // #936: the admin sees, during the run, which schools get sample data. A LAESTAB is not
            // personal data.
            if (sampleSchools is { Count: > 0 })
            {
                yield return new ValidationProgress("Sample data",
                    $"Sample data for {string.Join(", ", sampleSchools.Select(s => LaestabList.Display(s.Laestab)))}{label}",
                    recordsRead, recordsValidated, 0, totalErrors, false, false);
            }

            int datasetRecordCount = partition.RowCount + sampleGroups.Sum(group => group.Value.Count);
            recordsRead += datasetRecordCount;

            yield return new ValidationProgress("Counting", $"{datasetRecordCount} records found{label}", recordsRead, recordsValidated, 0, totalErrors, false, false);

            // Validate every school up front, collecting all errors rather than stopping at the
            // first. The transformed records of each clean school go to a spool file so we can
            // write them later only once we know every dataset is valid. A run that writes nothing,
            // or already has an error, spools nothing.
            Dictionary<string, IReadOnlyList<string>> errorsBySchool = new(StringComparer.Ordinal);
            Dictionary<string, int> recordsBySchool = new(StringComparer.Ordinal);
            bool wantsMerged = releaseId is null || dataset.FeedsJourney;
            foreach (KeyValuePair<string, List<IDictionary<string, object>>> group in SchoolGroups(workspace, partition, sampleGroups))
            {
                cancellationToken.ThrowIfCancellationRequested();

                string schoolId = group.Key;
                int groupRecordCount = group.Value.Count;
                SchoolTransformResult result = TransformSchool(group.Value, datasetTransform);
                IReadOnlyList<string> schoolErrors = result.Errors;

                if (schoolErrors.Count > 0)
                {
                    totalErrors += schoolErrors.Count;
                    errorsBySchool[schoolId] = schoolErrors;
                }
                else if (!validateOnly && totalErrors == 0 && (wantsMerged || writesDatasetFiles))
                {
                    string spoolPath = await WriteSpoolAsync(workspace, result.Records, cancellationToken);

                    if (wantsMerged)
                    {
                        if (!mergedSpool.TryGetValue(schoolId, out List<string>? spoolPaths))
                        {
                            spoolPaths = [];
                            mergedSpool[schoolId] = spoolPaths;
                        }

                        spoolPaths.Add(spoolPath);
                    }

                    if (writesDatasetFiles)
                    {
                        datasetSpool.Add((dataset.DatasetId, schoolId, spoolPath));
                    }
                }

                recordsBySchool[schoolId] = groupRecordCount;
                recordsValidated += groupRecordCount;

                yield return new ValidationProgress(
                    "Validating",
                    $"Validated {recordsValidated} of {recordsRead} records{label}",
                    recordsRead,
                    recordsValidated,
                    0,
                    totalErrors,
                    false,
                    false);
            }

            // Buckets come in hash order. The error log and the summary list the schools in the
            // order in which they first appear in the file, then the sample schools.
            foreach (string schoolId in partition.SchoolRowCounts.Keys.Concat(sampleGroups.Select(group => group.Key)))
            {
                if (errorsBySchool.TryGetValue(schoolId, out IReadOnlyList<string>? schoolErrors))
                {
                    errorLogBuilder.AppendLine($"--- Validation Failed for School: {schoolId}{label} ---");
                    foreach (string errorMessage in schoolErrors)
                    {
                        errorLogBuilder.AppendLine($"Row Error: {errorMessage}");
                    }
                    errorLogBuilder.AppendLine();
                }

                // The summary counts every record read, clean or not, across all datasets.
                recordCountBySchool[schoolId] = recordCountBySchool.GetValueOrDefault(schoolId) + recordsBySchool[schoolId];
            }
        }

        // Per-school record counts for the summary CSV and the on-screen table, across every
        // dataset. Built from all groups so the summary is complete whether the run passes or fails.
        IReadOnlyList<SchoolRecordCount> schoolSummary = recordCountBySchool
            .Select(kv => new SchoolRecordCount(kv.Key, kv.Value,
                sampleSchools is { Count: > 0 } && sampleSchools.Any(s => s.Laestab == LaestabNormaliser.Normalise(kv.Key))))
            .ToList();

        if (recordsRead == 0)
        {
            summaryCapture?.SetFailure(IngressFailureStage.Validation, IngressFailureCode.RecordValidationFailed);
            yield return new ValidationProgress("Counting", "No records found", 0, 0, 0, 0, true, true);
            yield break;
        }

        // Any error in ANY dataset means nothing is saved. Persist the full error log so every
        // error can be retrieved, then report a failure summary. A validate-only run writes
        // nothing to storage, so its errors come back on the stream only.
        if (totalErrors > 0)
        {
            summaryCapture?.SetFailure(IngressFailureStage.Validation, IngressFailureCode.RecordValidationFailed);
            // Even on failure we still persist the summary (record counts per school) so there is
            // always a record of the run. A validate-only run writes nothing to storage.
            if (!validateOnly)
            {
                try
                {
                    await WriteAsync(container, errorLogBlobName, errorLogBuilder.ToString(), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to write error log {BlobName}", errorLogBlobName);
                }

                await WriteSummaryAsync(container, summaryBlobName, schoolSummary, checkingWindowId, cancellationToken);
            }

            yield return new ValidationProgress(
                "Failed",
                $"Validation failed with {totalErrors} error(s) across {schoolSummary.Count} school(s). No data files saved.",
                recordsRead,
                recordsValidated,
                0,
                totalErrors,
                true,
                true,
                schoolSummary);
            yield break;
        }

        // Validation passed. On a validate-only run we stop here without writing any data files
        // (or the summary CSV), returning the summary on the stream for display only.
        if (validateOnly)
        {
            yield return new ValidationProgress(
                "Complete",
                $"Validation complete. {recordsRead} record(s) validated with no errors. No files saved.",
                recordsRead,
                recordsValidated,
                0,
                0,
                true,
                false,
                schoolSummary);
            yield break;
        }

        // Every dataset is valid, so write one merged JSON file per school (and, on a release run,
        // one file per dataset per school). Track written files so partial output from an I/O
        // failure can be rolled back.
        List<string> writtenBlobNames = new List<string>();
        int recordsProcessed = 0;
        int filesWritten = 0;
        string? writeError = null;

        // Never clear a dataset that is currently good until every supplied pair has validated.
        // Clearing first meant one bad supplier file emptied the school's page.
        // A release writes under a new prefix, so the output that schools see now stays untouched
        // until the caller switches to the new release. There is nothing to clear.
        if (clearExistingFiles && !validateOnly && releaseId is null)
            await ClearOutputAsync(container, checkingWindowId, exercise, errorLogBlobName,
                cancellationToken, checkingExerciseId);

        // The merged file per school (the journey's file), then, on a release run, each
        // dataset's own file per school. Records are counted once: from the dataset files when
        // they are written, where every record lands exactly once, and from the merged files otherwise.
        IEnumerable<(string BlobName, IReadOnlyList<string> SpoolPaths, bool Counted, bool DeleteAfter)> outputs = mergedSpool
            .Select(entry => (
                checkingExerciseId is { } outputId
                    ? CheckingExerciseBlobPaths.DataBlobName(outputId,
                        dataType ?? CheckingExerciseBlobPaths.DefaultDataType(exercise), entry.Key, releaseId)
                    : CheckingExerciseBlobPaths.DataBlobName(exercise!.Value, entry.Key),
                (IReadOnlyList<string>)entry.Value,
                !writesDatasetFiles,
                // The dataset files use the same spool files, so they delete them.
                !writesDatasetFiles))
            .Concat(datasetSpool.Select(entry => (
                CheckingExerciseBlobPaths.DatasetBlobName(checkingExerciseId!.Value, releaseId!.Value,
                    entry.DatasetId, entry.School),
                (IReadOnlyList<string>)[entry.Path],
                true,
                true)));

        foreach ((string outputBlobName, IReadOnlyList<string> spoolPaths, bool counted, bool deleteAfter) in outputs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            JArray jsonArray = ReadSpool(workspace, spoolPaths);
            try
            {
                await WriteAsync(container, outputBlobName, jsonArray.ToString(Formatting.Indented), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Failed to write {BlobName}", outputBlobName);
                writeError = ex.Message;
                break;
            }

            if (deleteAfter)
            {
                foreach (string spoolPath in spoolPaths)
                {
                    workspace.Delete(spoolPath);
                }
            }

            writtenBlobNames.Add(outputBlobName);
            filesWritten++;
            if (counted) recordsProcessed += jsonArray.Count;

            yield return new ValidationProgress(
                "Processing",
                $"Processed {recordsProcessed} of {recordsRead} records",
                recordsRead,
                recordsProcessed,
                filesWritten,
                0,
                false,
                false);
        }

        if (writeError is not null)
        {
            summaryCapture?.SetFailure(IngressFailureStage.DataWrite, IngressFailureCode.DataWriteFailed);
            await CleanUpAsync(container, writtenBlobNames, cancellationToken);
            yield return new ValidationProgress(
                "Failed",
                $"Processing stopped: {writeError}",
                recordsRead,
                recordsProcessed,
                0,
                1,
                true,
                true);
            yield break;
        }

        // Save the run summary (per-school counts plus totals) alongside the data files.
        await WriteSummaryAsync(container, summaryBlobName, schoolSummary, checkingWindowId, cancellationToken);

        yield return new ValidationProgress(
            "Complete",
            $"Validation complete. {filesWritten} file(s) written from {recordsRead} records.",
            recordsRead,
            recordsProcessed,
            filesWritten,
            0,
            true,
            false,
            schoolSummary);
    }

    private async Task WriteSummaryAsync(
        BlobContainerClient container,
        string summaryBlobName,
        IReadOnlyList<SchoolRecordCount> schoolSummary,
        Guid checkingWindowId,
        CancellationToken cancellationToken)
    {
        try
        {
            await WriteAsync(container, summaryBlobName, BuildSummaryCsv(schoolSummary), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to write summary CSV for checking window {CheckingWindowId}", checkingWindowId);
        }
    }

    private static string BuildSummaryCsv(IReadOnlyList<SchoolRecordCount> schoolSummary)
    {
        StringBuilder builder = new StringBuilder();
        builder.AppendLine("LAESTAB,RecordsProcessed");

        foreach (SchoolRecordCount school in schoolSummary)
        {
            builder.AppendLine($"{EscapeCsv(school.Laestab)},{school.RecordCount}");
        }

        builder.AppendLine();
        builder.AppendLine($"Total LAESTAB,{schoolSummary.Count}");
        builder.AppendLine($"Total records,{schoolSummary.Sum(s => s.RecordCount)}");

        return builder.ToString();
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }

    private async Task ClearOutputAsync(BlobContainerClient container, Guid checkingWindowId, CheckingExerciseType? exercise, string errorLogBlobName, CancellationToken cancellationToken, Guid? checkingExerciseId = null)
    {
        if (!await container.ExistsAsync(cancellationToken))
        {
            return;
        }

        List<string> blobNames = new List<string>();

        // Per-school data files and every timestamped summary from previous runs — both scoped to
        // the running exercise. Blob prefixes match as plain strings, so sweeping "data/" does not
        // reach "results-enquiry/data/" and vice versa.
        foreach (string prefix in new[]
                 {
                     checkingExerciseId is { } outputId
                        ? CheckingExerciseBlobPaths.DataPrefix(outputId)
                        : CheckingExerciseBlobPaths.DataPrefix(exercise!.Value),
                     checkingExerciseId is { } logId
                        ? CheckingExerciseBlobPaths.LogPrefix(logId)
                        : CheckingExerciseBlobPaths.SummaryPrefix(exercise!.Value, checkingWindowId)
                 })
        {
            await foreach (BlobItem blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, cancellationToken))
            {
                blobNames.Add(blob.Name);
            }
        }

        blobNames.Add(errorLogBlobName);
        await CleanUpAsync(container, blobNames, cancellationToken);
    }

    private static ValidationProgress Failed(string message) =>
        new ValidationProgress("Failed", message, 0, 0, 0, 1, true, true);

    private async Task CleanUpAsync(BlobContainerClient container, IEnumerable<string> blobNames, CancellationToken cancellationToken)
    {
        foreach (string blobName in blobNames)
        {
            try
            {
                await container.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Failed to remove {BlobName} during clean up", blobName);
            }
        }
    }

    private static bool ChecksumMatches(byte[] hash, string expectedChecksum)
    {
        if (string.IsNullOrWhiteSpace(expectedChecksum))
        {
            return false;
        }

        string actual = Convert.ToHexString(hash);
        return string.Equals(actual, expectedChecksum, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureSchemaFieldsExist(JObject record, JSchema schema)
    {
        foreach (KeyValuePair<string, JSchema> schemaProperty in schema.Properties)
        {
            if (record.ContainsKey(schemaProperty.Key))
            {
                continue;
            }

            if (schema.Required.Contains(schemaProperty.Key))
            {
                continue;
            }

            if (schemaProperty.Value.Type?.HasFlag(JSchemaType.Null) == true)
            {
                record[schemaProperty.Key] = JValue.CreateNull();
                continue;
            }

            if (schemaProperty.Value.Type?.HasFlag(JSchemaType.String) == true)
            {
                record[schemaProperty.Key] = string.Empty;
                continue;
            }

            record[schemaProperty.Key] = JValue.CreateNull();
        }
    }

    /// <summary>
    /// A property read from other CSV columns: <c>"x-ingress": { "source": "GNUMBER" }</c>, or
    /// <c>{ "source": ["SEASON", "EXAMYEAR"], "separator": "" }</c> to join several.
    /// </summary>
    private sealed record DatasetTransform(
        IngressDataset Dataset,
        JSchema Schema,
        JSchema SchoolSchema,
        IReadOnlyList<SourceColumn> SourceColumns,
        InclusionRule? Inclusion,
        IncludableRule? Includable,
        CodeDescriptions CodeDescriptions,
        Guid CheckingWindowId,
        CheckingExerciseType? Exercise);

    // The records of one school after the schema steps, and the validation errors. Records are
    // given an Id of our own only when there are no errors.
    private sealed record SchoolTransformResult(JArray Records, IReadOnlyList<string> Errors);

    private static SchoolTransformResult TransformSchool(
        IEnumerable<IDictionary<string, object>> rows, DatasetTransform transform)
    {
        IngressDataset dataset = transform.Dataset;
        JSchema schema = transform.Schema;
        JSchema schoolSchema = transform.SchoolSchema;
        IReadOnlyList<SourceColumn> sourceColumns = transform.SourceColumns;
        InclusionRule? inclusion = transform.Inclusion;
        IncludableRule? includable = transform.Includable;
        CodeDescriptions codeDescriptions = transform.CodeDescriptions;
        Guid checkingWindowId = transform.CheckingWindowId;

        List<string> schoolErrors = [];

        JArray jsonArray = new();
        foreach (IDictionary<string, object> row in rows)
        {
            jsonArray.Add(JObject.FromObject(row));
        }

        foreach (JObject record in jsonArray.Children<JObject>())
        {
            CopySourceColumns(record, sourceColumns);
            RemoveFieldsNotInSchema(record, schema);
            EnsureSchemaFieldsExist(record, schema);
            SchemaTypeConvertor.ApplySchemaTypes(record, schema);

            if (schema.Properties.ContainsKey("Id"))
            {
                string? id = record["Id"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(id))
                {
                    record["Id"] = Guid.NewGuid().ToString();
                }
            }

            if (schema.Properties.ContainsKey("CheckingWindowId"))
            {
                string? id = record["CheckingWindowId"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(id))
                {
                    record["CheckingWindowId"] = checkingWindowId;
                }
            }

            // Inclusion is decided here, once, and stamped as INCLUDED, so every reader
            // reads the stamp and none knows a code. The slot's file of origin wins (the
            // 16-19 non-included file has no P_INCL column); otherwise the schema's rule
            // reads the record's own code. Stamped BEFORE validation because
            // AllowAdditionalProperties is false, so the schema must declare INCLUDED.
            // A rule that gives descriptions only (16-19) stamps nothing here.
            if (dataset.Included is bool included && schema.Properties.ContainsKey("INCLUDED"))
            {
                record["INCLUDED"] = included;
            }
            else if (inclusion is { DecidesInclusion: true })
            {
                record["INCLUDED"] = inclusion.IsIncluded(record);
            }

            // #711: who may be asked to be included. A schema's x-ingress.includable rule
            // decides alone (the 16-19 included file, #711; KS4 Autumn, #750). Without a
            // rule, a record that is not included is includable. Stamped only when INCLUDED
            // was, and only when the schema declares it (AllowAdditionalProperties is
            // false). Readers read the stamp.
            if (schema.Properties.ContainsKey("INCLUDABLE") &&
                record["INCLUDED"] is { Type: JTokenType.Boolean } stampedIncluded)
            {
                record["INCLUDABLE"] = includable?.Matches(record) ?? !stampedIncluded.Value<bool>();
            }

            // Provenance by file of origin, the exact analogue of INCLUDED above: the
            // results CSVs carry no SOURCE column, so the tag comes from the dataset slot
            // the file was uploaded to. Stamped BEFORE validation for the same reason
            // (AllowAdditionalProperties is false), and guarded by the schema check so a
            // pupil-data schema is untouched. ResultRecord.SourceFile, the result
            // picker's file column reads this.
            if (dataset.SourceFile is { Length: > 0 } sourceFile && schema.Properties.ContainsKey("SOURCE"))
            {
                record["SOURCE"] = sourceFile;
            }

            codeDescriptions.Describe(record);
        }

        if (!jsonArray.IsValid(schoolSchema, out IList<string> errorMessages))
        {
            schoolErrors.AddRange(errorMessages);
        }

        // A pupil's Id is always ours, generated here, never the supplier's: the journeys select
        // a pupil by it. Stamped after validation, so the supplier's schema need not declare it,
        // and over any Id the file carries.
        if (schoolErrors.Count == 0 && transform.Exercise == CheckingExerciseType.PupilData)
        {
            foreach (JObject record in jsonArray.Children<JObject>())
            {
                record["Id"] = Guid.NewGuid().ToString();
            }
        }

        return new SchoolTransformResult(jsonArray, schoolErrors);
    }

    private sealed record SourceColumn(string Property, IReadOnlyList<string> Columns, string Separator);

    // The schools of the file, one bucket at a time, then the sample schools. A bucket is deleted as
    // soon as it is in memory.
    private static IEnumerable<KeyValuePair<string, List<IDictionary<string, object>>>> SchoolGroups(
        IngressWorkspace workspace, CsvPartition partition, List<KeyValuePair<string, List<IDictionary<string, object>>>> sampleGroups)
    {
        for (int bucket = 0; bucket < partition.BucketNames.Count; bucket++)
        {
            foreach (KeyValuePair<string, List<IDictionary<string, object>>> school in CsvSchoolPartitioner.ReadBucket(workspace, partition, bucket))
            {
                yield return school;
            }

            if (partition.BucketNames[bucket] is { } name)
            {
                workspace.Delete(name);
            }
        }

        foreach (KeyValuePair<string, List<IDictionary<string, object>>> school in sampleGroups)
        {
            yield return school;
        }
    }

    private static async Task<string> WriteSpoolAsync(IngressWorkspace workspace, JArray records, CancellationToken cancellationToken)
    {
        await using IngressWorkspace.TempBlobWriter blob = workspace.CreateWriter();
        await using StreamWriter writer = new(blob);
        await writer.WriteAsync(records.ToString(Formatting.None).AsMemory(), cancellationToken);
        return blob.Name;
    }

    // Dates stay text and numbers stay decimal, so the records come back exactly as they went in.
    private static JArray ReadSpool(IngressWorkspace workspace, IEnumerable<string> names)
    {
        JArray merged = new();
        foreach (string name in names)
        {
            using Stream blob = workspace.OpenRead(name);
            using StreamReader reader = new(blob);
            using JsonTextReader json = new(reader)
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Decimal
            };

            foreach (JToken record in JArray.Load(json).Children().ToList())
            {
                merged.Add(record);
            }
        }

        return merged;
    }

    internal static string? FindHeader(IEnumerable<string> headers, string requested)
        => headers.FirstOrDefault(header => string.Equals(header, requested, StringComparison.OrdinalIgnoreCase));

    private static string? ReadIdentifier(IDictionary<string, object> record, string? column)
    {
        if (column is null || !record.TryGetValue(column, out var value))
            return null;

        var identifier = value.ToString();
        return string.IsNullOrWhiteSpace(identifier) ? null : identifier.Trim();
    }

    /// <summary>#938: <c>"x-ingress": { "sample": "ks2-pupils" }</c> at the schema's root, or null.</summary>
    private static string? SampleGeneratorName(JSchema schema) =>
        schema.ExtensionData.TryGetValue(IngressSchemaKeys.Extension, out JToken? ingress) &&
        ingress[IngressSchemaKeys.Sample] is JValue { Type: JTokenType.String } name &&
        !string.IsNullOrWhiteSpace(name.Value<string>())
            ? name.Value<string>()!.Trim()
            : null;

    private static string InstitutionKey(JSchema schema) =>
        schema.ExtensionData.TryGetValue(IngressSchemaKeys.Extension, out JToken? ingress) &&
        ingress[IngressSchemaKeys.InstitutionKey] is JValue { Type: JTokenType.String } key &&
        !string.IsNullOrWhiteSpace(key.Value<string>())
            ? key.Value<string>()!
            : "LAESTAB";

    private static string UrnKey(JSchema schema) =>
        schema.ExtensionData.TryGetValue(IngressSchemaKeys.Extension, out JToken? ingress) &&
        ingress[IngressSchemaKeys.UrnKey] is JValue { Type: JTokenType.String } key &&
        !string.IsNullOrWhiteSpace(key.Value<string>())
            ? key.Value<string>()!
            : "URN";

    /// <summary>
    /// What a pupil file's own inclusion code means: <c>"x-ingress": { "inclusion": { "field":
    /// "P_INCL", "included": ["201"], "descriptionField": "P_INCL_DESC", "descriptions": { "201":
    /// "..." } } }</c> at the schema's root. Codes are compared as trimmed text. A rule with no
    /// <c>included</c> gives descriptions only: the file a record came from decides inclusion
    /// (16-19, #841).
    /// </summary>
    private sealed record InclusionRule(string Field, IReadOnlySet<string>? Included, CodeDescriptionRule? Description)
    {
        public static InclusionRule? From(JSchema schema)
        {
            if (!schema.ExtensionData.TryGetValue(IngressSchemaKeys.Extension, out JToken? ingress) ||
                ingress[IngressSchemaKeys.Inclusion] is not JObject rule)
                return null;

            return new InclusionRule(
                rule[IngressSchemaKeys.Field]?.Value<string>() ?? string.Empty,
                rule[IngressSchemaKeys.Included] is JArray codes
                    ? codes.Select(code => code.ToString().Trim()).ToHashSet(StringComparer.Ordinal)
                    : null,
                rule[IngressSchemaKeys.DescriptionField] is null or { Type: JTokenType.Null } ? null : CodeDescriptionRule.Parse(rule));
        }

        /// <summary>The rule names included codes, so it can stamp INCLUDED.</summary>
        public bool DecidesInclusion => Included is not null;

        public string? ErrorFor(JSchema schema) =>
            string.IsNullOrWhiteSpace(Field) ? $"{IngressSchemaKeys.InclusionPath} names no field."
            : !schema.Properties.ContainsKey(Field) ? $"{IngressSchemaKeys.InclusionPath} reads {Field}, which the schema does not declare."
            : !DecidesInclusion && Description is null ? $"{IngressSchemaKeys.InclusionPath} names no included codes and no {IngressSchemaKeys.DescriptionField}, so it does nothing."
            : DecidesInclusion && !schema.Properties.ContainsKey("INCLUDED") ? $"{IngressSchemaKeys.InclusionPath} needs the schema to declare INCLUDED, the stamp it writes."
            : Description is not null && !schema.Properties.ContainsKey(Description.DescriptionField)
                ? $"{IngressSchemaKeys.InclusionPath} writes {Description.DescriptionField}, which the schema does not declare."
            : Description?.DescriptionsErrorFor(IngressSchemaKeys.InclusionPath);

        public bool IsIncluded(JObject record) => Included is not null && Included.Contains(Code(record));

        private string Code(JObject record) =>
            record[Field] is { Type: not JTokenType.Null } value ? value.ToString().Trim() : string.Empty;
    }

    /// <summary>
    /// Which records a school may ask to include:
    /// <c>"x-ingress": { "includable": { "field": "P_INCL", "codes": ["502"] } }</c> at the
    /// schema's root. Codes are compared as trimmed text. When a schema has a rule, only the codes
    /// it names are includable, whether the record is included or not (#711, #750). Without a
    /// rule, a record that is not included is includable.
    /// </summary>
    private sealed record IncludableRule(string Field, IReadOnlySet<string> Codes)
    {
        public static IncludableRule? From(JSchema schema)
        {
            if (!schema.ExtensionData.TryGetValue(IngressSchemaKeys.Extension, out JToken? ingress) ||
                ingress[IngressSchemaKeys.Includable] is not JObject rule)
                return null;

            return new IncludableRule(
                rule[IngressSchemaKeys.Field]?.Value<string>() ?? string.Empty,
                (rule[IngressSchemaKeys.Codes] as JArray ?? []).Select(code => code.ToString().Trim()).ToHashSet(StringComparer.Ordinal));
        }

        public string? ErrorFor(JSchema schema) =>
            string.IsNullOrWhiteSpace(Field) ? $"{IngressSchemaKeys.IncludablePath} names no field."
            : !schema.Properties.ContainsKey(Field) ? $"{IngressSchemaKeys.IncludablePath} reads {Field}, which the schema does not declare."
            : !schema.Properties.ContainsKey("INCLUDABLE") ? $"{IngressSchemaKeys.IncludablePath} needs the schema to declare INCLUDABLE, the stamp it writes."
            // A rule with no codes makes nobody includable, and a blank code would match every empty field.
            : Codes.Count == 0 ? $"{IngressSchemaKeys.IncludablePath} names no codes."
            : Codes.Contains(string.Empty) ? $"{IngressSchemaKeys.IncludablePath} names a blank code."
            : null;

        public bool Matches(JObject record) =>
            Codes.Contains(record[Field] is { Type: not JTokenType.Null } value ? value.ToString().Trim() : string.Empty);
    }

    private static IReadOnlyList<SourceColumn> SourceColumns(JSchema schema)
    {
        List<SourceColumn> sources = [];
        foreach (KeyValuePair<string, JSchema> property in schema.Properties)
        {
            if (!property.Value.ExtensionData.TryGetValue(IngressSchemaKeys.Extension, out JToken? ingress)) continue;

            string[] columns = ingress[IngressSchemaKeys.Source] switch
            {
                JArray list => [.. list.Values<string>().OfType<string>()],
                JValue { Type: JTokenType.String } single => [single.Value<string>()!],
                _ => []
            };
            if (columns.Length > 0)
                sources.Add(new SourceColumn(property.Key, columns, ingress[IngressSchemaKeys.Separator]?.Value<string>() ?? string.Empty));
        }
        return sources;
    }

    // A copy, not a move: a CSV that already carries the property by its own name keeps its value,
    // and the source columns are then dropped with every other column the schema does not declare.
    // Blank parts are skipped when joining, so a missing season does not leave a stray separator.
    private static void CopySourceColumns(JObject record, IReadOnlyList<SourceColumn> sourceColumns)
    {
        foreach (SourceColumn source in sourceColumns)
        {
            if (record.ContainsKey(source.Property)) continue;

            List<string> parts = [.. source.Columns
                .Select(c => record.TryGetValue(c, out JToken? value) ? value.Type == JTokenType.Null ? null : value.ToString() : null)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!.Trim())];
            if (parts.Count > 0 || source.Columns.Any(record.ContainsKey))
                record[source.Property] = parts.Count > 0 ? string.Join(source.Separator, parts) : null;
        }
    }

    private static void RemoveFieldsNotInSchema(JObject record, JSchema schema)
    {
        foreach (JProperty property in record.Properties().ToList())
        {
            if (!schema.Properties.ContainsKey(property.Name))
            {
                property.Remove();
            }
        }
    }

    private async Task<byte[]> DownloadBytesAsync(BlobContainerClient container, string blobName, CancellationToken cancellationToken)
    {
        await using Stream stream = await OpenReadAsync(container, blobName, cancellationToken);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    // Copies a blob to a new workspace blob and hashes it on the way, so memory holds one buffer.
    internal async Task<DownloadedFile> DownloadToFileAsync(BlobContainerClient container, IngressWorkspace workspace,
        string blobName, CancellationToken cancellationToken)
    {
        await using Stream source = await OpenReadAsync(container, blobName, cancellationToken);
        await using IngressWorkspace.TempBlobWriter target = workspace.CreateWriter();
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        byte[] buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        await target.FlushAsync(cancellationToken);
        return new DownloadedFile(target.Name, hash.GetHashAndReset());
    }

    internal sealed record DownloadedFile(string Name, byte[] Checksum);

    private async Task<Stream> OpenReadAsync(BlobContainerClient container, string blobName, CancellationToken cancellationToken)
    {
        BlobClient? blob = container.GetBlobClient(blobName);

        if (!await blob.ExistsAsync(cancellationToken))
        {
            throw new FileNotFoundException(
                $"Source blob '{blobName}' was not found in container '{container.Name}'.",
                blobName);
        }

        Response<BlobDownloadStreamingResult>? response = await blob.DownloadStreamingAsync(cancellationToken: cancellationToken);
        return response.Value.Content;
    }

    private async Task WriteAsync(
        BlobContainerClient container,
        string blobName,
        string content,
        CancellationToken cancellationToken = default)
    {
        await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

        var blob = container.GetBlobClient(blobName);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await blob.UploadAsync(stream, overwrite: true, cancellationToken);
    }
}


public sealed record ProcessingResult(
    int RecordsRead,
    int FilesWritten,
    int ErrorCount,
    StringBuilder ErrorLogs,
    IReadOnlyList<SchoolRecordCount>? SchoolSummary = null
    );
