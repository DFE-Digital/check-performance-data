# Request Journey

This document describes the full user flow from the Check Your Pupil Data page through to submission or draft-save of a change request. It covers URLs, session state, blob storage, and the database at each stage.

---

## Overview

A change request is initiated when a school user decides they want to amend a pupil's record. The journey proceeds through five distinct phases:

```
Check Your Pupil Data
        ↓
What Would You Like to Amend?
        ↓
Question Flow  (starts with one or more PupilSearch pages, then config-driven questions)
        ↓
Summary  →  Submit  →  Confirmation
              or
           Save Draft  →  Check Your Pupil Data
```

Throughout the journey, state is accumulated in an ASP.NET session keyed by `windowId`. No data is written to permanent storage until either submission or a draft save.

---

## Stage 1 — Check Your Pupil Data

**URL:** `GET /CheckYourPupilData/{windowId}`  
**Controller:** `CheckYourPupilDataController.Index`

This page lists the pupils in a checking window. Navigating here **clears any existing request state** for the window:

```csharp
HttpContext.Session.ClearRequestState(windowId);
```

This means navigating back to this page from mid-journey abandons any in-progress request. The `windowId` is a `Guid` matching the `CheckingWindow.Id` in the database.

From here, the user clicks a "Request change" or equivalent link, which takes them to:

---

## Stage 2 — What Would You Like to Amend?

**URL:** `GET /WhatToChange/{windowId}`  
**Back link target:** `GET /WhatToChange/{windowId}/back`  
**Controller:** `WhatToChangeController.Index` / `Confirm` / `Back`

The user selects what they want to change (e.g. `Remove`). When the window type offers one change
type, the GET selects it and the page is not shown. In both cases
`IChangeTypeSelectionService.StartJourneyAsync` updates the session state, and the controller
saves it:

```csharp
journey.SelectedWhatToChange = change;
journey.CheckingWindow = window;    // CheckingWindowDto loaded from DB
```

The service reads the question flow config for the selected `WhatToChange` + window type
combination. The controller redirects to the config's first page:

**Redirects to:** `GET /Journey/{windowId}/page/{config.FirstPageId}`

