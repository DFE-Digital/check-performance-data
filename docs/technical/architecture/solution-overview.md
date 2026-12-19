# Check Performance Data (CYPMD) — solution overview

> Audience: developers maintaining or extending the solution. This is a tour of the whole solution. Each
> part links to the document that has the detail. The plain-language version is the
> [functional overview](../../stakeholders/functional-overview.md).
> Solution root: `check-performance-data/`, solution file `src/DfE.CheckPerformanceData.slnx` (.NET 10 / C# 12).

---

## 1. Overview

Check Performance Data ("Check Your Pupil/Performance/Measures Data", CYPMD) is a DfE service that lets schools review the pupil data DfE holds for a performance-measures **checking window**, request amendments (include / remove / merge a pupil), or confirm the data is correct. Submitted requests are triaged automatically by a JSON-configurable **rules engine** running in a separate background worker, and are ultimately raised as **Zendesk** tickets for human processing. The service is a server-rendered ASP.NET Core MVC app (GOV.UK Design System, progressive enhancement, no SPA), backed by PostgreSQL and Azure Blob Storage, deployed as Docker containers to AKS.

## 2. Solution structure

Six projects under `src/`, strict clean-architecture dependency flow:

```mermaid
flowchart LR
  domain["Domain<br/>(enums only)"]
  app["Application<br/>(interfaces, DTOs, use cases,<br/>rules-engine evaluator)"]
  pers["Persistence<br/>(EF Core, entities,<br/>migrations, repositories)"]
  infra["Infrastructure<br/>(Blob, queue impl, Zendesk,<br/>Notify, DfE Sign-In, analytics)"]
  web["Web<br/>(MVC, Razor, GOV.UK)"]
  worker["RulesEngineWorker<br/>(background service)"]
  app --> domain
  pers --> app
  infra --> pers
  web --> infra
  worker --> infra
```

| Project | Responsibility | Notes |
|---|---|---|
| `DfE.CheckPerformanceData.Domain` | Pure domain types | **Enums only**, for example `CheckingWindowType {KS4June, KS2, Post16, KS4Autumn}`, `CheckingExerciseType`, `KeyStages {KS2, KS4, Post16}`, `RequestType`, `RequestStatus`, `ProcessingStatus`, `CountryKind`, and the egress and home banner enums. No entity classes. |
| `DfE.CheckPerformanceData.Application` | Interfaces, DTOs, use cases | Also hosts the **rules-engine evaluator** (`Application/RulesEngine/RulesEngine.cs`), journey engine types, analytics event records, Notify contracts. |
| `DfE.CheckPerformanceData.Persistence` | Data layer | `PortalDbContext` (+ `IPortalDbContext`), all entities, **all EF migrations**, repositories, audit interceptor. Owns Npgsql. EF Core lives in this project, **not** in `Infrastructure`. |
| `DfE.CheckPerformanceData.Infrastructure` | External adapters | Azure Blob clients, `PostgresQueueService`, Zendesk (Refit), GOV.UK Notify, DfE Sign-In OIDC + API client, DfE Analytics adapter, blob rules provider/seeder. No DbContext. |
| `DfE.CheckPerformanceData.Web` | ASP.NET Core MVC front end | Controllers, Razor views, GOV.UK/DfE frontend, session-backed journeys, admin area. |
| `DfE.CheckPerformanceData.RulesEngineWorker` | Background worker | Queue consumers (`RulesConsumer`, `ZendeskConsumer`), rules-config self-seeder, DLQ retention job, app log retention job, health endpoints. |

Service registration is by extension methods / `DependencyManager.cs` in each owning layer. Central package versions: `src/Directory.Packages.props` (note: does **not** reach `tests/`). Every project has a committed `packages.lock.json` (`RestorePackagesWithLockFile` in `src/Directory.Build.props`, imported by `tests/Directory.Build.props`), and CI and both Docker builds restore in locked mode — a package change is committed together with the lock files `dotnet restore` rewrites, or `Build` fails with NU1004.

## 3. Runtime architecture

```mermaid
flowchart LR
  user["School user<br/>(browser)"] --> web["Web app<br/>(ASP.NET Core MVC)"]
  admin["DfE admin<br/>(browser)"] --> web
  web --> dsi["DfE Sign-In<br/>(OIDC + API)"]
  web --> pg[("PostgreSQL<br/>app data, queues,<br/>session, logs, audit")]
  web --> blob[("Azure Blob Storage<br/>pupil data, releases, requests,<br/>evidence, rules, media")]
  web --> notify["GOV.UK Notify"]
  worker["RulesEngineWorker"] --> pg
  worker --> blob
  worker --> zd["Zendesk"]
  web -. "events" .-> bq[("BigQuery<br/>dfe-analytics")]
  worker -. "events" .-> bq
```

Two deployable containers (Web, RulesEngineWorker) share the same PostgreSQL database and blob storage. They communicate **only** through the Postgres-backed queue and shared tables — there is no direct call between them.

## 4. End-user journeys (Web)

### 4.1 Entry and sign-in

1. `/` — anonymous marketing page (`HomeController.Index`) with a Start button and guidance links.
2. `/LandingPage` (`LandingPageController`) requires auth; the global fallback policy (`Program.cs`) forces `RequireAuthenticatedUser()` on everything not `[AllowAnonymous]`, so this triggers the DfE Sign-In OIDC challenge.
3. On `OnTokenValidated`, `ClaimsEnrichmentService` (`Application/ClaimsEnrichment/`) calls the DfE Sign-In API for roles and organisation, and adds `organisation_id`, `ukprn`, `organisation_name`, `organisation_urn`, `organisation_laestab`, `organisation_type_id` claims. No usable org/role → no cookie, redirect to `/Account/NoAccess`. An ID token with an old `auth_time` → no cookie, redirect to `/Account/SignInAgain`. So is one with no `auth_time`, when `DfeSignIn:RequireAuthTime` is true.
4. Landing page lists **open checking windows** for the user's school; picking one stores `SelectedWindowId` in session and reveals the "Pupils" / "Amendment requests" service navigation.

### 4.2 Check your pupil data

`CheckYourPupilDataController` shows included/non-included pupils in tabbed, searchable, paginated tables, with CSV/ZIP download. If the window is open, a radio choice forks the journey: **Request a change** → `WhatToChangeController`, or **Confirm data is correct** → `ConfirmCorrectController`.

### 4.3 Amendment journey (the question-flow engine)

The journey is data-driven from JSON flow configs:

- **Types** (`Application/Journey/`): `QuestionFlowConfig` → `JourneyPage` (`PageType`: `Question`, `Content`, `EvidenceUpload`, `PupilSearch`) → `Question` (`Radio`, `FreeText`, `Date`, `FileUpload`, `TextArea`, `Autocomplete`; supports `Optional`, `CharacterLimit`, named `Validator`, per-option `NextPageId` branching, `VisibleWhen` conditions).
- **Config source**: the files that ship in the release image at `Web/Data/QuestionFlows/{WhatToChange}_{CheckingWindowType}.json`, read via `IQuestionFlowConfigSource` / `FileSystemQuestionFlowClient` and cached in `IMemoryCache` with `NeverRemove` priority (flow edits need a redeploy). There is **no blob container and no seeding step** — a flow reaches an environment by deploying the commit that contains it. See `docs/technical/journeys/question-flow-deployment.md`.
- **Flows that exist today**: KS4 June — `Add_KS4June.json`, `Include_KS4June.json`, `Merge_KS4June.json`, `Remove_KS4June.json`; KS4 Autumn — `Add_KS4Autumn.json` (a copy of the KS4 June add flow), `Include_KS4Autumn.json` (a copy of the KS4 June include flow), `Merge_KS4Autumn.json` (a copy of the KS4 June merge flow), `Remove_KS4Autumn.json`, plus the results-enquiry flows `IncorrectGrade_KS4Autumn.json` and `ResultDoesNotBelong_KS4Autumn.json` and `MissingQualification_KS4Autumn.json`; KS2 — `Remove_KS2.json`; 16-19 — `Include_Post16.json`, `Merge_Post16.json`, `Remove_Post16.json`, plus the results-enquiry flows `IncorrectGrade_Post16.json`, `MissingQualification_Post16.json`, `ResultDoesNotBelong_Post16.json`. What to change offers exactly the pupil-data changes whose flow file exists for the window type (`IQuestionFlowService.GetPupilDataChangesAsync`); a posted change with no flow file is refused.
- **State**: `RequestState` per window in session — answers keyed by question id, plus `QuestionHistory` (ordered visited pages). Session is a **Postgres distributed cache** (`AddDistributedPostgreSqlCache`, table `session_cache`) so journeys survive load-balancing across replicas. Auth cookie is sliding (`DfeSignIn:IdleTimeoutMinutes`, default 30 minutes). There is **no auto-save** — drafts persist only on explicit "Save and continue later".
- **Mechanics** (`Controllers/Journey/JourneyController.cs`, about 2,500 lines, with view-model builders beside it): navigation guard prevents URL-hacking ahead of answered history; changing a branch answer trims downstream history; `fromSummary=true` returns to Summary after single-page edits unless the branch changed. Evidence upload: **PDF only** (verified by PdfPig page counting in `Web/FileStorage/PdfPageCounter.cs`), **10 MB max per file**; the page-count cap exists but is **disabled** (`maxEvidencePages` defaults to 0 in the `JourneyValidationService` constructor). Validation failures emit `ValidationErrorEvent` analytics with coded reasons.
- **Reference numbers**: `CYPMD_{type}_{7-char-uppercase-GUID-fragment}` from `JourneyValidationService.GenerateReference`, where `{type}` is the `CheckingWindowType` name, or `16to19` for Post16. Results enquiries use `GenerateEnquiryReference`: `CYPMD_{KS4|16to19}_RE_{fragment}`.
- **Duplicate guard**: pupil search checks `IRequestService.HasSubmittedRequestAsync` and blocks a second request for the same pupil.

### 4.4 Summary, submit, drafts, withdraw

- **Summary** (check-answers) offers **Submit request** and **Save and continue later**.
- **Submit** → `RequestService.ConfirmRequestAsync` (see §5).
- **Save draft** persists `RequestState` JSON to blob and upserts the `ChangeRequests` row as `InProgress` or `ReadyToSubmit`.
- **Amendment requests page** (`AmendmentRequestsController.Index`) lists drafts (Edit/Delete) and submitted requests (View/Delete). A school can also select several saved requests, review them and submit them together (`BulkSubmissionService`); that sends one `BulkSubmissionConfirmed` email. **Resume** (`ResumeDraftAsync`) is org-scoped — it verifies the caller's organisation owns the row before reading the draft blob (fails closed against IDOR).
- **Delete** (`RequestService.DeleteAsync`): drafts are **hard-deleted** (row + blob); submitted requests are **soft-withdrawn** (`Status → Withdrawn`, kept for audit) and trigger a withdrawal email.

### 4.5 Confirm data is correct

`ConfirmCorrectController`: single-declaration flow (no question engine, no pupil selection). Creates a `ChangeRequest` with `RequestType.ConfirmCorrect`, status `Submitted`, generates a reference number, fires `CorrectDataConfirmedEvent`, sends a confirmation email. Users can still submit amendments afterwards (the UI says so explicitly), and can view/withdraw the declaration from the amendment-requests page.

### 4.6 Contact, content, and other public surfaces

- **`/contact`** (`ContactController`, `[AllowAnonymous]`) is the Contact us form. It has the questions of the Zendesk help centre form, from `Data/ContactForm/contact-form.json`. A valid submission creates a Zendesk ticket at once. If Zendesk fails, the message goes on the `contact` queue and the worker sends it. A honeypot and a rate limit protect it. See [contact-us.md](../journeys/contact-us.md).
- **CMS catch-all**: `PageController.Show` binds `/{*path}` at `Order = int.MaxValue`, `[AllowAnonymous]`. Resolves the unified `PageNode` tree (page types: folder / content / wiki), renders widget-tree content pages, breadcrumbs and side nav. Unpublished pages preview only for editors; everyone else gets a CMS-authored 404 (`help/not-found`). Seeded roots: `support`, `wiki`, `help`, `guidance` (stable GUIDs for content-staging).
- **`/search`** (`SearchController`, anonymous) unifies page and content-block search.
- **`/cookies`** sets a `cookies_policy` consent cookie (365-day, Lax, Secure).
- **`/healthcheck`** anonymous health endpoint.

## 5. Submission processing pipeline

```mermaid
sequenceDiagram
  participant U as School user
  participant W as Web (RequestService)
  participant DB as PostgreSQL
  participant B as Blob storage
  participant Q as queue_messages
  participant RC as Worker RulesConsumer
  participant A as Admin (close window)
  participant ZC as Worker ZendeskConsumer
  participant Z as Zendesk

  U->>W: Submit request (Summary)
  W->>DB: Upsert ChangeRequest (Submitted)
  W->>Q: Enqueue RequestDocument ("rules-engine")
  W->>B: Persist journey JSON (read-only view)
  W-->>U: Confirmation page + email (async)
  RC->>Q: Dequeue (FOR UPDATE SKIP LOCKED)
  RC->>RC: Map RuleContext, Evaluate rules
  RC->>DB: ExecuteUpdate: Outcome, OutcomeKey, MatchedRuleId,<br/>RulesVersion, DecidedAtUtc, ProcessingStatus=Decided
  A->>W: Close exercise / Send requests for processing
  W->>Q: Enqueue saved RequestDocument per Decided request ("zendesk") + ProcessingStatus=TicketQueued
  ZC->>Q: Dequeue
  ZC->>DB: Claim (CrmId null AND TicketQueued → TicketCreating)
  ZC->>Z: Find ticket by external_id, or create it, + upload evidence attachments
  ZC->>DB: CrmId + ProcessingStatus=TicketCreated
```

Key points (`Application/RequestSubmission/RequestService.cs`, `RulesEngineWorker/Consumers/`):

- The `ChangeRequest` row is written **before** enqueueing so its id can ride in the message. The `RequestDocument` is saved to blob storage at submit (`request_{reference}.json`); the close sweep sends that copy. The journey JSON blob backs the read-only view.
- `RulesConsumer` converts **any** mapping/engine exception into a synthetic **Scrutiny** decision (`_mapper_error` / `_engine_error`) — a fault never silently auto-decides. Decision persistence runs in a transaction; the `request_decision` analytics event is emitted after commit, never inside it.
- **Rules → Zendesk hand-over.** Closing a checking exercise, or **Send … requests for processing** after it closed, sends each `Decided` amendment's saved `RequestDocument` to `zendesk` and sets `TicketQueued`. A request the Rules Engine has not decided is reported as waiting and sent by a later run. The same sweep cancels unsubmitted drafts (`NotSubmitted`). The service also runs the sweep by itself: `ExerciseHandOverJob` starts 2 hours after an exercise's end and tries every 5 minutes for 24 hours (`ExerciseHandOver__Enabled`, on by default). See `docs/technical/domain/exercise-close-and-hand-over.md`.
- `ZendeskConsumer` is idempotent: conditional `ExecuteUpdateAsync` claim + a **partial unique index on `CrmId`** (migration `20260615083842`). Ticket priority/status derive from the decision (Scrutiny → high/new/question; Auto\* → normal/open/task); custom fields carry decision, URN, CYPMD id, pupil identifiers. It finds a ticket from an earlier attempt by `external_id`, and hands its claim back after a failure. See `docs/technical/journeys/rules-engine.md`.

**Status enums** (`Domain/Enums/RequestStatus.cs`):

```
RequestStatus:  InProgress → ReadyToSubmit → Submitted
                                           ↘ Withdrawn
                InProgress/ReadyToSubmit → NotSubmitted   (window closed, never submitted)
ProcessingStatus: (null) → Decided → TicketQueued → TicketCreating → TicketCreated
```

## 6. Postgres-backed queue

`Infrastructure/Queue/PostgresQueueService.cs` over tables `queue_messages` / `queue_dead_letters` (entities `QueueMessageEntity`, `DeadLetterEntity`).

- **Dequeue** uses raw SQL `FOR UPDATE SKIP LOCKED` with a `visible_after_utc` push-forward, giving a **visibility timeout** (default 30 s) so a crashed worker's claim resurfaces. `Attempts` counts every claim; `MaxAttempts = 5`.
- **Dead-lettering** copies to `queue_dead_letters` **before** deleting from `queue_messages` (never loses a message), with a sanitised PII-free reason and a SHA-256 payload hash. `RedriveAsync` re-inserts with the same id (idempotent); `PurgeExpiredAsync` backs `DlqRetentionJob`. When the depth is above `Dlq:AlertThreshold`, `DlqRetentionJob` emails `Dlq:AlertRecipients` (`INotifyService.SendDlqThresholdEmailAsync`), at most once in `Dlq:AlertIntervalHours` across all worker replicas: `IDeadLetterAlertThrottle` claims the send with one atomic upsert on the `Settings` table. The claim is dropped when the depth falls to the threshold or when Notify accepts no email, so the next alert is not delayed.
- Queue names: `"rules-engine"`, `"zendesk"` (`Application/Queue/QueueOptions.cs`). No pause/resume flag exists.
- Because work rows are deleted on ack, throughput/latency history lives in the append-only `queue_metrics_events` table (`QueueMetricEvent`), which feeds the observability dashboard.
- Admin surfaces: `/admin/queues` (depth/latency), per-queue listing, DLQ inspect/redrive/purge (payloads redacted by default via `PayloadRedactor`; full payload behind the `Dlq:FullPayloadEnabled` setting).

## 7. Rules engine

- **Evaluator** (`Application/RulesEngine/RulesEngine.cs`) is pure (no I/O). `RuleSet { Version, Outcomes[] }` → `OutcomeRules { Key, Rules[] }` → `RuleBranch { Id, Status, When }`. The branch list is walked top-to-bottom; first predicate that evaluates `True` wins; every outcome must end in an `"otherwise"` branch (`RuleSetValidator`). No matching outcome key → `Decision.UnmatchedOutcome` (Scrutiny).
- **Window-relative dates**: a rule can compare a date with a date relative to the window, for example `secondMondayOfMay` (`RelativeDateResolver`). The engine resolves it from the start date of the window's PupilData exercise. See `docs/technical/journeys/rules-engine.md`.
- **Tri-state logic**: leaves (`FieldEq`, `FieldNeq`, `FieldIn`, `FieldCompare`, `IsKnownAndCertain`, `OfficialLanguageIs`) return `Unknown` when a field is missing, low-confidence, or wrong-typed, and `OfficialLanguageIs` also when the country code is not in `country-languages.json`; `AllOf`/`AnyOf`/`Not` propagate `Unknown` conservatively. The engine records a structured trace of each branch it tries and each condition it evaluates (capped at 200 conditions). The admin request details page explains it in plain words.
- **Field production**: `RuleContextMapper` + `AnswerFieldMap` translate journey answers into canonical fields per `FieldCatalogue` (plain copy, radio fan-out, vocabulary translation, window-resolved). `checkingWindowType` and `requestType` come from the message envelope. **`CheckingWindowType` is the rules-facing field**; the older `KeyStage` remains on `CheckingWindow` for grouping but rules don't read it.
- **Config loading** (`Infrastructure/RulesEngine/BlobRulesProvider.cs`): hosted service loads `rules.json` + `country-languages.json` from the `rules-config` container, validates, atomically swaps an immutable `RulesSnapshot` (`Interlocked.Exchange`). Refresh every ~300 s with ETag short-circuiting. Health states: `ColdFallback` (no rules yet → everything Scrutiny) → `Healthy` → `StaleLastKnownGood`. Exposed as health check `rules-provider`.
- **Self-seeding** (`RulesConfigSeeder`): the worker image bundles `seed/rules.json` / `seed/country-languages.json` and uploads them when the (Terraform-provisioned, empty) container lacks them. Both files are version-gated (structural `(DateOnly, long)` comparison of `yyyy.MM.dd-NN` vs admin-save `yyyy.MM.dd-HHmmss` stamps) and self-heal if the stored blob fails validation. `country-languages.json` carries its version as `{ "version": …, "countries": { … } }`.
- **Version history**: every admin save also appends to the `RulesConfigVersion` table for the editor's history/diff/rollback view — separate from the live blob the evaluator reads.

## 8. Admin area

Access is gated per section by `[RequireAdminSection]` (`Web/Admin/RequireAdminSectionAttribute.cs`) against a DB-backed **role × section grant grid** (`AdminSectionAccess`, cached 1 min). No grant → **404** (not 403; the admin surface is undiscoverable). Defaults (`DefaultAdminAccessSeeder`): `cypmd_admin` → every section (force-rewritten server-side on every save); `cypmd_content_access_user` → content sections only. Grid editable at `/admin/system/roles`.

| Section | URL | Purpose | Grant key |
|---|---|---|---|
| Admin landing | `/admin` | Dashboard, tiles filtered by grants | any grant |
| Page builder | `/admin/pages` | PageNode tree CRUD, widget editor, versions + publish windows, move/copy, soft delete | `content-pages` |
| Deleted pages | `/admin/pages/deleted` | Restore soft-deleted pages | `deleted-pages` |
| Content blocks | `/admin/content-blocks` | Inline-editable content snippets, versions/revert | `content-blocks` |
| Content staging | `/admin/content-staging` | Export/import schema-versioned JSON content bundle (`cpd-content-v2`) between environments; preview→confirm; per-item collision decisions; destructive clear-all | `content-staging` |
| Rules editor | `/admin/rules` | Outcomes/branches predicate builder (AJAX + no-JS fallback), lookups, ETag concurrency, history + rollback-as-new-save, bootstrap upload | `rules-config` |
| Observability | `/admin/observability` | Health strip, throughput/decision-mix/dwell charts, transactions, replay/walkthrough, CSV export, SSE live stream (≤30 s heartbeat for AKS ingress) | `observability` |
| Queues + DLQ | `/admin/queues` | Depth/latency, listings, DLQ redrive/purge | `rules-engine-queue` |
| Uncommitted requests | `/admin/uncommitted-requests` | List `Submitted` requests + outcomes | `uncommitted-requests` |
| Storage browser | `/admin/storage` | Browse/preview/download/upload/delete blobs in app + ingress accounts; with JavaScript, files up to 2 GiB go in 8 MiB parts (block blobs), every environment | `storage-admin` |
| System settings | `/admin/settings` | Key/value `Setting` editor (page sizes, DLQ options, health thresholds) | `system-settings` |
| Role settings | `/admin/system/roles` | The grant grid itself; can register new role names | `role-settings` |
| Logs viewer | `/admin/system-administration/logs` | Filter/page `AppLogs`, streamed CSV download, clear | `app-logs` |
| Share admin | `/admin/share` | Mint/revoke share + wallboard tokens (plaintext shown once; only hash stored) | `share-admin` |
| Danger zone | `/admin/danger-zone/reset-seed-data` | Wipe + reseed data; grant **and** hard `IsProduction()` 404 guard | `reset-seed-data` |
| Home banners | `/admin/home-banners` | Start-page notification banners, with versions | `home-banners` |
| Media library | `/admin/media` | Images that CMS pages use: folders, upload, usage, picker | `media` |
| Site assets | `/admin/site-assets` | Site-wide CSS and JavaScript. Also needs the `cypmd_admin` role, whatever the grid says | `site-assets` |
| Audit log | `/admin/audit-log` | Search and export the audit trail | `audit-log` |
| Data egress | `/admin/egress`, `/admin/egress/runs` | Make the output files, and the history of runs | `egress`, `egress-runs` |
| Messages | `/admin/Messages` | Search feedback inbox | `messages-inbox` |
| Search analytics | `/admin/Search` | Search dashboard and session data | `search-analytics` |
| Test data | `/admin/test-data` | Dev seeders for sample pages and search data | `test-data-group`, `seed-sample-pages` |
| Window admin: create | `/admin/windows/new` and the create steps | Create a checking window | `new-window` |
| Window admin: manage | `/admin/windows/{id}/…` | Exercises, dates, dataset files, validation, releases, extensions, sample schools, close and send, the window's requests | `manage-window` |

**Checking-window management** (`Controllers/WindowAdmin/`): the admin creates a window (title, window type), then adds its checking exercises. Each exercise has its own dates, kind (`PupilData`, `ResultsEnquiry`, or none for a data share) and dataset slots. The window's start and end dates are derived from its exercises. For each slot the admin picks a supplier file from the ingress account. The app copies it to `ingress/{exerciseId}/{datasetId}/{checksum}/{file}` in the window's container. **Validate** runs ingress and publishes a release that schools see. Each window gets a **blob container named after its GUID**. See `docs/technical/domain/domain-model.md` and `docs/technical/domain/checking-exercise-releases.md`.

Anonymous-but-tokened surfaces: `/share/{token}` and `/wallboard/{token}` serve **aggregate-only** observability view-models (no pupil data), constant-time token-hash compare, 404 on invalid/revoked, `no-store` + `Referrer-Policy: no-referrer`.

Dev-only tooling (`Dev*Controller`s incl. impersonation used by E2E): `[AllowAnonymous]` but double-gated on `Dev:ToolsEnabled` **and** `!IsProduction()`.

## 9. Authentication & authorization summary

- OIDC to DfE Sign-In (`Infrastructure/DependencyManager.cs`, `AddDfeSignInAuthentication`): cookie sign-in scheme, `CallbackPath /auth/callback`, scopes `openid profile email organisationid`, claims from userinfo, `SaveTokens`. The cookie expires after `DfeSignIn:IdleTimeoutMinutes` without a renewal (default 30 minutes). The same value goes to DfE Sign-In as `max_age`, and the service sends no `prompt` parameter. A request renews the cookie after `DfeSignIn:RenewalIntervalMinutes` (default 1 minute). The renewal interval must be less than the idle timeout, or the service does not start. Each renewal reads and writes the sign-in ticket in the distributed cache (Postgres). When `DfeSignIn:SingleSessionPerUser` is true, each renewal also reads the record of the user's current session and extends the life of the record. With the default, that is at most one a minute for each active user. On the callback, the service reads `auth_time` from the ID token. It refuses a token with an `auth_time` older than the idle timeout plus `DfeSignIn:SignInAgeToleranceMinutes` (default 5 minutes). The user goes to `/Account/SignInAgain`. DfE Sign-in did not return `auth_time` in a test on 9 December 2026. So `DfeSignIn:RequireAuthTime` defaults to false, and a token with no `auth_time` is accepted. Until DfE Sign-in sends `auth_time`, the service cannot prove a new sign-in. A browser can remove `max_age`, and the service does not detect it. The service logs an Information line for each ID token it accepts with no `auth_time`. If these lines stop in an environment while users still sign in, DfE Sign-in sends `auth_time`. Then set `DfeSignIn:RequireAuthTime` to true in that environment. After that, a token with no `auth_time` is refused too. `appsettings.json` sets these five values. The defaults in `DfeSigninSettings` apply when a key is absent. `OnRemoteFailure` → `/Account/NoAccess` (never a raw 500). The callback accepts an authorisation code only: a response with an ID token or an access token goes to `OnRemoteFailure`. The service checks the signature, issuer, audience, lifetime and nonce of the ID token. `DfeSignIn:AllowUnvalidatedTokens` (default false) turns these checks off for a plain-HTTP provider, and only in the Development environment, for the local Mockoon mock. Setting `DfeSignIn:RequireHttpsMetadata` to false (default true) allows plain-HTTP metadata. It does not change the token checks. The service does not start with either setting at its non-default value outside the Development environment. Local dev uses a Mockoon fake IdP (`docs/technical/local-development/mockoon.md`); docker localhost:8080 uses the `DFESIGNIN_*` values in `.env`: Mockoon (`dsi-docker.json`) or the **real test** DfE Sign-In.
- A user has one sign-in session when `DfeSignIn:SingleSessionPerUser` is true (the default). The ticket store (`DistributedCacheTicketStore`) keeps a record of the current session for each user id. A sign-in removes the ticket of the user's earlier session, so the next request from the earlier browser goes to sign-in. A renewal of the current session keeps the session. A renewal of a session that is not the current session removes that session. The cache key of the record contains a hash of the user id, and the value of the record is encrypted. Only a sign-in writes the record. A renewal extends the life of the record and does not change it. A session that has no record stays until the user signs in again; its next renewal then removes it. Sign-out does not remove the record. The record expires when no sign-in or renewal has read or extended it for the lifetime of the ticket. A change to the setting applies after a restart.
- The app is single-organisation-per-session; org selection happens inside DfE Sign-In. LA-Estab is composed as `{localAuthority.code}/{establishmentNumber}`, with a hardcoded `DSI/TEST` override for the DSI sandbox org (URN 990082).
- **DataProtection** key ring persisted to blob (`data-protection-keys/keys.xml`) so OIDC state cookies survive multi-replica load balancing.
- Antiforgery header name `X-XSRF-TOKEN` — all `fetch()` POSTs send it (`wwwroot/js/site.js` `getToken()` pattern).
- A failed antiforgery check goes through the global `AntiforgeryFailureFilter` (`Web/Filters/`). The filter logs a Warning with event id 4003 (`AntiforgeryValidationFailed`). The log has the method, the path, the DfE Sign-in user id, and whether the cookie and the request token are present. It never has the token values or the user's name. The user sees "Your session has changed" with status 400 and a link back to the form page (the same-site `Referer`, or `/`).
- `UseStatusCodePagesWithReExecute("/Home/NotFound")` shows the "Page not found" page for any 4xx response that has no body. `HomeController.NotFound` keeps the original status code, so the request log shows a 400 as 400. A direct request to `/Home/NotFound` gets 404.
- Security headers (`SecurityHeadersMiddleware`): CSP (`script-src` has a per-request nonce and no `'unsafe-inline'` or `'unsafe-eval'`; `CspNonceTagHelper` adds the nonce to each `<script>`; allow-list for self + GTM/GA/Clarity, `object-src 'none'`, `base-uri 'self'`, `frame-ancestors 'self'` so no other site can frame the service, `form-action 'self'` plus the DfE Sign-in origin), HSTS outside dev, HTTPS redirect, forwarded headers for the AKS ingress.

## 10. Data model

All migrations are in `Persistence/Migrations/`. Core request/window relationships (simplified):

```mermaid
erDiagram
  CHECKING_WINDOW ||--o{ CHANGE_REQUEST : scopes
  CHANGE_REQUEST {
    guid Id
    string ReferenceNumber
    string Status
    string RequestType
    string PupilId
    string Outcome
    string OutcomeKey
    string MatchedRuleId
    string RulesVersion
    string ProcessingStatus
    string CrmId
  }
  CHECKING_WINDOW {
    guid Id
    string Title
    date StartDate
    date EndDate
    string KeyStage
    string CheckingWindowType
    string IngressFile
    string IngressFileChecksum
  }
  PAGE_NODE ||--o{ PAGE_NODE_VERSION : versions
  PAGE_NODE ||--o{ PAGE_NODE : children
  CONTENT_BLOCK ||--o{ CONTENT_BLOCK_VERSION : versions
```

| Entity | Purpose |
|---|---|
| `ChangeRequest` | Core request row: submitter, pupil identity, status, decision fields, Zendesk state |
| `CheckingWindow` | Window definition: title, key stage, window type. Start and end dates are derived from its exercises. |
| `CheckingExercise` | One activity in a window, on its own dates, with its kind and `CurrentReleaseId` |
| `CheckingWindowDataset` | A dataset slot: one supplier file that an exercise ingests |
| `CheckingExerciseExtension` / `CheckingExerciseExtensionSchool` | Extra time for chosen schools |
| `CheckingWindowSampleSchool` | Schools whose data is a sample |
| `PageNode` / `PageNodeVersion` | Unified CMS page tree + versioned, publish-windowed content |
| `ContentBlock` / `ContentBlockVersion` | Editable content snippets + history |
| `HomeBanner` / `HomeBannerVersion` | Start-page banners + history |
| `MediaAsset` / `MediaAssetVersion` / `MediaUsage` / `MediaFolder` | CMS media library |
| `ContentStagingSession` | Parsed import bundle, kept between preview and import |
| `RulesConfigVersion` | Append-only rules/lookups config history for the editor |
| `Setting` | Key/value overrides (absent row = code default) |
| `AdminSectionAccess` | Role → section grant rows |
| `AuditEntry` | Insert-only audit trail (see below) |
| `AppLog` | Row-per-log-event for the admin logs viewer |
| `QueueMessageEntity` / `DeadLetterEntity` / `QueueMetricEvent` | Queue working tables + append-only metrics |
| `ShareToken` | SHA-256-hashed scoped tokens for share/wallboard |
| `Country` | Country reference data (~203 rows) for autocomplete |
| `DevZendeskTicket` | Dev-only captured "tickets" from the fake Zendesk service |
| `EgressRun` / `EgressRunOutput` / `EgressNewLearner` / `EgressRemoveLearner` | Data egress runs and their output rows |
| `SearchEvent` / `SearchEventResult` / `SearchMessage` | Search analytics and search feedback |
| `OrganisationLogin` | One row per school sign-in, with no user id; feeds the admin dashboard |

The wiki (`WikiPage`) was removed by the `DropWikiPagePlumbing` migration. Pages, page versions and content blocks have a `SearchVector` column for site search (`docs/technical/content/site-search.md`).

**Auditing**: `PortalDbContext.SaveChangesAsync` hand-rolls a two-phase interceptor — one `AuditEntry` per Added/Modified/Deleted entity (old/new/changed values as JSON), with deferred capture of generated PKs via a second save. A Postgres `BEFORE UPDATE OR DELETE` trigger makes `AuditEntries` immutable at the DB level. **Caveat:** bulk `ExecuteUpdate`/`ExecuteDelete` (used by the worker consumers and close-window) **bypass** this interceptor.

**Retried transactions**: `PortalDbContext` retries transient faults. A transaction delegate can run more than once, with the same context. Each delegate that changes tracked entities starts with `ChangeTracker.Clear()`. The dead letter redrive clears only when it starts the transaction. An admin action can call it inside its own transaction. The repository `ExecuteInTransactionAsync` wrappers clear for delegates that the Application layer writes. Without the clear, a retry saves the failed attempt's rows twice or loses an update. Two requests can create the same content block at the same moment. Then the second request reads the block that the first one made.

**Session**: `session_cache` table via `AddDistributedPostgreSqlCache` — shared across replicas.

Migrations run on **every boot** (environment guard commented out) plus a raw `DO $$` history-normalisation block.

## 11. Blob storage layout

| Container | Contents | Client |
|---|---|---|
| `{windowId}` (one per checking window) | `ingress/{exerciseId}/{datasetId}/{checksum}/{file}` (copied supplier file), `exercises/{exerciseId}/releases/{releaseId}/…` (one JSON file per school, written by ingress), `request_{ref}.json` (`RequestDocument`), `requests/{ref}.json` (`RequestState` of a draft or submitted request), `evidence-uploads/…` (PDF bytes). Full layout: `docs/technical/domain/blob-storage.md` | `PupilDataBlobClient`, `RequestBlobClient`, `RequestStateBlobClient`, `EvidenceBlobStorageService` |
| `cms-media` | Media library images that CMS pages use | `IMediaBlobStore` |
| `rules-config` | `rules.json`, `country-languages.json` | `BlobRulesConfigStore` / `AzureRulesBlobReader` |
| `data-protection-keys` | `keys.xml` DataProtection ring | ASP.NET DataProtection |

Two storage accounts: **app** (`ConnectionStrings:AzureStorage`) and **private ingress/LDS** (`ConnectionStrings:IngressStorage`, infrastructure-encrypted). Pupil PII stays in blob; the DB carries only the stable `PupilId`/UPN/name fields needed for listing and dedup. Pupil ingress parsing is strict C# DTO binding (`PupilRecord`, UPPER_SNAKE `[JsonPropertyName]`s, numeric-bool converter) — malformed JSON throws rather than reading empty.

## 12. Notifications (GOV.UK Notify)

Producer/consumer split so requests never wait on Notify: `RequestNotificationService` builds an `EmailNotification` → in-process channel (`ChannelNotificationDispatcher`) → `NotificationBackgroundService` drains off-thread → `NotificationSender` resolves recipients (originator, plus all DfE Sign-In org users when `IncludeOrganisationUsers`; DfE Sign-In finds org users by UKPRN only, so with no UKPRN or a failed lookup the email goes to the originator only, with a log entry) → `NotifyService` maps `NotificationType` → template id (`NotifySettings`) via the Notify .NET SDK with Polly resilience. Failures are logged and swallowed; undelivered messages are lost on ungraceful shutdown (accepted until a durable-queue migration). Where configuration selects the fake (`Notify:UseFake`) or has no usable key, `NotifyService` runs over the console client (`DevConsoleNotifyEmailClient`), which writes each email to the application log instead of sending it.

| NotificationType | Trigger | Recipients |
|---|---|---|
| `SubmissionConfirmed` | Amendment submitted | Originator + org users |
| `BulkSubmissionConfirmed` | Two or more amendments submitted together | Originator + org users |
| `ResultsEnquirySubmitted` | Results enquiry submitted | Originator only |
| `DataCheckConfirmed` | Confirm-correct declared | Originator + org users |
| `AmendmentWithdrawn` | Submitted amendment withdrawn | Originator only |
| `DataCheckWithdrawn` | Declaration withdrawn | Originator + org users |
| (ops) DLQ threshold alert | Dead-letter depth above `Dlq:AlertThreshold`, at most once in `Dlq:AlertIntervalHours` | `Dlq:AlertRecipients` |

Bulk consolidation: a submission of two or more requests (the `NotifySettings.BulkConsolidationThreshold` default) sends one `BulkSubmissionConfirmed` email. It lists one bullet per submitted request — `[reference number] – [pupil name] – [request type]` — and counts the submitted requests. Below the threshold, a bulk submission instead sends one `SubmissionConfirmed` email per request.

Personalisation keys: every email carries `email address` and `ref number`; the bulk email's `ref number` is empty, because one email covers many requests. Every email except the results enquiry also carries `deadline` and `ce name`, plus `turnaround commitment` when it is set; the bulk email always carries `turnaround commitment`, because its template declares the placeholder even when the window has none. The two submission emails carry `submit others url`. The withdraw and declare types carry `learner noun`. Only the bulk email carries `references` and `number of requests`. The single-request template does not declare the count, and Notify fails a whole send on a missing placeholder. The results-enquiry template's keys are documented in `docs/technical/journeys/results-enquiry.md`.

## 13. Analytics (dfe-analytics / BigQuery)

- Port/adapter: `IAnalyticsService` (Application) → `DfeAnalyticsService` (Infrastructure, only place touching the `Dfe.Analytics` SDK, v0.5.2) or `NullAnalyticsService` when `DfeAnalytics:DatasetId` is unset (local/review/tests) — everything no-ops safely.
- 22 custom events in `Application/Analytics/*Event.cs`, including: journey funnel (`ChangeTypeSelectedEvent`, `DraftSavedEvent`, `DraftResumedEvent`), submission (`RequestSubmittedEvent`, `RequestSubmissionFailedEvent`, `CorrectDataConfirmedEvent`), evidence (`EvidenceUploadAttemptedEvent`, `EvidenceContinueEvent`, `EvidenceFileRemovedEvent`), deletion (`AmendmentRequestDeletedEvent`, `ConfirmationDeletedEvent`), `ValidationErrorEvent` (coded reasons), `PupilDataSearchResultsEvent`, `ContactUsSubmittedEvent`, search and help events (`SearchResultCountEvent`, `InstantSearchTelemetryEvent`, `HelpDetailsExpandedEvent`, `FeedbackClickedEvent`, `ExternalLinkClickedEvent`), `DuplicateCheckDecisionEvent`, `EvidenceFileSelectedEvent`, and the worker-side `RequestDecisionEvent`. The SDK's `web_request` event is enriched with org context by `Web/Analytics/OrganisationEventEnricher.cs`.
- Controllers use best-effort `TrackSafeAsync` (analytics can never break a user action); the worker uses `TrackAsync` post-commit. `reference_number` is the only identifier sent, always as a `Hidden` (policy-tag-masked) field.
- GCP auth is Workload Identity Federation configured via Terraform (`terraform/application/dfe_analytics.tf`); settings come from Terraform per environment. Known upstream bug: service-account `CredentialsJson` auth is broken in the SDK — WIF is the working path.
- Client-side, GTM + Microsoft Clarity run in parallel behind cookie consent (`GtmSettings`, `ClaritySettings`).
- `ThirdPartyScripts.Suppressed` decides, for each response, if GTM, Clarity and the site-wide custom JavaScript stay off. They stay off on the paths that `QueryRedaction.SuppressesThirdPartyAnalytics` names. They also stay off on the response that shows the subscriber claim notice ("We linked your email updates for ..."), because the notice shows the person's address. The notice also has `data-clarity-mask`. Sign-out deletes the notice cookie.
- Event catalogue doc: `docs/technical/analytics/bigquery-analytics.md` (can be behind the code; the `*Event.cs` files are the source of truth).

## 14. Configuration

- Options pattern throughout. Key sections: `ConnectionStrings` (`Postgres`, `AzureStorage`, `IngressStorage`), `DfeSignIn`, `Notify`, `Zendesk` + `ZendeskTicketFieldSettings`, `DfeAnalytics`, `QueueOptions`, `RulesEngineOptions` (worker poll/retry/blob/refresh), `BlobRulesProviderOptions`, `AppLogSink` (minimum level Warning / batch 50 / flush 1 s / channel 10k), `AppLogRetention` (worker batch size and batches per run), `IngressValidation` (the most errors that the validation result page lists), `RequestLog` (quiet request paths and level), `PollySettings` / `NotifyPollySettings`, `GoogleTagManager`, `Clarity`, `Dev:ToolsEnabled`, `Serilog`.
- `Zendesk:UseFake` **defaults to true** (fresh envs never hit real Zendesk); config-gated rather than environment-gated because the DfE test site also runs `ASPNETCORE_ENVIRONMENT=Development`.
- `RequestSubmission:WriteToBlobInsteadOfQueue` is **dead config** — read by nothing.
- Deployed secrets come from Azure Key Vaults (`*-app-kv`, `*-inf-kv`) surfaced as env vars by Terraform; local dev uses `.env` + docker-compose (double-underscore env-var naming, e.g. `DfEAnalytics__CredentialsJson`).

## 15. Logging, monitoring, health

- **Serilog**: bootstrap logger, then `UseSerilog` (`ReadFrom.Configuration`, console: expression template in dev / compact JSON otherwise), `writeToProviders: true` so the DI `DatabaseLoggerProvider` receives events too. The console is the only Serilog sink, and Logit reads it. The only log entries stored in the database are the ones the AppLogs pipeline below keeps. The request log takes its level from `RequestLogLevel`. A request below a `RequestLog:QuietPathPrefixes` prefix (the health check and the static file folders) logs at `RequestLog:QuietLevel`, which is Verbose by default, so nothing writes it. On those paths a status of 400 or more logs at Information, and a status of 500 or more, or an exception, logs at Error. The configured prefixes add to the default list.
- **AppLogs pipeline** (separate from the Serilog sink): bounded channel → `DatabaseLogWriter` hosted service batches to the `AppLogs` table → admin viewer with CSV export. `SkipCategories` prevents self-logging loops. The sink keeps entries at `AppLogSink:MinLevel` and above (default Warning). The worker's `AppLogRetentionJob` deletes the oldest rows older than `AppLogs:RetentionDays` (default 14, limited to 1 to 90), at most `AppLogRetention:BatchSize` rows (default 5,000) in each delete and `AppLogRetention:MaxBatchesPerRun` deletes (default 20) in each run. It runs every `AppLogs:RetentionIntervalMinutes` (default 60, limited to 1 to 1,440; a value of 0 or less gives 60). `PortalDbContext` does not audit `AppLog` rows.
- **Access refusals**: a signed-in user refused an admin section by `RequireAdminSection`, and a school asking for a request reference that is not theirs (`SubmittedRequestService`, `EditAdviceService`), are logged at Warning under one named event, `AccessRefused` (id 4001), through `Application/Logging/AccessRefusalLog`. The message starts "Access refused" and carries the user id plus the section key and path, or the URN, window and reference — never a name, email or pupil. Search "Access refused" on the admin App logs page; filter `EventId.Name = AccessRefused` in Logit. There is no alert yet on repeated refusals from one user.
- **Sign-in sessions ended**: when a sign-in ends the user's earlier session, or a renewal finds that its session is not the current one, the ticket store writes an Information line under the event `SignInSessionEnded` (id 4002, `SignInSessionLog`). The message starts "Sign-in session ended" and contains the user id only.
- **Sign-up limit reached**: when the service-wide limit on sign-up confirmation emails is reached, the first refused request in the window logs one Warning under the named event `SignupServiceWideLimitReached` (id 4004), through `Application/Logging/SignupLimitLog`. The message starts "Sign-up limit reached" and carries the limit and the window, never an address. Filter `EventId.Name = SignupServiceWideLimitReached` in Logit to alert on it.
- **No Application Insights.** Monitoring = Postgres logs + observability dashboard + StatusCake (Terraform) + AKS Log Analytics.
- **Front Door logs**: access, health-probe and WAF logs for `s189p01-cypd-dom-fd` go to the Log Analytics workspace `s189p01-cypd-dom-fd-log` in `s189p01-cypd-dom-rg` (production subscription), 30-day retention, via `azure_enable_monitoring = true` on the `domains/infrastructure` module. Query: `AzureDiagnostics | where Category == "FrontDoorAccessLog"`. No link to a SOC exists yet.
- Health: web `/healthcheck` (+ `rules-provider` check); worker `/healthz/live` + `/healthz/ready` probed by exec `curl` in the AKS pod spec. Worker readiness also runs `notification-backlog`. It is Degraded (still HTTP 200) when an email waits longer than 30 minutes, when sending is held with emails waiting, or while the outbox is paused. The probe body shows the status only. The check then logs one warning each 15 minutes with the count of waiting emails, the age of the oldest, and the held and paused state, for alerting.

## 16. Hosting & deployment

- **Docker**: multi-stage Dockerfiles for Web and Worker (sdk:10.0 → aspnet:10.0, port 8080); both runtime images run as the aspnet image's unprivileged `app` user (uid 1654, `USER $APP_UID`) and the AKS modules enforce `run_as_non_root`; both build stages restore once with `--locked-mode` from the committed lock files and build/publish `--no-restore`, and `src/.dockerignore` keeps host `bin/`/`obj/` out of the `./src` context; pinned Playwright image for E2E; nginx maintenance page (`maintenance_page/`). The Web Dockerfile also has a `vscode-debug` stage for `docker-compose.vscode.yml`.
- **docker-compose**: profiled services — `web`, `rules_engine`, `db` (Postgres 18.1-alpine), `azurite` (+ one-shot `azurite_init` rules seeder), `pgadmin`; `docker-compose.e2e.yml` adds the one-shot `e2e-tests` runner (kept separate so the VS `docker-compose.dcproj` orchestration ignores it). `docker-compose.sandbox.yaml` runs a second, isolated stack for experiments. Never add a `docker-compose.override.yml` (breaks `make test-e2e`).
- **CI/CD** (`.github/workflows/build-and-deploy.yml`): build + push both images to GHCR + Snyk scan + CycloneDX SBOM per image (workflow artifact and OCI referrer in GHCR; `docs/technical/security/sbom.md`) → PR review apps (`deploy` label) → E2E smoke tests and an OWASP ZAP passive baseline scan of the review app's anonymous pages, side by side, as PR checks (`docs/technical/security/zap-baseline.md`) → the whole E2E suite (non-visual) from `e2e.yml` → sequential deploy matrix **development → qa → preproduction → production** on push to `main`, via shared `DFE-Digital/github-actions` actions. Also: DB backup/PTR/restore workflows, maintenance toggle, Terraform validation, review-app teardown.
- **Terraform** (`terraform/application/`): AKS web app + worker (separate replica counts, exec health probes), Azure Postgres **Flexible Server v17** (note: local compose runs 18.1), two storage accounts (app: `files`, `rules-config`, `cms-media`; private `lds` ingress account: `files`), two Key Vaults, StatusCake, GCP WIF for analytics, optional Airbyte database replication (`airbyte_enabled`); `terraform/domains/` for DNS + Front Door. Environments: development, qa, review (per-PR), preproduction, production (`config/*.tfvars.json`).

## 17. Testing

| Project | Framework | Scope | Run |
|---|---|---|---|
| `tests/...UnitTests` | xUnit + NSubstitute | about 7,200 test methods across all layers | `dotnet test tests/DfE.CheckPerformanceData.UnitTests/` |
| `tests/...IntegrationTests` | xUnit + Testcontainers (Postgres + Azurite) + TestHost | about 1,300 test methods: architecture/layering rules, audit, queue, rules config/engine, observability (incl. SSE auth), content staging, persistence | `dotnet test tests/DfE.CheckPerformanceData.IntegrationTests/` (needs Docker) |
| `tests/...E2ETests` | xUnit + Playwright | about 390 test methods: real Chromium against a running instance; auth via dev impersonation | `make test-e2e` (Docker) or `make test-e2e-fast` (native) |
| `tests/...PerformanceTests` | k6 (TypeScript) | Load and journey tests for the amendment and results-enquiry journeys | See its `README.md` |

Notes: **xUnit, not NUnit**; mock with NSubstitute, not Moq. CI runs E2E against review apps only. Test SDK versions drift because central package management doesn't cover `tests/`.

## 18. Frontend conventions

- GovUk.Frontend.AspNetCore v5.1.0 + DfE Frontend 2.0.0 + MoJ Frontend 9.0.0; server-rendered Razor, progressive enhancement only (no SPA).
- `_Layout`'s `Head` section holds the stylesheets, the antiforgery `<meta>` token, the establishment context script and the GTM and Clarity snippets. Other scripts go in `BodyEnd`. Every `<script>` gets the CSP nonce from `CspNonceTagHelper`; no inline event handlers.
- JS enhancement inventory (`wwwroot/js/`): async form submit + XSRF helper (`site.js` — when intercepting submits read the `formaction` **attribute**, not the property), page-tree + content-editor drag-drop, rules predicate builder (`admin-rules.js`), observability SSE board/replay/export, `<govuk-confirm-modal>` tag helper (`docs/technical/frontend/govuk-confirm-modal.md`), DLQ bulk select, accessible autocomplete, media library and picker, instant search, chunked storage upload, TinyMCE 7 (vendored in `wwwroot/lib/tinymce`) for rich text.
- WCAG 2.2 AA is mandatory; health/status UI uses shape + colour, not colour alone.

## 19. Known gaps & gotchas

**Security / correctness**
- Bulk `ExecuteUpdate`/`ExecuteDelete` bypass the audit interceptor (worker decision writes, close-window status flips are unaudited).
- GTM, GA and Clarity domains are on the CSP allow-list, so a script from those hosts can run on every page.
- `.env` contains real test secrets (DfE Sign-In, Zendesk, pgAdmin) — git-ignored, but rotate if ever exposed.

**Functional gaps**
- Not every window type has every journey. KS2 has Remove only. KS4 Autumn has Add (a copy of the KS4 June Add flow), Include, Merge and Remove. 16-19 has Include, Merge and Remove, and no Add. The flow list above is the source of truth.
- Evidence page-count limit disabled (`maxEvidencePages = 0`).
- The home page's "get email notifications" link is an `href="#"` placeholder.
- `Views/Shared/Error.cshtml` is the unstyled default MVC scaffold (not GDS-styled).

**Code smells / drift**
- Namespace drift `DfE.CheckPerformance.Persistence.*` (missing "Data") in 15 files, mostly early migrations.
- `Country.Kind` stored as INT (all other enums stored as text) — positional-fragile.
- Two colliding `CheckingWindowDto` types (LandingPage vs WindowManagement).
- `KeyStage` and `CheckingWindowType` coexist on `CheckingWindow` (additive, not a replacement).
- `QuestionFlowService` caches flows `NeverRemove` — flow-config edits require an app restart.
- `docs/technical/analytics/bigquery-analytics.md` and `docs/technical/analytics/search-analytics.md` are slightly behind code.

## 20. Extending the solution

| Task | Where |
|---|---|
| New amendment journey / window type | Author `Web/Data/QuestionFlows/{WhatToChange}_{CheckingWindowType}.json` — it ships in the image, so no upload step; add any new answer fields to `FieldCatalogue` + `AnswerFieldMap` so the rules engine can read them |
| New rule / outcome | Prefer the `/admin/rules` editor (versioned, validated); the worker seed (`RulesEngineWorker/seed/rules.json`) only bootstraps empty environments — bump its version stamp if you change it |
| New question validator | Implement in `Application/Journey/Validators/`, register by name; flow JSON references it via `validator` — unregistered names fail open |
| New entity | `Persistence/Entities/` + configuration + migration in Persistence (never Domain); interface in Application; repository in Persistence |
| New external service | Interface in Application, adapter in Infrastructure, register via the layer's `DependencyManager`/`*Extensions` |
| New admin section | Controller with `[RequireAdminSection("your-key")]`, nav entry in `Web/Admin/Nav/`, key added to `DefaultAdminAccessSeeder.AllSections` |
| New analytics event | Record in `Application/Analytics/`, emit via `TrackSafeAsync` (web) / `TrackAsync` post-commit (worker); update `docs/technical/analytics/bigquery-analytics.md` |
| New email | Add `NotificationType`, template id in `NotifySettings`, build in `RequestNotificationService` |

**Further reading in-repo**: `docs/technical/README.md` (index of the developer docs), `docs/technical/journeys/request-journey.md`, `docs/technical/journeys/rules-engine.md`, `docs/technical/content/content-page-builder.md`, `docs/technical/analytics/bigquery-analytics.md`, `docs/stakeholders/system-context.md`, `docs/technical/architecture/c4-container.md`, `docs/technical/testing/E2E-Playwright.md`, `docs/technical/frontend/govuk-confirm-modal.md`, `docs/stakeholders/access-to-the-service.md`, `docs/technical/local-development/mockoon.md`.
