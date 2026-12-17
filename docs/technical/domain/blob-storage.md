# Blob storage

Where pupil, results and exercise data live in blob storage. See also [checking-exercise-releases.md](checking-exercise-releases.md) for the release layout.

## Pupil Storage

Pupils are stored as **one JSON file per school in blob storage**. An ingress run writes the file from the supplier's CSV files. The container is `{windowId}`. The blob name comes from `CheckingExerciseBlobPaths` (see **Checking exercise blob layout** below). For a current exercise it is `exercises/{exerciseId}/releases/{releaseId}/data/{laestab}_pupils.json`. The `/` in a laestab is removed, so `933/4290` becomes `9334290_pupils.json`. The file is a JSON array of `PupilRecord`; each record carries a stable `Id` (Guid). There is no `Pupils` database table.

`IPupilDataBlobClient` (Application, implemented by `Infrastructure/BlobStorage/PupilDataBlobClient.cs`) reads the file (`GetPupilsAsync` → `null` when missing; malformed JSON is allowed to throw), checks existence (`HasPupilDataAsync`), and writes it (`UploadPupilsAsync`, used by dev tools only). It finds the file in two steps. First, `ICheckingExerciseStorageResolver` maps the window and the exercise kind to one live exercise. Then the exercise's `CurrentReleaseId` gives the path. When the resolver finds no exercise, the client returns nothing (fail closed). `CheckYourPupilDataRepository` loads a school's file via this client, **caches it in `IMemoryCache`** (`pupils:{windowId}:{laestab}`, 30-min sliding expiry), and does all filtering / search / paging / the included-vs-non-included split **in memory**. It still uses `IPortalDbContext` for `CheckingWindows` and for the `ChangeRequests` UPN-exclusion query in `SearchPupilsAsync`.

Pupil identity throughout the journey is the `Guid Id` from the JSON. Repository methods key on **`laestab`** (which scopes the file to a school); `SearchPupilsAsync` also takes `urn` purely for the `ChangeRequests` exclusion query, which matches on **UPN** (`ChangeRequest.PupilUpn`), never on `Id`.

