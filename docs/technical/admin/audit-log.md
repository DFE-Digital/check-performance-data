# Audit log

The admin **Audit log** (`GET /admin/audit-log`, root tile "Audit log", grant `audit-log`) lists every
row of `AuditEntries` newest first, with **data egress transfers** distinguishable among them, three
cumulative filters, 20 rows a page, and a CSV export of the filtered set.

## What is audited

- **Generic capture.** `PortalDbContext.SaveChangesAsync` writes one `Insert`/`Update`/`Delete` row
  per tracked entity change: `EntityType` is the CLR type name, `EntityId` the primary key,
  `UserId` the DfE Sign-In subject (`system` outside a request, `rules-engine-worker` in the
  worker). Excluded as telemetry or bulk-derived data: queue metrics, search events and hit rows,
  organisation logins, the egress learner rows, `EgressRunOutput`, `AppLog`, the notification send
  and recipient rows, and `SubscriberToken` rows (each page-change email mints one or two, and the
  send's own `Queue` row is the record). Any "App log / Insert" rows already in the table stay
  until someone removes them.
- **Deliberate rows** written by hand: `ContentBundle/Import`, `DlqMessage/…` (redrive, purge,
  full-payload view), `SearchSession/SearchSessionDelete`, `SearchAnalyticsSink/…`, rules-config
  actions, and the two egress rows below.
- **Page follower list names.** `Page/RenameFollowerList` is written when an admin sets or clears
  the name of a page's follower list. `EntityId` is the page id. `OldValues` holds `listName`.
  `NewValues` holds `listName` (null when the list goes back to its default) and `isDefault`.
  `PageFollowerList` rows are not in the generic capture, because this row is the record.
- **Media library.** The generic capture records uploads, replaces, metadata edits and deletes as
  `MediaAsset` and `MediaAssetVersion` `Insert`/`Update`/`Delete` rows. `MediaUsage` rows are
  excluded: they come from page content and are written again on every page-version save, and the
  page version's own row records the change. Moving embedded images
  (`/admin/media/move-embedded`) writes hand-written `EmbeddedImageMove` rows (camelCase JSON in
  `NewValues`). A page or block row is in the same save as its change:
  - `PageChanged`: one for each page changed. `EntityId` is the page id. The payload carries
    `pageNodeId`, `path`, `versions`, `imagesMoved` and `assetIds`. Each entry in `versions` is a
    version that the move replaced: `state` (`Live`, `Scheduled` or `Draft`), `oldVersionId` and
    `oldId` (the old version's number and row id), and `newVersionId` and `newId` (the new
    version's number and row id). The generic capture also records each new `PageNodeVersion`
    as an `Insert` row, and the old live version's `IsCurrent` change as an `Update` row.
  - `ContentBlockChanged`: one for each content block changed. `EntityId` is the block id. The
    payload carries `contentBlockId`, `key`, `version` (the new block version), `imagesMoved` and
    `assetIds`.
  - `Run`: one for each run, in its own save after the run ends or stops. `EntityId` is the run id. The payload
    carries `runId`, `pagesChanged`, `imagesMoved`, `imagesCreated`, `duplicatesReused`,
    `pagesFailed`, `failedPageIds`, `blocksChanged`, `blocksFailed` and `failedBlockIds`.

  The images the move adds are also `MediaAsset` and `MediaAssetVersion` `Insert` rows.
  "Delete unused images" (`/admin/media/delete-unused`) writes one hand-written
  `MediaUnusedDelete`/`Run` row for each run, in its own save after the deletes. `EntityId` is the
  run id. The payload (camelCase JSON) carries `runId`, `imagesDeleted`, `deletedAssetIds`,
  `imagesInUse` and `inUseAssetIds` (images that content started to use, so they were not
  deleted), and `imagesNotFound`. Each deleted image is also a `MediaAsset` and
  `MediaAssetVersion` `Delete` row from the generic capture. A content
  block's new version is a `ContentBlockVersion` `Insert` row. A content import's
  `ContentBundle/Import` row adds `MediaAssetsCreated`, `MediaAssetsUpdated`,
  `MediaAssetsReused` and `MediaFoldersCreated`.
  Folders: the generic capture records each folder that is created, renamed, moved or deleted
  as a `MediaFolder` `Insert`, `Update` or `Delete` row. The log shows them as "Media library
  folder". "Move selected images" and a content import that moves an image write one
  `MediaAsset` `Update` row for each image, with `FolderId` in `ChangedColumns`.
- **Egress pulls.** The run row itself is not excluded from the generic capture, so every pull is
  also an `EgressRun`/`Insert` row (PascalCase payload with the window id and the starter's name).
  The log shows it as **Data egress · Run started**, naming the person who pulled, with no status;
  the status filter never matches it.
- **Egress transfers.** `EgressRunRepository.MarkTransferredAsync` and `MarkTransferFailedAsync`
  each write one `EgressRun` row — `Transfer` or `TransferFailed` — **inside the same transaction as
  the guarded status flip**, so a run that reached transfer always has exactly one row per attempt
  and a write that lost its race has none. Both payloads (`NewValues`, camelCase JSON) carry
  `outcome`, `windowId`, `outputTypes` and `transferredBy`; success adds the files, hashes,
  container and time; failure adds the `reason`. A run that failed in preprocessing or was
  abandoned never left the service and is not an audit row — the runs history shows those.
- **Early closure of a checking exercise.** `WindowRepository.CloseExerciseEarlyAsync`
  writes one `WindowAdmin`/`ClosedEarly` row **inside the same transaction as the guarded end-date
  move**, so an exercise closed early always has exactly one row and a close that lost its race has
  none. `EntityId` is the window id, `UserId` the admin's subject, `Timestamp` the UTC instant of
  the close. The payload (`NewValues`, camelCase JSON) carries `windowId`, `windowTitle`,
  `exerciseType`, `scheduledEnd` (the end date it had), `newEndDate`, `closedEarly`, `closedBy` and
  `closedAtUtc`. The end-date move itself is an `ExecuteUpdate`, so the generic capture writes no
  `CheckingExercise`/`Update` row for it — this row is the record.
- **Automatic hand-over of a checking exercise's requests.** `WindowAdminAuditWriter`
  writes one `WindowAdmin`/`RequestsSentAutomatically` row when the service hands an exercise's
  requests over by itself, two hours after the exercise ends — but only for a run that sent or
  cancelled something, so the day of repeat runs that follows leaves no rows. `EntityId` is the
  window id, `UserId` is null (nobody did it; the screen says "System"), `Timestamp` the UTC
  instant of the run. The payload carries `windowId`, `windowTitle`, `exerciseId`, `exerciseType`,
  `extensionId`, `exerciseEnd`, `requestsSent`, `draftsCancelled`, `automatic` and `ranAtUtc`.
  `extensionId` names the extension handed over and is null for the exercise's own
  hand-over; `exerciseEnd` is the end it was judged on (for an extension, the later of its own end
  and the exercise's); the screen prefixes "(extension)". It is written after the sweep rather than
  in a transaction with it, so a failed write loses the row, not the hand-over.
- **Extensions.** An extension is extra time on one checking exercise for a named list
  of schools (LAESTABs, no pupil data). Four admin actions each write one `WindowAdmin` row from
  `ExerciseExtensionRepository`. `EntityId` is the window id, `UserId` the admin's subject,
  `Timestamp` the UTC instant of the change. Every payload (camelCase JSON) carries `windowId`,
  `windowTitle`, `exerciseId`, `exerciseType`, `extensionId`, `endDate` and `actorName`. The first
  three rows are written in the same transaction as the change, so a change that lost its
  compare-and-set has none. Each row adds:
  - `ExtensionAdded`: `schoolCount` and `schools` (digits). `endDate` is the extension's end.
  - `ExtensionEdited`: `previousEndDate`, `newEndDate`, `schoolCount`, `schoolsAdded` and
    `schoolsRemoved`. `endDate` is the new end.
  - `ExtensionClosedEarly`: `scheduledEnd`, `newEndDate`, `closedEarly`, `closedBy` and
    `closedAtUtc`. `endDate` is the new end; `closedBy` and `actorName` are the same name.
  - `ExtensionRequestsSent`: `extensionEnd`, `requestsSent` and `draftsCancelled`. `endDate` is
    `extensionEnd`. It is written after the manual Send's sweep, in a transaction of its own.

## The screen

| Column | Egress row | Window admin row | Any other row |
|---|---|---|---|
| User | `transferredBy` from the payload (the subject id for a pull row) | `closedBy`, else `actorName`, from the payload | the `UserId` subject (there is no user directory) |
| Activity | turquoise **Data egress** tag ("Run started" beneath for a pull row) | orange **Window admin** tag | grey tag with the entity type's label, the action beneath |
| Checking window | the run's window title, output types beneath | the window title, "{exercise} closed early, before scheduled end" beneath | the window title for a `CheckingWindow` row; otherwise empty |
| Time | `d MMM yyyy` and `HH:mm:ss UTC` | same | same |
| Status | green **Success** / red **Failed** | green **Success** | none |

An extension row is a window-admin row too: the actor's name, the orange **Window admin** tag, the
window title with one sentence beneath ("{exercise} extension added for 3 schools, ending
12/11/2026 17:00", "edited: N schools added, M removed", "closed early, before its end", "requests
sent for processing: N requests sent, M drafts cancelled"), and green **Success**.

An automatic hand-over is a window-admin row as well: **System** as the user, the orange
**Window admin** tag, the window title with "{exercise} requests sent for processing
automatically: N requests sent, M drafts cancelled" beneath, and green **Success**.

Filters (a plain GET form, no script): **activity** = the row's `EntityType` (options are the
distinct types present, plus `EgressRun` always; `?activity=EgressRun` isolates egress); **checking
window** = egress rows whose run belongs to the window (resolved through `egress_runs`, so it never
parses JSON in SQL) or `CheckingWindow` and `WindowAdmin` rows whose id is the window; **status** =
egress rows whose action is `Transfer` (Success) or `TransferFailed` (Failed), plus
`WindowAdmin` rows whose action is `ClosedEarly`, `RequestsSentAutomatically`, `ExtensionAdded`,
`ExtensionEdited`, `ExtensionClosedEarly` or `ExtensionRequestsSent` (Success only).
Filters AND together; an unknown value is no filter. Page links and the export carry every filter.

## Export

`GET /admin/audit-log/export?activity=&windowId=&status=` streams every matching row as
`text/csv` (`audit-log-{yyyyMMdd-HHmmss}.csv`): `Timestamp (UTC),User,Activity,Action,Entity type,
Entity id,Checking window,Output types,Status`. No cap; rows stream straight to the response.

## Immutability, retention, privacy

- A `BEFORE UPDATE OR DELETE` trigger on `AuditEntries` raises, so nothing — including the app —
  can amend or delete a row; the page has no such control. Pinned by
  `AuditEntryActionLengthTests.AuditEntries_AreImmutable_UpdateAndDeleteRaise`.
- Nothing purges `AuditEntries`; there is no retention job for them.
- `OldValues`/`NewValues`/`ChangedColumns` are **never rendered or exported**: the generic capture
  stores pupil-bearing entities (`ChangeRequest`) in them. The query projects `NewValues` only for
  `EgressRun` and `WindowAdmin` rows (two hand-written payloads with no pupil data), and
  `AuditLogRow` has no payload member. The export shows a window-admin row's exercise in the
  Action column, as `ClosedEarly (PupilData)` or `RequestsSentAutomatically (PupilData)`, and the extension
  actions the same way.
- Subscriber rows are audited without their personal data: the address, display name, sign-in
  subject id, names given on a mailing list, and the organisation snapshot (name, URN, UKPRN,
  LAESTAB) are replaced by a fixed marker in `OldValues`/`NewValues`, while `ChangedColumns` still
  names which column changed. The audit trail is immutable, so erasing a subscriber cannot remove
  anything from it.
- When a person signs in and takes over the anonymous subscriber row for their address, the
  service writes one `ClaimSubscriber` audit entry for that row. The actor is the person's own
  sign-in subject. The entry holds the row id only, with no address.
- The email log (`/admin/notifications/email-log`) is separate from the audit trail and holds
  recipient addresses and the content of every email the service tries to send. The token in each
  confirm, preferences and unsubscribe link is stored masked, so the log holds no live link. It is visible only
  to holders of the `email-log` section (administrators by default), its rows are deleted once they
  are older than `Notifications:EmailLogRetentionDays` (default 90), and erasing a subscriber
  deletes every row for their address. The erasure's audit entry carries only the count. An admin
  who deletes one row writes a `Delete` audit entry for `EmailLogEntry`. It holds the template key,
  the masked address, the time the row was written and its outcome, but no content.
- The daily unconfirmed sign-up purge writes one `PurgeUnconfirmed` audit entry per run that deletes
  anything. It carries counts and the cutoff time only. The two settings that control it are audited
  like any other setting.
- Two traces of a subscriber remain after erasure and are accepted: the erased rows' ids, which
  stay in audit entries and in the request path of logged requests; and, where email sending is
  mocked or faked, the recipient's **domain** in the log line `To: ***@<domain>`. Log inserts are
  themselves audited, so that domain reaches `AuditEntries`. A domain on its own can identify a
  person (a small organisation or a personal domain), so this belongs in the service's data
  protection impact assessment and record of processing.

## Known limits

- Non-egress rows show the sign-in subject id, not a name.
- Old egress failure rows can carry no `windowId`/`outputTypes`/`transferredBy`
  (dev and review databases only): they show "Unknown window", no files and the subject id, but
  still filter by window through their run.
- A dev "Reset seed data" or `/dev/egress/cleanup` deletes the runs; their audit rows remain and
  still show the window's title (the payload carries the window id), but they no longer match the
  checking-window filter, which resolves through `egress_runs`. Production never deletes runs.
