# Domain model and features

The detailed reference for the entities, features and Application services. `AGENTS.md` has the short version and the rules that are easy to break. Blob paths are in [blob-storage.md](blob-storage.md). The question flow format is in [question-flows.md](../journeys/question-flows.md).

## Key Entities

**CheckingWindow** — a time-bounded data checking period with a `KeyStage`, `Title`, `StartDate`, and `EndDate`. Entities live in `Persistence/Entities/`. Its `StartDate`/`EndDate` is **derived** as the union of its `CheckingExercises` — `CheckingWindowDto.DeriveDatesFromExercises`, called by `WindowService` on every create and update. There is no window-level date step in the admin wizard, so the two can never disagree; to move a window's dates, move an exercise's.

**CheckingExercise** — one activity inside a window, on its own dates, owning the datasets it ingests. It carries the validation stamp (`ExerciseValidated`). There is no window-level stamp, because one window-level flag can describe only one exercise. The stamp holds the dataset checksums the clean run was taken over, so `CheckingExerciseDto.IsValidated` goes false once a file behind it is replaced — the summary page shows that as "Not since the files changed" rather than as "No".

An exercise is identified by its own **`Id`**, not by its kind, and may have a **null
`ExerciseType`**: a display-only data share the admin named (`Name`/`TabName`). The window/type
unique index survives only for legacy rows — it is filtered to `"UsesExerciseStorage" = false`. A
window still holds **at most one exercise of each kind** (one pupil data checking, one results
enquiry), enforced in code (see below), plus unlimited typeless shares. A check constraint,
`"ExerciseType" IS NOT NULL OR ("DisplayOnly" AND "UsesExerciseStorage")`, stops a half-configured
row: no kind is only meaningful for a display-only share on the new storage.

Every kind lookup (`FindExercise(kind)`, `IsOpen`, next steps, close) ignores null-kind rows by
construction — lifted equality means a null kind matches no member — and `FindExercise(null)`
deliberately finds nothing, because "the typeless one" is not a question with an answer.

**`UsesExerciseStorage` decides where an exercise's blobs live.** True (every row the code creates)
means `exercises/{id}/data/` and `exercises/{id}/logs/`, with uploads at
`ingress/{exerciseId}/{datasetId}/{file}`; false keeps the old kind-based paths, which is why the
change needed **no blob migration**. `CheckingExerciseBlobPaths` holds both sets — do not delete the
kind-based ones.

**Every clean run of a new-storage exercise is a release.** The run writes under
`exercises/{id}/releases/{releaseId}/data/`, never over the live output. `PublishReleaseAsync` then
records the release (with a copy of each slot's files) and makes it current in one save. The
release also records the schools the run wrote per-school output for
(`CheckingExerciseRelease.WrittenLaestabs`): the LAESTABs in digits, each once, in LAESTAB order.
Readers follow `CurrentReleaseId` (null = the unversioned `exercises/{id}/data/`, where seeders
write). An admin can make an earlier release live (`ExerciseReleaseController`). `ChangeRequest`
records `CheckingExerciseReleaseId`. Neither release pointer is a foreign key (EF cannot order the
cycle). Full design: `docs/technical/domain/checking-exercise-releases.md`.

- **The display reads schemas from `CheckingExerciseDto.PublishedDatasets`** (the current release's
  files, or the complete slots when there is no release), **never** from `DatasetsToIngest`. An
  uploaded-but-unrun schema must not reach schools. Uploads go under a checksum folder, so a
  same-named upload never overwrites a file a release names.
- **A release writes one file per dataset** (`DatasetBlobName`, what the tab reads) plus a **merged
  file from the journey slots only** (what the journeys read). The exception is an exercise with
  **one** dataset that feeds the journey (e.g. KS4 pupil data): the merged file is then that
  dataset's file, so no copy is written and the tab reads the merged file
  (`CheckingExerciseBlobPaths.MergedFileIsDatasetFile`, used by both the run and `ExerciseTabBuilder`).
- **`CheckingWindowDataset.FeedsJourney` is set at creation and never updated**
  (`WindowDatasets.DefaultsFor` / `AddedSlotFeedsJourney`). Data shares and pupil data checking start
  with **no** slots, except KS4 June pupil data, which starts with one `pupils` slot (journey, no
  inclusion stamp: each pupil carries `P_INCL`). A file added to pupil data is merged into the
  journey's pupils data, unless the admin adds it as a **data share** ("What is this file for?" on
  the add-file page, e.g. 16-19 previously published), which is display only. A results enquiry
  starts with its supplier result slots (journey), and a file added to it feeds the journey unless
  the admin adds it as a data share.
- **An added results file stamps its own name as `SourceFile`**, so schools see that name as the
  result's source and a new supplier file needs no code change. Only the default slots stamp a
  `ResultsSources` tag.
- Saving a window keeps every slot and removes only a stale supplier slot of another window type
  (`IsStaleSupplierSlot`).
- Layout is `CheckingExercise.Layout`, set on the exercise edit page. A schema's `x-display.layout`
  is ignored.

**The journeys reach storage through `ICheckingExerciseStorageResolver`.** Pupil data checking and
results enquiry address "this window, this kind", which does not identify one row, so the
resolver maps the pair to one exercise. It **fails closed**: two equally good candidates resolve to
null and the journey finds no data, because serving one release's data under another's journey is
worse than an empty page an admin can see and fix. It considers only **live** exercises
(`CheckingExerciseDto.IsLiveAt`: enabled and inside `VisibleFrom`/`VisibleUntil`).

**`TabOrder` is the only exercise order (there is no `SortOrder`).** It orders the school tabs, the admin pages, the next steps and the deadlines, all through `ExerciseOrder.InTabOrder` (tab order, then id). The wizard gives a kind `WindowExercises.DefaultTabOrder` (pupil data 100, results enquiry 200).

