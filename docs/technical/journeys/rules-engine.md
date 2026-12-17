# Rules Engine

How the service automatically triages a pupil-record change request into approve, reject, or send-to-a-human. This is a functional overview: a plain-English summary first, then the technical detail.

---

## What it does

When a school submits a change request (for example "remove this pupil"), the rules engine decides what should happen to it automatically:

- **Auto-approved** — the request clearly meets the criteria to be accepted.
- **Auto-rejected** — the request clearly does not qualify.
- **Scrutiny** — the request goes to a human reviewer.

The goal is to take the routine, clear-cut requests off caseworkers' desks while making sure anything uncertain is still seen by a person.

```mermaid
flowchart LR
    R[Change request] --> E{Rules engine}
    E -->|matches an approve rule| A[Auto-approved]
    E -->|matches a reject rule| X[Auto-rejected]
    E -->|no match or any doubt| S[Scrutiny - human review]
```

**The one rule that matters: fail safe to Scrutiny.** Any doubt — a missing answer, an unreadable value, a request reason the rules don't recognise, or an unexpected error — routes to a human. The engine never auto-approves or auto-rejects when it is unsure.

**Three-valued logic in one line.** Every condition evaluates to `True`, `False`, or **`Unknown`**. Only `True` can win a rule; both `False` and `Unknown` fall through to the next rule, and ultimately to the catch-all `otherwise` rule, which is always Scrutiny. That third value — `Unknown` — is what lets the engine tell *"this is false"* apart from *"we don't actually know"*.

---

## How a request flows through

The background worker (`RulesEngineWorker`) runs a **two-stage queue pipeline**. The first stage evaluates the request; the second turns the decision into a support ticket. Both stages share a common dequeue loop (`ConsumerBase`): claim a message, process it, acknowledge on success, or dead-letter it once it exceeds the attempt cap — and each records a per-stage queue metric.

The worker also reads a third queue, `contact`. It holds Contact us tickets that Zendesk did not accept when the user sent the form. `ContactConsumer` sends them, and records no metric. See [contact-us.md](contact-us.md).

```mermaid
sequenceDiagram
    participant Web
    participant RQ as Rules-engine queue
    participant RC as RulesConsumer
    participant Eng as Mapper + RulesEngine
    participant DB as ChangeRequests table
    participant An as Analytics
    participant ZQ as Zendesk queue
    participant ZC as ZendeskConsumer
    participant Z as Zendesk

    Web->>RQ: enqueue RequestDocument (on submit)
    RC->>RQ: dequeue message
    RC->>Eng: Map → Evaluate(rules, context, lookups)
    Eng-->>RC: Decision (status + matched rule id + trace)
    RC->>DB: record Outcome, OutcomeKey, MatchedRuleId, RulesVersion, DecidedAtUtc
    RC->>An: emit request_decision (best-effort)
    RC->>DB: set ProcessingStatus = Decided
    Note over DB,ZQ: Admin closes the exercise, or sends its requests for processing
    DB->>ZQ: sweep puts the saved RequestDocument on the queue (ProcessingStatus = TicketQueued)
    ZC->>ZQ: dequeue ticket message
    ZC->>DB: claim TicketQueued row (ProcessingStatus = TicketCreating)
    ZC->>DB: read the persisted decision
    ZC->>Z: find the ticket by external_id, or create it (priority/fields by decision), + evidence
    ZC->>DB: record CrmId, ProcessingStatus = TicketCreated
```

The two stages are decoupled through the database: the `RulesConsumer` writes the decision onto the request's `ChangeRequest` row, and the `ZendeskConsumer` reads it back when it builds the ticket (so ticket creation never re-evaluates the rules). A redelivery does not open a second ticket: see [One ticket for each request](#one-ticket-for-each-request).

If the mapper or the engine throws, the `RulesConsumer` catches it and still records a **synthetic Scrutiny** decision (rule id `_mapper_error` or `_engine_error`), so a fault can never silently auto-decide.

---

## Architecture at a glance

The evaluator is a **pure function** — no database, no network, no clock. That keeps the decision logic simple to test and reason about. Everything stateful (blob storage, the queue) lives in Infrastructure and the worker.