`HasPupilData` on the landing page is set by `LandingPageService` through `ICheckingDataReader.HasSchoolDataAsync` per live exercise — see [Landing page](domain-model.md#features).

The school's laestab reaches the services via an `organisation_laestab` claim (added in `ClaimsEnrichmentService` from the DfE Sign-in organisation, exposed as `ICurrentUserService.OrganisationLaestab`).

## Checking exercise blob layout

`Application/WindowManagement/CheckingExerciseBlobPaths.cs` is the only description of where a checking window's blobs live. Two exercises share one `{windowId}` container, so each owns a prefix and an ingress run belongs to an exercise, not to the window — otherwise one exercise's clear sweep destroys another's output and data that was never at fault has to be re-uploaded.

There are two layouts. `CheckingExercise.UsesExerciseStorage` chooses the layout for each exercise.

### Exercise-id layout (every exercise the code creates)

`UsesExerciseStorage` is true by default. The wizard, the add-exercise page and the dev seeders make only these exercises. Every path starts with the exercise id, so one window can hold any number of exercises.

| What | Path |
|---|---|
| Uploaded CSV or schema of one dataset slot | `ingress/{exerciseId}/{datasetId}/{checksum}/{file}` |
| Merged per-school file of a release (what the journeys read) | `exercises/{exerciseId}/releases/{releaseId}/data/{laestab}_{type}.json` |
| One dataset's per-school file of a release (what the tabs read) | `exercises/{exerciseId}/releases/{releaseId}/datasets/{datasetId}/{laestab}.json` |
| Per-school file with no release | `exercises/{exerciseId}/data/{laestab}_{type}.json` |
| Run logs | `exercises/{exerciseId}/logs/` |
| Ingress summary | `exercises/{exerciseId}/logs/ingress_summary.json`, earlier attempts under `logs/summaryHistory/` |

The run logs include `error_log.txt`. It holds every schema error of the last failed run, with the school, row, field and problem. Apart from the LAESTAB, it never holds a cell value.

`{type}` comes from the data type: `pupils`, `results`, `previously-published`, `value-added` or `data`. The release layout and its rules are in [checking-exercise-releases.md](checking-exercise-releases.md). Deleting an exercise deletes everything under `CheckingExerciseBlobPaths.OwnedPrefixes`: `ingress/{exerciseId}/` and `exercises/{exerciseId}/`.

### Kind layout (rows with `UsesExerciseStorage = false`)

This layout uses one prefix for each exercise kind. The code reads it for a row with `UsesExerciseStorage = false`. Nothing creates such a row.

| Exercise | Prefix | Data files | Summaries / error log |
|---|---|---|---|
| `PupilData` | *(bare)* | `data/{laestab}_pupils.json` | `{windowId}_summary_{ts}.csv`, `{windowId}_error_log.txt` |
| `ResultsEnquiry` | `results-enquiry/` | `results-enquiry/data/{laestab}_results.json` | `results-enquiry/{windowId}_summary_{ts}.csv`, `results-enquiry/{windowId}_error_log.txt` |

Two rules the kind lookup exists to enforce:

- **The prefix is a kebab-case slug, never the enum's `ToString()`.** `$"{exercise}/"` would emit `ResultsEnquiry/` and orphan every results blob already written.
- **There is no default case.** A new `CheckingExerciseType` with no prefix throws `ArgumentOutOfRangeException` rather than silently sharing another exercise's prefix.

**Pupil data keeps the bare prefix on purpose**, because blob prefixes match as plain strings, so a `data/` sweep never reaches `results-enquiry/data/`. Do not tidy pupil data under a `pupil-data/` prefix without budgeting a migration of every window's blobs.

**Every dataset slot belongs to an exercise, and stamps by file of origin.**
`WindowDatasets.DefaultsFor(windowType, exerciseType)` decides the slots: pupil data takes the
supplier's pupil files (two on Post16), and a results enquiry takes one per source file, named by
the `ResultsFileTags` tag it stamps — seven on Post16, four on KS4, none on KS2, which has no results
feed. **A schema property may name the CSV column it is read from**, or a list of columns joined with
`x-ingress.separator` (`x-ingress.source`, copied by
`CsvSchemaFileProcessor` before undeclared columns are dropped): that is how the supplier's late results
columns (`GNUMBER`, `BRDSUBNO`, `EXAM_YEAR_SEASON`/`SEASON_AND_YEAR`, `SYLLABUS_TITLE`/`QUALIFICATION_DESCRIPTION`)
reach the journey as `QAN`, `SYLLABUS`, `SESSION` and `QUAL_NAME`; in the 16-18 results data file
`SESSION` is `SEASON` + `EXAMYEAR` and `QUAL_NAME` is `Short_Qual_Desc` + `SubjectDescription`. Never add supplier names to
`ResultRecord`. A late `Amendment` row is kept beside the result it corrects. `ResultsSources`
(Application) is the only list of results files: the tags in arrival order, and the label of each. A
KS4 Autumn school sees the tag. A school in a window of another type sees the label
(`ResultsSources.SchoolLabelFor`). A dataset's `SourceFile` is the exact analogue of its `Included`:
`Included` stamps inclusion
by file of origin, `SourceFile` stamps provenance, and both are stamped by the processor before
validation and guarded by the schema declaring the column (`INCLUDED` / `SOURCE`), because
`AllowAdditionalProperties` is false. A third stamp, `INCLUDABLE`, says whether a school may
ask to include the pupil. When the schema has an `x-ingress.includable` rule, the rule decides
alone: true when the record's code is one the rule names (the 16-19 included file names `P_INCL`
502; the KS4 Autumn file names its 12 includable codes). Without a rule, it is true when the
record is not included. It is stamped only when `INCLUDED` is, so it follows the same guard. The Include journey reads it. A rule with
no field, an undeclared field, no codes or a blank code fails the run by name before any row is
read, and so does a schema that declares `INCLUDED` but not `INCLUDABLE`: it would otherwise
offer nobody for inclusion. A pupil blob written before `INCLUDABLE` existed lacks it, on every
key stage, and reads as nobody includable: the Include search finds nobody, and the "already
included" check matches every typed name. Validate the exercise again to restamp it. A run writes
`CheckingExerciseBlobPaths.DataBlobName(exercise, laestab)` — never `PupilsBlobName` directly: the
two normalise the laestab differently on purpose. Every feed must carry a `LAESTAB` column, or the column its schema's `x-ingress.institutionKey` names
(`LAESTAB_0` in the previously published file): it is what splits one supplier file into one blob per school; a file without it fails the run by name.