**Every exercise has a `TabName`** (NOT NULL since `RequireExerciseTabName`, which gave each null
row its kind's default name and enabled it).
`WindowExercises.DefaultTabName` names wizard-created exercises ("Pupils"/"Students", "Results"),
and they start **disabled** — schools see nothing until an admin enables the exercise.
**A window never has two exercises of one kind** (`OneExercisePerKind.FindClash`: same non-null
kind, whether or not either is enabled or visible — a disabled duplicate still makes
`FindExercise(kind)` and the kind-keyed admin routes ambiguous). The add/edit exercise pages show it
as a form error on the exercise type, and `WindowService` refuses such a save. A data share has no
kind and never clashes.
`WindowService` refuses only a save that *adds* an exercise to a kind, so a window saved before the
rule with two of a kind can still be saved and sorted out. It also refuses a kind change on an
exercise that is legacy, has a live release, or has change requests
(`IWindowService.KindChangeBlockAsync`, which the edit page asks first to show a form error).

Admin screens are `CreateCheckingExerciseController` (`admin/windows/{id}/exercises/new`),
`EditCheckingExerciseController` (`.../{exerciseId}/edit`) and `ExerciseDataController`
(`.../{exerciseId}/data/new`), all keyed by **id** because a dataset name is only unique within one
exercise and a display-only exercise has no kind to name. Dropping a configured exercise from the wizard
sets `IsEnabled = false` rather than deleting it. To remove one for good, the summary card's
**Delete** link goes to `DeleteExerciseController` (`.../{exerciseId}/delete`, GET confirm then POST,
like `DeleteWindowController`). `IDeleteExerciseService` deletes the row (datasets and releases
cascade), **deletes its change requests** (the admin must tick a box when there are any), clears any
`ReplacesCheckingExerciseId` pointing at it, sets the window's dates again from the exercises left,
then deletes the blobs under `CheckingExerciseBlobPaths.OwnedPrefixes`. An exercise with
`UsesExerciseStorage = false` keeps its blobs: they sit under kind-named prefixes that nothing
marks as its own. Validate, Close and "Send requests for processing" are per exercise
id; **a display-only exercise has no Close or Send requests button**, because a change request only
reaches an exercise through `WhatToChangeCheckingExerciseMap`, which maps kinds, so a data share
can never hold one to close.

**CheckingWindowSampleSchool** — a school of a window that sees sample data, not its real data
. Fields: `CheckingWindowId`, `Laestab` (7 digits), `Urn`, `AddedAt` (UTC), `AddedBy`. A
window lists each LAESTAB once. Admins add and remove schools on the window page
(`SampleSchoolsController`, gate `ManageWindow`). The add page has the same school search as
impersonation (`EstablishmentDirectory`), which fills the LAESTAB and URN. The generic audit capture records each change. At
ingress, the processor replaces the rows of each listed school with generated rows, and the release
records the list (`CheckingExerciseRelease.SampleLaestabs`). See `docs/technical/domain/blob-storage.md` and
`docs/adrs/0004-sample-data-for-chosen-schools-at-ingress.md`.

**PupilRecord** — read model in `Application/CheckYourPupilData/PupilRecord.cs` for the per-school pupil JSON, matching the **confirmed supplier schema**. The supplier uses UPPER_SNAKE field names that don't map to our C# names by a uniform rule, so every property carries an explicit `[JsonPropertyName]` (e.g. `FORENAME`→`Firstname`, `DOB`→`DateOfBirth`, `P_INCL`→`Pincl`, `ENTRYDAT`→`EntryDate`, `NEWMOBILE`→`NewMobile`). A class-level `[JsonNumberHandling(AllowReadingFromString)]` makes numeric fields bind whether the supplier sends a JSON number or a quoted string (`401` or `"401"`); `NewMobile` uses `NumericBoolJsonConverter` (arrives as `0`/`1`); `DateOfBirth`/`EntryDate` are kept as raw strings because their date format is supplier-defined. `Urn` is a `long`, and it cannot read a null. Each schema that this record reads requires `URN`. Each gives it the type `integer` with no `null`. So a file with an empty URN fails validation, and the service does not publish it. `PupilRecordSchemaTests` checks each shipped schema that this record reads. A window keeps the copy of a schema that an admin uploaded. Upload a changed schema to the window again. Unknown JSON fields are ignored. KS2 uses this record too: its schema reads its supplier columns under these names through `x-ingress.source`. Pupils are **not** in the database — they live in blob storage as one JSON file per school (see [Pupil Storage](blob-storage.md#pupil-storage)).

The JSON Schema marks several fields nullable, so the model is hardened for null: `Pincl` is `int?` (null / absent = inclusion flag not supplied, treated as **not included**), and every string property is guaranteed non-null via `NullToEmptyStringJsonConverter` (registered on the pupil `JsonSerializerOptions`; null → `""`) so downstream `StartsWith`/`Contains` search never NREs. `DateOfBirth`/`EntryDate` are stored raw but formatted to `dd/MM/yyyy` for display/CSV via `PupilDateFormatter.ToDisplayDate` (tolerates the schema's ISO `yyyy-MM-dd`, the sample's `yyyy-MM-dd HH:mm:ss.fffffff` timestamp, and the dev seed's `dd/MM/yyyy`; unparseable input is returned unchanged). **Inclusion is the `INCLUDED` stamp, never a code.** Ingress decides it once: from the slot's file of origin (16-19 included and non-included files), or else from the schema's `x-ingress.inclusion` rule (`field`, `included` codes, `descriptionField`, `descriptions`), which also writes `P_INCL_DESC`. A rule with no `included` codes (the 16-19 included file) gives the descriptions only, and the slot still decides inclusion. A schema's `x-ingress.codeDescriptions` gives the same kind of description for other fields. It is a list of rules, each with a `field`, a `descriptionField` and `descriptions`. Ingress (`CsvSchemaFileProcessor`, Infrastructure) writes both kinds with one method. The 16-19 results schemas use it for `R_INCL`, `R_INCL_EM` and `QUAL_KS4`. The KS4 June schema includes 401/403/414/421/431; the KS2 schema includes 201. `PupilRecord.IsIncluded` and `Post16PupilRecord.IsIncluded` read only the stamp, and so do the exercise tabs (`PupilInclusion.IsIncluded`). No reader knows a key stage's codes. The add-back code is a different thing: an add-back pupil has P_INCL 403 (`AnswerFieldMap.AddBackPincl`). The journey condition `pupil.isAddBack`, the rules engine fact `isAddBack` and the `ZendeskConsumer` "Reason for removal" value `add_back_removal` use it.

**Country** — EF entity in `Persistence/Entities/Country.cs`. Fields: `Id`, `Code` (ISO 3166-1 alpha-2, or ISO 3166-2 subdivision for UK home nations e.g. `GB-ENG`), `Name`, `OfficialName`, `Kind` (`CountryKind` enum: `Sovereign`, `HomeNation`, `CrownDependency`, `OverseasTerritory`). Seeded from the FCDO Geographical Names Index CSV (embedded resource in Persistence) plus hand-written entries for the four UK home nations and three Crown Dependencies (Isle of Man `IM`, Jersey `JE`, Guernsey `GG`). `GB` (United Kingdom) is deliberately excluded — the home nations replace it. `GB-ENG` is kept so the dataset can serve both "destination" and "country of origin" question flows.

**ContentBlock / ContentBlockVersion** — a named piece of CMS content with full version history. A change adds a version record. It does not update a version in place. (The old wiki entities were removed by the `DropWikiPagePlumbing` migration. CMS pages are `PageNode`, below.)

**PageNode / PageNodeVersion** — a CMS page and its versions (`PageNodeVersions`). Each version has a GUID `Id` and a `VersionId`, the next free number for the page when the version is added. (`PageNodeId`, `VersionId`) is unique. The version history, the edit screens and the published and draft labels show `VersionId` (`PageVersionNumbering`), so no two versions of a page show the same number, and a number never changes.
- Which version is live comes from the publish windows: the latest start that has opened and not closed wins, then the higher `VersionId` (`LiveVersionResolver`). `IsCurrent` caches the answer. The working draft is the highest-numbered version with no window.
- `SupersededById` is a foreign key to the version that replaced this one. The embedded image move sets it on each live, scheduled or draft version that it adds a new version for. A superseded version is never live, scheduled, current or the working draft, whatever either window says, and the history shows it as "Replaced". Publishing or scheduling it again clears the marker. Copy page and content export and import keep it (the bundle names the replacing version by `VersionId`).

**MediaAsset / MediaAssetVersion** — a media library image (`media_assets`) and its stored files (`media_asset_versions`, one row for each version, never changed after insert). The asset holds the file name, slug, default alt text, caption, credit, tags and `CurrentVersion`. A version holds the blob key, content type, size in pixels and bytes, the SHA-256 of the stored bytes and whether it animates. Uploads and replaces go through `IMediaUploadService`, which cleans the file first (`IMediaFileCleaner`). Replace adds a version. (`Id`, `CurrentVersion`) is a foreign key to the version rows, checked at the end of the transaction. The full reference, with serving, signed renditions, permissions, the reports and the staging format, is [media-library.md](../content/media-library.md).

**MediaFolder** — a folder of the media library (`media_folders`). It has a `Name` and a `ParentId` (null at the top of the library), and `MediaAsset.FolderId` names the folder that holds an image (null at the top). The database keeps the tree sound: a name is unique in each place, ignoring case (a stored `lower(name)` column and a unique index with nulls not distinct), a folder cannot be its own parent, a trigger refuses a move into a folder inside it, and both keys refuse to delete a folder that holds an image or a folder. `IMediaFolderService` checks the name and the move before it writes. A folder does not change an image's id or URL. See [media-library.md](../content/media-library.md#folders).

**MediaUsage** — one use of a media library image on one page version (`media_usages`). `PageNodeRepository` writes the rows in the same save as the page version, on every path that creates a version or changes its content: save draft, publish, copy, and content import. `MediaReferenceExtractor` (Application) finds the images in the content: a widget's `mediaId` prop, and an `<img>` with `data-media-id` or a `/media/{id}/` src in rich-text HTML. A wiki body is read as rich text. An image id that is not in the library is skipped, so a save never fails on it.
- Each row pins the image version that was current when the page version was saved. A historic page version shows that file.
- Replacing an image moves the pins of current page versions to the new file, in the same save. Current means live, scheduled or the working draft (`PageVersionStates`), and never a superseded version. Older versions keep their pins.
- The image page lists pages whose current version uses the image, and pages where only older versions do. Any usage blocks a delete.
- `IPageNodeRepository.RebuildMediaUsagesAsync` rebuilds every page version's rows from the content. It does not touch content block rows. It keeps existing pins, and a second run changes nothing.
- A page version row's (`PageNodeVersionId`, `PageNodeId`) is a foreign key to the page version and its page. (`AssetId`, `AssetVersion`) is a foreign key to the image version.
- A content block also has usages. A row belongs to a page version (with its page) or to a content block, never both (`ck_media_usages_owner`). `ContentBlockRepository` writes a block's rows in the same save as its value: a new block, an edit, a revert and content import. Only a `Content` block holds images, and its value is read as rich text. A block's rows always pin the current image version, because a block always shows the newest file. Replacing an image moves them too. The rows go when the block goes (cascade).
- The image page lists the content blocks that use the image, with a link to each block's editor. A block usage blocks a delete.
- A usage row does not hold a use's crop or size. `IMediaVariantService` reads them from the current content when the image page lists its "Crops and sizes". See [media-library.md](../content/media-library.md#crops-and-sizes).

- `IMediaDeletionService.DeleteUnusedAsync` deletes a listed set of unused images ("Delete unused images" on the library page). It deletes each one with the same usage check, skips an image that content uses now, and writes one `MediaUnusedDelete` audit row. Nothing else deletes an image: a content import never does.

**Image widget** — the `image` content widget shows a media library image on a content page. Its props are strings: `mediaId`, `alt`, `decorative` (`"true"` or `"false"`), `caption`, `credit`, `width` (`full`, `two-thirds`, `one-half` or `one-third`), `align` (empty, `left`, `right` or `centre`), `href`, `crop` (`x,y,width,height` as fractions), `aspect` (empty, `16:9`, `4:3`, `1:1` or `3:2`) and `focal` (`x,y` as fractions). The props never hold an image version.
- Save: `ImageWidgetValidator` (an `IWidgetPropsValidator`) checks the props when an editor saves the widget, through `PageNodeContentEditor.UpdateWidgetAsync`. The image must be in the library. Alt text is required unless the image is decorative, and a decorative image saves an empty alt. A link must pass `SafeLink`: http or https, a path that starts with one `/`, or `#`. When the check fails, nothing is saved and the editor shows the errors. Adding a widget, saving a draft, publishing and importing do not run the check.
- Render: `IMediaVersionResolver` (one per request) chooses the version. Live, draft and preview pages show the current version. A version opened from the version history shows the version pinned in `media_usages` for that page version, or the current one when there is no pin. A page loads all its images in one call before its widgets render. `ImageWidgetViewBuilder` makes the markup values: a `<figure>` with signed rendition URLs, a `srcset`, `sizes` from the GOV.UK grid, and `width` and `height` from the shape shown. An SVG or an animation uses its original file, with no `srcset`. Bad stored values are left out, so a page never fails to render.
- A missing image shows nothing on a public page. The editor and previews show a warning. An imported widget with no alt text (and not decorative) uses the image's library alt text.
- The alt text, then the caption, go into the page's search text.

**RequestState** — session state for an in-progress change request (`Application/Journey/RequestState.cs`). Holds the selected pupil, checking window, what-to-change, question answers, and question history. For Merge journeys, also holds `MatchedPupil` / `MatchedPupilId` / `MatchedPupilLabel` — the second record being merged. Stored in `ISession` via `SessionExtensions` (Web layer).

**Request statuses.** Two columns, one job each. `ChangeRequest.Status` is what the school
did (`InProgress`, `ReadyToSubmit`, `Submitted`, `Withdrawn`, `NotSubmitted`), written by the web
app (and the sweep's draft step). `ChangeRequest.ProcessingStatus` is where a submitted request is
on its way to a Zendesk ticket: null (undecided) → `Decided` (RulesConsumer, only from null) →
`TicketQueued` (close sweep for amendments; submit for results enquiries) → `TicketCreating` →
`TicketCreated` + `CrmId` (ZendeskConsumer, which claims only `TicketQueued`). `CrmId` is the only
record of which ticket exists. Never mark a request sent anywhere else.

**Results enquiry subject.** `ChangeRequest.EnquiryQan` and `EnquirySession` (nullable `text`) hold what a submitted results enquiry is about. Both are null on every other request. `EnquirySubject` (`Application/ResultsEnquiry/`) is the match key: the QAN and, for a held result, the session, trimmed and upper-cased. Two submitted enquiries for one student with equal subjects are duplicates. See [results-enquiry.md](../journeys/results-enquiry.md#duplicate-enquiries).

Session readiness for the journey requires only `SelectedWhatToChange` and `CheckingWindow` — the pupil is selected via in-journey `PupilSearch` pages and therefore need not be set before the journey begins.


**MailingList** — a named list that people join from a sign-up button (`Persistence/Entities/MailingList.cs`).
It has a stable, lower-case `Key` that pages refer to, so a rename never breaks a page. A list can be
**closed**: it keeps its members and its export, but nobody new can join. An admin can also **delete**
a list. A delete hides the list: it sets `DeletedAtUtc` and `DeletedBy`, and the list row stays in
the database. The delete removes the list's memberships, because they hold names and nothing sends to
a deleted list. The ledger records each removal with source `list-deleted`, which the statistics do
not count as a leave. A query filter on `MailingList` and on `ListSubscription` hides a
deleted list from every admin page, sign-up button and notification setting. The key stays taken, so
it cannot be used again. Code that must still see a deleted list says so with `IgnoreQueryFilters()`.
Two examples are the key check when a list is created, and the erasure of a person's data. The delete
writes an audit entry with the list name, key and member count, and never an address.

A `ListSubscription` also has a nullable `SourcePageNodeId`, the page the person joined from. It is not a foreign key and has no navigation, because pages are soft-deleted and the id must outlive the page. The service stores it only when the page offers the list (`IOpenSignupSourceCheck.OffersListAsync`), so a forged `from` value writes nothing. A person who is already a member keeps the first page. An import or an older membership has none. The member export has a last column, `Source page`. It holds the stored page's path with a leading slash. `MailingListAdminService` reads it with the page query filter off, so a deleted page still shows its path. The cell is blank when the membership has no source page or the page row no longer exists. Only the CSV has the column; the member table on the screen does not.

**PageFollowerList** — the name an admin gives to the followers of one page
(`Persistence/Entities/PageFollowerList.cs`, table `page_follower_lists`). The page id is the key.
A page with no row uses a default name, `Changes to <page title>`. The default is not stored.
Clearing the name deletes the row, and the page goes back to its default. Like `PageSubscription`,
the row has no navigation to `PageNode`. When a page row is deleted, its name row goes too.

**List names are unique.** No two lists that people can join share a name, so an editor can see
which list a sign-up widget feeds. `ListNames` (`Application/Notifications/ListNames.cs`) holds the
rules. Names are compared trimmed and without case. A name is taken when it equals one of these:

- the name of a mailing list that is not deleted,
- a name stored for any page's followers,
- the default name of another live page with no stored name, with or without its path.

When a page's default is taken, the page uses `Changes to <title> (/<path>)` instead. Two live pages
with one title both get their path. The check runs in the service (`ListNameQueries`), because the
names are in two tables. A unique index on `name_normalised` also stops two pages storing one name.
The rule applies when a mailing list is created or renamed. A mailing list saved with its name
unchanged is always kept, so lists that already share a name stay as they are until renamed.

## Features

**Landing page** (`LandingPageController` / `LandingPageService`):
- Shows every window that `ICheckingExerciseService.IsWindowShown` says schools see: started (first exercise's `StartDate`), and either an exercise's dates still run **or** a live exercise has a `VisibleUntil` ahead. That second half is the read-only period after the last exercise closes. KS4 June has one exercise, so without it the window vanished at the moment schools lost their actions. The admin sets the period with the exercise's **Visible until**; blank means the window goes at its last end date. The repository (`GetStartedWindowsAsync`) filters only on the start; the service decides the end. `StatusOf` (admin summary) uses the same rule.
- A window past its pupil-data end date shows the "has closed … You can still view and download" banner above its card. There is no separate closed-windows table.
- **A window with no live exercise is hidden completely** — no card and no "no data" or "not for your school" message, because it is not set up yet. `LandingPageService` decides this, not the repository.
- `HasPupilData` means the school has a file in **any** live exercise (`ICheckingDataReader.HasSchoolDataAsync`: the merged file, or any dataset file of the current release). "Your school has no … data" shows only for a live window where every live exercise lacks this school's file.
- Each shown window with data for the school is a DfE card with a Continue button.

**Check Your Pupil Data** (`CheckYourPupilDataController` / `CheckYourPupilDataService`):
- The "what would you like to do?" options come from `INextStepsService.GetAvailableSteps(window.Exercises)` — whatever the **open checking exercises** offer, never a window-type test. `PupilData` → `RequestChange` + `Confirm` (they appear and disappear together); `ResultsEnquiry` → `ResultsEnquiry`. Adding an exercise type means adding a row to `NextStepsService.StepsByExercise`, not a new branch. The POST re-derives the same list and rejects anything outside it, so a hand-crafted post cannot start a journey for a shut exercise.
- The submission confirmation pages use `INextStepsService.GetConfirmationPageSteps(window.Exercises)` — the same open exercises minus `Confirm` and `SignOut`. They offer the amendment and the enquiry actions, not the data-confirmation journey; the words come from `NextStepLabels` as on this page.
- Three form states: **many** options → radios (Confirm last, after the `or` divider); **one** → a single button, never a one-item radio group; **none** → no form at all, and a line saying the window is closed for changes. The form sits between the "Download all" link and the tables. The tables, search and downloads always render — a closed exercise removes actions, never content.
- The deadline sentence uses `EndDateFor(exercises, PupilData)`, never the outer window's `EndDate` (months later on a multi-exercise window). It flips to past tense from `IsOpen(exercises, PupilData)`. `NextStepLabels` (Web) holds the on-screen wording.
- The controller holds **no `TimeProvider`** — every "is it open" question goes through `ICheckingExerciseService`.
- Displays paged, searchable pupil lists for a given checking window and school (by `laestab`).
- `CheckYourPupilDataRepository` loads the school's pupil JSON (cached) and filters/searches/sorts/pages **in memory** — sorted by surname/firstname. **The pupil search boxes share one rule, `PupilSearchTerms`** (parse the query once with `Parse`, then `Matches` per row): the query splits on spaces, tabs and commas, and each word must match the start of a word in some field (words start after a space, tab, hyphen or apostrophe), ignoring case, in any order ("John Smith", "Smith, John"; "ohn" finds nothing). Identifiers match from their start too ("A860" finds a UPN, "8604" does not). The journey autocomplete checks names, UPN/ULN, CYPMD ID and displayed DOB; the pupil tabs check names; the results table checks names, CYPMD ID and subject; the schema-driven tabs check the schema's `searchable` columns. Only the Add-pupil duplicate check (fuzzy on purpose, not a search box) does not use it.
- Pupils are split into included (`IsIncluded`, the `INCLUDED` stamp) and non-included (all others) tabs. A second stamp, `INCLUDABLE`, says who a school may ask to include; only the Include journey reads it.
- **Every CSV file a school downloads goes through `PupilCsvGenerator.Generate`.** It puts an
  apostrophe before a heading or a value that starts with a formula character. A spreadsheet then
  shows the text with its apostrophe and does not calculate it (OWASP CSV injection). The
  rule is `SpreadsheetFormula.Neutralise` (`Application/Common`). The characters are `=`, `+`,
  `-`, `@`, tab, carriage return, line feed, and the full-width forms of `=`, `+`, `-` and `@`.
  These supplier forms stay as they are: a signed number (`-1.00`, `-1.5E-07`), a signed number
  with a `%` sign (`-5%`), a signed number with a bracketed interval (`-1.10 (-2.35 to 0.15)`),
  and a lone `+` or `-`.
- **The tabs can be exercise-driven.** `IExerciseTabBuilder` (Application) returns one
  tab per *visible* exercise — enabled, within `VisibleFrom`/`VisibleUntil` (exclusive at the end),
  and every exercise has a `TabName`. When no exercise is visible the list is empty and the page
  renders the inclusion tabs above. That fallback is still live code in the `else` branch of
  `Index.cshtml`; removing it is a separate decision.
- **The schema decides the layout, not the tab name or the kind.** `IExerciseDisplayService`
  (Application) parses each uploaded schema's `x-display` / `x-csv` / `x-ingress` and returns
  view-ready records: `x-display.layout: "vertical"` pivots one record per school to label/value
  rows, and anything else is a searched, paged table. A mix of layouts on one exercise renders as a
  table and logs a warning. An exercise with no published dataset shows an empty tab ("There is no
  data available for this exercise"). If `ExerciseTabBuilder` cannot read a published dataset's
  schema, it throws `InvalidOperationException` with the exercise id and dataset id, and the request
  goes to the error page. Validation read the schema, so the page never shows the school's file
  without it. A school cannot download the raw JSON of an exercise.
  A tab lists its datasets by the schema's `x-display.selectorOrder`, lowest first. A schema with
  none comes last, and ties keep the order the files were published. A schema with
  `x-download.columnVariant` exports only the fields that have a column letter under that key.
  All of this lives in Application — the controller reads session, calls the service, returns the
  view. Do not move it back into Web.
- **A summary list can show its fields in groups, on one page.** A schema's `x-display.groups`
  (`[{key, title}]`, in show order) and each property's `x-display.group` split the one record
  into sections. Each section has an `h3` heading (below the dataset's `h2`) and its own summary
  list. Fields with no group can come first, and show above the first heading with no heading of
  their own (KS2 shows LAESTAB and URN this way). A group with no field in that file is left out.
  The schema shows ungrouped, in one list, when a field names a group the schema does not declare,
  or a field with no group comes after a grouped field. Then a typo cannot hide a field.
- **A group can show its fields in sub-groups, one level deeper.** A group entry may declare
  `subgroups` (`[{key, title}]`, in show order); a key is scoped to its group, so two groups may
  reuse a key. A property under such a group names its sub-group with `x-display.subgroup`. The
  group shows one `h4` per sub-group (below the group's `h3`), and each sub-group shows its own
  list. A sub-group with no field in that file is left out. The schema shows ungrouped, in one
  list, when a field names a sub-group its group does not declare, a field under a sub-grouped
  group names no sub-group, or a field names a sub-group without a group. Then a typo cannot hide
  a field or leave an empty sub-heading.
  `ShippedSchemaGroupTests` checks the shipped schemas. The KS2 summary schemas and the KS4
  Autumn summary schema declare one-level groups. The four 16-19 summary schemas declare groups
  with sub-groups, in the heading and sub-heading order of the 1618 Summary Data specification.
- **A school sees only the fields of its own summary CSV.** A field of the KS4 autumn
  summary schema lists the summary CSVs it is in with `x-summary-csv` (a list of summary CSV
  keys), and each list contains `state`. A field with no list is in every summary CSV. The four
  summary CSVs are `state` (every field, the superset), `independent`, `fe-college` and
  `non-maintained-special`. `SummaryCsv.For` picks the school's
  summary CSV from the sign-in `organisation_type_id` claim: GIAS 1, 2, 3, 5, 6, 7, 12, 28, 33,
  34, 35, 36, 40, 41 and 44 give `state`; 10 and 11 give `independent`; 18 gives `fe-college`;
  8 gives `non-maintained-special`. Any other, missing or non-numeric id gives
  `SummaryCsv.None`, and the school sees no field: an unknown type fails closed. An impersonated
  establishment has no type in its session, so an admin chooses the report type on the
  impersonation form. `ExerciseDisplayService.BuildVertical` filters the fields and the download
  once, so the tab and the CSV always agree. The filter runs only when the schema declares at
  least one `x-summary-csv`; a schema without one keeps every field for every key, so a KS2 or
  16-19 summary does not change. A group
  whose fields all leave the summary CSV is left out, as for a field missing from the file.
- `ExerciseDisplayService.DatasetFor` resolves which dataset a row belongs to by `DATASET`, then
  then `INCLUDED`, then best field match — and **refuses to guess on a tie**. Picking
  the first would show a school another dataset's records; a test pins the refusal. It names no
  supplier column: a row is placed by the fields it fills.
- **A table sorts its rows by its visible columns, in the schema's display order**
  (`ExerciseDisplayService.BuildTable`), so the page and its CSV download share one order and the
  code names no field.
- **`ExerciseLayout.InclusionTabs` splits one exercise into two tabs**, "{TabName} included" and
  "{TabName} not included", by `PupilInclusion.IsIncluded` (the `INCLUDED` stamp only). It is
  for pupil data whose one supplier file carries each pupil's own code (KS4); Post16 stays `Table`. KS2's file carries the code
  too, but schools see one Pupils tab and one CSV, so KS2 is `Table`: the code still stamps `INCLUDED`, which is what limits
  removal to included pupils. A KS4 June pupil-data exercise created by the wizard starts with it
  (`WindowExercises.DefaultLayout`); every other kind starts as `Table`. `ExerciseTab.Key` identifies a tab (not the exercise id), and
  the page's `tab` query value keeps a search or page change on the tab it was made on.
- An exercise with no data for this school **still draws its tab**, saying there is nothing. A
  vanishing tab tells a school nothing; an empty one says the exercise exists and holds nothing yet.

**Journey / Change Request** (`JourneyController`):
- Multi-step question flow for submitting a pupil data change request.
- Session state (`RequestState`) tracks answers, page history, selected pupil(s), and reference number.
- Pupil selection is an in-journey `PupilSearch` page (the first page of every flow config). `WhatToChangeController` (through `IChangeTypeSelectionService.StartJourneyAsync`) redirects to `Journey.Page(firstPageId)` after saving the window and `WhatToChange` to session. The journey's `IsSessionReady` check requires only those two fields.
- **What to change offers a change only when its flow file exists** (`IQuestionFlowService.GetPupilDataChangesAsync`: Merge, Include, Remove, Add, in that order, each only when `{WhatToChange}_{CheckingWindowType}.json` exists). The view renders `WhatToChangeViewModel.AvailableChanges` and names no change or window type; the POST refuses any change outside the same list. To give a window type a journey, add its flow file. There are no window-type lists. 16-19 offers Include: `Include_Post16.json`, whose search uses `pupilFilter: "Includable"` (the `INCLUDABLE` stamp — the non-included file plus the included file's P_INCL 502 students). Every 16-19 include goes to Scrutiny: the `Inclusion` rules name KS4 codes only. KS4 Autumn offers Merge. `Merge_KS4Autumn.json` is a copy of the KS4 June file: the first record must be `Included`, the second may be `All` but not the first. Both pages find a pupil by name, CYPMD ID, UPN or date of birth. Every merge goes to Scrutiny (`MRG-DEF`, no window-type condition). KS4 Autumn offers Add. `Add_KS4Autumn.json` is a copy of the KS4 June file. The Add journey's duplicate-check page offers Include this pupil and Switch to include only when the window type has an Include flow (`DuplicateCheckViewModel.IncludeJourneyAvailable`, from the same list). KS4 Autumn offers Include. `Include_KS4Autumn.json` is a copy of the KS4 June file. Its search finds only the not-included pupils whose `P_INCL` the KS4 Autumn schema's `x-ingress.includable` rule names. The `Inclusion` rules decide each code as on KS4 June: auto accept, auto reject or scrutiny (`INC-ACC`, `INC-REJ`, `INC-DEF`, no window-type condition). Every Add goes to Scrutiny (`ADD-DEF`, no window-type condition).
- **What to change is skipped when the window type offers one change type**. The GET selects it and redirects to the first page. The journey's first-page Back links use `WhatToChangeController.Back`, which goes to Check your pupil data in that case. See `docs/technical/journeys/ks2-journeys.md`, decision 9.
- On submission, `IRequestService.ConfirmRequestAsync` builds the `RequestDocument` (including an optional `MatchedPupil` for Merge) and saves it to blob storage (container named by `windowId`, blob `request_{referenceNumber}.json`). The close sweep sends this saved copy.
- The Summary page shows "First record to merge" / "Second record to merge" rows (with Change links to the respective `PupilSearchPage`) when `MatchedPupil` is set; otherwise shows the standard "Pupil name" row.

## Application Services

**`IQuestionFlowService`** — config and navigation
Owns the `QuestionFlowConfig` loaded from the shipped flow files and all logic that operates on its structure: fetch a page, determine the next page from answers, guard whether navigation to a page is valid (`GetNavigationGuard`), build a CMS content key. All methods take a `QuestionFlowConfig` as a parameter.

**`IChangeTypeSelectionService`** — the change type choice
Gets the pupil-data change types a window type offers (`GetChoiceAsync`; `OnlyChange` when there is one; throws when there is none) and starts the journey for one (`StartJourneyAsync`): refuses a change type the window type does not offer, records the change type and window on the `RequestState`, clears the previous request's state when the change type has a flow config, and sends `ChangeTypeSelectedEvent`. It returns a `JourneyStart`. The controller saves the session and clears the edit modes when the start is recorded.

**`IJourneyValidationService`** — in-journey input validation and reference generation
Stateless rules applied while the user moves through the journey: check whether a question is answered (`IsAnswered`), validate a question answer, validate a file upload against the page limit, enforce a page's `requireAtLeastOne` rule (`ValidateRequireAtLeastOne` → `RequireAtLeastOneResult`), generate a reference number. Does not touch config or session state.

**`IOptionVisibilityService`** — conditional radio option filtering
`GetVisibleOptions(question, ctx)` returns the subset of a question's options that should be shown for the given `JourneyConditionContext`. It evaluates each option's `visibleWhen` with `JourneyConditionEvaluator`: each entry is a fact test on a registered `IJourneyCondition`, an answer test, or an any-of test (`JourneyConditionRef`), and an undecided entry hides the option (fail closed). `IQuestionOptionalityService` uses the same evaluator for `optionalWhen` and `requireAtLeastOneWhen`. See [Conditions](../journeys/question-flows.md#conditions-visiblewhen-optionalwhen-requireatleastonewhen).

**`IRequestService`** — change request lifecycle
Two operations: `ConfirmRequestAsync` resolves the flow config, builds a `RequestDocument` (written to blob or queued), upserts a `ChangeRequest` DB row, and persists the full `RequestState` (stamped with `SubmittedByEmail`/`SubmittedAt`) to the requests blob so the read-only view can rebuild the summary without the `RequestDocument`. `SaveDraftAsync` writes the `RequestState` to the same requests blob and upserts the row with the draft status. Both use `IRequestStateBlobClient`. `FindDuplicateResultsEnquiryAsync` returns the reference of a matching submitted results enquiry, or null. It matches the signed-in school, the journey's student and an `EnquirySubject`.

**`ISubmittedRequestService`** — read-only view of a submitted request
`GetAsync(windowId, referenceNumber)` loads the persisted `RequestState` via `IRequestStateBlobClient.GetAsync` plus its `QuestionFlowConfig` and projects a `SubmittedRequestView` (Q&A rows, evidence files, merge displays, and the "Submitted by" email/when/reference). It never reads the `RequestDocument` (saved at submit as `request_{ref}.json` for the close sweep). Served by `SubmittedRequestController` → `Views/SubmittedRequest/View.cshtml` (the "View" link on the Amendment Requests submitted-requests grid).

**`ISampleSchoolService`** — the sample data schools of a window
Lists, finds, checks, adds and removes the schools of a window that see sample data.
`SampleSchoolInput.Check` accepts a LAESTAB as `933/4290` or `9334290`, and a 6-digit URN. An add
returns `AlreadyListed` when the window lists the LAESTAB already.

**`ICheckingExerciseService`** — is this checking exercise open?
The only place in the solution that compares a checking exercise's dates against the clock. `IsOpen(exercises, type)`, `OpenCheckingExercises(exercises)` (in tab order, `ExerciseOrder.InTabOrder`) and `EndDateFor(exercises, type)` all read the `IReadOnlyList<CheckingExerciseDto>` they are given. It takes the list, not a window DTO, because two unrelated classes are named `CheckingWindowDto` (LandingPage and WindowManagement) and the second carries its own `IsOpen` property. Time comes from an injected `TimeProvider` (`GetLocalNow()`) and is never accepted from a caller. **Fails closed:** no row for that type, or an empty list, means closed — but closed means "no actions", never "no content", so an empty `OpenCheckingExercises` must not hide a card or a page. No branch in the service may depend on `CheckingWindowType`. `IsWindowShown(exercises)` decides whether schools see a window at all (see **Landing page**). Both window read paths carry the list: `LandingPageRepository.GetStartedWindowsAsync` and `CheckYourPupilDataRepository.GetCheckingWindowAsync` project `Exercises` onto the LandingPage `CheckingWindowDto`; `WindowRepository` already did for the WindowManagement one.

**Journey entry points are gated on the exercise.** Every way into a journey asks `IsOpen` before doing anything: `JourneyController.IsSessionReady` (which every journey action already ran), `WhatToChangeController` and `ConfirmCorrectController` on `PupilData`, `ResultIssueController` on `ResultsEnquiry`, and `CheckYourPupilDataController`'s next-steps POST via `INextStepsService`. `AmendmentRequestsController.Edit` blocks resuming a draft whose exercise has closed — the decision is block the resume, not the submit, so nobody edits a request that could never be sent.

The journey's exercise is **derived** from `RequestState.SelectedWhatToChange` through `WhatToChangeCheckingExerciseMap.CheckingExerciseFor` (`Application/WindowManagement/`, because it maps every `WhatToChange` member, not just the enquiry one; returns `CheckingExerciseType`), never stored on the session — a stored copy can disagree with the journey's own change type. A new exercise type is therefore gated by adding a row to that map, without touching `IsSessionReady`.

**No gated path returns 404.** Rejections redirect to Check your pupil data and `ClosedExerciseGuard` (Web, beside `NextStepLabels`) stashes the message that `_ClosedExerciseBanner.cshtml` renders there. `MessageFor` has **no default case**, same rule as `CheckingExerciseBlobPaths`; `ClosedExerciseGuardTests` pins that every `CheckingExerciseType` has its own wording, so a new type cannot reach a user with a throw.

**Amendment Requests deadlines are per exercise.** `AmendmentRequestsResult.Deadlines` carries one `ExerciseDeadlineDto` per exercise in tab order, each with its own `EndDate` and its own `IsOpen` from `ICheckingExerciseService`. There is no `WindowEndDate` — the outer window's end is the union of its exercises, so on a 16-19 window it is the results-enquiry close months after pupil data shuts, and reading it told a school it still had time to amend. The page prints one sentence per exercise and the Requests tab lists only the open ones. **The grid itself stays unsplit** — both populations share one table, one set of checkboxes and one bulk submit; only the deadline is per exercise. The bulk-submit confirmation banner is the exception that reads a single exercise: it offers *another amendment*, so it quotes `EndDateFor(..., PupilData)` and is dropped entirely (`WindowCloseLabel` null) on a window with no pupil-data exercise.

**A journey's config key does not name the exercise.** It stays `{WhatToChange}_{CheckingWindowType}.json`. The trigger to add the exercise as a third axis, and everything that must move with it, is recorded in [ADR 0005](../../adrs/0005-checking-exercises-inside-a-window.md). Do not re-run that decision from scratch.

**`ICloseExerciseService`** — close one checking exercise
`CloseAsync(windowId, exercise)` sends that exercise's decided amendments (`ProcessingStatus = Decided`)
to the Zendesk queue from the `RequestDocument` saved at submit, sets them `TicketQueued`, reports
undecided ones as waiting, and cancels its `InProgress`/`ReadyToSubmit` drafts;
`PreviewAsync` returns the same counts without writing, for the confirmation page. Replaces
`AdminRequestsService.ProcessCloseWindowEvent`, which swept **every open window at once** and so
could not be driven from a per-window page — `AdminRequestsService` is now only the requests-list
reader it is named for.

**`IZendeskTicketLinks`** — link from an admin page to a Zendesk ticket
`TicketUrl(crmId)` gives `https://{Subdomain}.{Domain}.com/agent/tickets/{CrmId}` from
`ZendeskSettings`. It gives null when the CrmId is not a ticket id, when `Zendesk:UseFake` is true
(or not set), or when the host settings are not set. `AdminRequestsService` puts the address on each
`AdminRequestRow` and on `AdminRequestDetails`. A page shows a link only when the address is not null.

**`IAdminRequestsService` request details** — one request for an admin
`GetDetailsAsync(windowId, reference)` returns `AdminRequestDetails`: the `ChangeRequest` fields, the
decision and its trace, the Zendesk link, and the `RequestDocument` from blob storage. The repository
finds the row by the window id and the reference together, so a reference from another window
returns null. The service reads the stored trace JSON and adds a `DecisionExplanation` from
`DecisionExplainer`: a summary, a verdict and plain reasons for each rule, and the full trace lines.
It also adds a `DecisionNarrative` from `DecisionNarrator`: "This went to {outcome}
because…" in plain English, with the question titles and answer labels from the request document.
The explanation and the narrative are null when the stored trace cannot be read. The narrative is
also null when the request has no outcome. The document is null when its blob
does not exist. `GetRequestDocumentJsonAsync` returns
the document as indented JSON. `GetEvidenceAsync` returns one evidence file under its original name,
but only when the request document lists that stored file name. The details page
(`admin/windows/{windowId}/requests/{reference}`) and its JSON and evidence routes are gated on
`ManageWindow`, are `no-store`, and log each JSON or evidence access by id.

Rules the move settled:

- **Scoped to one window AND one exercise row.** Rows match on `ChangeRequest.CheckingExerciseId`
  against the exercise id the admin pressed Close on (a window may hold several releases of one kind). A row with a **null** stamp
  matches nothing and is deliberately left alone — the FK is `onDelete: SetNull`, so such a row was
  orphaned or belongs to a window that never ran the mapped exercise. It stays
  `Submitted` and `Decided` and visible on the Requests page rather than being sent under a guess.
- **It ignores the exercise's dates.** There is no `TimeProvider` and no date predicate: an admin
  may close an exercise whose end date has not passed. The date rules live in the controllers
  around it: Close is offered only while the exercise is open, Send requests only once it has closed.
- **Amendments only.** A results enquiry is queued at submit (`TicketQueued`), and a ConfirmCorrect
  declaration never goes to Zendesk, so the `Decided` filter leaves both out. Add requests are swept
  like any amendment, because they go through the Rules Engine (`AddPupil` outcome).

Driven by `CloseExerciseController` (`admin/windows/{id}/exercises/{exerciseId}/close`, GET confirm
then POST), offered only while that exercise is open (it first ends the exercise early
through `IExerciseEarlyClosureService`, then sweeps). Once it has closed, the summary offers
`SendExerciseRequestsController` (`.../exercises/{exerciseId}/send-requests`) instead. The old disabled "Process Close Window" button on the Amendment
Requests page is removed.

**The service also runs the sweep by itself.** `ExerciseHandOverJob` (Web) runs
`IAutomaticExerciseHandOver` every five minutes. It sweeps each exercise from two hours after its
end date, for 24 hours. The buttons above are for an admin who wants the sweep sooner, or again.
Early close, automatic hand-over and their settings are in
[exercise-close-and-hand-over.md](exercise-close-and-hand-over.md).

**`ICheckYourPupilDataService`** — pupil data queries (partial)
`GetPupilSuggestionsAsync(windowId, query, PupilFilter filter, Guid? excludeId, bool requireResults, PupilSearchField searchField, PupilSuggestionStyle style)` returns up to 10 `PupilSuggestionDto(Id, Label)` records. `PupilFilter.Included` restricts to pupils stamped `INCLUDED`; `PupilFilter.All` returns all pupils for the school; `PupilFilter.Includable` restricts to pupils stamped `INCLUDABLE` and `PupilFilter.NotIncludable` to the rest. `excludeId` removes a specific pupil from results (used by the match-pupil page to prevent selecting the primary pupil again). `requireResults` restricts the search to students in `IResultsClient.GetCypmdIdsWithResultsAsync` (the same cached school results file the enquiry itself reads), and is passed down to `SearchPupilsAsync` as a CYPMD id allow-list so it applies **before** the ten-suggestion cap — filtering afterwards would drop the one student who holds results whenever ten who do not sort ahead of them. `style` chooses the layout of the text of each row: a results enquiry page asks for `PupilSuggestionStyle.ResultsEnquiry`, and it does not change which pupils return. Served by `PupilSuggestionsController` at `GET /pupils/suggestions`. The `WhatToChange?`-based overload no longer exists — callers must pass an explicit `PupilFilter`.

**`ICountryService`** — country/autocomplete lookup
`SearchAsync(query)` returns up to 10 `CountrySuggestionDto(Code, Name)` records matching the query against `Country.Name` (case-insensitive `ILike`). Used by `CountryController.Suggestions` to serve the `Autocomplete` question type. The underlying `Countries` table is seeded from the FCDO Geographical Names Index and is not checking-window-specific.


**`IDeliveryStatusReconciler`** — delivery status on the email log (`Persistence/Notifications/DeliveryStatusReconciler.cs`)
Each `email_log_entries` row has a nullable `delivery_status` and `delivery_status_at_utc`. They hold what GOV.UK Notify reported: `delivered`, `permanent-failure`, `temporary-failure`, `technical-failure`, or `unknown-after-retention`. Page-change emails get the value from the send's own status loop. Every other sent email is looked up by its Notify message id, at most 50 per run, oldest first. A row is written once, only while the column is null. This information is for display only. It never suppresses an address and never re-queues a message. The email log shows it as the Delivery column.

**`INotifyAcceptedLookup`** — a page-change email that may already have gone (`Infrastructure/Notify/NotifyAcceptedLookup.cs`)
The worker job `NotificationOutboxJob` sends the emails of every send kind. The job does the steps that all kinds share: the suppression check, the claim renewal, the send and the handling of the result. One `INotificationEmailComposer` for each kind builds the email: which rows to skip, which links to mint and which words to fill in. A row whose kind has no composer becomes Failed with the error `Unknown send kind`, and nothing is sent. The send kinds are `PageChanged`, `ListWelcome`, `DailyDigest` and `WeeklyDigest`. A list welcome is queued in the same save as the membership it welcomes: `SubscriptionService.JoinListAsync` (a signed-in join) and `OpenSignupService.ConfirmAsync` (a confirmed anonymous sign-up) stage one send, one recipient row and one `NotificationSend` audit entry when they create the membership. If the save loses a duplicate-join race, the welcome rolls back with the membership, so each membership has at most one welcome. Nothing is queued for a member who is already on the list, for a sign-in merge, for an admin action, for a suppressed or unconfirmed address, or when no enabled `ListJoined` rule has a published template. The send records the list in `mailing_list_id` and the rule in `rule_key`. `ListWelcomeEmailComposer` mints the leave-list link (and a preferences link for a person with no DfE Sign-in account) and fills in the list name and the names on the membership. For a list welcome, the job checks that the address still belongs to the list. If it does not, the row becomes Skipped with the reason `Unsubscribed`. If the list was deleted, the reason is `ListRemoved`. A digest send has one recipient row for each address. `DailyDigestEmailComposer` and `WeeklyDigestEmailComposer` read the `notification_digest_items` of that row at send time, keep the pages that are not deleted and have a live version, and build `{{DigestItems}}` with `DigestItemsMarkdown`. The email carries a `UnsubscribeAllPages` link, which removes the page follows and keeps the mailing lists, and a manage link: `/notifications` for a signed-in person, a preferences link for anyone else. If no page is left (all were unfollowed, deleted or unpublished after the digest was gathered), the row becomes Skipped with the reason `NothingToSend`. If a page link fails the link check, the row becomes Failed and nothing is sent. For a page-change row, the job checks that the address still follows the page. Any confirmed subscriber row for the address counts. If no row follows the page, the row becomes Skipped with the reason `Unsubscribed`, and nothing is sent. Every email of a send carries the send id as its GOV.UK Notify client reference, on every attempt. A send has one row for each address. A timeout, a network error or a 5xx does not say whether Notify accepted the email. After one of these, the row waits and stores the reference in `notification_send_recipients.unconfirmed_client_reference`. Before the next attempt, the job asks Notify for the emails with that reference and looks for the row's address. A message with a technical failure does not count. If Notify has the email, the row becomes Sent with Notify's message id, and nothing is sent again. The links in that email stay live. The email log row of the failed attempt becomes Sent, with the message id. The delivery status reconciler then records the delivery status. If Notify does not have the email, the job sends it. If Notify cannot answer for the whole reference, the row waits again and nothing is sent. Only a sent row clears the stored reference. A 4xx means Notify refused the email, so the next attempt sends without a lookup. Erasing a subscriber skips their waiting rows, and leaves a row that a worker holds inside its lease to that worker. When the worker records the result, the outbox deletes the email log rows for the erased address, unless the address has a subscriber again. The settle pass at the start of each drain skips a row with no subscriber as `Erased`: a waiting row at once, and a row in progress after its lease. The send can then complete.

A subscriber can ask for one summary email each day or each week, instead of an email for each page change. `DigestCadence` holds the three values: `Immediate`, `Daily` and `Weekly`. `DigestSchedule` says when a summary is due. It is a pure function: the caller passes the current instant. The system settings `Notifications:DigestHour` (0 to 23, default 8) and `Notifications:DigestWeekday` (1 is Monday to 7 is Sunday, default 1) hold the schedule as Europe/London wall-clock time. `DigestSchedule.MostRecentDue` returns the latest due instant at or before now, so a worker that was down catches up. The London date of that instant is the period date. A value out of range uses the default. A London hour that does not exist, on the day the clocks go forward, moves one hour later. A London hour that happens twice, on the day the clocks go back, uses the first.

A person whose cadence is `Daily` or `Weekly` is not emailed when a page changes. `NotificationOutbox.EnqueuePageChangeAsync` still writes a recipient row for every address, so the send, its recipient count and its drift check keep their meaning. The row of a held person has the status `Skipped` and the skip reason `HeldForDigest`, and the send also writes one `NotificationDigestItem` for that person (table `notification_digest_items`). When two rows share an address, the row that `AudienceDedupe` keeps decides. The item has a foreign key with cascade to the page-change send, to the person's `PageSubscription` and, once a summary has been built, to the summary's recipient row (`digest_recipient_id`, empty until then). A person can follow a page once, so the unique index on the subscription and the send holds each person at most once. A pending item goes with the follow. Unfollowing, every unsubscribe link, stop all emails, the erasure of an address and the sign-in merge need no extra step. A merge moves the item of a dropped duplicate follow to the follow that stays, unless that follow already holds the same send. A send is not finished while one of its items has no summary: `CompleteSendIfDrainedAsync` and the erasure settle step wait for it. The send history and the statistics page count such an item as waiting (`NotificationSendCounts.HeldWaiting`), so the send is not `Finished` and an admin can stop it. Stopping a send deletes its items that have no summary and changes the reason of their rows to `SendCancelled`. One statement deletes the items first and marks only the rows of the items it deleted. An item that a gather takes at the same moment stays, and its row keeps `HeldForDigest`. An item that a summary already holds stays. The table `notification_digest_runs` holds one row for each cadence and London date, with a unique index, so a summary run happens once.

`NotificationDigestJob` in the worker calls `INotificationDigestGatherer.RunAsync` every 5 minutes. It only queues rows. The outbox job sends them. For each cadence the gatherer computes the due instant with `DigestSchedule` from the two settings, and then works in one transaction. It takes a transaction advisory lock for the cadence, loads the held items, locks the subscriber rows of those items, inserts the `notification_digest_runs` row for the cadence and period date, resolves the live version of the `digest-daily` or `digest-weekly` template from the publish windows, writes one `NotificationSend`, and points the items at its recipient rows. The send has the kind `DailyDigest` or `WeeklyDigest`, no rule key and no page. Its subject is the subject of the template version that it uses. It has one `Pending` recipient row for each address, chosen with `AudienceDedupe` from the subscribers that the lock returned. A subscriber erased after the items were read is not returned, so the summary leaves that subscriber out and another row on the same address can take its place. Every item of an address, from every follow on that address, has its `DigestRecipientId` set to that row. The daily run takes the items of every person who is not on `Weekly`, so the items of a person who changed to `Immediate` still go out. The weekly run takes the items of people on `Weekly`. The gather reads the cadence when it runs, so a person who changes between `Daily` and `Weekly` while a change waits gets that change in the summary of the new cadence. A run with no items is still recorded and writes no send, even when no version of the template is live. A period is done when a run exists for that period or for a later period of the cadence. A second pass, or a second replica, finds the run row or meets its unique index and writes nothing. A change of the weekday or the hour can move the most recent due instant to before the last run. That period counts as done, so the change never sends an extra summary. The next summary goes out at the next due instant of the new schedule. When items wait and no version of the template is live, the run writes nothing, logs a warning and tries again on the next pass, so the items wait. Items of a stopped send are ignored. Each cadence runs on its own: when one cadence throws, its transaction rolls back, `RunAsync` returns the status `Failed` for it, and the other cadence still runs. The job logs the failure as an error, and the next pass tries again. After both cadences, once for each pass, the gatherer sets `CompletedAtUtc` on a page-change send that holds changes for summaries when none of its rows is `Pending` or `Sending` and none of its items waits. This also finishes a send whose items were all deleted because people unfollowed or were erased. The partial index `ix_notification_sends_open` holds only the sends that are not completed and not stopped, so this step reads few rows. The gather reads all the held items of a cadence in one query. Only page announcements add items, so the number stays small.

The job waits between passes with `Task.Delay`. It waits 1 second when it has work, 30 seconds when it is idle and 5 seconds when the send rate limit holds it back. The constants `BusyInterval`, `IdleInterval` and `ThrottledInterval` are in `NotificationOutboxJob` (`RulesEngineWorker/Maintenance/NotificationOutboxJob.cs`). One interval that an administrator sets cannot send fast when the job is busy and also poll less when the job is idle. For this reason, the job has no interval setting.

The outbox survives a GOV.UK Notify outage and a refused key. It does not fail a row because Notify is unavailable.

- **Unavailable.** A 5xx, a 429, a timeout or a network error means Notify is unavailable. A failed lookup means the same. The row does not spend an attempt. It goes back to Pending and waits. The wait is the time since its first such failure, from 1 minute up to 30 minutes, so the wait doubles. `notification_send_recipients.first_failed_at_utc` records that first failure. A row that a worker took back after its lease records the old claim time there, because that attempt may have gone.
- **Time budget.** A row may wait 72 hours from its first failure. After that, the next failure parks it as Failed, and it keeps its reference. A row that has a reference and is past its budget is not sent again. The job asks Notify for it once more. If Notify has it, the row becomes Sent. If not, the row becomes Failed. GOV.UK Notify keeps an email for 7 days. The budget ends before that, so a "not found" from Notify is still true when a row resumes.
- **Pause.** Three unavailable answers in a row, in one pass, pause the outbox for 5 minutes. Three is enough to tell an outage from a fault on one message. It is also all that an outage costs: three calls for each worker in each pause. The pass stops, and the rows it did not start go back to Pending with no attempt spent. A sent email resets the count. A lookup that cannot run because there is no key does not count, because that is not an outage.
- **Refused key.** A 403 or an auth failure, on a send or on a lookup, holds the outbox for 15 minutes and logs an error. No row is failed. The row and the rest of the batch go back to Pending with no attempt spent. The first pass after the hold tries again. If the key is still refused, that pass stops after one call.
- **Where the pause is.** `notify_service_settings.outbox_paused_until_utc` holds the end of the pause, so both workers see it. A drain claims nothing before that time. It still settles stopped sends. A new pause can make the pause longer, never shorter. The pause is not an admin setting and is not audited.
- **Attempt ceiling.** An attempt is spent only when a worker stops while it holds a row, or when the job fails on a row for a reason of its own. The claim that takes a row past 5 attempts reports `AtCeiling`. The job then asks Notify for the email and never sends it again. If Notify has it, the row becomes Sent. If not, it becomes Failed and keeps the reference, so a retry asks Notify again. If Notify cannot answer, the row waits.
- **Shutdown.** When the worker stops, the rows of the batch that it did not start go back to Pending with no attempt spent. The row that it was sending stays Sending until its lease ends. The claim after that asks Notify first.
- **Claim token.** Each claim writes a new random `notification_send_recipients.claim_token` on the row. A worker holds a row only while the row is Sending and has the token that its own claim returned. Every write after the claim checks this, so a worker that lost the row changes nothing. The attempt count cannot do this job, because it goes down as well as up: an unavailable answer gives the attempt back, and a retry sets it to 0. A later claim can therefore give a row the same count that a lost claim had. The claim time cannot do it either, because the renewal below moves it.
- **Lease renewal.** The lease is 10 minutes from `claimed_at_utc`. The claim, the renewal, the settle pass and the erasure write and compare `claimed_at_utc` with the database clock, as does the 60-second rate window. Two workers whose own clocks differ therefore agree on when a lease ends and how many emails went in the last minute. The back-off, the pause and the time budget use the worker's own clock. The claim stamps one time for the whole batch of up to 50 rows. Just before the job mints a row's links and calls Notify, it renews that row's lease from the current time. If the renewal changes no row, another worker took the row back, and this worker does not send it. Each call to Notify times out after 30 seconds (`NotifyClientFactory.RequestTimeout`), so a send ends well inside its lease. A timeout counts as unavailable.
- **Batch time limit.** A pass starts no new row 5 minutes after its claim. The rows that it did not start go back to Pending with no attempt spent.
- **Sending switched off.** The job reads the sending switch again before each row (`INotifyRuntime.IsSendingEnabledAsync`). When an admin turns sending off, the pass stops, and the rows that it did not start go back to Pending with no attempt spent.
- **Retry failed emails.** The send history detail page has a "Retry failed emails" button when the send has Failed rows and was not stopped. It needs the `NotificationSend` section, the same as Stop. The form posts to `/admin/notifications/sends/{id}/retry-failed` with an antiforgery token. `INotificationOutbox.RetryFailedAsync` locks the send row, then puts its Failed rows back to Pending with 0 attempts, no wait and a new time budget. A row keeps `unconfirmed_client_reference`, so the job asks Notify for an earlier email before it sends again. A row with no subscriber stays Failed. The send is marked not finished again. One `NotificationSend`/`RetryFailed` audit entry records the count, with no address. A stopped send is not changed. Notify keeps an email for 7 days, so after that a retry can send a second copy of an email that arrived.
- **Indexes.** The claim reads waiting rows through `ix_notification_send_recipients_claimable` and in-progress rows through `ix_notification_send_recipients_sending`. Both are partial indexes, so the claim and the settle pass do not read the rows of finished sends. The claim stays one statement with an `OR` of the two branches. PostgreSQL combines the two partial indexes in one bitmap scan. A `UNION ALL` cannot take `FOR UPDATE SKIP LOCKED` with one `ORDER BY` and one `LIMIT`. The full `claimed_at_utc` index stays, because the per-minute budget counts the claims of every status.
- **Subscriber address indexes.** `ux_subscribers_email_anonymous` is unique for rows with no `user_sub`. `ix_subscribers_email_normalised` is a plain index on every row. The claim's suppression and follow checks, the erasure, the sign-in merge and the temporary-failure rule use the plain index.

**`IPageFollowerAdminService`** — who follows which page, for admins (`Persistence/Notifications/PageFollowerAdminService.cs`)
`ListPagesAsync(filter, page, pageSize)` lists the pages that have at least one follower, ordered by title, with a follower count. The filter is a case-insensitive "contains" on the title. A soft-deleted page is still listed, with `PageDeleted` set, because its followers stay in the database. `GetPageAsync(pageId)` returns the title, path, deleted flag and follower count, or null. `GetFollowersAsync(pageId, filter, page, pageSize)` lists the followers ordered by address. The filter matches the address or the display name. `UnsubscribeAsync(pageId, subscriberIds, actor)` removes those followers, ignores ids that do not follow the page, and returns the number removed. The ledger triggers record each removal as a `Removed` event with source `admin`. The service also writes one audit entry that holds ids and counts, never an address. The follower count is one per `page_subscriptions` row, the same as `ISubscriptionReader.CountPageFollowersAsync`. That method has a second form that takes a list of page ids and returns one count per id, with 0 for a page nobody follows, from one grouped query. It returns an empty map for an empty list without querying. The admin page grid at `/admin/pages` calls it once for the rows on the current page to fill its Followers column.
`GetPageListNameAsync(pageId)` returns the name of the page's follower list and whether an admin set it, or null for an unknown page. `SetPageListNameAsync(pageId, name, actor)` stores a name for a live page and returns `Saved`, `Cleared`, `Duplicate`, `TooLong` (over 200 characters) or `PageNotFound`. A blank name clears it. Each change writes one `Page`/`RenameFollowerList` audit entry with the old and the new name.

The page editor has a Subscribers tab. Its label shows the count in brackets when the page has followers. Every editor sees the count. Only a user who holds both the page-followers and subscribers sections sees the list and can unsubscribe. The tab uses the query names `fq` and `fpage`. The editor also shows a blue "N people are watching this page" tag after the status tags. It uses the same follower count as the tab label, so the two figures agree, and it is hidden when the count is 0. It does not depend on the send grant or on a rule covering the page; the publish button keeps its own mailable count.

The tab and the Notifications, Pages detail screen show "List name:" and the name. A user who can unsubscribe followers can also change the name there. The form posts to `/admin/notifications/pages/{id}/list-name`. Other editors see the name only. The Subscribe widget's editor shows "List name:" too. In page mode it is the page's follower list name, with a link to the Subscribers tab. In list mode it is the chosen mailing list, and `wwwroot/js/cms-subscribe-widget-editor.js` updates it when the editor changes the mode or the list.

### Who can sign up without signing in

The Subscribe widget has the setting "Only people signed in with DfE Sign-in can sign up" (prop `requireSignIn`). A new widget has it ticked. A widget without the prop, or with any value other than `false`, also needs a sign-in. `SubscribeWidgetSettings.RequiresSignIn` reads the prop.

In list mode, a signed-out visitor goes to `/notifications/lists/{key}/join?from={pageId}`. A ticked widget also adds `&signIn=true`, which makes the page show only the sign-in button. The join page and its POST ask `IOpenSignupSourceCheck.AllowsOpenListSignupAsync`. It returns true only when that page is a content page, its published version has a list-mode Subscribe widget for the same list, and that widget has the setting unticked. Then the page shows the address form with a "Sign in instead" link, and the double opt-in starts as before. Otherwise the page shows only a "Sign in to join this list" button. Both links go to `/notifications/lists/{key}/sign-in`, which signs the visitor in and returns to the join page.

### How a signed-in visitor joins a list

A signed-in visitor joins a list only when they ask to, and only from a published page that offers the list:

- `IOpenSignupSourceCheck.OffersListAsync(from, key)` returns true when the published version of page `from` has a list-mode Subscribe widget for the list. The sign-in setting of the widget does not matter. Each signed-in join checks it: the join page, `POST /notifications/list/join` and `POST /notifications/lists/{key}/join-names`. When it is false, the page says "This mailing list is not available" and joins nothing.
- The widget posts `/notifications/list/join` with an antiforgery token, the list key, the return path and `from`.
- A GET of `/notifications/lists/{key}/join` never joins on its own, because a link from another site can open it in a signed-in browser. It shows a page that names the list and the sign-in address, with a "Join this list" button. The button posts `/notifications/list/join`. The page sends `no-store`. A visitor already on the list goes to `/notifications`.
- The one exception is the return from a sign-in that the join page started. When the join page shows a sign-in link to a visitor who is not signed in, `ListJoinIntents` issues a one-time value. The value is 32 random bytes, kept in the session for 30 minutes, and bound to the list key. The sign-in link and the return address carry it as `intent`. On the return, the join page joins the visitor only when the value matches. A value works once: the join page removes it on every check, also when the check fails. A link from another site cannot know the value, so a forged link to the join page or to the sign-in route only shows the page that asks.
- The value is kept in the session, not in a database row. The session is in PostgreSQL and shared by all replicas, it keeps its values through the sign-in, and it already belongs to one browser. The value cannot be bound to a user when it is issued, because nobody is signed in yet. It is bound to the browser session and the list.

In page mode, a ticked widget sends a signed-out visitor to `/notifications/sign-in?page={pageId}`, which signs them in and follows the page. An unticked widget links to `/notifications/pages/{pageId}/follow` instead. That page and its POST ask `IOpenSignupSourceCheck.GetOpenPageFollowAsync`. It returns the page title only when the page is a published content page with a page-mode Subscribe widget that has the setting unticked. Otherwise the page shows only a "Sign in" button. The form asks for an email address, and for an optional first and last name when the widget has "Ask for a name" ticked (prop `askName`, default `false`, read by `SubscribeWidgetSettings.AsksName`). The editor shows this checkbox in page mode only. A mailing list keeps its own name setting.

Submit calls `IOpenSignupService.RequestPageFollowAsync`. It uses the same double opt-in as a list: an unconfirmed anonymous subscriber, a single-use `ConfirmAddress` token that names the page (`PageNodeId`), and the "Check your email" page for every accepted request. A list sign-up and a page follow share the per-address and per-client rate limits. The email is the system template `page-follow-confirmation` (trigger `PageFollowConfirmation`, subject "Confirm you want emails about {{PageTitle}}"). It has no interim GOV.UK Notify template: with nothing published, the email log records it as not sent. The link opens `/notifications/confirm/{token}`. Confirm marks the subscriber confirmed, then adds the `page_subscriptions` row, with the typed names in its `first_name` and `last_name`. A list sign-up that came from a page keeps that page on the token (`PendingSourcePageNodeId`), as it keeps the typed names, and the confirm step copies it to `ListSubscription.SourcePageNodeId` and clears it. A repeat request that finds a live link replaces the parked page with the newest one. A token for a deleted page, or for a closed or deleted list, is no longer valid. A page-follow token is also not valid while the page does not allow sign-up without sign-in (`IOpenSignupSourceCheck.GetOpenPageFollowAsync` returns nothing). This holds when an editor turns on "sign-in only" or unpublishes the page after the email was sent. The confirm page and the confirm step show the same "link not valid" answer, and the link is not used up, so it works again when the page opens again. A resend from the email log for a page-follow confirmation is refused in the same case. The confirm step applies the list's own name setting, as the sign-up form does: a list that requires names refuses a confirm with a name missing and leaves the link live, a list with optional names accepts blanks, and a list that collects none keeps none. Confirming revokes every other live `ConfirmAddress` token for the same address and list or page. Redeeming an unsubscribe token revokes the live ones for that list or page, or for all of them when the token is "unsubscribe from everything". Every other removal revokes the same links: leaving a list, unfollowing a page or leaving everything while signed in, a stop on the preferences page, an administrator's removal, and a list deletion. All of them go through `SubscriptionRemoval`. A merge and an erasure do not. An older confirm link therefore cannot join someone again after they have left.

A list sign-up and a page follow do not send the confirmation email in the request. The service writes the subscriber and mints the token, then queues the email on `ISignupConfirmationQueue` and returns. In the Web host this is `SignupConfirmationQueue`, a bounded in-process channel. `SignupConfirmationBackgroundService` reads it, opens a new DI scope for each email, and calls `SignupConfirmationSender`. The sender calls `INotificationMailer`, which writes the email log row. An address that is suppressed, or already confirmed on the list or page, gets no email. So the form takes the same time for a known address and a new one, and the response time does not show which addresses the service knows. A full queue refuses the email at once, and the request is still accepted. The service then revokes the new link, because no email holds it, so a repeat request sends a fresh one. Before it sends, the sender asks `ISignupConfirmationGate` with the token hash that the queued email carries. The gate lets the email go only when the confirm token is unused, not revoked and not expired, and the address is not suppressed. If the address was erased, or kept blocked, while the email waited, the sender skips it: nothing is sent, no email log row is written, and one log line names the list or page, never the address. A failed send is logged with the list or page, and never the address. An admin can resend it from the email log. An email still in the queue when the Web pod stops is lost. Its link stays live, so a repeat request sends nothing until that link expires.

A daily worker job (`UnconfirmedSignupPurgeJob`) deletes requests that nobody confirmed. It calls `IUnconfirmedSignupPurgeService`. The service deletes every anonymous subscriber that has no confirmation time, no suppression, no list or page membership, and no request newer than the cutoff, with its tokens and the list and page confirmation emails logged for its address. Other emails to the address stay in the log. The delete repeats every check, so a person who confirms or asks again during the run keeps their row. It also deletes unused `ConfirmAddress` tokens older than the cutoff, with any name typed on them, for an anonymous subscriber who confirmed something else. Signed-in, confirmed and suppressed subscribers stay. The ledger needs no entry, because the deleted rows have no memberships. The run writes one `PurgeUnconfirmed` audit entry with counts only. An admin turns the job on or off, and sets the number of days to wait (7 to 365, default 7; the minimum is the life of the confirm link), on the Email settings page (`Notifications:UnconfirmedSignupPurgeEnabled` and `Notifications:UnconfirmedSignupPurgeDays`).

A link in a sent email (unsubscribe or preferences) expires a set number of months after the token was minted. The setting is `Notifications:LinkLifetimeMonths` on the Settings page. It defaults to 12, and a value below 1 means 12. A confirm link keeps its own, shorter life. A token that has expired does nothing. The unsubscribe page, the unsubscribe result and the preferences page show the same "This link has expired" page for an expired token and for one the service does not know, so the page cannot be used to find valid tokens. The page says to sign in at `/notifications` or to use the link in a newer email. The pages send `no-store`. A daily worker job (`SubscriberTokenPurgeJob`) deletes expired tokens through `ISubscriberTokenPurgeService`, in batches, and stops between batches when the worker stops. It logs how many it deleted.

Each token records the address it was sent to (`subscriber_tokens.email_normalised`): the subscriber's address when the token was minted. An unsubscribe link acts on that address, not on the subscriber's current address. After an address move, a link in the old mailbox stops nothing at the new address. An erasure deletes every token that holds the erased address, also the tokens of a row that has moved to another address.

A daily worker job (`SendRecipientPurgeJob`) deletes the recipient rows (`notification_send_recipients`) of notification sends that finished more than `Notifications:SendRecipientRetentionDays` ago. The default is 400 days, so the statistics page has the rows for its longest range of 365 days. A recipient row links a subscriber to one email, so it is not kept for ever. The job calls `ISendRecipientPurgeService`, which deletes in batches and stops between batches when the worker stops. It never deletes a Pending or Sending row. Each batch also writes `notification_sends.recipients_purged_at_utc` on the sends that lost rows. The send stays, with its subject and recipient count. The send history then shows "Recipient details deleted" in place of the counts, and the detail page gives the date. A value below 30 days is refused with a warning, and nothing is deleted: the delivery status check and "Retry failed emails" need the rows for some days after a send finishes. The job logs how many rows it deleted. Rules that read the history of an address, such as three temporary failures in a row and the email log resend check, see only the rows that are kept.

A daily worker job (`RateLimitPurgeJob`) deletes rate-limit rows whose window has ended. It calls `IRateLimitPurgeService`, which deletes in batches and stops between batches when the worker stops. The table keeps when a window opened, not how long it lasts, so the cutoff is the longest configured window (at least one hour). The job logs how many rows it deleted.

A list sign-up or a page follow passes these checks, in this order, before the service writes anything (settings in `NotificationAbuse`, class `NotificationAbuseSettings`):

1. The per-client limit: `SignupsPerClientPerWindow` (default 10) in `SignupWindow` (default 1 hour). It is checked first, so a client that is over its limit does not use up the allowance of the address it typed. Otherwise anyone could stop a person signing up for themselves.
2. The per-mailbox limit: `SignupsPerAddressPerWindow` (default 3) in `SignupWindow`.
3. The daily per-mailbox cap: `SignupsPerAddressPerDay` (default 6) in `SignupDayWindow` (default 24 hours).

All three are fixed windows. A request over a limit gets the "too many requests" page.

The two mailbox limits count against a mailbox key, not the address as typed. `EmailAddressNormaliser.MailboxKey` makes the key: it lower-cases the address, removes a `+tag` from the local part for every domain, and for gmail.com and googlemail.com removes the dots and uses gmail.com. It also converts a Unicode domain to its ASCII form. So `jane+1@example.com` and `jane+2@example.com` share one allowance. The key is used only for the rate limit. The subscriber row keeps the address as typed. Every other address comparison uses `EmailAddressNormaliser.Normalise`, which trims and lower-cases the address.

A request also sends nothing while the subscriber has a live confirm link (unused, not revoked, not expired) for the same list or page. The live link gets the names from the latest request, and the visitor sees the same "Check your email" page. A new email goes only when no live link exists.

The per-client key comes from `ClientNetworkKey.For(RemoteIpAddress)`. An IPv4 address is used as it is. An IPv4-mapped IPv6 address (`::ffff:a.b.c.d`) is used as the IPv4 address. A native IPv6 address is cut to its /64 network, because one subscriber line usually has a whole /64. A request with no remote address uses one shared key.

`RemoteIpAddress` is not always the TCP peer. `UseForwardedHeaders` runs first in the request pipeline, and `AddCpdCoreWeb` sets it to read `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host`, with both trust lists (`KnownProxies` and `KnownIPNetworks`) cleared and the default `ForwardLimit` of 1. So the right-most `X-Forwarded-For` entry replaces `RemoteIpAddress`. The proxies in front of the deployed service decide whose address that entry is: the visitor, or a proxy between the visitor and the ingress. If it is a proxy, the visitors behind that proxy share one per-client allowance. The mailbox limits are not affected.

The database refuses a `page_subscriptions` row for a subscriber who is neither signed in (`user_sub`) nor confirmed (`confirmed_at_utc`). The trigger `trg_page_subscriptions_require_signed_in` enforces this. A confirmed follower who is not signed in gets page-change emails, the automatic unsubscribe link and the one-click unsubscribe like any other follower, and one address still gets one email. When that person later signs in with the same address, `SubscriberReconciler` claims the row or moves its follows to the signed-in row. Sign-in and every later follow or join copy the sign-in claims onto the subscriber row with one rule, `SubscriberSnapshot`. A missing display name keeps the stored name. The organisation fields are replaced together, and a blank claim is stored as null. The admin follower list marks these followers "Not signed in, confirmed by email" and shows the name they gave.

An erasure can keep the address blocked. It then leaves one bare, suppressed row with the origin `Blocked`. `SubscriberReconciler` never claims, merges or changes this row. A person who signs in with that address gets a row of their own when they first subscribe. Suppression applies to the address, so the `Blocked` row stops every email to it. The suppressions page refuses to lift the suppression of any row on that address. The suppressions page needs the mailing-lists section. To lift a suppression, a user also needs the Subscribers section, and the page shows the lift link only to such a user.

A subscriber who is not signed in cannot open `/notifications`. `ITokenPreferencesService` gives them a preferences page at `/notifications/preferences/{token}`, with a `ManagePreferences` token (`SubscriberTokenScope`). The page lists their followed pages and mailing lists, each with a Stop or Leave button that posts back with the token. A Stop or Leave acts on every subscriber row with the same address, like an unsubscribe link. The token can be used again, like an unsubscribe link, until it expires or until a newer link replaces it. Minting a new token does not revoke the earlier ones, because the email that carries it may not go out. When GOV.UK Notify accepts an email with a new preferences link, the outbox drain revokes the subscriber's preferences tokens that were minted before that send was queued. It never revokes the token in that email. A token minted after the send was queued stays live, so the link on a confirmed sign-up page still works after the list welcome goes out. An email that Notify refuses, or that is not sent, revokes no earlier link. Unsubscribe and confirm tokens are not affected. Confirming a sign-up mints one for a subscriber who is not signed in, and the confirmed page links to it. The token goes from the confirm POST to the confirmed page in TempData, protected with `IDataProtector`, because TempData is in the session store in the database. Each page-change email to such a follower mints one more for `{{ManageUrl}}`. A signed-in follower's `{{ManageUrl}}` stays `/notifications`. Only a token with one of the three unsubscribe scopes, spelled exactly as stored, works as an unsubscribe link. A preferences or confirmation token, or a token with any other scope, posted to the unsubscribe endpoint stops nothing. An unsubscribe link, for a page, a list or everything, acts on every subscriber row with the same address, because two accounts can share one mailbox.

A person with a subscriber row chooses how often they get emails about pages: `Immediate` (the default), `Daily` or `Weekly`. The choice is the `DigestCadence` column, saved by `ISubscriptionService.SetCadenceAsync` for every row of the signed-in user, and by `ITokenPreferencesService.SetCadenceAsync` for the one row that a preferences link names. Both refuse a value that is not one of `DigestCadences` and change nothing. The form is the `How often` radios on `/notifications` and on the preferences page, above Stop all emails. It posts to `/notifications/how-often` or `/notifications/preferences/{token}/how-often` and redirects with the banner "Your email preference has been saved." The hint under each radio gives the London send time. `DigestSendTimeTextProvider` builds it from `Notifications:DigestHour` (default 8) and `Notifications:DigestWeekday` (1 is Monday, default 1). A value out of range uses the default. Welcome and confirmation emails always go at once.

"Publish and notify" announces one page version once. `IPageNodeService.PublishDraftAsync` returns the id of the version it publishes, and the send stores it in `notification_sends.page_node_version_id`. The unique index `ux_notification_sends_page_node_version_announced` allows one send that was not stopped for each version. A second submit for the same version, from a double click or a second editor, fails on that index. Its transaction rolls back, so nothing is published or queued again, and the editor sees "Nothing was sent again". After an editor stops a send, that version can be announced again.

The confirmation page names the page, its path, the version number that goes live (`IPageNodeService.GetPublishTargetVersionAsync`), and the template name and version. A scheduled publish never sends emails: the page editor and the confirmation page both say so, and the editor publishes and notifies when the page goes live.

A signed-in person who starts following a page gets one welcome email. `ISubscriptionService.FollowPageAsync` returns true only when it creates the follow. Then `IPageFollowWelcomeService` sends the system template `page-follow-welcome` (trigger `PageFollowWelcome`, subject "You are now following {{PageTitle}}"). An administrator can edit it. The email has the page link and the per-page unsubscribe link, and the service adds the unsubscribe link when the body has none. A repeat follow, a suppressed address and a page that no longer exists send nothing. A failed send is logged and never undoes the follow. The email log shows it as "Page follow welcome", sent by "Service (automatic)". It can be resent from the email log. The resend gets a new unsubscribe link for the page.

The trigger `PageDigest` has two system templates, `digest-daily` ("Pages you follow that changed since your last summary") and `digest-weekly` ("Pages you follow that changed this week"). The service seeds each one as a published version 1 at startup when it is missing, and never overwrites an edited template. The placeholder `{{DigestItems}}` has the kind `PlaceholderKind.Markdown`. `DigestItemsMarkdown.Build` makes the value: one bullet for each changed page (the newest change of the page), newest first, with the page title as a link and the London date of the change. Every title goes through `NotifyMarkdownEscaper.Escape`, and every link goes through `EmailLinkGuard.TryCheck` against the link base. A rejected link, or no items, makes the result not sendable. The renderer checks a Markdown value again before it inserts it. Every inline link must pass `EmailLinkGuard.TryCheck`. The value must not hold an unescaped `<` (an HTML tag or an autolink) or an unescaped `]:` (a link reference definition). A value that fails is left out and its placeholder is added to `RejectedLinks`, so the email is not sendable. The validator refuses `{{DigestItems}}` in a subject, and a digest template cannot be published without it. When a digest body has no `{{UnsubscribeUrl}}`, the renderer adds the link "Stop getting emails about the pages you follow".

The token scope `UnsubscribeAllPages` (the last value of `SubscriberTokenScope`, stored by name) is the unsubscribe link of a digest. Redeeming it removes every page follow of the address and keeps its mailing lists. It revokes the page confirm links of the address and keeps the list confirm links. The unsubscribe page says "You will stop getting emails about every page you follow". Like the other unsubscribe scopes, a second redeem reports that the link was already used.

A follow of a page that does not exist or is not published gets a 404, and nothing is stored.

`ISubscriptionService.JoinListAsync` takes each name from the names form when the person typed one, and otherwise from the sign-in claim (`given_name`, `family_name`). `SubscriberNameRules.ForSignedInJoin` then applies the rules of a typed name: letters, spaces, hyphens, apostrophes and full stops, at most 50 characters. A full stop followed directly by two or more letters, such as `www.example`, is refused, because a mail client can turn the name into a link. `St. John` and `J.R.` pass. The rules first apply Unicode NFKC normalisation, so a full-width full stop counts as a full stop. A combining mark is allowed only after a letter, and characters that show nothing, such as a zero-width space, are refused. A name from a claim must pass the same rules, because the name goes into list emails and the member export like a typed name. On a list that requires names, `JoinListAsync` returns `NamesNeeded` when either name is missing or fails the rules, and stores nothing. The join form then asks for both names. A person already on the list is not asked again. On a list with optional names, a name that fails the rules is left out and the other name is kept. A list that collects no names keeps none.

An administrator with the template publish permission can archive a whole email template from its edit page, but only when nothing uses it. `IEmailTemplateService.CheckTemplateArchiveAsync` decides, using `EmailTemplateArchiveRules`. A template is in use when it is a system template (one of `EmailTemplateCatalogue.SystemTemplates`) or when any notification rule names its key, switched on or off. The edit page lists the reasons when it cannot be archived. The archive button opens a confirmation dialog. Without JavaScript it opens a confirmation page at `/admin/notifications/templates/{id}/archive`. The POST runs the check again, so a template that became in use is refused with the reasons. Archiving keeps the row: `email_templates.archived_at_utc` and `archived_by` are set. The template leaves the active list and the rule editor. Its edit page, Version history and version previews stay open, read-only. Its versions stay, so the email log and send history keep the name. Its key stays reserved, so a new template cannot reuse it. The Email settings general template id is a GOV.UK Notify id, not one of these templates, so it never blocks archiving.

A notification rule (`notification_rules`) names a trigger, a scope, an email template and an audience. Two triggers exist for rules. `PagePublished` rules apply to a page path and email the followers of the page (`PageWatchers`). `ListJoined` rules apply to one mailing list and email the person who joined (`TriggeringSubscriber`). `NotificationRule.ScopeListKey` holds the key of the list, or an empty string for every list. A page rule keeps `ScopeListKey` empty. A list rule keeps `ScopePathPrefix` empty. Both columns are never null, so the unique index `ux_notification_rules_enabled_scope` on (`trigger`, `scope_path_prefix`, `scope_list_key`) for enabled rules refuses two enabled rules for the same scope. The trigger is chosen when the rule is created and does not change. `INotificationRuleService.CreateAsync` refuses a list key that names no mailing list, or a deleted one, and a template that belongs to another trigger. `ResolveForListJoinAsync` returns the enabled rule for the list, or the every-list rule when no rule names the list. A rule whose template is missing, not published or for another trigger counts as absent. The migration seeds the rule `list-welcome` (every list, template `list-welcome`), switched off. The `ListJoined` trigger offers the placeholders `ListName`, `FirstName`, `LastName`, `ManageUrl` and `UnsubscribeUrl`. A body without `{{UnsubscribeUrl}}` gets the footer "Leave this mailing list" at the end, and an email with no unsubscribe link value is not sendable. `notification_sends.mailing_list_id` records the list a welcome send is about. It has no foreign key, because mailing lists are soft-deleted.



An archived template is read-only. Its edit page, Version history and version previews show a notice ("This template was archived on <date> by <name>. Restore it to make changes."), every field is disabled, and no save, publish, schedule, test send, rename or version delete link is offered. The server refuses each of those changes too: `EmailTemplatesAdminController.RefuseIfArchivedAsync` sends the request back to the read-only page, and `EmailTemplateService` refuses to lock a version of an archived template, so a schedule, cancel or version delete cannot reach it. Test sends find no version of an archived template.

The edit page of an archived template replaces "Archive this template" with "Restore this template", for people with the template publish permission. The button opens a confirmation dialog. Without JavaScript it opens a confirmation page at `/admin/notifications/templates/{id}/restore`. `IEmailTemplateService.RestoreTemplateAsync` clears `archived_at_utc` and `archived_by` and leaves the versions as they were. It is never blocked. Restoring a template that is already active changes nothing and writes no history.

The Version history page ends with a "Template history" table (date, what happened, by, newest first). It reads `email_template_events`, which has one row for each of these: created, name changed (from and to), description changed, version published, scheduled, unscheduled or deleted, archived and restored. Draft saves are not recorded, because the version table shows them. The service writes each event in the same transaction as the change. The general audit log was not used: it records column differences for every save, cannot say what a change meant, and holds nothing for templates that already exist. The migration adds a Created event from `created_at_utc` and `created_by` for every existing template, and an Archived event for each template that is already archived.
The template list at `/admin/notifications/templates` has an Active / All / Archived filter (`?show=active|all|archived`, Active when missing or invalid). Archived rows show a grey Archived tag with when and by whom, and are links to the read-only pages. `IEmailTemplateService.GetListAsync` serves the list. `GetAllAsync` stays active-only, so pickers never offer an archived template.

## Other patterns

**Authentication:** Every environment uses `AddDfeSignInAuthentication()` (OpenID Connect against DfE Sign-in). Configuration sets the provider. In local development, `appsettings.json` points `DfeSignIn` at a Mockoon mock on `localhost:8000`. See [local-development/mockoon.md](../local-development/mockoon.md). Dev impersonation (`/dev/impersonate/*`) works on top of a signed-in user.

**Database:** PostgreSQL via EF Core with Npgsql. Fluent API configurations live in `Persistence/Configurations/`. Local dev uses docker-compose for the database.

**DTO Mapping:** Uses Mapperly (source generation) for `ContentBlockMapper` (`Persistence/Mappers/`) and `ZendeskMapper` (`Infrastructure/Mappers/`). CheckingWindow projections (EF) and `PupilRecord` → pupil DTO mapping (in-memory LINQ) both use plain `.Select()` in the repository — do not introduce Mapperly for these.

**Blob clients:** Each blob concern has its own Application interface and Infrastructure implementation. All follow the same pattern: a `BlobServiceClient` singleton, a fixed container name, and `CreateIfNotExistsAsync` before writes. Current blob clients: `IRequestBlobClient` (submitted `RequestDocument`), `IRequestStateBlobClient` (full `RequestState` for drafts **and** submitted requests, blob `requests/{referenceNumber}.json`), `IFileStorageService` (uploaded evidence files), `IPupilDataBlobClient` (per-school pupil JSON in container `{windowId}`; the path comes from `CheckingExerciseBlobPaths`, see [blob-storage.md](blob-storage.md)).

**Queue Processing:** The web app and the `RulesEngineWorker` communicate through a queue in PostgreSQL. `PostgresQueueService` (Infrastructure) implements `IQueueService` over the tables `queue_messages` and `queue_dead_letters`. There are two queues: `rules-engine` and `zendesk` (`QueueOptions`). There is no Azure Storage queue. Azurite is for blob storage only.

**Frontend:** GOV.UK Frontend ASP.NET Core (`GovUk.Frontend.AspNetCore`) for all UI components. Markdown content is rendered via Markdig and sanitised with HtmlSanitizer.

**Window admin wizard.** Title → window type → a date page per default exercise → check answers. **There is no exercise step:** choosing the type gives the draft `WindowExercises.DefaultsFor(windowType)` (`CheckingWindowDraft.UseDefaultExercises`, which keeps the dates of an exercise the new type also runs), and check answers has no Change link on the exercises row. An admin adds other exercises after the window is created, from its summary page. There is no key stage step: `WindowKeyStage.For(windowType)` derives it, and `WindowService` sets it on every create and update (`CheckingWindowDto.DeriveKeyStageFromWindowType`), so changing a window's type moves its key stage with it. There is no "which exercises" page: on an existing window an admin adds an exercise (`CreateCheckingExerciseController`), deletes one (`DeleteExerciseController`), or switches one on and off with its Enable box. The wizard creates only kind-bearing exercises, each with its kind's default tab name and **disabled**; a display-only data share is added afterwards through `CreateCheckingExerciseController`. `WindowExercises` decides what a new window starts with; the admin may add or delete any kind on the existing window, 16-19 and KS4 Autumn start with pupil data checking and a results enquiry; every other type starts with pupil data checking only.

Each exercise's dates are captured on **one** page (`ExerciseDatesController` / `ExerciseDates.cshtml`), both ends together. Editing an existing window's exercise — its name, tab name, tab order, visibility, layout, display-only flag, the exercise it replaces, and its dates — is `EditCheckingExerciseController` (`admin/windows/{id}/exercises/{exerciseId}/edit`), beside `CreateCheckingExerciseController` and `ExerciseDataController`.

**Schema, ingress and validate are all per exercise.** Their routes name it — `admin/windows/{id}/{exercise}/schema-file/{dataset}`, `.../ingress-file/{dataset}`, `.../validate` — because a dataset name is only unique within one exercise. `ValidateWindowController` runs **one exercise per request** rather than looping: a loop would emit several terminal events down a progress stream whose client expects one, and would stop an admin revalidating a single exercise after swapping one of its files. `CheckingWindowDto.AllDatasets` is retired; use `FindExercise(type).Datasets`.