```mermaid
flowchart TB
    subgraph App["Application — pure, no I/O"]
        RE[RulesEngine evaluator]
        DM[RuleContext / Decision / Predicate / FieldValue]
        Map[RuleContextMapper + AnswerFieldMap]
        Cat[FieldCatalogue]
        Val[RuleSetValidator]
    end
    subgraph Infra["Infrastructure"]
        Prov[BlobRulesProvider]
        Seed[RulesConfigSeeder]
        Reader[AzureRulesBlobReader]
    end
    subgraph Worker["RulesEngineWorker"]
        Cons[RulesConsumer]
        ZCons[ZendeskConsumer]
    end
    Blob[("Azure Blob — rules.json + country-languages.json")]

    Seed --> Blob
    Reader --> Blob
    Prov --> Reader
    Prov --> Val
    Cons --> Prov
    Cons --> Map
    Cons --> RE
    RE --> DM
    Map --> Cat
```

A key boundary is `AnswerFieldMap`: it translates the **journey's question vocabulary** (what the web form calls things) into the **rules' canonical field names**. The rules never depend on the web layer, so question wording can change without touching the rules.

The same worker process also hosts the downstream `ZendeskConsumer` and a handful of supporting background services — queue-metric recording, dead-letter and metrics retention jobs, and health checks — but none of those touch the evaluator, which stays a pure function of its inputs.

---

## The decision data model