**Sample data schools.** A window can list schools that see sample data, not their real data
(`CheckingWindowSampleSchools`, admin page "Schools that use sample data"). When the list is not
empty, each run removes every CSV row of a listed school and adds generated rows for it. A listed
school that is not in the file gets rows too. A schema names its generator with
`"x-ingress": { "sample": "<name>" }`. `SampleDataGeneratorCatalogue.All` (Infrastructure) holds the
generators. KS2 has its own generators (`Ks2SampleData`), which the KS2 dev seed uses too. KS4 and
16-19 use `SchemaSampleGenerator`: it reads the file's schema and fills the fields that it knows by
name (identifiers, names, dates, the inclusion code, qualifications, grades). It sets other numbers
to small values and leaves other text blank. A pupil has the same identifiers in each file of a
school, so results belong to the pupils. A schema that names no generator, or an unknown one, fails
the run by name, so real rows of a listed school never pass. During a run, the validation page shows a
"Sample data" step for each dataset, with the listed LAESTABs. The final table tags each school that
uses sample data (`SchoolRecordCount.UsesSampleData`). The generated rows then go through the normal steps and schema
validation. The ingress summary (`exercises/{exerciseId}/logs/ingress_summary.json`) counts the
generated rows of a listed school, not its removed CSV rows. Impersonation reads this
summary to find the exercises that have data for a school. See `docs/adrs/0004-sample-data-for-chosen-schools-at-ingress.md`.

**A slot may be optional.** Only the files a results enquiry starts with are required (`ResultsSource.IsRequired`:
16-19 included, non-included and late results 1; KS4 main); the others
arrive weeks apart and one may never arrive, so `CheckingExerciseDto` asks
`InUse.Any(IsComplete) && InUse.Where(Required).All(IsComplete)` and a run reads
`DatasetsToIngest` — the complete slots in use only.

**A slot may be retired.** `CheckingWindowDataset.Retired` takes a slot whose file was replaced out of
every run, the required check and the validation checksums (16-19 February: the revised files replace
included, non-included and both late files; March: retention replaces included revised). It is kept,
not deleted, because releases name it; the Data tab retires it and puts it back through a
confirmation page. The late-results guidance shows while the results enquiry's **Show late results warning**
box is ticked (`CheckingExercise.ShowLateResultsWarning`, read only by `LateResultsWarning`). It is set by the
admin on the exercise edit page, not derived from the files, and a new results enquiry starts ticked
(`WindowExercises.ShowsLateResultsWarningByDefault`). Full detail: `docs/technical/journeys/results-enquiry.md`. A run rewrites the exercise's whole output, so the
exercise is simply re-run when the next file lands. Every pupil-data slot stays required: both 16-19
pupil files carry a whole population, and a run missing one writes a blob missing half the school.

`ICsvSchemaFileProcessor.ProcessAsync` and every path-naming method on `IPupilDataBlobClient` (`GetPupilsAsync`, `HasPupilDataAsync`, `ListSchoolLaestabsAsync`, `UploadPupilsAsync`) take a `CheckingExerciseType`. `IResultsClient` does not — its exercise is implied by the class — but `ResultsEnquiryBlobPaths` derives its paths from the shared helper rather than describing the layout a second time.


## Media library

The media library keeps its files in the `cms-media` container of the app storage account.
Terraform provisions it (`terraform/application/storage.tf`). `MediaBlobStore` also creates it
when it is missing. Get every name from `MediaBlobKeys`. Do not build one by hand.

| Path | Holds |
| --- | --- |
| `originals/{assetId}/{version}` | The stored file of one image version, as cleaned by the upload pipeline. Written once, never overwritten. |
| `renditions/{assetId}/{version}/{hash}` | A resized or cropped WebP copy. `hash` comes from the canonical rendition settings. Made on the first request and kept. |

- Every write is create-only. A second write of the same name does nothing.
- Deleting an image removes everything under `originals/{assetId}/` and `renditions/{assetId}/`,
  after the rows are gone.
- A content import of a new image id deletes stale files under the same two prefixes first.
- The size report lists everything under `renditions/` once, to count the copies and their bytes
  (`IMediaBlobStore.ListAsync`, `MediaBlobKeys.AllRenditionsPrefix`).

The URL signing key is blob `media-url-signing-key` in the `data-protection-keys` container, next
to the Data Protection key ring. See [media-library.md](../content/media-library.md#the-signing-key).

## Contact us attachments

The `contact-attachments` container holds the files of every Contact us message. The worker reads
them to send a queued message. The admin Contact us messages page downloads them.

| Path | Holds |
| --- | --- |
| `{submissionId}/{guid}` | One attached file. The name has no part of the user's file name, because a file name can contain personal data. |

`ContactAttachmentBlobStore` writes the files before the portal sends the message. Nothing deletes
them: there is no retention rule yet. The `attachments` column of `contact_messages` holds each blob
name. See [contact-us.md](../journeys/contact-us.md).
