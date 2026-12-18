# CYPMD Performance Tests

This project contains a reusable k6 performance and journey-testing framework for validating CYPMD amendment and Results Enquiry journeys.

The suite currently contains 36 registered journeys covering:

- KS2 Remove requests
- KS4 amendments
- 16 to 19 amendments
- 16 to 19 Results Enquiries

Journeys are configuration-driven rather than being implemented as individual k6 scripts. Shared behaviour such as authentication, pupil selection, navigation, question handling, evidence upload, submission and cleanup is implemented once and reused by journey configurations.

The suite also tests the file downloads on the Check your pupil data page. See [Download tests](#download-tests).

---

# Quick start

The k6 entry points are:

```text
tests/journey.ts     amendment and Results Enquiry journeys
tests/downloads.ts   Check your pupil data downloads
```

## Type check

```bash
npx tsc --noEmit -p tsconfig.json
```

## Smoke test

Runs a single safe amendment journey:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=smoke tests/journey.ts
```

## Download smoke test

Downloads the ZIP file and one single CSV file for each window:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=smoke tests/downloads.ts
```

## Run a single journey

For example:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=single -e JOURNEY=ks4-remove-pupil-died tests/journey.ts
```

## Run Add Pupil

Add Pupil generates pupil data from the run ID. Set `RUN_ID` to reuse a run ID. Leave it unset to generate one, which is printed at the start of the run:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=single -e JOURNEY=ks4-add-pupil tests/journey.ts
```

## Full regression

The regression profile runs all 36 registered journeys sequentially:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=regression -e RUN_ID=reg-01 tests/journey.ts
```

Set `JOURNEY_WINDOWS` to run journeys from one or more windows:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=regression -e JOURNEY_WINDOWS=ks2 tests/journey.ts

k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=regression -e JOURNEY_WINDOWS=ks2,post16 tests/journey.ts
```

> NOTE: Regression includes Add Pupil and Results Enquiry journeys. Each one is cleaned up after submission, the same as amendment journeys.

## Repeat journeys without concurrency

Run 50 journeys sequentially, with a two-second pause after each journey:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=sequential -e SEQUENTIAL_ITERATIONS=50 -e SEQUENTIAL_PAUSE_SECONDS=2 tests/journey.ts
```

Do not combine any profile with CLI `--vus`, `--iterations`, `--duration` or `--stages`; the profile defines the execution model.

For example, do not run:

```bash
k6 run --vus 2 --iterations 2 -e PROFILE=regression tests/journey.ts
```

k6 can reject these options because they override the scenario configuration defined by the test framework.

---

# Profiles

## Journey profiles

`tests/journey.ts` supports six execution profiles.

| PROFILE | Journeys | Execution | Purpose |
| --- | --- | --- | --- |
| `smoke` | `ks4-remove-pupil-died` | 1 VU, 1 iteration | Check that the framework and target environment are working |
| `single` | Journey specified by `JOURNEY` | 1 VU, 1 iteration | Run and debug one journey |
| `regression` | All journeys in `JOURNEY_WINDOWS`, or all 36 when unset | Sequential, each journey once | Full functional regression of the selected window journeys |
| `sequential` | Repeating weighted journey schedule | 1 VU, configured iteration count and pause | Repeated journeys without overlap within this test instance |
| `concurrent` | Weighted journey schedule | One iteration per VU, started together | Run a fixed number of journeys concurrently |
| `load` | Weighted journey schedule | Constant arrival rate | Generate a workload at a target arrival rate. Can also run downloads beside the journeys: see [Mixed load with downloads](#mixed-load-with-downloads) |

If `PROFILE` is not supplied:

- `JOURNEY=all` selects `regression`
- any other `JOURNEY` selects `single`
- specifying neither is an error

## Download profiles

`tests/downloads.ts` supports three execution profiles. Each one is described in [Download tests](#download-tests).

| PROFILE | Execution | Purpose |
| --- | --- | --- |
| `smoke` | 1 VU, each target once | Check that the downloads work |
| `load` | Constant arrival rate | Downloads at a target rate |
| `stress` | Ramping arrival rate: up to a peak, hold, then down | Find the rate at which the service stops coping |

`PROFILE` is required.

---

# Safety and known limitations

## Request cleanup

Every request created by the framework is cleaned up after successful submission. This applies to all journey types, including Add Pupil and Results Enquiry. The application allows only one amendment request per pupil, so without cleanup the same pupil could not be amended again.

If the cleanup call fails, the framework tries once more when the journey has a reference number. If the journey fails before it gets a reference number, the framework cannot clean up. Find and withdraw that request by hand in the application.

The implementation lives in:

```text
journeys/cleanup-request.ts
```

Submitted requests are withdrawn by the application, which leaves them in the `Withdrawn` state. The request is not physically deleted.

---

# Architecture

## Amendment flow

A typical amendment journey follows this server-side flow:

```text
Check Your Pupil Data
        ↓
What To Change
        ↓
Pupil Search
        ↓
Question Flow
        ↓
Summary
        ↓
Submit
        ↓
Confirmation
        ↓
Cleanup
    (request withdrawn)
```

Not every journey contains every step. For example, Add Pupil does not start with a pupil search.

Results Enquiry is a separate flow family and has its own start and submission behaviour.

---

# Project structure

The framework is organised into the following layers:

- `journey-config/`: describes individual journeys and contains the central journey registry
- `journeys/`: reusable journey flow functions
- `lib/`: shared HTTP, assertions, authentication, configuration, workload and test-data helpers
- `types/`: shared TypeScript types
- `tests/`: k6 entry point

```text
DfE.CheckPerformanceData.PerformanceTests/
├── data/
│   └── evidence-upload.pdf
├── journey-config/
│   ├── registry.ts
│   ├── ks2/
│   │   └── remove/
│   │       └── *.ts
│   ├── ks4/
│   │   ├── add/
│   │   │   └── add-pupil.ts
│   │   ├── include/
│   │   │   └── include-pupil.ts
│   │   ├── merge/
│   │   │   └── merge-duplicate-pupils.ts
│   │   └── remove/
│   │       └── *.ts
│   └── post16/
│       ├── merge/
│       │   └── merge-duplicate-students.ts
│       ├── remove/
│       │   └── *.ts
│       └── results-enquiry/
│           ├── pupils.ts
│           └── *.ts
├── journeys/
│   ├── answer-question.ts
│   ├── cleanup-request.ts
│   ├── find-draft-request.ts
│   ├── pupil-search.ts
│   ├── run-journey.ts
│   ├── save-request.ts
│   ├── start-amendment.ts
│   ├── start-results-enquiry.ts
│   ├── submit-request.ts
│   └── upload-evidence.ts
├── lib/
│   ├── workload.ts
│   ├── download-workload.ts
│   ├── downloads.ts
│   ├── journey-selection.ts
│   ├── metrics.ts
│   ├── run-id.ts
│   ├── navigation.ts
│   ├── assertions.ts
│   ├── failure-context.ts
│   ├── failure-reasons.ts
│   ├── antiforgery.ts
│   ├── auth.ts
│   ├── config.ts
│   ├── pupil-selection.ts
│   ├── test-data.ts
│   └── windows.ts
├── tests/
│   ├── downloads.ts
│   └── journey.ts
└── types/
    └── ...
```

`tests/journey.ts` runs the journeys. `tests/downloads.ts` runs the downloads only.

---

# Journey runner

## `journeys/run-journey.ts`

`run-journey.ts` is the generic journey engine.

A journey is primarily described by a `JourneyConfig`, rather than being implemented as a standalone script.

For amendment journeys the runner:

1. starts the amendment
2. performs pupil search where configured
3. executes configured question steps
4. handles evidence upload where required
5. reaches the summary
6. completes the journey using its configured completion mode

The configured completion mode can be:

```text
submit
```

or:

```text
save-for-later
```

The runner returns:

```text
{ referenceNumber, completion }
```

No individual amendment type is hard-coded into the generic runner.

---

# Amendment bootstrap

## `journeys/start-amendment.ts`

Implements the common amendment startup flow used by amendment journeys.

The appropriate `WindowProfile` determines the window-specific route and page expectations.

---

# Results Enquiry bootstrap

## `journeys/start-results-enquiry.ts`

Results Enquiry uses a separate start flow rather than forcing Results Enquiry behaviour through the amendment bootstrap.

Results Enquiry configs can also define `preSteps` that are executed before pupil selection.

---

# Pupil search

## `journeys/pupil-search.ts`

Handles pupil/student search and selection.

The journey configuration controls values including:

- page ID
- expected heading
- expected redirect
- pupil filtering where required

The framework also supports journeys requiring more than one pupil search, such as Merge Duplicate Pupils.

---

# Question engine

## `journeys/answer-question.ts`

Reusable engine for answering configured journey pages.

Answers can contain:

- individual string values
- repeated or multi-value fields
- values calculated for the current iteration

Iteration-aware answers are used by journeys such as Add Pupil, where generated test data must differ between iterations.

---

# Evidence upload

## `journeys/upload-evidence.ts`

Handles evidence-file upload.

The live evidence flow uses the evidence page's upload `formaction` and performs a multipart POST.

The observed flow is:

```text
Evidence page
      ↓
multipart upload
      ↓
302 back to evidence page
      ↓
verify uploaded filename
      ↓
refresh antiforgery token
      ↓
submit evidence answers
```

The default evidence file is:

```text
data/evidence-upload.pdf
```

---

# Completion

## `journeys/submit-request.ts`

Submits an amendment from its summary page and obtains the resulting reference number from the confirmation page.

## `journeys/save-request.ts`

Uses the application's "Save and continue later" behaviour.

The button field name and form action are read from the page rather than being hard-coded.

## `journeys/find-draft-request.ts`

Finds a saved draft associated with the relevant pupil.

The helper throws unless exactly one draft matches.

This is intentional. Ambiguous matching must not result in one test run cleaning up another run's request.

---

# Amendment request cleanup

## `journeys/cleanup-request.ts`

This performs post-test cleanup for amendment requests. Cleanup lets the same pupil be amended again, because the application allows only one amendment request per pupil.

Draft requests are deleted. Submitted requests are withdrawn by the application, which leaves them in the `Withdrawn` state.

`tests/journey.ts` performs this cleanup after every successful submission, for all journey types.

---

# Journey registry

## `journey-config/registry.ts`

The registry contains every journey available to the test runner.

`lib/journey-selection.ts` uses the registry for:

- single-journey lookup
- regression ordering
- journey classification
- weighted workload selection

## KS2 journeys

```text
ks2-remove-added-after-summer-term
ks2-remove-assessments-deferred
ks2-remove-child-missing-education
ks2-remove-elective-home-education
ks2-remove-english-not-first-language
ks2-remove-life-limiting-illness
ks2-remove-permanent-exclusion
ks2-remove-permanently-excluded
ks2-remove-permanently-left-england
ks2-remove-pupil-died
ks2-remove-social-care-involvement
```

The KS2 journeys are configured in `journey-config/ks2/remove/`. They use the `ks2` window profile and the shared `isIncluded` pupil filter in `lib/pupil-inclusion.ts`, which reads the `INCLUDED` stamp. The Confirm journey is not included.

KS2 has one change type. Its What to change page redirects to the first journey page, which then redirects to pupil search. The `ks2` profile has no `whatToChangeHeading`, so `startAmendment` requires that redirect and skips the What to change POST (see `journeys/start-amendment.ts`).

## KS4 journeys

```text
ks4-add-pupil
ks4-include-pupil
ks4-merge-duplicate-pupils
ks4-remove-admitted-following-exclusion
ks4-remove-admitted-from-abroad
ks4-remove-child-missing-education
ks4-remove-dual-registered-moved
ks4-remove-elective-home-education
ks4-remove-life-limiting-illness
ks4-remove-permanently-excluded
ks4-remove-permanently-left-england
ks4-remove-pupil-died
ks4-remove-social-care-involvement
ks4-remove-year-group-change-higher
ks4-remove-year-group-change-lower
```

## 16 to 19 journeys

```text
post16-merge-duplicate-students
post16-remove-not-at-end
post16-remove-not-on-roll
post16-remove-other
post16-remove-student-died
post16-results-enquiry-incorrect-grade-not-whole-cohort
post16-results-enquiry-incorrect-grade-whole-cohort
post16-results-enquiry-missing-qualification-not-whole-cohort
post16-results-enquiry-missing-qualification-whole-cohort
post16-results-enquiry-result-does-not-belong
```

There are currently 36 registered journeys.

---

# Results Enquiry (16 to 19)

The `ResultsEnquiry` journey type covers the 16 to 19 Results Enquiry flow.

Configs are stored in:

```text
journey-config/post16/results-enquiry/
```

| Journey ID | Config file | Selection |
| --- | --- | --- |
| `post16-results-enquiry-incorrect-grade-not-whole-cohort` | `incorrect-grade-not-whole-cohort.ts` | Single student from enquiry pool |
| `post16-results-enquiry-incorrect-grade-whole-cohort` | `incorrect-grade-whole-cohort.ts` | Cohort count 2, then student from enquiry pool |
| `post16-results-enquiry-missing-qualification-not-whole-cohort` | `missing-qualification-not-whole-cohort.ts` | Single student from enquiry pool |
| `post16-results-enquiry-missing-qualification-whole-cohort` | `missing-qualification-whole-cohort.ts` | Cohort count 5, then student from enquiry pool |
| `post16-results-enquiry-result-does-not-belong` | `result-does-not-belong.ts` | Single student from enquiry pool |

Routes, live page headings and submitted answer values were confirmed against the running application when the configs were created.

Each config uses `preSteps` where necessary to answer issue-type and cohort-scope questions before pupil search.

## Results Enquiry pupil pool

Enquiry pupils are derived at load time from the 16 to 19 results file. `setup()` finds the newest copy of that file (see `lib/release-lookup.ts` under [Shared libraries](#shared-libraries)).

`lib/test-data.ts` matches each results row to a pupil by `CYPMD_ID`. It sets the pupil's `resultKey` to `QAN|SESSION|SOURCE`, and its `resultQan` and `resultGrade` to the `QAN` and `GRADE` of the pupil's first result. Pupils with no result are not enquiry pupils.

Results Enquiry configurations use `isEnquiryPupil` (pupil has a `resultKey`) as the pupil filter, and `enquiryResultKey` to read the key.

The two incorrect-grade journeys use `isRevisableEnquiryPupil` as the filter. It keeps only pupils whose QAN has a grade scale that offers a grade other than the current one. `revisedGradeFor` returns the first such grade, and it always differs from the current `GRADE`. The grade `1` is valid only for QANs `60146084` and `60148366`, so a fixed grade fails validation for other QANs.

Selection is deterministic:

```text
iteration % pupils.length
```

Record IDs and result keys are regenerated when the data is seeded, so `CYPMD_ID` is used as the join key and nothing is hard-coded.

> NOTE: The pool follows the results file of the newest release in storage. Publishing a newer release changes the pool.

---

# Window profiles

## `lib/windows.ts`

Window-specific behaviour is defined using `WindowProfile`.

Each profile contains:

- window ID (stable across reseeds)
- file names of the pupil and, where used, results data
- expected page headings
- other window-specific configuration

Current profiles:

| Key | Window | Data files | Headings |
| --- | --- | --- | --- |
| `ks4` | KS4 | `8604070_pupils.json` | "Check your pupil data" / "What pupil data would you like to amend?" |
| `ks2` | KS2 | `8604070_pupils.json` | "Check your pupil data" (no What to change heading: the window auto-starts its only change type) |
| `post16` | 16 to 19 | `8604070_pupils.json`, `8604070_results.json` | "Check your student data" / "What student data would you like to amend?" |

The profiles hold no release or exercise GUIDs. Seeding creates new GUIDs each time, so `setup()` resolves the file paths at run time. See `lib/release-lookup.ts` under [Shared libraries](#shared-libraries).

A journey selects 16 to 19 using:

```typescript
window: "post16"
```

A configuration without an explicit `window` uses KS4.

16 to 19 pupil suggestions exclude non-included records by default.

16 to 19 journeys use `isIncluded` from:

```text
lib/pupil-inclusion.ts
```

to select included students.

The KS4 Include journey (`ks4-include-pupil`) selects pupils with the `includable` flag. Ingress writes that flag from the `INCLUDABLE` value in the pupil file. The suite does not read supplier codes to decide eligibility.

---

# Shared libraries

## `lib/navigation.ts`

Provides common HTTP navigation and form-post functionality, including multi-value form data and multipart upload support.

## `lib/assertions.ts`

Provides shared response and page assertions.

Failure messages contain the URL, the HTTP status, the expected heading or redirect location, and the configured expectation. They do not contain rendered page text, because that text can hold pupil names and k6 writes failure messages to its logs.

A failure message also gives the failure reason, the UTC time, the journey, the step and the page details. A response of 1 second or more writes a `Slow response` line. See [Journey log output](#journey-log-output).

## `lib/failure-context.ts` and `lib/failure-reasons.ts`

`failure-context.ts` holds the current journey, iteration, step and request reference of each VU. The request helpers in `lib/navigation.ts` record the step. The assertions record why a check failed.

`failure-reasons.ts` lists the failure reasons and their report labels, and makes the `journey_failures` thresholds. It has no k6 imports, so the report can use it.

## `lib/release-lookup.ts`

Finds the pupil and results files for each window the selected journeys use, before any journey runs. A run of KS4 journeys does not read KS2 files. `setup()` calls `resolveWindowBlobs` for each of those windows.

The lookup reads the admin storage browser for the window's container. It walks `exercises/`, then each `releases/` folder, then each `data/` folder. It takes the file with the latest Last modified time for each required file name. It fails when:

- a required file is not in any release
- two copies of the same file have the same Last modified time
- a Last modified cell does not match `yyyy-MM-dd HH:mm`

The lookup parses HTML from the storage browser. A change to that page can break it.

The lookup sends one request for each folder, so it can take several minutes when a window has many exercises and releases. Setup logs its progress:

```text
Loading test data for ks4. This can take several minutes.
ks4: finding the newest release in admin storage...
ks4: searching 30 exercises...
ks4 pupil blob: exercises/<exercise id>/releases/<release id>/data/8604070_pupils.json
ks4: downloading pupil data...
Loaded 242 pupils for ks4 in 2.2 s
Setup complete in 3.7 s. Starting journeys.
```

The lines hold window keys, counts, blob paths and times only.

> NOTE: The lookup takes the newest release folder. It does not check `CurrentReleaseId`. A newer release that failed or was not published can therefore supply the data. Remove old or failed release folders from storage if this matters.

## `lib/antiforgery.ts`

Handles antiforgery-token extraction used by forms.

## `lib/auth.ts`

Handles test authentication.

Impersonation authentication runs for each iteration because k6 clears the VU cookie jar between iterations. Cookie mode reapplies the existing cookie for each iteration and validates the protected page once in setup.

The test environment uses either the application's development impersonation endpoint or an externally obtained application cookie.

## `lib/config.ts`

Contains common framework configuration.

`BASE_URL` defaults to:

```text
http://localhost:8080
```

Override it using:

```text
-e BASE_URL=<target>
```

## `lib/journey-selection.ts`

Handles:

- journey lookup
- journey classification
- regression ordering
- weighted load selection

## `lib/workload.ts`

Defines:

- profiles
- k6 scenarios
- thresholds
- workload validation
- safety guards

## `lib/workload-config.ts`

Provides shared positive-number, duration, arrival-count, VU-pool and scenario-execution validation. It is used by both journey and download profiles.

## `lib/metrics.ts`

Defines custom metrics used to determine whether expected business journeys actually completed.

These include:

```text
journey_completion
journeys_completed
```

Business metrics show the journey outcome and timing. The HTML report shows them at the top. They do not change pass or fail.

```text
journey_duration
journey_pause_duration
journey_active_duration
pupil_search_duration
evidence_upload_duration
submission_duration
submissions
journey_failures         one sample per failed journey, tagged with its reason and journey
```

Download metrics. One sample for each download:

```text
download_success         rate of downloads that passed every check
downloads_completed      count of downloads that passed every check
download_zip_duration    HTTP time of the ZIP request
download_csv_duration    HTTP time of the single CSV request
download_bytes           size of the downloaded file
```

## `lib/downloads.ts`

Downloads one file and checks it. It also reads `DOWNLOAD_WINDOWS` and `DOWNLOAD_KINDS`, and gives the download thresholds. Both entry points use it.

## `lib/download-workload.ts`

Defines the profiles, scenarios and thresholds of `tests/downloads.ts`.

---

# Configuration-driven testing

Journey behaviour is primarily expressed as configuration.

Example:

```typescript
{
    id: "ks4-remove-pupil-died",
    journeyType: "Remove",
    reason: "Pupil died",
    pupilSearch: {
        pageId: "select-pupil",
        expectedHeading: "What is the name of the pupil to be removed?",
        expectedRedirect: "/page/reason",
    },
    completion: "submit",
    steps: [
        {
            pageId: "reason",
            expectedHeading: "Why are you asking to remove",
            answers: {
                Q_Reason: "pupil-died",
            },
            expectedRedirect: "page/pupil-died",
        },
    ],
}
```

This allows new journeys to reuse the same HTTP and flow implementation where the application behaviour is genuinely shared.

---

# Environment variables

| Variable | Used by | Meaning |
| --- | --- | --- |
| `BASE_URL` | all | Target URL. Defaults to local application |
| `SETUP_TIMEOUT` | journey and download runs | k6 setup timeout using `Ns` or `Nm`, default `5m` |
| `PROFILE` | all | `smoke`, `single`, `regression`, `sequential`, `concurrent` or `load` |
| `JOURNEY` | single/regression | Journey ID. `all` is accepted with regression |
| `JOURNEY_WINDOWS` | load/sequential/concurrent/regression | Comma-separated windows: `ks2`, `ks4`, `post16`. Default: all |
| `PAGE_PAUSE_SECONDS` | all journey profiles | Fixed or random pause between page actions. For example `5` or `3-8`. Default `0`; maximum `300` |
| `RUN_ID` | Add Pupil | Optional run identifier. Generated in `setup()` when unset |
| `SEQUENTIAL_ITERATIONS` | sequential | Required positive whole number of journeys to run |
| `SEQUENTIAL_PAUSE_SECONDS` | sequential | Required pause after each journey; finite number of at least 0, including fractions |
| `CONCURRENT_ITERATIONS` | concurrent | Required positive whole number of journeys to start concurrently |
| `LOAD_RATE_PER_MINUTE` | load | Iterations started per minute |
| `LOAD_DURATION` | load | Load duration using `Ns` or `Nm` format |
| `LOAD_PREALLOCATED_VUS` | load | Number of pre-allocated VUs |
| `LOAD_MAX_VUS` | load | Maximum VUs; must be at least the pre-allocated VU count |
| `JOURNEY_WEIGHTS` | load/sequential/concurrent | JSON journey-to-weight mapping |
| `AUTH_MODE` | all | `impersonate` for local execution or `cookie` for an HTTPS DEV environment. Default: `impersonate` |
| `AUTH_COOKIE_NAME` | cookie mode | Application authentication cookie name, normally `.AspNetCore.Cookies` |
| `AUTH_COOKIE_VALUE` | cookie mode | Opaque externally obtained cookie value. Prefer `AUTH_COOKIE_FILE` |
| `AUTH_COOKIE_FILE` | cookie mode | Absolute path to a file containing only the opaque cookie value. Keep it outside the repository |
| `DOWNLOAD_RATE_PER_MINUTE` | load (mixed), downloads load | Downloads started per minute. In `tests/journey.ts` it adds the download scenario |
| `DOWNLOAD_PREALLOCATED_VUS` | load (mixed), downloads load/stress | Pre-allocated VUs for downloads |
| `DOWNLOAD_MAX_VUS` | load (mixed), downloads load/stress | Maximum VUs for downloads |
| `DOWNLOAD_WINDOWS` | load (mixed), all download profiles | Comma-separated windows: `ks2`, `ks4`, `post16`. Default: all |
| `DOWNLOAD_KINDS` | load (mixed), all download profiles | Comma-separated kinds: `zip`, `csv`. Default: both |
| `DOWNLOAD_DURATION` | downloads load | Duration using `Ns` or `Nm` format |
| `DOWNLOAD_PEAK_RATE_PER_MINUTE` | downloads stress | Highest download rate |
| `DOWNLOAD_RAMP_DURATION` | downloads stress | Time to go up to the peak rate, and down again |
| `DOWNLOAD_HOLD_DURATION` | downloads stress | Time at the peak rate |
| `DOWNLOAD_MIN_COMPLETED` | load (mixed), downloads load/stress | Optional minimum count of completed downloads. Values must be from 1 to the expected start count. Load defaults to 100 percent of expected starts. Stress defaults to N-1 of expected starts, with a minimum of 1 when N is 1 |
| `ZIP_P95_THRESHOLD_MS` | all download profiles and mixed load | ZIP p95 limit in milliseconds. Default: 2000, marked PROVISIONAL |
| `CSV_P95_THRESHOLD_MS` | all download profiles and mixed load | CSV p95 limit in milliseconds. Default: 2000, marked PROVISIONAL |
| `DOWNLOAD_BASELINE` | all download profiles | Path to a download baseline. Every download must match it exactly. See [Download baseline](#download-baseline) |
| `DOWNLOAD_BASELINE_RECORD` | all download profiles | `true` records a download baseline in setup. Do not set it with `DOWNLOAD_BASELINE` |

Profile-specific variables are rejected under other profiles. `JOURNEY_WEIGHTS` is accepted only by `load`, `sequential` and `concurrent`. `JOURNEY_WINDOWS` is accepted by `load`, `sequential`, `concurrent` and `regression`. Download-only variables are invalid in `tests/journey.ts`. `ZIP_P95_THRESHOLD_MS` and `CSV_P95_THRESHOLD_MS` require `DOWNLOAD_RATE_PER_MINUTE` in a mixed load. Mixed load uses `LOAD_DURATION`, not `DOWNLOAD_DURATION`.

---

# RUN_ID and Add Pupil

`ks4-add-pupil` generates deterministic test data from the run ID. `setup()` uses `RUN_ID` when it is set. Otherwise it generates one, such as `auto-mw0sccon-qw5p`. Every VU in the run uses the same run ID.

The generated surname is:

```text
Add + 5-letter RUN_ID hash + 3-letter iteration code
```

Example:

```text
Addjrmfcaaa
```

Properties:

- the same `RUN_ID` and iteration always generate the same surname
- different iterations in one run receive different surnames
- the generated value contains letters only
- up to 17,576 iteration codes are supported
- `RUN_ID` accepts 1–32 letters, digits, `-` or `_`
- uncontrolled randomness is not used

A different run ID gives fresh Add Pupil data. Leave `RUN_ID` unset for a new run. Set it to repeat a run with the same surnames.

Different `RUN_ID` values can rarely map to the same 5-letter hash code. When you set `RUN_ID`, use a distinct descriptive identifier.

Missing or invalid configuration fails before application requests are sent. An invalid `RUN_ID` stops `setup()` before any request.

Example, to reuse a run ID:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=single -e JOURNEY=ks4-add-pupil -e RUN_ID=run-01 tests/journey.ts
```

---

# JOURNEY_WINDOWS

The load, sequential, concurrent and regression profiles can select journeys by checking window.

`JOURNEY_WINDOWS` accepts a comma-separated list:

- `ks2`
- `ks4`
- `post16`

It defaults to every window.

```bash
k6 run -e PROFILE=load -e JOURNEY_WINDOWS=ks4 -e LOAD_RATE_PER_MINUTE=<rate> -e LOAD_DURATION=<duration> -e LOAD_PREALLOCATED_VUS=<vus> -e LOAD_MAX_VUS=<max> tests/journey.ts

k6 run -e PROFILE=regression -e JOURNEY_WINDOWS=ks2,post16 tests/journey.ts

k6 run -e PROFILE=sequential -e JOURNEY_WINDOWS=ks2,ks4,post16 -e SEQUENTIAL_ITERATIONS=50 -e SEQUENTIAL_PAUSE_SECONDS=2 tests/journey.ts
```

Unknown or empty window values fail at init. Duplicate values are removed.

The selected windows also determine the pupil and results blobs loaded in setup.

`JOURNEY_WEIGHTS` applies inside the selected windows. A listed journey outside `JOURNEY_WINDOWS` fails at init.
The run stops instead of silently ignoring the journey.

# PAGE_PAUSE_SECONDS

`PAGE_PAUSE_SECONDS` adds think time before user actions in journey tests.
It does not add pauses to setup, authentication, redirect follow, cleanup or the download scenario.

Set a fixed number of seconds:

```bash
k6 run -e PROFILE=single -e JOURNEY=ks4-remove-pupil-died -e PAGE_PAUSE_SECONDS=5 tests/journey.ts
```

Set a range for a random pause on each page:

```bash
k6 run -e PROFILE=single -e JOURNEY=ks4-remove-pupil-died -e PAGE_PAUSE_SECONDS=3-8 tests/journey.ts
```

The value defaults to `0`. It accepts fractions, such as `2.5`, and a range must have a smaller first value.
Each value must stay between `0` and `300` seconds. Invalid values fail at init.

The HTML report records:

- `journey_duration`: wall-clock journey time, including page pauses;
- `journey_pause_duration`: time spent in page pauses;
- `journey_active_duration`: wall-clock journey time without page pauses.

`pupil_search_duration`, `evidence_upload_duration` and `submission_duration` exclude the page pauses. You can compare them between runs with different `PAGE_PAUSE_SECONDS` values.

Page pauses increase journey duration and the number of concurrent journeys.
The load profile estimates the minimum journey VUs from the selected schedule and maximum page pause.
Increase `LOAD_MAX_VUS` when k6 reports dropped iterations.

The run checks the pauses against the profile's time limit at init. The check uses the maximum pause for each page:

- `smoke` and `single` stop after 30 minutes. `regression` and `sequential` stop after 2 hours. One VU runs the journeys one after another, so their pauses add up.
- `concurrent` stops after 2 hours. Its journeys run at the same time, so only the longest journey counts.
- `load` runs for `LOAD_DURATION`. When it ends, k6 stops journeys that are still running. A stopped journey skips its cleanup and leaves its request behind. With page pauses, the run gives these journeys more time to finish. The time is the pauses of the longest journey plus 60 seconds. The run prints this time at setup.

# JOURNEY_WEIGHTS

The load, sequential and concurrent profiles can select journeys using weighted scheduling.

`JOURNEY_WEIGHTS` is JSON mapping journey IDs to integer weights.

Example:

```json
{
  "ks4-remove-pupil-died": 2,
  "ks4-include-pupil": 1
}
```

Unlisted journeys receive weight `0`.

Each configured weight must be between:

```text
0 and 1000
```

and the total must not exceed:

```text
10000
```

Invalid journey IDs or invalid weights cause configuration validation to fail before application requests are sent.

## Default workload mix

The default mix for load, sequential and concurrent profiles is provisional.

It gives weight `1` to every journey in the selected `JOURNEY_WINDOWS`. It gives weight `1` to every registered journey when `JOURNEY_WINDOWS` is unset. Add Pupil and Results Enquiry run as often as the other selected journeys. These profiles generate a run ID when `RUN_ID` is unset. Override the mix with `JOURNEY_WEIGHTS` if required.

These weights do not represent agreed production traffic volumes.

Production-like workload percentages must be agreed before using the profile for representative performance testing.

---

# Sequential profile

`PROFILE=sequential` repeats the weighted journey schedule using one VU for `SEQUENTIAL_ITERATIONS` iterations. Each journey, including amendment cleanup, finishes before the next starts. Unlike regression, the schedule repeats until the configured iteration count is reached; it does not necessarily cover every journey.

`SEQUENTIAL_PAUSE_SECONDS` replaces the usual one-second end-of-iteration pause. It applies after successful journeys and failures caught by the journey runner, including after the final journey. Set it to `0` for back-to-back journeys or a positive number for a gap between journeys.

The maximum duration is two hours, including pauses. Choose an iteration count and pause that fit within that limit. The completion threshold requires exactly the configured number of successful journeys; failures or a duration limit that prevents completion cause the test to fail.

The profile uses the same default weights and optional `JOURNEY_WEIGHTS` as load. Add Pupil is in the default mix, so the iteration count cannot exceed 17,576 per run ID.

Throughput depends on journey duration plus the pause; there is no fixed arrival rate or queue of scheduled starts. One VU prevents overlapping journeys within this test instance only, not requests from other test processes or application users.

---

# Concurrent profile

`PROFILE=concurrent` starts one iteration on each VU at scenario start. Set `CONCURRENT_ITERATIONS` to the number of journeys to run:

```bash
k6 run -e PROFILE=concurrent -e RUN_ID=concurrent-01 -e CONCURRENT_ITERATIONS=10 tests/journey.ts
```

Each VU runs one journey from the weighted schedule. The profile uses the default mix or `JOURNEY_WEIGHTS`, as the load and sequential profiles do. Add Pupil is in the default mix, so the count cannot exceed 17,576 per run ID.

With the default mix, KS2 journeys can share a pupil if `CONCURRENT_ITERATIONS` is 53 or more. Keep it at 52 or less. See [KS2 pupil pool](#ks2-pupil-pool).

This profile starts journeys together, but it does not guarantee their submit requests happen at the exact same time. It applies concurrency to full journeys.

---

# Load profile

The load profile uses a constant arrival-rate workload.

`LOAD_RATE_PER_MINUTE` sets how often k6 starts an iteration. Journeys can overlap when one journey lasts longer than the interval between starts. A rate below 60 iterations per minute can still produce overlapping journeys, but the rate alone does not guarantee overlapping submit requests.

A load execution requires:

```text
LOAD_RATE_PER_MINUTE
LOAD_DURATION
LOAD_PREALLOCATED_VUS
LOAD_MAX_VUS
```

Example structure:

```bash
k6 run -e PROFILE=load -e RUN_ID=load-01 -e LOAD_RATE_PER_MINUTE=<rate> -e LOAD_DURATION=<duration> -e LOAD_PREALLOCATED_VUS=<vus> -e LOAD_MAX_VUS=<max> tests/journey.ts
```

> NOTE: The load-profile example deliberately contains placeholders. No production traffic rate, concurrency model or journey distribution has yet been agreed.

## Mixed load with downloads

Set `DOWNLOAD_RATE_PER_MINUTE`, `DOWNLOAD_PREALLOCATED_VUS` and `DOWNLOAD_MAX_VUS` to add a `downloads` scenario. Mixed load computes the download minimum once and uses the same value in its threshold and run settings. It runs beside the journeys for `LOAD_DURATION`, at its own constant arrival rate and with its own VUs. Schools then download files while other schools make requests, as on a deadline day.

```bash
k6 run -e PROFILE=load -e RUN_ID=mixed-01 -e LOAD_RATE_PER_MINUTE=<rate> -e LOAD_DURATION=<duration> -e LOAD_PREALLOCATED_VUS=<vus> -e LOAD_MAX_VUS=<max> -e DOWNLOAD_RATE_PER_MINUTE=<rate> -e DOWNLOAD_PREALLOCATED_VUS=<vus> -e DOWNLOAD_MAX_VUS=<max> tests/journey.ts
```

`DOWNLOAD_WINDOWS` and `DOWNLOAD_KINDS` select the files. The download thresholds are added to the run. Each download variable without `DOWNLOAD_RATE_PER_MINUTE` is an error.

`JOURNEY_WINDOWS` and `DOWNLOAD_WINDOWS` are separate settings. For example, the following runs KS4 journeys and downloads only KS2 files:

```bash
k6 run -e PROFILE=load -e JOURNEY_WINDOWS=ks4 -e DOWNLOAD_RATE_PER_MINUTE=<download-rate> -e DOWNLOAD_PREALLOCATED_VUS=<vus> -e DOWNLOAD_MAX_VUS=<max> -e DOWNLOAD_WINDOWS=ks2 tests/journey.ts
```

---

# Download tests

`tests/downloads.ts` tests the files that a school downloads from Check your pupil data. Downloads only read data, so the run creates nothing and cleans up nothing. `RUN_ID` only names the report.

Each iteration:

1. signs in as the dev editor
2. opens Check your pupil data for the window, and checks the heading
3. finds the download links that the page renders
4. downloads one file from those links, and checks it

There are two kinds of download:

| Kind | Link | Checks |
| --- | --- | --- |
| `zip` | Download all CSV files as a ZIP file | 200, `application/zip`, a `.zip` attachment, `no-store`, a ZIP signature, at least one entry, only `.csv` entries, one entry for each single-file CSV link on the page, and no empty entry |
| `csv` | One single-file CSV link on the page | 200, `text/csv`, a `.csv` attachment, `no-store`, a header line and at least one nonblank data row, and balanced quotes. A line break inside a quoted field does not end a row. An unterminated quote fails clearly. The check does not copy or log the file content |

The ZIP checks read the entry sizes from the ZIP central directory. They do not unzip the entries. The parser supports ordinary 32-bit entry metadata. It rejects ZIP64 sentinel metadata instead of using `0xFFFFFFFF` as a real entry size.

The `csv` kind takes the links from the page, so it does not need exercise ids. Each pass over the targets moves on to the next link, so a long run reaches every link.

The tests never log a response body or the names of the files in a ZIP. The files hold pupil data.

Setup opens the page of each selected window once, and fails when the page has no link for a selected kind. The run then stops before its iterations. This applies to `tests/downloads.ts` and to the downloads in a mixed load. It does not apply in baseline record mode, which downloads every file in setup.

A link can also go away during a run. The download then fails with "The page has no single-file download link" or "no ZIP link". The message describes what the page showed:

- `tabs`: the number of tabs on the page;
- `tables`: the number of tables;
- `sections with no data`: the number of sections that show "No data to check" or a similar message in place of a table.

The message holds counts only, never table content. Sections with no data while the run continues mean the service read no pupils for the school.

## Run the download profiles

The profiles are listed in [Download profiles](#download-profiles).

A target is one window and one kind. `DOWNLOAD_WINDOWS` and `DOWNLOAD_KINDS` select the targets. Iterations run the targets in turn.

```bash
k6 run -e PROFILE=smoke tests/downloads.ts
k6 run -e PROFILE=smoke -e DOWNLOAD_KINDS=zip -e DOWNLOAD_WINDOWS=ks4 tests/downloads.ts
k6 run -e PROFILE=load -e DOWNLOAD_RATE_PER_MINUTE=<rate> -e DOWNLOAD_DURATION=<duration> -e DOWNLOAD_PREALLOCATED_VUS=<vus> -e DOWNLOAD_MAX_VUS=<max> tests/downloads.ts
k6 run -e PROFILE=stress -e DOWNLOAD_PEAK_RATE_PER_MINUTE=<rate> -e DOWNLOAD_RAMP_DURATION=<duration> -e DOWNLOAD_HOLD_DURATION=<duration> -e DOWNLOAD_PREALLOCATED_VUS=<vus> -e DOWNLOAD_MAX_VUS=<max> tests/downloads.ts
```

To run downloads beside the journeys, see [Mixed load with downloads](#mixed-load-with-downloads).

## Download baseline

A baseline records the expected contents of each file. A run that uses it fails when a file has a different size, number of rows or header. Use it to find a file that is missing data.

The baseline holds the host, and for each window:

- the size of each ZIP entry, by entry file name
- the size, the number of data rows and the header line of each single-file CSV, by link label

Exercise UUIDs are replaced by `<uuid>` in baseline link labels. The baseline stays valid after reseeding changes exercise ids.

It holds no pupil data. The file names hold the school URN, the window type and the year only. Baseline entry sizes must be ordinary positive 32-bit sizes below `4294967295`. Each CSV baseline entry needs bytes and rows of at least 1 and a non-empty header.

The baseline and ZIP checks fail when entry names, CSV file names or CSV link labels are duplicated. This prevents two files from being treated as one file. Do not edit a baseline by hand. Record a new one.

To record a baseline:

1. Check the data on the target environment by hand.
2. Run a smoke test with `DOWNLOAD_BASELINE_RECORD=true`:

   ```bash
   k6 run -e PROFILE=smoke -e DOWNLOAD_BASELINE_RECORD=true -e RUN_ID=baseline-dev tests/downloads.ts
   ```

   Setup downloads each file of each selected window once without pacing. A large window or several selected windows may need a larger `SETUP_TIMEOUT`, for example `-e SETUP_TIMEOUT=10m`. It stops when a ZIP entry and its single CSV are a different size, or when a CSV has no data rows. Then the iterations compare their downloads with the new baseline.

   The baseline reflects the data that `BASE_URL` held when setup ran. It is a snapshot, not proof that the data is correct. Check the source data before recording it. Refresh or reseed the environment and record a new baseline after a new data release.

   The setup requests can run several downloads one after another. Do not use record mode for load or stress testing.
3. The run writes `reports/<RUN_ID>-download-baseline.json`.

To use a baseline, set `DOWNLOAD_BASELINE` on any download profile:

```bash
k6 run -e PROFILE=load -e DOWNLOAD_BASELINE=../reports/baseline-dev-download-baseline.json ... tests/downloads.ts
```

- A relative path resolves from the `tests/` folder.
- The baseline must have the same host as `BASE_URL`.
- At init, each selected window must be in the baseline. ZIP sizes and CSV sizes, rows and headers must be positive and valid. A window with CSV targets must have CSV entries. A window with ZIP targets must have ZIP entries.
- In setup, k6 opens one Check your pupil data page for each selected window. It checks that every rendered CSV link has a baseline label and that every baseline label is still rendered. It also checks the ZIP entry count against the page's CSV link count.
- These checks fail before the load or stress iterations start.
- The comparison is exact. Record a new baseline after each new data release.

Mixed load in `tests/journey.ts` does not use a baseline.

## Download thresholds

| Threshold | Meaning |
| --- | --- |
| `checks rate==1` | Every check must pass |
| `http_req_failed rate==0` | No unexpected HTTP failures |
| `download_success rate==1` | Every download must pass its checks |
| `downloads_completed count==N` | Smoke only. `N` is the number of targets |
| `downloads_completed count>=N` | Load and stress only. Load defaults to 100 percent of expected starts. Stress defaults to N-1, but never below 1. `DOWNLOAD_MIN_COMPLETED` replaces the default |
| `dropped_iterations count==0` | Load and stress only. k6 started every download on time |
| `http_req_duration{transaction:download-all-zip}` | `ZIP_P95_THRESHOLD_MS`, default `2000 ms`, marked PROVISIONAL |
| `http_req_duration{transaction:download-single-csv}` | `CSV_P95_THRESHOLD_MS`, default `2000 ms`, marked PROVISIONAL |
| `http_req_duration{transaction:download-check-data-page}` | Download page p95, default `2000 ms`, marked PROVISIONAL |

The test rotates the selected window and kind targets. It does not rotate organisations.

For load, the minimum count is 100 percent of `ceil(rate per minute × duration seconds / 60)`. For stress, the expected count is the whole-download estimate from the stage area:

```text
floor(peak per minute × (ramp seconds + hold seconds) / 60)
```

The theoretical area is rounded down because k6 starts whole iterations. The stress minimum defaults to `N-1`, where `N` is this estimate. It is clamped to 1 when `N` is 1. This allows for the final ramp-down boundary. Set `DOWNLOAD_MIN_COMPLETED` to use an explicit value.

The CSV target follows only rendered CSV links. It excludes ZIP and JSON links. The download page check does not apply the journey suite's 1-second page timing check. It validates the page status and heading only. ZIP and CSV p95 thresholds measure the file request. The ZIP is built in memory on the server. During load and stress runs, also watch the memory, GC and CPU of the web app.

## Log output

Each download writes a line when it starts, and a line when it ends. The lines come from `lib/downloads.ts`, so a mixed load run writes them too. Every line starts with `Download`.

```text
Download: ks4 zip - all
Downloaded (zip): 142313-KS4June-2026.zip, 200, 5748 bytes, 48 ms, 2 entries
Download: post16 csv - exercise/<exercise id>/summary
Downloaded (csv): KS5_Summary_26-142313-Post16-2027.csv, 200, 5082 bytes, 164 ms
Download failed (zip): ks4 - (not chosen): Authentication failed: role=editor, status=0, location=
```

- The start line gives the window, the kind and the link. The link is the part of the URL after `/download/`. Exercise dataset links keep their `tab` query value, so included and non-included tabs have distinct log labels.
- The success line gives the file name from the server, the status, the size and the HTTP time. A ZIP line also gives the number of entries.
- The failure line gives the target, the link and the error. `(not chosen)` means the run failed before it chose a link, for example at sign-in. k6 then prints the same error at `level=error`.

The file names hold the school URN, the window type and the year only.

To keep the log of a long run, add `--console-output=reports/<RUN_ID>.log`. Report files are git-ignored.

---

# Journey log output

Journey lines hold ids and reference numbers only. They never hold a pupil name, a date of birth or page text.

```text
Using pupil 3f2a9c1e-0b7d-4c5e-9a1f-6d8e2b4c7a90
Journey failed: reason=duplicate_request, utc=2026-12-18T13:58:17.509Z, journey=ks4-remove-pupil-died, window=ks4, iteration=7, vu=12, step=submit-amendment-request, errorSummary=yes, errorSummaryItems=2, existingRequestLink=yes
Journey failed: reason=server_error, utc=2026-12-18T13:58:17.510Z, journey=ks4-remove-pupil-died, window=ks4, iteration=9, vu=4, step=remove-select-pupil, requestId=00-abc123-def-01
Slow response: status=200, duration=1350 ms, utc=2026-12-18T13:58:20.004Z, journey=post16-remove-other, window=post16, iteration=11, vu=3, step=summary-page
```

Each failed journey writes one `Journey failed` line. The line gives:

- `reason`: why the journey failed. The reasons are listed below.
- `utc`: the time in UTC. App logs also use UTC. k6 prints `ERRO[1057]`, which is seconds since the start of the run.
- `journey`, `window`, `iteration` and `vu`: which journey failed.
- `step`: the transaction tag of the last request.
- `reference`: the request reference, when the journey has one.
- `requestId`: for a server error, the Request ID on the error page. The app logs the same id, so use it to find the server error.
- `errorSummary`, `errorSummaryItems` and `existingRequestLink`: what the page showed in place of the expected page or redirect. These are counts only, because error messages can hold pupil names.

| Reason | Meaning |
| --- | --- |
| `server_error` | Status 500 or more |
| `duplicate_request` | A page in place of the redirect, with an error summary and a link to an existing request |
| `unexpected_page` | A page in place of the redirect, with no link to an existing request |
| `wrong_redirect` | A redirect to the wrong place, or another unexpected status |
| `wrong_page` | A page with the wrong status or heading |
| `no_response` | No response, for example a timeout |
| `other` | A failure that no page check recorded, for example sign-in or test data |

The `Page check failed` and `Redirect check failed` errors that k6 prints also include the reason and these fields.

Each response that takes 1 second or more writes a `Slow response` line. It names the step, so you can find the slow page.

To keep the log of a run, add `--console-output=reports/<RUN_ID>.log`. Then search it for `Journey failed`, and search the app logs near each UTC time or for each Request ID.

---

# Pass criteria

Do not use the k6 process exit code alone as proof that a run succeeded.

A run passes only when:

- all configured thresholds pass
- no unexpected HTTP failures occur
- all checks pass
- every expected journey reaches its successful business completion point

Successful completion also produces diagnostic output containing the submitted reference, for example:

```text
Completed (submit): reference ...
```

These log entries are useful for investigation and cleanup, but are not the sole pass criterion. The same applies to the download log lines. See [Log output](#log-output).

Current correctness thresholds include:

| Threshold | Meaning |
| --- | --- |
| `checks rate==1` | Every check must pass |
| `http_req_failed rate==0` | No unexpected HTTP failures |
| `journey_completion rate==1` | Every journey must reach its expected completion point |
| `journeys_completed count==N` | Expected number of completed journeys |

For smoke and single profiles, `N` is `1`.

For the regression profile, `N` is `36`.

For sequential and concurrent profiles, `N` is the configured journey count.

A journey-count threshold is not used for the load profile.

---

# Response-time thresholds

Selected submit and cleanup transactions currently have a provisional threshold:

```text
p(95) < 1000 ms
```

This is a development threshold only.

It is not an agreed SLO, SLA or production performance requirement.

Formal response-time targets should be agreed before using these thresholds as acceptance criteria.

Cleanup transaction thresholds are always included, because every journey type is cleaned up after submission.

---

# Metric tags

Each iteration tags metrics with:

```text
journey
journey_type
window
```

This allows metrics to be analysed by individual journey and flow type.

Each download iteration tags metrics with `window` and `download` (`zip` or `csv`).

Authentication and pupil loading performed during `setup()` are not tagged as journey execution.

---

# Regression profile

Regression runs all registered journeys exactly once and sequentially.

Current expected journey count:

```text
36
```

Regression generates a run ID when `RUN_ID` is unset. Set `RUN_ID` to reuse one.

Example:

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=regression -e RUN_ID=reg-01 tests/journey.ts
```

Do not add `--vus` or `--iterations` to this command.

Regression controls its own sequential execution.

---

# HTML reports

There are two types of reporting available within this framework:

- Custom HTML Report
- K6 Built-in Web Dashboard

The Custom HTML report is most useful for sharing with stakeholders as it contains configured business-level metrics.

## Custom HTML Report

Each run writes two files to `reports/`, named after the run ID:

- `reports/<RUN_ID>-summary.html`: a readable report with the result, business metrics, run settings, thresholds, checks and technical metrics.
- `reports/<RUN_ID>-summary.json`: the same metrics as JSON.

The business metrics section shows:

- the journey success rate, and the number of journeys completed of those attempted
- the number of submissions
- the number of samples, median and 95th percentile for four durations:
  - journey duration: from the start of the journey to submission. 
    - It excludes authentication and cleanup. It records successful journeys only.
  - pupil search duration: each pupil search, including the second search for journeys that need one
  - evidence upload duration: each evidence file upload
  - submission duration: each submission request
  - ZIP download duration and single CSV download duration: each file request
- the download success rate and the number of downloads completed

For a run with journeys, the report then has a **Journey failures** section. It counts failed journeys by reason and by journey. The reasons are in [Journey log output](#journey-log-output). The section uses the `journey_failures` counter. Each reason and journey has a `count>=0` threshold, so that k6 puts its count in the summary. These thresholds always pass, and the threshold table does not show them.

A measure with no samples shows "not recorded". A measure for a kind or type of iteration that the run does not do shows "n/a". A ZIP-only run shows "n/a" for the CSV duration row. For example, a download-only run shows "n/a" for the journey figures.

`SETUP_TIMEOUT` controls the k6 setup timeout for journey and download runs. The default is `5m`. Download record mode downloads every selected file in setup, so increase it for a large window. Use `-e SETUP_TIMEOUT=10m` to allow ten minutes.

The console prints the result and the two paths. 

The report is written when the test ends, including when a threshold fails. 

If `setup()` fails, for example a failed sign-in, the report still uses the run ID from `RUN_ID`. 

Without `RUN_ID`, the name starts with `unrecorded-`. Check the console output for the cause.

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=single -e JOURNEY=ks4-remove-pupil-died -e RUN_ID=report-01 tests/journey.ts
```

## Web dashboard export

k6 will write its built-in dashboard to a standalone HTML file which can be accessed and shared:

```powershell
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=sequential -e SEQUENTIAL_ITERATIONS=3 -e SEQUENTIAL_PAUSE_SECONDS=10 -e K6_WEB_DASHBOARD=true -e K6_WEB_DASHBOARD_EXPORT=reports/dashboard-01.html tests/journey.ts
```

```bash
k6 run -e BASE_URL=http://localhost:8080 -e PROFILE=sequential -e SEQUENTIAL_ITERATIONS=3 -e SEQUENTIAL_PAUSE_SECONDS=10 K6_WEB_DASHBOARD=true K6_WEB_DASHBOARD_EXPORT=reports/dashboard-01.html tests/journey.ts
```

- The dashboard graphs will only be generated during a run longer than 30 seconds. 
  - The default period is 10 seconds, and graphs need 3 periods. A shorter run writes no export file.
- The dashboard serves a live page at `localhost:5665` during the run. 
  - Set `K6_WEB_DASHBOARD_PORT=-1`.
- Review the exported file before you share it.

## Report storage location

The reports are saved to `reports/`.

If `reports/` is missing, create it before the run as k6 does not create folders. 

The `reports/` folder is kept in git with a `.gitkeep` file. Report files are git-ignored. 

Review a report before you share it.

---

# Authentication

The performance suite supports two authentication modes.

## Impersonation mode

The default mode uses the local development endpoint:

```text
/dev/impersonate/{role}
```

Set no authentication variables for local execution. This keeps the existing behaviour and does not exercise browser-based DfE Sign-in.

## External cookie mode

Set `AUTH_MODE=cookie` to reuse an application cookie obtained from an external environment sign-in. The k6 script allows only the known development, QA or preproduction hosts. It rejects production and unknown targets.

Review apps are not supported targets. Their hosts change with each pull request, and impersonation is local only. Use local Docker, development, QA or preproduction.

```bash
k6 run -e AUTH_MODE=cookie -e AUTH_COOKIE_NAME=.AspNetCore.Cookies -e AUTH_COOKIE_FILE=c:/Temp/dev-cookie.txt -e BASE_URL=<development-host> -e PROFILE=smoke tests/journey.ts
```

`AUTH_COOKIE_FILE` is preferred. Use an absolute path. For example, `AUTH_COOKIE_FILE=c:/Temp/dev-cookie.txt` uses an absolute Windows path. Keep the file outside the repository. Do not use `cookie.txt`, `../cookie.txt` or another relative path. The file must contain only the opaque cookie value. Never commit or print the value. `AUTH_COOKIE_VALUE` is supported for controlled environments, but prefer the file for local runs.

Cookie mode requires:


- An HTTPS `BASE_URL`.
- `AUTH_COOKIE_NAME` is optional and defaults to `.AspNetCore.Cookies`.
- `AUTH_COOKIE_VALUE` or `AUTH_COOKIE_FILE`.
- A cookie from the same host that `BASE_URL` names.
- A cookie name with no whitespace, semicolons or control characters.
- Journey runs need a signed-in cookie account with the `storage-browser` admin section grant.

Journey setup validates the cookie against a protected Check Your Pupil Data page and validates `/admin/storage` before pupil or results blob lookup. Download setup validates the protected page and the first selected download window. Authentication failures name the status and sanitized redirect. Cookie failures explain whether the cookie was not accepted, expired or the target failed. Impersonation failures do not tell the user to refresh or replace an authentication cookie. The journey `/admin/storage` check requires the `storage-browser` admin section grant. It fails setup on `404`, `403` or an authentication redirect.

Cookie mode reapplies the cookie in setup and on each journey/download iteration. It validates protected pages only during setup. Download setup validates the first selected window. Journey setup also validates `/admin/storage` because journey setup loads pupil and results blobs through the admin storage browser.

Every journey POST reads the establishment-context stamp from that page and sends it as `EstablishmentContext`. The browser obtains this stamp through `_EstablishmentContextScript.cshtml` and JavaScript. k6 does not execute that JavaScript, so the performance helpers read and send the stamp directly.

Impersonation mode authenticates each journey iteration. Cookie mode reapplies the existing cookie but does not repeat protected-page validation after setup.

The externally obtained cookie belongs to one DEV organisation and user. It is a session credential. Revoke it after testing and refresh it if the session expires or the DEV environment redeploys.

The script sets the cookie as `Secure`, so k6 sends it over HTTPS only. Keep the cookie on your machine:

- Do not use `k6 archive` or `k6 cloud` in cookie mode. An archive can contain files that the script opens and `-e` values.
- Do not use `--http-debug`. It prints request headers, including the `Cookie` header.
- Do not share terminal output or reports from a debug run.
- Delete the cookie file and sign out after testing.

Journey runs require Kingsmead School, LAESTAB `860/4070`. Setup reads the signed-in LAESTAB from the "You're contacting us about" inset on the contact page and stops before pupil or results blob lookup when it differs. The contact page reads the LAESTAB from the sign-in claims, so the check does not need the DfE Sign-in API. Download-only runs do not impose this organisation requirement.

---

# Test data and cleanup considerations

Performance tests write data to the target application.

The expected cleanup behaviour depends on journey type.

| Type | Behaviour |
| --- | --- |
| Amendment | Cleaned up after submission. The request is withdrawn, so the same pupil can be amended again. Withdrawal sends a Notify email |
| Add Pupil | Cleaned up after submission. The request is withdrawn, which sends a Notify email. The generated pupil record is not removed |
| Results Enquiry | Cleaned up after submission. The request is withdrawn. No email is sent |

Use appropriate non-production environments for executions that write test data. Journey setup reads pupil and results blobs through the admin storage browser, so the journey account needs the `storage-browser` admin section grant. Download setup only follows links on Check Your Pupil Data and does not require that grant.

---

# Known limitations

## Results Enquiry pupil pool

The Results Enquiry pupil/result pool is read from the results file of the newest release in the post16 window's storage, so it follows that release.

Recheck the pool after a new release is published.

## KS2 pupil pool

The KS2 journeys pick pupils from school 8604070. The seeded data has 37 included pupils. Each iteration picks a pupil by `iteration % 37`, and picks a journey by `iteration % 36` under the default mix.

The app's conflict check matches a submitted request on window, pupil and school. It does not check the reason or the time. Two iterations in one run that pick the same KS2 pupil therefore conflict. With the default equal weights, the first clash is iterations 15 and 52.

- The run does not check for clashes. Setup does not stop a run that has one.
- Keep `CONCURRENT_ITERATIONS` at 52 or less. This limit comes from the arithmetic. It was not checked in a live run.
- The limit changes with `JOURNEY_WEIGHTS`. Recalculate it if the weights change.
- Load runs have the same risk. It applies when two KS2 iterations overlap in time, which depends on journey duration and arrival rate.
- The limit applies within one run. Each journey withdraws its submitted request at the end (`cleanupRequest`), so a later run does not reuse a pupil. If a withdrawal fails, the request stays submitted and can clash with a later run.

## Workload distribution

The default journey weights are provisional and are not based on agreed production usage statistics.

## Response-time targets

The current:

```text
p(95) < 1000 ms
```

limit is provisional and is not an agreed service-level target. The download limit of `p(95) < 2000 ms` is provisional too.

## Download data

Dev impersonation always signs in as Kingsmead School (URN 142313). Downloads do not enforce a Kingsmead journey guard, but local download smoke uses Kingsmead and its file sizes. The tests do not model a large school, or many different schools.

---

# Current verification baseline

The current full sequential regression baseline is:

```text
36 journeys
2598 checks
0 failed checks
0 unexpected failed HTTP requests
```

This baseline was established using sequential execution, with one regression run.

It does not demonstrate concurrent behaviour. Use the `concurrent` profile to run a fixed number of journeys together, or the `load` profile to measure a constant arrival rate.

Changes to the number of configured checks may legitimately change the expected `2598` total. Journey completion and threshold results remain the primary regression criteria.

---

# Development guidance

When adding a new journey:

1. Identify the equivalent E2E behaviour where available.
2. Confirm live routes, headings, form actions and submitted values rather than assuming the E2E representation exactly matches the current application.
3. Prefer adding a `JourneyConfig` when the existing runner already supports the flow.
4. Add generic framework behaviour only when a genuinely reusable capability is missing.
5. Verify the new journey independently using the `single` profile.
6. Require zero failed checks and zero unexpected HTTP failures.
7. Confirm the expected business completion point.
8. Confirm cleanup behaviour.
9. Run the complete sequential regression afterwards.
10. Do not work around genuine application failures simply to produce a passing performance test.

The live application behaviour is the final source of truth when older E2E tests, page-object names or historical assumptions differ from the running service.

---

# Type checking

Run:

```bash
npx tsc --noEmit -p tsconfig.json
```

A clean type check should be maintained alongside successful k6 verification.

---

# TODO

## Add Pupil withdrawal sends an email

Cleanup withdraws each Add Pupil request. The withdrawal sends a Notify email.

The application sends this email because Add Pupil is submitted as an Amendment-type request. `RequestService.DeleteAsync` sends an email for Amendment and ConfirmCorrect requests. Results Enquiry requests send no email.

Check that schools or the target environment can receive these emails. The behaviour is left as it is for now.