Rules are organised by **outcome** (the request's reason), and each outcome holds an ordered list of **branches**. The engine walks the branches top-to-bottom and the **first branch whose condition is `True` wins**.

```mermaid
classDiagram
    class RuleSet {
        +string Version
        +DateTimeOffset UpdatedAt
        +OutcomeRules[] Outcomes
    }
    class OutcomeRules {
        +string Key
        +string Label
        +RuleBranch[] Rules
    }
    class RuleBranch {
        +string Id
        +DecisionStatus Status
        +Predicate When
    }
    class Predicate {
        <<abstract>>
        +AllOf / AnyOf / Not
        +FieldEq / FieldNeq / FieldIn
        +FieldCompare
        +IsKnownAndCertain
        +OfficialLanguageIs
        +Otherwise
    }
    class FieldValue {
        <<abstract>>
        +Str / Bool / Num / Date
        +RelativeDate
        +Unknown
        +Uncertain
        +bool IsKnownAndCertain
    }
    RuleSet --> OutcomeRules
    OutcomeRules --> RuleBranch
    RuleBranch --> Predicate
    Predicate --> FieldValue
```

- **`RuleBranch.Id`** (e.g. `EHE-KS4`) is a stable identifier that appears in the audit trace and the ticket, so a business decision can always be traced back to the exact rule that fired.
- **`FieldValue`** is the tri-state value. `IsKnownAndCertain` is `true` only for a concrete `Str`/`Bool`/`Num`/`Date`/`RelativeDate` — deliberately `false` for `Unknown` and for `Uncertain` (a value supplied with low confidence). This is what stops a low-confidence answer from driving an automatic decision. A context field is never a `RelativeDate`; only a rule literal is.

---

## Rules as JSON

Rules live in a single `rules.json` blob. Here is one outcome (most are trimmed; see [`seed/rules.json`](../../../src/DfE.CheckPerformanceData.RulesEngineWorker/seed/rules.json) for the full set):

```json
{
  "key": "Inclusion",
  "label": "Inclusion",
  "rules": [
    { "id": "INC-ACC", "status": "AutoApproved",
      "when": { "field": "inclusionFlag", "in": ["402", "404", "407", "408", "422"] } },
    { "id": "INC-REJ", "status": "AutoRejected",
      "when": { "field": "inclusionFlag", "in": ["413", "430"] } },
    { "id": "INC-DEF", "status": "Scrutiny", "when": "otherwise" }
  ]
}
```

Every outcome **must end with an `"otherwise"` branch** — the validator enforces this — so there is always a defined result, and that result defaults to Scrutiny.

### Predicate reference

| `when` shape | Meaning |
|---|---|
| `{ "field": "x", "eq": "ENG" }` | field equals the literal (type-strict) |
| `{ "field": "x", "neq": "ENG" }` | field does not equal the literal |
| `{ "field": "x", "in": ["a","b"] }` | field equals any value in the list |
| `{ "field": "x", "lt": "2024-09-01" }` | numeric or date comparison (`lt` / `lte` / `gt` / `gte`) |
| `{ "field": "x", "lt": { "windowRelative": "secondMondayOfMay" } }` | window-relative date comparison; the engine resolves the date from the PupilData exercise's start date (below) |
| `{ "isKnownAndCertain": "pupilAge" }` | true only if the field is a concrete, certain value |
| `{ "officialLanguageIs": "English", "countryField": "countryOfOrigin" }` | looks the country up in `country-languages.json`. A country code that is not in the file gives `Unknown`, not false, so `not officialLanguageIs` cannot approve it |
| `{ "all": [ … ] }` | every child must be true (short-circuits on first false) |
| `{ "any": [ … ] }` | at least one child true (short-circuits on first true) |
| `{ "not": { … } }` | negation (`Unknown` stays `Unknown`) |
| `"otherwise"` | terminal catch-all, always true, always last |

A date literal is either an ISO date string or a window-relative object. "Window year" means the calendar year of the checking window's **PupilData exercise** start date. Anchoring on that exercise — not the earliest exercise in the window — means adding or removing a display-only data share never moves a rule's date. The three relative forms all resolve from the window year:

| Form | Resolves to |
|---|---|
| `{ "windowRelative": "secondMondayOfMay" }` | the second Monday of May of the window year |
| `{ "windowRelative": "firstSeptemberMinusYears", "years": 3 }` | 1 September of the window year, minus `years` |
| `{ "windowRelative": "dayMonthOfWindowYear", "month": 4, "day": 1 }` | that month and day of the window year |

The engine holds the PupilData exercise start date on the rule context, so it resolves a relative date without a clock. A request whose window has no PupilData exercise, or whose PupilData start date is before year 1 plus the offset, cannot resolve the form: the comparison is `Unknown`, the branch cannot match, and the request falls to `otherwise` → Scrutiny.

### When a condition is `Unknown`

A comparison returns `Unknown` (rather than `False`) whenever the field is **not known and certain** — i.e. the answer was missing, or supplied with low confidence, or `lt`/`gt` is asked of a value that isn't a number or date. A window-relative date that cannot resolve, because the window has no PupilData exercise start date, is `Unknown` too. `Unknown` then propagates: `all` becomes `Unknown` if no child is false but some are unknown; `any` becomes `Unknown` if no child is true but some are unknown. The net effect is the fail-safe rule — uncertainty drifts down to `otherwise` → Scrutiny.

### The decision trace

The engine records a structured trace for each decision (`DecisionTrace`). The trace holds each
rule that the engine tried, in order, with its result (`true`, `false` or `unknown`). Each rule
holds the conditions that the engine evaluated. Each condition holds its field, its operator,
the value or values that the rule needs, the value from the request, and its result. `all` and
`any` stop at the condition that decides them, so a failed rule shows the condition that made it
fail. A `not` around one condition marks that condition as negated. Its result is the result
after the negation. When an `any` passes, the engine marks its earlier options as `Overruled`.
They did not decide the `any`, so an explanation does not give them as a reason. Each rule
records the status that it gives (`Status`), and the default rule is marked `IsDefault`.

- The engine records at most 200 conditions (`RulesEngine.MaxTraceConditions`), then marks the
  trace as truncated.
- The engine shortens each string value to 200 characters, inside its quotes
  (`RulesEngine.MaxValueLength`).
- `RulesConsumer` stores the trace as JSON (`DecisionTraceJson`) in `ChangeRequest.DecisionTrace`.
  The JSON is at most 100,000 characters. When it is longer, the earliest rules are dropped. The
  rule that matched always stays.
- A synthetic decision (for example `_mapper_error`) has no rules. Its trace has a note with the
  reason.
- The Zendesk ticket never gets the trace.
- The worker log gets only the rule ids and their results (`RulesConsumer.TraceSummary`). The
  trace holds answer values, which are personal data, so the full trace never goes to the log.

#### How the admin page explains a decision

The request details page (`admin/windows/{windowId}/requests/{reference}`) shows a section
"Why this outcome". It has two parts.

**Plain English.** `DecisionNarrator` writes "This went to {outcome} because…" for an
admin user. It shows no field names, codes or rule ids:

- When a rule other than the default rule applied, it lists each part of that rule that the
  request met.
- When the default rule applied, it explains the **closest rule**. This is a rule that could have
  approved or rejected the request. A rule that only sends requests to Scrutiny is never the
  closest rule. A rule that could not decide (`unknown`) comes first, then
  the rule with the most parts that passed. A rule that failed on `checkingWindowType` is for
  another window, so it is never the closest rule. The text lists the parts that stopped the
  rule, then the parts that passed.
- It names a question by the title that the school saw, and an answer by its label. It gets them
  from the request document through `AnswerFieldMap.QuestionIdsFor`. When there is no answer, it
  uses `FieldPhrases`. Dates show as "1 September 2023".
- For a field that one option of a shared question sets (`AnswerFieldMap.OptionFanOut`), it says
  whether the answer included that option.
- It uses each condition's `TraceReason` to say why a condition is `unknown`: a country that is
  not in the country-languages lookup, or a window-relative date that cannot be resolved.

The text uses `Status` to say what the closest rule could have done, and `IsDefault` to find the
default rule when the trace was cut short.

**Technical detail.** A `govuk-details` section holds the output of `DecisionExplainer`:

- A summary sentence. For example: "No other rule applied, so the default rule EAL-DEF decided
  the outcome. 1 rule could not decide, because an answer is missing or not certain."
- A table of each rule tried, with a verdict: **Applied**, **Did not apply** or **Could not
  decide** (`unknown`).
- The reasons for each verdict, in plain words. A reason is a condition with the same result as
  its rule. So a rule that did not apply shows the condition that stopped it. A rule that could
  not decide shows each missing or uncertain answer. The rule that applied shows each condition
  that it met.

`FieldLabels` gives the plain words for each field in `FieldCatalogue`. A unit test fails when a
catalogue field has no words. Add the words when you add a field.

```
EAL-ACC-NEWADM-2022-ALL   Could not decide   First language: not certain (believed "ENG"). The rule needs a certain answer.
EAL-DEF                   Applied            This is the default rule. It applies when no earlier rule applies.
```

The page also shows the full trace as text lines, under "Show the full trace":

```
EAL-ACC-NEWADM-2022-ALL → unknown
  checkingWindowType == "KS4June" → true (got "KS4June")
  firstLanguage == "OTH" → unknown (got uncertain("ENG"))
EAL-DEF → true (matched)
  otherwise → true
```

A trace stored before this format cannot be read. The page says so. It does not guess.

---

## Where the field values come from

The mapper (`RuleContextMapper`) turns a submitted `RequestDocument` into the typed fields the rules read. Answers are produced in four shapes, defined in `AnswerFieldMap`:

| Shape | What it does | Example |
|---|---|---|
| **Plain copy** | One question → one field, parsed to the type declared in `FieldCatalogue`. | `date-pupil-started` → `schoolAdmissionDate` (Date) |
| **Option fan-out** (`OptionFanOut`) | One radio or checkbox → several independent booleans (each chosen option `true`, the rest `false`, all `Unknown` if unanswered). A checkbox's raw value is its ticked values joined with a comma. | the "social care reason" checkbox → `hadSocialCareInvolvement`, `hadRecentPoliceInvolvement`, `hasBeenDetainedInPrison` |
| **Vocabulary translation** | Journey answer values mapped to canonical values; a "believed" answer becomes `Uncertain`; anything unlisted becomes `Unknown`. | `first-language: believed-english` → `Uncertain("ENG")` |
| **Window-resolved** | One question resolves to different fields depending on the checking window. | the SAT-exams question → `hasSatExamsAsYear11` (KS4) or `hasSatExamsAsYear6` (KS2) |

Two fields come straight from the message **envelope** rather than an answer: `checkingWindowType` (normalised — see below) and `requestType` (the raw reason code). The envelope's PupilData exercise start date lands on the context as `PupilDataStartDate`; the engine resolves window-relative rule dates from it. Other fields are calculated from the pupil record on the message, with a deliberate fail-safe guard: `pupilAge` (only when `Age > 0`), `inclusionFlag` and `isAddBack` (only when the inclusion code `Pincl > 0`). A missing or zero value is left `Unknown` rather than read as `0`.

`hasSupportingEvidence` is calculated from the answer types, not from question ids. It is `true` when a `FileUpload` answer has a file or a `TextArea` answer has text. It is `false` when neither has content. It is `Unknown` when the request has no `FileUpload` answer, because no evidence page was on the path. `EAL-REJ-KS2-NOEVIDENCE` reads it.

A few fields referenced by rules have **no producer at all** yet (e.g. `whereaboutsKnown`, `locatedAfterReasonableEfforts`, `illnessHasSevereProfoundEffect`). They are always `Unknown`, so any rule depending on them defers to Scrutiny — which is the intended safe behaviour until the question exists. The `PupilMissingInEducation` outcome is decided instead by `childMissingEducationGround`, a plain copy of the KS4 Remove flow's `why-removed` radio: `other` is auto-rejected by `PMIE-OTHER-REJ`, while Ground H and Ground I fall through to `PMIE-DEF` (Scrutiny).

**`CheckingWindowType`** is the field that drives most window-specific rules. Its canonical values are `KS2`, `KS4June`, `KS4Autumn`, and `Post16` (it replaced the older `keyStage` field). Legacy phrasings like `"16 to 18"` are normalised to `Post16`; anything unrecognised passes through, matches no rule, and lands in Scrutiny.

---

## Loading rules safely

Rules are configuration, not code — they are loaded from blob storage and refreshed live, with several safety nets.

- **Self-seeding** (`RulesConfigSeeder`, on worker startup): real environments get only an *empty* `rules-config` container from Terraform, so the worker uploads its image-bundled seed when the blob is missing. Both files are version-gated: a newer bundled seed upgrades the stored blob, and admin edits stamped later always survive. `country-languages.json` has the form `{ "version": "yyyy.MM.dd-NN", "countries": { "FR": ["French"] } }`. Bump its `version` each time you change the seed, or the worker keeps the stored map. The seed `country-languages.json` has one entry for each country that the journey offers: each code in `FCDO_Geographical_Names_Index.csv`, and the home nations and Crown dependencies in `SeedCountries` (`SeedRulesValidationTests` checks this). A rule asks if English is *an* official language of the country, not *the* official language. The English entries follow the business's countries removal list: a country that the list marks "Reject" has English. That list does not always match legal official status. A stored blob that is not valid (for `rules.json`, against the current field catalogue) is restored from the seed whatever its version, which self-heals an environment stranded on a superseded schema.
- **Hot reload** (`BlobRulesProvider`): refreshes on a timer (default every 300s) using blob ETags, so an unchanged blob costs nothing. A new rule set is **validated before it is installed**, and swapped in atomically — no request ever sees a half-applied update. If a blob is broken, the previous good rule set keeps serving.
- **Relative dates fail install validation.** A `windowRelative` literal is checked when a rule set is installed. The checks are: a known token, no extra properties, a `Date` field, a month of 1-12, a day that exists in a leap year, and years of 0-99. A failure rejects the set before install. The error names the outcome and the branch. The previous good rule set keeps serving.

```mermaid
stateDiagram-v2
    [*] --> ColdFallback: startup (all-Scrutiny fallback)
    ColdFallback --> Healthy: first successful load
    Healthy --> Healthy: refresh succeeds or 304 (unchanged)
    Healthy --> StaleLastKnownGood: refresh failing past the staleness threshold
    StaleLastKnownGood --> Healthy: a later refresh succeeds
```

These three states map to the health check as `Healthy` → healthy, `StaleLastKnownGood` → degraded, `ColdFallback` → unhealthy. **Cold fallback is itself safe**: it has no rules, so every request matches nothing and becomes Scrutiny.

---

## Current state

The queue path is **live**. On submit, `RequestService.ConfirmRequestAsync` enqueues the `RequestDocument` onto the Postgres-backed rules-engine queue; the worker's `RulesConsumer` dequeues it, evaluates it, and writes the decision (`Outcome`, `OutcomeKey`, `MatchedRuleId`, `RulesVersion`, `DecidedAtUtc`) back to the request's `ChangeRequest` row. The `RequestSubmission:WriteToBlobInsteadOfQueue` flag in [`Web/appsettings.json`](../../../src/DfE.CheckPerformanceData.Web/appsettings.json) is **read by no code**. It is dead configuration.

**From decision to ticket.** The `RulesConsumer` stores the decision and sets
`ProcessingStatus = Decided`, only on a row that has no processing status yet. It never enqueues a
ticket. The sweep runs in three ways: an admin closes the checking exercise, an admin presses
**Send … requests for processing** after it has closed, or the automatic hand-over job runs it from
two hours after the exercise's end (see
[exercise-close-and-hand-over.md](../domain/exercise-close-and-hand-over.md)). Each time,
`CloseExerciseService` sends each decided amendment's saved `RequestDocument`
(`IRequestBlobClient`, blob `request_{reference}.json`, written at submit) to the `zendesk` queue
and sets `TicketQueued`. `ZendeskConsumer` claims only `TicketQueued` rows, so a request the Rules
Engine has not decided is never ticketed under a guess: the sweep reports it as waiting and a later
run sends it. Add-pupil requests take the same route, with the `AddPupil` outcome (one Scrutiny
rule until Add rules are written). Results enquiries skip the Rules Engine: they are written
`TicketQueued` with a Scrutiny decision and queued at submit.