This first page is usually a `PupilSearch` page (the Add journey's is not) — see [PupilSearch pages](#pupilsearch-pages) below.

### What the start of a journey does, and why

- **The exercise check.** Each change type belongs to pupil data checking. `Index` and `Confirm`
  check that this exercise is open for the signed-in school. A saved URL still reaches
  them after the exercise closes. A school's extension can end later than the exercise
 . `Back` does not check, and it writes nothing. It redirects to What to change,
  which checks, or to Check your pupil data, which starts no journey.
- **Offered change types only.** `StartJourneyAsync` refuses a change type that the window type
  does not offer. It refuses before it changes the state. A posted form can
  carry a value that the page does not show (`docs/technical/journeys/ks2-journeys.md`, decision 1).
- **The previous request.** A journey that starts here is a new request. `StartJourneyAsync`
  calls `ClearPreviousRequest` for each change type that has a flow config. Check your
  pupil data clears the whole request state, but a user can also start a journey without that
  page. Back can lead to What to change, and other pages link to it. Without the clear, the new
  journey reads the state of the earlier request:
  - The navigation guard reads the page history. The fault needs a history that does not
    hold the first page of the new flow. It must also end on a page of another flow. The
    guard then sends the user to the summary.
  - A pupil search page shows the selected pupil of the earlier request in its box.
  - A flow with no `PupilSearch` page (Add) uses the reference number of a submitted request
    and overwrites its row. The matched pupil of an abandoned Merge journey also goes into the
    Add request document.
- **A pupil search page does not protect the start.** `PupilSearchPost` sets a new reference
  number and selected pupil, and clears the matched pupil and the selected result. It does
  this when the user selects a pupil. The page opens before that.
- **An unknown flow.** When the change type has no flow config, the previous request stays. A
  missing flow is not a flow with no pupil search. This case does not occur today, because the
  service offers a change type only when its flow file exists.
- **The cleared fields.** `SelectedResultQualification` goes with `SelectedResult`.
  `SelectedQualification` belongs to the missing-qualification enquiry. The
  amendment journeys do not read it, but `ClearPreviousRequest` clears it too.
  `OriginCountryLanguageCapture` changes `OriginCountryCode` and `OriginCountryLanguages` only
  on a page that has the country question. `ClearPreviousRequest` clears them, so a new
  journey does not keep the country data of an abandoned journey.
- **The transient fields.** `ClearPreviousRequest` also clears `DuplicateCheck`,
  `IncludeSearchLabel` and `IncludeMatchedPupils`. The Add and Include journeys set
  them for one decision page. `JourneyController` clears `DuplicateCheck` when the user
  continues, aborts, or moves to the Include journey. It clears the two Include fields when
  an Include decision page opens. A journey that stops before that keeps them.
- **The field it keeps.** `ClearPreviousRequest` keeps `SelectedNextStep`, which Check your
  pupil data sets.
- **A new field.** When you add a field to `RequestState`, decide if `ClearPreviousRequest`
  must clear it. `ChangeTypeSelectionServiceTests` fails for a field that a start does not
  clear, set or keep.
- **Edit modes.** A journey that starts here is not an edit of a request. The controller ends
  the bulk edit mode and the single edit mode.
- **The GET writes.** A window type with one change type has no page to show. Each
  `GET /WhatToChange/{windowId}` then starts a journey. It clears the previous request,
  updates the session, ends the edit modes and sends `change_type_selected`. A request in
  progress on that window does not continue after it. `Back` writes nothing.

**Session after this stage:**
| Field | Value |
|---|---|
| `SelectedWhatToChange` | e.g. `WhatToChange.Remove` |
| `CheckingWindow` | `CheckingWindowDto` (Id, Title, Type, StartDate, EndDate) |

---

## Stage 3 — Question Flow

**URLs:**
- `GET  /Journey/{windowId}/page/{pageId}` — display a question page
- `POST /Journey/{windowId}/page/{pageId}` — submit answers and advance
- `GET  /Journey/{windowId}/pupil-search/{pageId}` — display a pupil search page
- `POST /Journey/{windowId}/pupil-search/{pageId}` — submit pupil selection and advance
- `POST /Journey/{windowId}/page/{pageId}/question/{questionId}/upload` — upload a file
- `POST /Journey/{windowId}/page/{pageId}/question/{questionId}/remove` — remove a file

**Controller:** `JourneyController`

### Session readiness

The journey checks `IsSessionReady` before every action. This requires only `SelectedWhatToChange` and `CheckingWindow` to be non-null — pupil selection happens within the journey via `PupilSearch` pages and does not need to be pre-populated.

### Config

The question flow is defined by a JSON file in `Web/Data/QuestionFlows/{WhatToChange}_{CheckingWindowType}.json` (e.g. `Remove_KS4June.json`, `Merge_KS4June.json`). The file ships inside the release image and is read from there at runtime via `IQuestionFlowConfigSource` — there is no upload step and no blob container (see `docs/technical/journeys/question-flow-deployment.md`). The full file format is in [question-flows.md](question-flows.md).

The flow file is the only description of a journey's pages and branches. Read the JSON. Do not keep a copy of a flow in a doc, because the copy goes out of date.

The config is cached in-process with `Priority = NeverRemove`. The app reads each flow file from disk once in its lifetime, so a changed flow needs a new deployment.

Each page in the JSON has:
- `id` — unique string identifier
- `type` — `Question` (default), `Content`, `EvidenceUpload`, or `PupilSearch`
- `questions` — list of questions (question pages only)
- `nextPageId` — default next page (overridden per radio option for branching; absent on `PupilSearch` pages means redirect to Summary)

### PupilSearch pages

All flow configs begin with one or more `PupilSearch` pages. These are full-page accessible-autocomplete pupil selectors handled by `JourneyController.PupilSearchPage` / `PupilSearchPost`. The `JourneyController.Page` (GET) dispatcher transparently redirects to `PupilSearchPage` when the requested page has `type: "PupilSearch"`, so navigation guards, summary redirects, and `GetNextPageId` all work uniformly.

```json
{
  "id": "select-pupil",
  "type": "PupilSearch",
  "title": "Which pupil do you want to remove?",
  "pupilFilter": "Included",
  "pupilKey": "primary",
  "nextPageId": "reason",
  "validationFailure": "Select the name of the pupil you want to remove"
}
```

**`PupilSearch` page fields:**

| Field | Required | Values | Notes |
|---|---|---|---|
| `pupilFilter` | yes | `"Included"` / `"All"` / `"Includable"` / `"NotIncludable"` | `Included` limits results to pupils stamped `INCLUDED`; `All` returns every pupil for the school; `Includable` returns pupils stamped `INCLUDABLE` — the Include journey's search, which on 16-19 adds the included file's P_INCL 502 students to the non-included file, and on KS4 Autumn is only the not-included codes the schema names; `NotIncludable` is the rest, which the Include journey's "already included" guards look a name up in |
| `pupilKey` | yes | `"primary"` / `"match"` | Controls which session field is populated (see below) |
| `requireResults` | no | `true` / `false` (default) | Limits the search to learners the school holds a result for (16-19 and KS4 Autumn). Independent of `pupilFilter`, which selects by inclusion status. Used by the results enquiry — there is no grade to correct for a learner with no result. A page that sets it must say so in its `subheading`, because the restriction hides learners silently |
| `pupilSearchField` | no | `"All"` / `"CypmdId"` (default `All`) | Which field(s) the query is matched against. `All` (or absent) matches forename, surname, split names, UPN/ULN, CYPMD ID and date of birth. `CypmdId` matches **only** a trimmed, case-insensitive prefix of `Cypmd_Id` — a name, UPN or date of birth returns nothing. No shipped flow sets it. A page that sets it must say so in its `subheading`, because the narrowed search hides records silently |
| `nextPageId` | no | page id string | Absent → redirect to Summary after selection |
| `validationFailure` | no | string | Error shown when no pupil is submitted. Supports `{pupilName}`. Falls back to `"Enter the name of the pupil"` |

`pupilSearchField` does not change the suggestion text. Each KS4 suggestion shows the CYPMD ID, UPN, date of birth and inclusion status, so two duplicate records with the same name and date of birth can be told apart on every page.

The page posts `selectedPupilId` only when the search box shows the row that the user selected. If the user changes the text and selects no row, the id posts empty. `PupilSearchPost` then shows the page's `validationFailure`, and the box shows the pupil that the request holds. The first search page of the Include journey is an exception. There, text with no id starts the "already included" and "pupil not found" check.

A results enquiry page asks for the results enquiry row: `Forename, Surname, (CYPMD ID:…, UPN:…, DOB:…, INCLUDED)`, or `NOT INCLUDED`. `JourneyViewModelBuilder` takes the style from the journey type (`PupilSuggestionStyles.For`). No flow file sets it. On a 16-19 window each page shows this row, with `ULN`.

**Suggestions endpoint:** `GET /pupils/suggestions?windowId={id}&query={q}&filter=Included|All|Includable|NotIncludable&excludePupilId={guid}&requireResults=true&pupilSearchField=All|CypmdId&suggestionStyle=Standard|ResultsEnquiry`  
Served by `PupilSuggestionsController`. Reads the school's pupils from the cached per-school-window blob through `ICheckYourPupilDataService.GetPupilSuggestionsAsync` (`CheckYourPupilDataRepository`); it does **not** query PostgreSQL — the `Pupils` table was dropped when pupil data moved to blob storage. The `match` pupil page automatically passes the primary pupil's ID as `excludePupilId` so the same pupil cannot be selected twice.

`requireResults` is sent only when the page config sets it. The service resolves the school's set of CYPMD ids with results (`IResultsClient.GetCypmdIdsWithResultsAsync`, served from the same cached results file the enquiry itself reads) and passes it to `SearchPupilsAsync` as an allow-list, which applies it **before** the ten-suggestion cap — filtering afterwards would drop the one student who holds results whenever ten who do not sort ahead of them. It is a search restriction, never a permission: it can reach no pupil outside the signed-in school's own file. With it on, the autocomplete's no-match text becomes "No students found with results" (or "No pupils found with results": the window's learner noun), so a school can tell a typo from a student who holds nothing.