| `Status` (what the school did) | `ProcessingStatus` (on the way to a ticket) |
|---|---|
| `InProgress`, `ReadyToSubmit`, `Submitted`, `Withdrawn`, `NotSubmitted` | null → `Decided` → `TicketQueued` → `TicketCreating` → `TicketCreated` (+ `CrmId`) |

### One ticket for each request

The queue can deliver a message again, and a call to Zendesk can time out after Zendesk made the
ticket. Three things stop a second ticket:

- **The claim.** The worker changes the row from `TicketQueued` to `TicketCreating` before it calls
  Zendesk. Only one worker can do this, so two workers do not work on one request at the same time.
- **The lookup.** Each ticket has the change request's id as its Zendesk `external_id`. Before the
  worker creates a ticket, it asks Zendesk for a ticket with that id. If there is one, the worker
  adds the evidence to it and records it. The id is not the reference number, because environments
  that share one Zendesk can hold the same reference.
- **The key.** The create call sends the same id as its `Idempotency-Key`. For two hours, Zendesk
  answers a repeat of the call with the first ticket, but only when the body is the same. The same
  key with another body is refused with a 400 error.

When a step after the claim fails, for example because Zendesk does not answer in time, the worker
sets the row back to `TicketQueued`. The queue then tries the message again. While a slow call runs,
another worker can use up the tries of the message, so the message can already be a dead letter. An
admin replays a dead letter. A replay is safe, because the lookup finds the ticket if there is one.
If the failure came after the worker added the evidence, the ticket can show the evidence twice.

A row stays in `TicketCreating` only when the process ends before the worker hands the claim back, or
when the database does not accept the change back. A deploy or restart can end the process while a
slow call to Zendesk is still running, because the call can take longer than the host waits at
shutdown. Each try then fails with `Could not claim ticket creation`. A developer sets
the row back to `TicketQueued`, and an admin replays the dead letter. The lookup finds the ticket if
there is one. It does not find a ticket that has no `external_id`, which is every ticket made before
the worker sent one: search Zendesk for the reference first.

**Ticket group and status.** The decision sets the Zendesk group and status of the ticket.
The Zendesk views select tickets by these values. The worker does not change the views.

| Decision | Status | Group | Zendesk view |
|---|---|---|---|
| `Scrutiny` | `new` | `SchoolCheckingExercise__ScrutinyGroupId` ("Scrutiny") | Scrutiny |
| `AutoApproved` | `solved` | `SchoolCheckingExercise__GroupId` | Decision made/solved |
| `AutoRejected` | `solved` | `SchoolCheckingExercise__GroupId` | Decision made/solved |

If `ScrutinyGroupId` is not set or is 0, Scrutiny tickets go to `GroupId`. Production sets both to 0
until its Zendesk IDs are confirmed.

**Ticket text is an internal note.** The worker signs in to Zendesk as an agent. Zendesk adds that
agent's signature to each public comment, so the comment looks like an email to the school. So
every ticket sends its text as `comment` with `public: false`, not as `description`.
`ZendeskAttachmentService` adds the evidence comment with `public: false` too. A ticket whose first
comment is an internal note is a private ticket (`is_public: false`). The requester is the API
agent, not the school, so this has no effect on the school.