`pupilSearchField` is sent only when the page config narrows the search; the endpoint defaults to `All`, so omitting it leaves every unconfigured page on the historical matching. It is a search restriction, not a permission — like `requireResults`, it cannot reach a pupil outside the signed-in school's own file, and the primary pupil's `excludePupilId` is still applied, so the first record can never be offered as its own match.

`suggestionStyle` is sent only on a results enquiry page; the endpoint defaults to `Standard`. It changes the text of each row and nothing else: the search returns the same pupils with or without it.

**On successful pupil selection (`PupilSearchPost`):**

- **`pupilKey: "primary"`** — saves to `SelectedPupil*`, generates the reference number, resets `QuestionAnswers` and `QuestionHistory`. This is the pupil the request is about.
- **`pupilKey: "match"`** — saves to `MatchedPupil*`. Preserves existing history and answers. Used by Merge to identify the second record.

After either key, the page ID is appended to `QuestionHistory` (identical to how question pages work), and navigation proceeds to `nextPageId` (or Summary if absent).

**Example — Remove (one PupilSearch page):**
```
GET /Journey/{windowId}/page/select-pupil
  → redirects to GET /Journey/{windowId}/pupil-search/select-pupil
  → user selects primary pupil
POST /Journey/{windowId}/pupil-search/select-pupil
  → saves SelectedPupil, generates reference
  → redirects to GET /Journey/{windowId}/page/reason
```

**Example — Merge (two PupilSearch pages):**
```
GET /Journey/{windowId}/pupil-search/select-pupil   ← primary (Included filter)
POST → saves SelectedPupil, generates reference
     → redirects to GET /Journey/{windowId}/pupil-search/select-match-pupil

GET /Journey/{windowId}/pupil-search/select-match-pupil   ← match (All filter, excludes primary)
POST → saves MatchedPupil
     → no nextPageId → redirects to Summary
```

**Include** uses one `PupilSearch` page with `pupilFilter: "Includable"` (the `INCLUDABLE` stamp: a code the schema's `x-ingress.includable` rule names, or not included where there is no rule — 16-19 P_INCL 502, KS4 Autumn's 12 codes), then an evidence page; `Include_KS4June.json`, `Include_Post16.json` and `Include_KS4Autumn.json` (a copy of the KS4 June file).

**Session after primary PupilSearch page:**
| Field | Value |
|---|---|
| `SelectedPupil` | `PupilDto` (name, DOB, UPN, Cypmd_Id, etc.) |
| `SelectedPupilId` | GUID string |
| `SelectedPupilLabel` | Display label from autocomplete |
| `ReferenceNumber` | e.g. `"CYPMD_KS4June_A3F8D12"` |
| `QuestionAnswers` | `{}` (reset) |
| `QuestionHistory` | `["select-pupil"]` |

**Session additionally after match PupilSearch page (Merge only):**
| Field | Value |
|---|---|
| `MatchedPupil` | `PupilDto` |
| `MatchedPupilId` | GUID string |
| `MatchedPupilLabel` | Display label from autocomplete |
| `QuestionHistory` | `["select-pupil", "select-match-pupil"]` |

### Question types

**Question pages** (`type: "Question"` or default) contain one or more questions:

| `type` | Renders | Answer stored as | Notes |
|---|---|---|---|
| `Radio` | Radio buttons | `TextValue` — the selected option value | Options can include `nextPageId` to branch the flow, and `visibleWhen` to gate visibility per user (see [Conditional option visibility](#conditional-option-visibility)) |
| `FreeText` | Single-line input | `TextValue` | |
| `TextArea` | Multi-line textarea | `TextValue` | Optional `charLimit` |
| `Date` | Day / month / year inputs | `DateValue` (`DateAnswer`) | |
| `FileUpload` | PDF upload widget | `FileValues` (list of `FileAnswer`) | Handled via separate upload/remove endpoints; at most 6 files |
| `Autocomplete` | Accessible-autocomplete dropdown | `TextValue` — the selected display name | Requires `dataSource` in JSON (e.g. `"countries"`). Suggestions fetched from `GET /{dataSource}/suggestions?query=`. A `{fieldName}_code` hidden field carries the machine-readable code but is not currently persisted in `QuestionAnswer`. |

### Navigation guard

Every `Page` and `PupilSearchPage` GET runs `IQuestionFlowService.GetNavigationGuard` before rendering. This prevents users from:
- Jumping ahead to an unvisited page (redirected to the correct next page)
- Revisiting a page after completing the journey (redirected to Summary)

Pages already in `QuestionHistory` are always allowed.

### Answering questions

On each `PagePost`:
1. Each answer is validated (`IJourneyValidationService.ValidateAnswer`). Required answers are validated unconditionally; an `optional` answer is skipped unless it has actually been filled in, in which case its format rules (character limit, real date) are still enforced.
2. If the page sets `requireAtLeastOne`, the page-level rule is checked (see [Require at least one](#require-at-least-one)).
3. If valid, answers are written to `QuestionAnswers` and the page ID is appended to `QuestionHistory`
4. The next page is determined from the config (radio answers can branch)

### Conditional option visibility

A `Radio` option may carry `"visibleWhen"`: one entry or an array of entries, with AND semantics. An entry is a fact test (`{ "fact": "school.isIndependent", "is": false }`), an answer test (`{ "answer": "<question id>", "in": [...] }`) or an any-of test (`{ "anyOf": [...] }`). See [Conditions](question-flows.md#conditions-visiblewhen-optionalwhen-requireatleastonewhen). The option is rendered only when every entry holds for the current user/journey. This lets one config show different options to different schools — e.g. the **Not on roll** removal reason appears only for independent schools and a listed set of FE colleges, while **Admitted following permanent exclusion** appears only for schools that are *not* independent.

- `JourneyController.BuildPageVm` assembles a `JourneyConditionContext` from the session `RequestState` plus a `JourneyUserContext` snapshot taken from `ICurrentUserService` (so the Application layer never touches `HttpContext`).
- `IOptionVisibilityService.GetVisibleOptions(question, ctx)` filters the options in order. Options with no `visibleWhen` always show; an option with an undecided entry (an **unregistered** name, or a question with no answer) is hidden (fail closed). The result is exposed as `QuestionPartialModel.VisibleOptions`, which `_Radio.cshtml` iterates instead of the raw config options.
- Conditions are pure-logic classes in `Application/Journey/Conditions/`, registered as `IJourneyCondition` in the Application `DependencyManager`. Registration is load-bearing, because these services treat an unregistered name as `false`; `QuestionFlowValidatorAlignmentTests` asserts both halves (every name a flow references has an implementation, and every implementation resolves from the container). **`DependencyManager` is the authoritative list of conditions — read it there rather than trusting a list restated in this document**, which is how the previous "Current condition:" wording here went stale.
  - `school.isIndependent` (`SchoolIsIndependentCondition`) is true when the GIAS establishment type id (`organisation_type_id` claim, from the DfE Sign-in `$.type.id` field) is `"11"` (Other Independent School). Type 10 is not included. **Admitted following permanent exclusion** uses `"is": false`, and **Not on roll** uses `"is": true`. The type id is in one class only.
- `school.isOnNotOnRollList` (`SchoolIsOnNotOnRollListCondition`) is true for an FE college whose LAESTAB (`organisation_laestab` claim, reduced to digits) is in the college list. The KS4 June **Not on roll** reason uses an `anyOf` of this fact and `school.isIndependent`. The list:
  - **Source of truth:** `Web/Data/NotOnRollColleges/not-on-roll-colleges.json` in the release image. Only `laestab` is read; URN, UKPRN and name are for people. To change the list, edit this file and deploy.
  - **Storage:** on web startup `NotOnRollCollegeListService` copies it to `not-on-roll-colleges.json` in the `rules-config` container and **replaces the blob when it differs**, so a hand edit to the blob lasts only until the next restart.
  - **Cache:** `NotOnRollCollegeListStore` (a singleton, `INotOnRollCollegeListProvider`) holds the list in memory, because conditions are synchronous. It starts with the bundled list, then reads the blob on startup and every five minutes. A missing, unreadable or malformed blob keeps the list already loaded.

### Conditional question optionality (optionalWhen)

A question may carry `"optionalWhen"`: one condition or an array, with AND semantics. Each entry is a fact test, an answer test or an any-of test (see [Conditions](question-flows.md#conditions-visiblewhen-optionalwhen-requireatleastonewhen)). The question is validated as **optional** — overriding `"optional": false` — only when every entry holds for the current journey; an undecided entry (an unregistered fact, or a question with no answer) leaves the question mandatory (fail closed). This is separate from `visibleWhen`: the question still renders, only its mandatory-validation status changes. When a question is optional, `JourneyViewModelBuilder` appends ` (optional)` to the resolved question title, so the label carries the suffix. Flow files never type the suffix into a title.

- `IQuestionOptionalityService.GetConditionallyOptionalQuestionIds(page, ctx)` returns the set of a page's question IDs that are currently optional. `JourneyController.PagePost` computes this once per page (right after building the `JourneyConditionContext`) and both the file-upload and text mandatory checks consult it via a local `IsMandatory(question)` helper.
- The same set is threaded into `IJourneyValidationService.ValidateEvidencePage(page, journey, pupilName, conditionallyOptionalQuestionIds)` so drafts (`JourneyController.IsEvidencePageValid` → `DetermineStatus`) and the amendment edit-advice screen (`EditAdviceService.GetEvidenceMessages`) re-validate a saved evidence page consistently with the live journey, rather than falling back to always-mandatory.
- **English not first language waiver.** The shared `evidence` page of `Remove_KS4June.json` and `Remove_KS2.json` waives the evidence upload and the text area when `reason` is `english-not-first-language` and `first-language` is one of four values. The file upload's `optionalWhen` is two plain answer tests, entry 1 for `reason` and entry 2 for `first-language` (a straight AND). The text area's `optionalWhen` also tests `reason` in entry 1, but entry 2 is an `anyOf`, because the text area is also waived for reasons without a `first-language` answer (see the KS2 five-reason waiver below). So evidence upload and comments are optional for exactly these answers:

  | `first-language` | Evidence |
  |---|---|
  | `other`, `believed-other`, `chose-not-to-say`, `not-known` | Optional (regardless of the origin country's official languages) |
  | `english`, `believed-english` | Mandatory |
  | different removal reason | Mandatory (the evidence page is shared across removal branches). On KS2, the five-reason waiver below is the exception |

  The rules engine does not read this waiver.
- **KS2 five-reason text area waiver.** On the `Remove_KS2.json` `evidence` page, the text area is also optional for five removal reasons: `elective-home-education`, `permanently-excluded`, `permanently-left-england`, `social-care-involvement` and `life-limiting-illness`. Its `optionalWhen` entry 1 lists those five values next to `english-not-first-language` and `child-missing-education`, and the entry 2 `anyOf` carries a third branch testing `reason` against the same five values. **The two reason lists must change together**: entry 1 and the `anyOf` branch each carry the five values, and a reason appears in the waiver only when it is in both, so adding or removing a reason means editing both. This waives the text area only: the file upload keeps its own EAL-only `optionalWhen`. Reasons without a waiver branch (for example `permanent-exclusion`) keep the mandatory text area, and `Remove_KS4June.json` is unchanged. The `evidence-with-comments` page's text area (`additional-comments`) is optional for `assessments-deferred` and `added-after-summer-term`, the two reasons that route to that page. Its title says `this pupil` rather than `{pupilName}` on purpose, matching the prototype wording for the two deferred reasons, so it is not "fixed" to the pupil's name like the `evidence` page.
- **`OriginCountryLanguageCapture`** resolves and stores the origin country's official languages on `RequestState.OriginCountryCode` / `OriginCountryLanguages` whenever a page POST answers the `country-originally-from` question — both `JourneyController.PagePost` (after validation succeeds) and `JourneyController.SaveDraft` (over the answers it re-reads from the form before persisting the draft) invoke it, so a "Save and exit" gets the same backfill as "Continue". It reads the same `country-languages.json` lookup the rules engine's `officialLanguageIs` predicate uses (via `IRulesConfigService.GetLookupsAsync`), so the stored languages and the engine agree by construction. If the autocomplete's hidden code field is empty (a re-POST of a previously answered page keeps the display name but drops the code — `_Autocomplete.cshtml`'s `_code` field is only populated by an explicit JS `onConfirm`), the code is recovered by an exact case-insensitive name lookup (`ICountryService.GetCodeByNameAsync`) and backfilled onto the answer's `CodeValue`; that backfill is the part the rules engine still depends on (it reads `CodeValue ?? TextValue`), so the engine resolves the country on a re-edited journey rather than from the display name. A lookup failure or an unresolvable country stores `null` languages. No condition reads `OriginCountryLanguages` — the waiver needs only the `reason` and `first-language` answers — so the stored languages are informational request state, not a gate on evidence.
- **Drafts** re-evaluate the waiver from the answers a resumed draft already has: the answer tests read only the `reason` and `first-language` answers, so a resumed EAL draft answered with one of the four waived answers (e.g. `other`) presents evidence as optional again without re-posting the country page, and `english` / `believed-english` drafts stay mandatory.
- Because the waiver depends on answers the user can still change afterwards, `Summary` re-validates the reachable evidence page before rendering and redirects back to it if a late change (e.g. `first-language` other → english) has made it mandatory again. Nothing between the Summary and submission validates otherwise.

### Require at least one

A page with `"requireAtLeastOne": true` must have at least one of its questions answered, even when each question is individually `optional`. This is used by the **Not on roll** evidence page, where either an uploaded file *or* a written explanation is acceptable. A page may also set `requireAtLeastOneWhen`, and then the rule applies only while its conditions hold. The 16-19 `not-on-roll-evidence` page in `Remove_Post16.json` sets `[{ "answer": "not-on-roll-reason", "in": ["other"] }]`: only the "Other" reason must carry a file or an explanation. An undecided entry, for example a missing reason, keeps the rule on (fail closed). `IJourneyValidationService.ValidateRequireAtLeastOne` returns a `RequireAtLeastOneResult` (a summary lead-in message plus per-question field errors) when nothing is answered; the controller adds these to `ModelState` and surfaces the summary message in `_JourneyErrorSummary.cshtml` via `PageViewModel.AtLeastOneError`.

**Session after each question page:**
| Field | Updated to |
|---|---|
| `QuestionAnswers` | `{ "reason": { TextValue: "social-care-involvement" }, ... }` |
| `QuestionHistory` | `["select-pupil", "reason", "social-care", ...]` — ordered list of visited page IDs |

### File uploads (EvidenceUpload page type)

The evidence page has `type: "EvidenceUpload"` in the JSON and renders a distinct Razor view (`EvidenceUpload.cshtml`). File uploads are handled separately to answer submission:

- Each upload is a separate POST to `/Journey/{windowId}/page/{pageId}/question/{questionId}/upload`
- The upload is refused straight away if it already holds 6 files (`EvidenceUploadLimits.MaxFiles`): "You can only upload 6 files. Remove a file before you upload another."
- Otherwise the name must not already be used in the request and the file must be ≤ 10 MB; it is then read as bytes and must be a readable PDF. The old limit of 6 total *pages* is switched off: `JourneyValidationService`'s `maxEvidencePages` defaults to 0 and the registration passes no value.
- Each upload question's `hint` says that we review only the first 6 pages. The hint is an instruction to the school. The service does not enforce it: it accepts a longer file, and the page limit stays off.
- If valid, the bytes are stored via `IFileStorageService` (`EvidenceBlobStorageService`) to:
  ```
  Container: {windowId}
  Blob:      evidence-uploads/{newGuid}
  ```
  The GUID blob name is returned and stored in session as `FileAnswer.StoredFileName`. The original filename and page count are also stored in session but the bytes themselves live only in blob storage.
- Removing a file (`/remove`) deletes the blob and removes the `FileAnswer` entry from session

The file control is GOV.UK Frontend's JavaScript-enhanced File upload: `_FileUpload.cshtml` wraps the input in `govuk-file-upload-wrapper` with `data-module="govuk-file-upload"`, the module renders a "Choose file" button that takes the id `fileUpload`, and the native input becomes `#fileUpload-input`, hidden, still named `fileUpload`. Scripts reach it by name; see `docs/technical/frontend/accessibility.md` → "File inputs are the JavaScript-enhanced GOV.UK File upload".

The text area on the evidence page is submitted via the normal `PagePost` route. An evidence page may set `requireAtLeastOne` so that the file upload and explanation are each `optional` individually but at least one must be provided — see [Require at least one](#require-at-least-one).

### Content pages

Pages with `type: "Content"` display CMS-managed content (via `EditableContent` view components) and have no questions. The user clicks Continue, which adds the page to history and moves to the next page.

### Autocomplete data sources

The `Autocomplete` question type is generic — the `dataSource` field in the question JSON determines which lookup is used at runtime. The partial view (`_Autocomplete.cshtml`) constructs the suggestions URL as `/{dataSource}/suggestions?query=...`.

Currently available data sources:

| `dataSource` | Endpoint | Backed by |
|---|---|---|
| `countries` | `GET /Countries/suggestions` | `Countries` table (seeded from FCDO Geographical Names Index + UK home nations + Crown Dependencies) |

The `Countries` table contains ~203 entries: ~195 FCDO sovereign states (excluding `GB`), four UK home nations (`GB-ENG`, `GB-SCT`, `GB-WLS`, `GB-NIR`), and three Crown Dependencies (`IM`, `JE`, `GG`). All entries carry a `CountryKind` discriminator (`Sovereign`, `HomeNation`, `CrownDependency`, `OverseasTerritory`). Note that `GB-ENG` is retained in the dataset — question flow configs for journeys where England should not appear as an option must filter it at the config level (e.g. by using a dedicated flow for schools in England).

---

## Stage 4 — Summary

**URL:** `GET /Journey/{windowId}/summary`  
**Controller:** `JourneyController.Summary`

The summary page renders a GOV.UK summary list of all answers. It can only be reached when `QuestionHistory` is complete (i.e. `GetNextPageId` after the last visited page returns null). Incomplete journeys are redirected back to the next unanswered page.

`PupilSearch` and `Content` pages are skipped when building summary rows — only question pages with answers appear.

**Pupil rows:**

- **Remove / Include** — a single "Pupil name" row shows `SelectedPupil` with a Change link to the primary `PupilSearch` page.
- **Merge** — two rows replace the single "Pupil name" row:
  - **"First record to merge"** has a Change link to the primary `PupilSearch` page.
  - **"Second record to merge"** has a Change link to the match `PupilSearch` page.
  - Both rows have one format: `"{Firstname} {Surname} (CYPMD ID: {Cypmd_Id}, UPN: {Identifier}, date of birth: {d MMMM yyyy})"`, for example `"John Doe (CYPMD ID: CYPMD456, UPN: UPN002, date of birth: 2 February 2010)"`. On a 16-19 window the label is `ULN`, because a 16-19 student has a ULN and no UPN.
  - A detail with no value is left out. If the date of birth cannot be parsed, the row shows the stored value. `MergeRecordDisplays` builds both rows, for the summary page and for the submitted request pages.
  
  Change links for `PupilSearch` pages use the `PupilSearchPage` action rather than the `Page` action. The back link on the summary page also uses `PupilSearchPage` when the last page in `QuestionHistory` is a `PupilSearch` page.

Each question row shows the resolved question title and display answer. Radio answers show their label (not raw value). File uploads show filename and page count. Dates show as "5 January 2026" (day without leading zero, full month name, four-digit year).

The user can click "Change" on any question row to return to that page (`fromSummary=true`). When they submit from a summary-edit page, only pages up to and including the edited page are kept in history — any later pages that depended on a changed radio branch are trimmed.

From the Summary, the user can:
- **Submit the request** → `POST /Journey/{windowId}/summary`
- **Save and continue later** → `POST /Journey/{windowId}/draft`

---

## Stage 5a — Submission

**URL:** `POST /Journey/{windowId}/summary`  
**Controller:** `JourneyController.SummaryConfirm`

### What happens

1. **Duplicate-request check** — `HasSubmittedRequestAsync` (called from `PupilSearchPost`) / `CheckForConflictAsync` (called from `ConfirmRequestAsync`) queries `ChangeRequests` for an existing `Submitted` row matching `WindowId + PupilId + OrganisationUrn` (excluding the current `ReferenceNumber` when one exists). Returns a `DuplicateCheckResult` discriminated record:

   - `NoConflict` — no conflicting request exists, proceed
   - `SelfSubmitted(ReferenceNumber, ConflictingReasonType, ConflictingRequestCategory, ConflictingUserName)` — the current user already has a submitted request
   - `OtherSubmitted(ReferenceNumber, ConflictingReasonType, ConflictingRequestCategory, ConflictingUserName)` — a colleague has a submitted request (identity revealed via `ConflictingUserName`)

   The check runs at two points:

   1. **Pupil selection** (`PupilSearchPost`) — after the user selects a pupil and clicks Continue. Only runs on non-`MatchKey` pages (skipped for the second pupil selector in Merge flows). On conflict, re-renders the page with:
      - A GDS error summary: **"A request has already been submitted for this pupil"** (top-level) + **"Choose another pupil"** (field-level)
      - A MOJ attention banner with a contextual message and a link to the existing request

   2. **Final submission** (`SummaryConfirm`) — catches conflicts that arose between pupil selection and submission (e.g. another user submitted in a different tab). On conflict, re-renders the Summary page with a contextual error message (no banner).

   Both check points produce messages from a 2×2 matrix of **`isSelf` × `reasonsMatch`** (whether the current request's reason type matches the conflicting request's):

   | Scenario | Pupil-search attention banner | Summary error message |
   |---|---|---|
   | **Self + same reason** | "You have already submitted a {topLevelRequest} for {pupilName}. Reference {refNum} [link]. To raise a new request, delete the previously submitted request. Then return to this page to continue." | "You have already submitted a {topLevelRequest} for this pupil." |
   | **Other + same reason** | "Your colleague {userName} has already submitted a {topLevelRequest} for {pupilName}. Reference {refNum} [link]. To raise a new request, delete the previously submitted request. Then return to this page to continue." | "A colleague at your school has already submitted a {topLevelRequest} for this pupil." |
   | **Self + different reason** | "You have already submitted a request of a different type ({topLevelRequest}) for {pupilName}. Reference {refNum} [link]. To raise a new request, delete the previously submitted request. Then return to this page to continue." | "You have already submitted a request of a different type ({topLevelRequest}) for this pupil." |
   | **Other + different reason** | "Your colleague {userName} has already submitted a request of a different type ({topLevelRequest}) for {pupilName}. Reference {refNum} [link]. To raise a new request check with your colleague, and if you want to proceed, delete the previously submitted request. Then return to this page to continue." | "A colleague at your school has already submitted a request of a different type ({topLevelRequest}) for this pupil." |

   `{topLevelRequest}` is mapped from the request category: `"Remove"` → `"pupil removal request"`, `"Include"` → `"pupil inclusion request"`, `"Merge"` → `"pupil merge request"`.

   The `DuplicateRequestException` carries `ConflictType` (`SelfSubmitted` / `OtherSubmitted`) plus `ConflictingReasonType`, `ConflictingRequestCategory`, `ConflictingUserName`, and `ReasonsMatch` so the error message is contextualised without re-querying.

   Idempotency is provided by the reference-number exclusion in `CheckForConflictAsync` (passing the actual `ReferenceNumber` at submit time avoids self-conflict) and the upsert's overwrite behaviour on the existing row.

2. **Build `RequestDocument`** — a structured document containing:
   - Reference number, submitted-at timestamp
   - Submitted-by (user ID and display name from `ICurrentUserService`)
   - School details (URN and name from `ICurrentUserService`)
   - `Pupil` — primary pupil details (from session `SelectedPupil`)
   - `MatchedPupil` — second pupil details (from session `MatchedPupil`, present for Merge only; null otherwise)
   - All answers in submission order (radio answers resolved to labels, dates formatted DD/MM/YYYY, files listed by filename). `PupilSearch` and `Content` pages are excluded from the answers list.

3. **Save request blob** — `IRequestBlobClient.SaveRequestAsync(windowId, document)` writes a JSON file to:
   ```
   Container: {windowId}
   Blob:      request_{referenceNumber}.json
   ```
   The close sweep sends this saved copy to Zendesk.

   `IRequestStateBlobClient.SaveAsync` also writes the full `RequestState` to
   `requests/{referenceNumber}.json` in the same container. The read-only view of a submitted
   request rebuilds its summary from this file.

4. **Upsert DB row** — `IRequestRepository.UpsertAsync(data)` with `Status = Submitted`. If a Draft row already exists for this reference number it is updated to Submitted; otherwise a new row is inserted into `ChangeRequests`. The insert runs in a `Serializable` transaction inside EF's retrying execution strategy. Postgres can cancel one of two concurrent submits with `40001`; EF then re-runs the whole delegate, so the delegate clears the change tracker first. Without that, the retry saved the first attempt's row too and `IX_ChangeRequests_ReferenceNumber` returned a `23505`.

5. **Partial session wipe** — Journey-specific fields are cleared so that back-button resubmit hits `IsSessionReady → false`:
   ```csharp
   s.SelectedWhatToChange = null;
   s.SelectedPupil = null;
   s.QuestionAnswers = new();
   s.QuestionHistory = new();
   // ReferenceNumber and CheckingWindow preserved for Confirmation page
   ```

6. **Redirect** → `GET /Journey/{windowId}/confirmation`

### ChangeRequests database row (submitted)

| Column | Value |
|---|---|
| `Id` | New `Guid` (or existing Draft row's Id) |
| `WindowId` | The checking window GUID |
| `ReferenceNumber` | e.g. `CYPMD_KS4June_A3F8D12` |
| `RequestType` | The chosen reason value from the `useAsRequestType` question (e.g. `not-on-roll`) |
| `Status` | `Submitted` |
| `OrganisationUrn` | School URN (long) |
| `PupilUpn` | Primary pupil's UPN |
| `PupilFirstname` / `PupilSurname` | From session `SelectedPupil` |
| `Submitted` | UTC timestamp (`timestamp without time zone`) |
| `SubmittedById` | DfE Sign-In user GUID |
| `SubmittedByName` | User's display name |

---

## Impersonation preview

During administrator impersonation, journey answers and evidence stay in the distributed cache
that every web replica shares. They never reach the school session, draft rows, request blobs or
evidence blobs.

`DistributedImpersonationPreviewStore` keeps one record for each authenticated session and
impersonation generation. The record holds the journey values and the names of the evidence files.
Each evidence file is a separate cache entry, so a page read does not decrypt every file. Data
Protection protects every entry, and a value that cannot be unprotected fails closed.

The impersonation middleware loads the record once for each request. It loads after it acquires
the PostgreSQL impersonation lock. It saves once, before it commits the session and releases the
lock. The lock is the cross-replica write serialiser, so one replica cannot overwrite the work
of another.

Every entry expires after 15 minutes without activity. When impersonation ends, the service
removes the record and its evidence for the previous generation. Every replica then sees the
removal.

Preview journeys do not write draft or submission records, request blobs, evidence blobs, queue
messages, or notifications. The final submit action shows a preview-only message. Pupil and results
reads continue through the selected establishment and existing read-only access checks. Request
logs carry an impersonation marker and do not include journey answers or pupil data.

## Stage 5b — Save Draft

**URL:** `POST /Journey/{windowId}/draft`  
**Controller:** `JourneyController.SaveDraft`

Available from:
- The **EvidenceUpload page** — button uses `formaction` to override the form's action, so the text area value is included in the POST. The `pageId` is passed so the controller can capture the unsaved text area answer into session before saving.
- The **Summary page** — no `pageId`, answers are already in session.

### What happens

1. If `pageId` is provided: any non-file answers on that page are read from the form and saved to session. This handles the case where the text area has been filled in but not yet submitted. If the posted answers include `country-originally-from`, `OriginCountryLanguageCapture.ApplyAsync` runs first (same as `PagePost`), backfilling `CodeValue` and `OriginCountryCode`/`OriginCountryLanguages` before they're saved — otherwise a re-rendered country page's empty hidden `_code` field would overwrite the good answer with a null code.

2. **Save draft blob** — `IRequestService.SaveDraftAsync(windowId, journey, status)` calls `IRequestStateBlobClient.SaveAsync`, which writes the full `RequestState` as JSON to:
   ```
   Container: {windowId}
   Blob:      requests/{referenceNumber}.json
   ```
   This keeps everything that is necessary to resume the journey: answers, history, pupil selection and reference number. A submitted request uses the same blob.

3. **Upsert DB row** — `IRequestRepository.UpsertAsync(data)` with `Status = InProgress` or `ReadyToSubmit`. It creates the row if it does not exist, or updates it (for example, when the user saves more than one time).

4. **Redirect** → `GET /CheckYourPupilData/{windowId}`

### ChangeRequests database row (draft)

Same structure as submitted, but `Status` is `InProgress` or `ReadyToSubmit`. The `Submitted` column holds the time the draft was last saved.

---

## Stage 6 — Confirmation

**URL:** `GET /Journey/{windowId}/confirmation`  
**Controller:** `JourneyController.Confirmation`

Reads `ReferenceNumber` and `CheckingWindow.EndDate` from the remaining session state. If either is absent, redirects to Check Your Pupil Data. Otherwise displays the reference number and the window close deadline.

---

## Session structure (`RequestState`)

`RequestState` (`Application/Journey/RequestState.cs`) is serialised to JSON and stored in the ASP.NET distributed session under the key `request_{windowId}`.

| Property | Type | Set at |
|---|---|---|
| `SelectedWhatToChange` | `WhatToChange?` | Stage 2 |
| `CheckingWindow` | `CheckingWindowDto?` | Stage 2 |
| `SelectedPupil` | `PupilDto?` | Stage 3 — primary `PupilSearch` page |
| `SelectedPupilId` | `string?` | Stage 3 — primary `PupilSearch` page |
| `SelectedPupilLabel` | `string?` | Stage 3 — primary `PupilSearch` page |
| `MatchedPupil` | `PupilDto?` | Stage 3 — match `PupilSearch` page (Merge only) |
| `MatchedPupilId` | `string?` | Stage 3 — match `PupilSearch` page (Merge only) |
| `MatchedPupilLabel` | `string?` | Stage 3 — match `PupilSearch` page (Merge only) |
| `ReferenceNumber` | `string?` | Stage 3 — primary `PupilSearch` page |
| `QuestionAnswers` | `Dictionary<string, QuestionAnswer>` | Stage 3 (question pages) |
| `QuestionHistory` | `List<string>` | Stage 3 (all pages including `PupilSearch`) |
| `OriginCountryCode` | `string?` | Stage 3 — any page POST answering `country-originally-from` (see [Conditional question optionality](#conditional-question-optionality-optionalwhen)); also recomputed on Save Draft (Stage 5b) if that page's answers are being saved |
| `OriginCountryLanguages` | `List<string>?` | Stage 3 — same as above |
| `SelectedNextStep` | `NextSteps?` | Not used in journey (future) |

`IsSessionReady` checks that `SelectedWhatToChange` and `CheckingWindow` are non-null. Pupil selection is handled in-journey via `PupilSearch` pages and is not required before the journey begins. Any action that fails this check redirects to Check Your Pupil Data.

---

## Blob storage layout

All blobs for a checking window share a container named by the window's GUID:

```
Container: f34d285b-8660-4d12-9c30-787328deaa0a   ← windowId
│
├── request_{referenceNumber}.json                  ← Submitted RequestDocument (sent by the close sweep)
│
├── requests/
│   └── {referenceNumber}.json                      ← Serialised RequestState (draft and submitted)
│
└── evidence-uploads/
    └── {guid}                                      ← Uploaded PDF bytes (no extension)
```

Question flow configs are **not** in blob storage. They ship inside the release image and are read
from `{ContentRootPath}/Data/QuestionFlows/` in every environment (see
`docs/technical/journeys/question-flow-deployment.md`):

```
Data/QuestionFlows/
├── Add_KS4Autumn.json                              ← Add flow config (KS4 Autumn)
├── Add_KS4June.json                                ← Add flow config (KS4 June)
├── Include_KS4Autumn.json                          ← Include flow config (KS4 Autumn)
├── Include_KS4June.json                            ← Include flow config (KS4 June)
├── Include_Post16.json                             ← Include flow config (16-19)
├── IncorrectGrade_KS4Autumn.json                   ← Incorrect grade flow config (KS4 Autumn)
├── IncorrectGrade_Post16.json                      ← Incorrect grade flow config (16-19)
├── Merge_KS4Autumn.json                            ← The same merge journey for KS4 Autumn
├── Merge_KS4June.json                              ← Merge flow config (KS4 June)
├── Merge_Post16.json                               ← Merge flow config (16-19)
├── MissingQualification_KS4Autumn.json             ← Missing qualification flow config (KS4 Autumn)
├── MissingQualification_Post16.json                ← Missing qualification flow config (16-19)
├── Remove_KS2.json                                 ← Remove flow config (KS2)
├── Remove_KS4Autumn.json                           ← Remove flow config (KS4 Autumn)
├── Remove_KS4June.json                             ← Remove flow config (KS4 June)
├── Remove_Post16.json                              ← Remove flow config (16-19)
├── ResultDoesNotBelong_KS4Autumn.json              ← Result does not belong flow config (KS4 Autumn)
└── ResultDoesNotBelong_Post16.json                 ← Result does not belong flow config (16-19)
```

---

## Guard rails and failure modes

**Navigation guards** — `GetNavigationGuard` prevents URL manipulation to skip pages or jump branches. Attempts to access an out-of-order page redirect to the correct next page. This applies equally to `PupilSearch` pages and question pages.

**Double-submit on confirmation** — there is no separate "already submitted" check. Three things stop a second submit of one request (back button, double click, network retry):

- The partial session wipe after the first submit. `IsSessionReady` then returns false, and the next POST redirects to Check Your Pupil Data.
- `UpsertAsync` keys on the reference number, so a second write updates the same row. The blob writes overwrite the same names.
- `CheckForConflictAsync` excludes the request's own reference number, so a request never conflicts with itself.

**Draft before submission** — if a draft row (`InProgress` or `ReadyToSubmit`) exists when submission occurs, `UpsertAsync` updates it to `Submitted`. It does not insert a duplicate. A draft row therefore never exists beside a submitted row for the same reference number.

**Session expiry** — the session has a sliding idle timeout. The default is 60 minutes (`SessionServiceCollectionExtensions.DefaultIdleMinutes`), and the `SearchAnalytics:SessionIdleMinutes` setting can change it. The sign-in cookie has its own sliding expiry. The `DfeSignIn:IdleTimeoutMinutes` setting gives the time (the default is 30 minutes). A request renews the cookie when the `DfeSignIn:RenewalIntervalMinutes` time has passed since the cookie was issued or last renewed. The default is 1 minute. Each renewal writes the sign-in ticket to the distributed cache. A user has one sign-in session (`DfeSignIn:SingleSessionPerUser`, default true): a sign-in in a second browser ends the session in the first browser, and the first browser goes to sign-in on its next request. With the defaults, a user stays signed in while their requests are less than 29 minutes apart. The service sends the `DfeSignIn:IdleTimeoutMinutes` time to DfE Sign-in as the OpenID Connect `max_age` parameter. This parameter asks DfE Sign-in for a new sign-in when the last sign-in there is older than that time. When DfE Sign-in sends the user back, the service checks the `auth_time` claim of the ID token. The user sees the Sign in again page when the claim is older than that time plus the tolerance. DfE Sign-in did not return the claim in a test on 9 December 2026. So a token with no claim is accepted unless the `DfeSignIn:RequireAuthTime` setting is true. The default is false. Until DfE Sign-in sends `auth_time`, the service cannot prove a new sign-in. A browser can remove `max_age`, and the service does not detect it. The service logs an Information line for each ID token it accepts with no `auth_time`. If these lines stop in an environment while users still sign in, DfE Sign-in sends `auth_time`. Then set `DfeSignIn:RequireAuthTime` to true in that environment. The `DfeSignIn:SignInAgeToleranceMinutes` setting gives the tolerance (the default is 5 minutes). If the session expires during a journey, `IsSessionReady` returns false and the user goes to Check Your Pupil Data. Uploaded files stay in blob storage with no owner. A saved draft stays available through its `requests/` blob and its database row.