A results enquiry does not use this table. `ResultsEnquiryTicketBuilder` makes its ticket: status
`new`, group `GroupId`, and the Results Enquiry DCI form. See
[results-enquiry.md](results-enquiry.md#the-enquiry-ticket-859).

**Fields that the previous system sent.** The worker sets these fields as the previous
system did. Each field ID is a `ZendeskTicketFields__*Id` setting. An ID of 0 leaves the field out.

| Field | Setting | Value |
|---|---|---|
| Correction reason (21) | `CorrectionReason21Id` | `5_21` on each Merge ticket |
| LDS matched pupil ID 2 | `LdsMatchedPupilId2Id` | The LDS id of the second pupil on a Merge. LDS matched pupil ID holds the first pupil. |
| Pupil year group (CYPMD) | `PupilYearGroupCypmdId` | The year group that a KS4 year group change moves the pupil to |
| Additional comments (CYPMD) | `AdditionalCommentsCypmdId` | Each free-text (`TextArea`) answer, with a blank line between them |

**Add-back, "other" and 16-19 not-on-roll correction reasons.** For these removals,
Correction reason (31) follows the "Reason for removal" value. The add-back and "other" codes are
the codes that the previous system sent. The 16-19 not-on-roll codes are LDS spec v2.4 K11.

| Reason for removal | Correction reason (31) |
|---|---|
| `add_back_removal` (an add-back pupil, P_INCL 403, or the reason `completed-ks4-elsewhere`) | `8_31` |
| `other_-_with_evidence` | `329_31` |
| `other_-_evidence_not_required` | `330_31` |
| `not_on_roll_international_student` | `326_31` |
| `not_on_roll_external` | `328_31` |
| `not_on_roll_apprentice` | `331_31` |
| `not_on_roll_other_with_evidence` | `329_31` |
| `not_on_roll_other_evidence_not_required` | `330_31` |

A KS4 not-on-roll removal has no sub-reason, so it takes the single code `6_31`.

**Cycle year and month.** The worker sets "Cycle year" and "Cycle month" from the checking
window's start date, not from the submission date. LDS wants the month that the exercise takes
place. A request document with no window start date gets neither field.

**Egress reads the ticket.** The LDS data egress reads each of its columns that has a Zendesk
field from the ticket, not from CYPMD's data. An agent can change a value on a scrutiny ticket,
and egress then sends the changed value. See [data-egress.md](../admin/data-egress.md#2-where-the-data-comes-from).

---

**Sample data tickets.** Before the ticket-creation claim, `ZendeskConsumer` checks the
release that the request names (`ChangeRequest.CheckingExerciseReleaseId`). When the release's
`SampleLaestabs` holds the school's LAESTAB, the ticket gets the tag `cpd_sample_data`
(`ZendeskConsumer.SampleDataTag`) and the subject prefix `[SAMPLE DATA] `. Agents use the tag to find
and leave these tickets. A failed read throws before the claim, so the queue retries and no
unmarked ticket goes out.

## Going deeper

- **Analytics** — every decision emits a `request_decision` event. See [bigquery-analytics.md](../analytics/bigquery-analytics.md).
- **The user journey** that produces a request — see [request-journey.md](request-journey.md).
- **Editing rules** locally and in real environments — see the [seed README](../../../src/DfE.CheckPerformanceData.RulesEngineWorker/seed/README.md).
- **Key code**: `Application/RulesEngine/` (`RulesEngine.cs`, `Predicate.cs`, `FieldValue.cs`, `RuleContextMapper.cs`, `AnswerFieldMap.cs`, `FieldCatalogue.cs`), `Infrastructure/RulesEngine/` (`BlobRulesProvider.cs`, `RulesConfigSeeder.cs`), `RulesEngineWorker/Consumers/` (`ConsumerBase.cs`, `RulesConsumer.cs`, `ZendeskConsumer.cs`), and the producer enqueue in `Application/RequestSubmission/RequestService.cs`.
- **Tests** (xUnit) live under `tests/DfE.CheckPerformanceData.UnitTests/RulesEngine/` and the end-to-end test under `tests/DfE.CheckPerformanceData.IntegrationTests/RulesEngine/`.
