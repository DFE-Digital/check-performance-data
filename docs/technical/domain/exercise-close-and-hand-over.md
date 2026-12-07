# Closing an exercise and handing over its requests

How a checking exercise closes, and how its submitted requests go to Zendesk. A close can come
from the end date, from an admin's early close, or from the automatic hand-over job.

Related docs:

- [domain-model.md](domain-model.md): `ICloseExerciseService` and the rules of the sweep.
- [rules-engine.md](../journeys/rules-engine.md): `ProcessingStatus` and how a decided request becomes a ticket.
- [ADR 0005](../../adrs/0005-checking-exercises-inside-a-window.md): why a window holds exercises on their own dates.
- [exercise-extensions.md](exercise-extensions.md): extensions for named schools.

## After pupil data closes

Once the pupil-data exercise has closed and results enquiry is still open, the landing page shows a
"data checking window has closed" banner per window and the card prints the pupil-data range and
the enquiry close date instead of the outer end date; Check your pupil data replaces its deadline
sentence with the closed paragraph and asks "Would you like to report an issue with an exam
result?" (Yes → the issue chooser, No → sign out). Both name the window's `NextOpportunity` date
(admin Summary → "Next opportunity", shown as month + year) when it is set. Nothing about the
enquiry journeys changes. A fully-ended window (results enquiry closed too) still drops its card and
shows nothing — deliberately out of scope.

## Closing an exercise early

An admin can close an open exercise before its scheduled end from the window summary page. There
is no "closed" flag. The close moves the exercise's `EndDate` to one second before the moment of
the close, in a compare-and-set on the end date read when the close was confirmed
(`WindowRepository.CloseExerciseEarlyAsync`), re-derives the window's own end date as the latest
exercise end, and writes a `WindowAdmin`/`ClosedEarly` audit row in the same transaction. One
second before, because `IsOpen` keeps an exercise's last instant open. The guard stops a second
press or a second admin closing twice; it does not detect a date edit made while the confirmation
page was on screen, and the close then goes ahead against the edited date.

**The clock is a UK clock**. The new end date, the success banner's time and every "is it
open" comparison read `TimeProvider.GetLocalNow()`, and both hosts register `UkTimeProvider`
(`Application/Common`), whose local zone is Europe/London whatever zone the container runs in. No
reader converts for itself, so the readers cannot disagree and the stamp is on the clock it is
later compared with.

Exercise dates are wall-clock values, so on the night the clocks go back the hour from 01:00 to
02:00 happens twice. A start or end inside that hour is passed twice, an hour apart, and an
exercise closed early during the first pass is open again for the second. The default times
(00:00 and 17:00) are unaffected.

Because an early close does not end on the hour, deadline sentences show the minutes when there are
some (`DeadlineTime`): "passed at 12:34pm", not "passed at 12pm".

Because the state is only a date, every gate above — which already asks `ICheckingExerciseService`
— shuts with no rule of its own, and a manual close lands in exactly the state a scheduled close
does: the deadline sentences turn to the past tense, the landing page shows the closed banner, and
a window whose last exercise is closed drops its card. The scheduled end survives only in the audit
row's payload.

One gate needed help. A journey keeps a snapshot of its window, exercise dates included, from the
moment it started (session, and the draft blob). A scheduled end is in that snapshot; an early
close is not. `JourneyController.OnActionExecutionAsync` therefore re-reads the window before every
journey action and replaces the snapshot, so `IsSessionReady` sees the close on the school's next
click.

**Close and the hand-over.** `CloseExerciseController` (`admin/windows/{id}/exercises/{exerciseId}/close`)
is offered only while the exercise is open. Both pages are addressed by exercise id, not kind: a
window has at most one exercise of each kind, but the id is what every exercise has (a data share
has no kind), so "open" is asked of the row
(`ICheckingExerciseService.IsOpen(CheckingExerciseDto)`), the guarded write moves only that row,
and the sweep matches change requests on that row's id. A data share has no kind, so it has no
change requests and neither page serves it. After the admin types the window's name it calls
`IExerciseEarlyClosureService` (the date move and the audit row) and then `ICloseExerciseService`
(the sweep: decided requests onto the Zendesk queue, undecided ones reported as waiting, leftover
drafts cancelled) — in that order, so no school can add a request behind the sweep. The sweep is still date-blind and still the
only way a pupil-data amendment reaches Zendesk. The service runs it by itself
two hours after an exercise ends (next section). Once an exercise has closed the summary still
offers it on its own, for an admin who wants it sooner or again: `SendExerciseRequestsController`
(`admin/windows/{id}/exercises/{exerciseId}/send-requests`). The sweep is not transactional (a blob read and a
queue write per request). If it fails after the close has committed, the admin is sent back to the
summary with a notice that the exercise closed and that its requests still need sending, rather
than to an error page.

**Bulk submit.** A review page can stay open across a close. So `BulkSubmissionService.SubmitAsync`
reads the window fresh and skips any
draft whose own exercise (derived from its change type) is not open; when that leaves nothing
submitted, the school is sent back to Check your pupil data with the closed message.

**Also worth knowing.** `AmendmentRequestsController.Edit` gates a resumed draft on the
draft's own snapshot, so after an early close the school is turned away one click later, by the
journey refresh, rather than on the resume itself.

The sweep sends only requests the Rules Engine has decided (`ProcessingStatus = Decided`). It
reports the rest as waiting. **Send … requests for processing** sends them once they are decided.
Add-pupil requests go through the Rules Engine like any amendment.

## Automatic hand-over two hours after an exercise ends

When an exercise reaches its end date, the service sends its submitted requests on by itself. An
admin does not need to press "Send … requests for processing".

**When.** An exercise is due while `EndDate + 2 hours <= now < EndDate + 2 hours + 24 hours`
(`ExerciseHandOverSchedule`). The web app's `ExerciseHandOverJob` looks every five minutes and, for
each due exercise, runs the same sweep the button runs (`ICloseExerciseService.CloseAsync`):
decided requests onto the Zendesk queue, leftover drafts cancelled. This is about the
*exercise's* end, never the window's — a window whose pupil-data checking has ended is usually
still open for results enquiries, and each exercise is judged on its own end date.

**No "done" flag.** The sweep only picks up requests that have not been sent and drafts that are
still live, so a second run finds nothing. The job therefore simply repeats the sweep on every
tick for a day, which is also its retry: after a failure, and for any request a run had to leave
behind. After that day it never looks at the exercise again. There is no column, no migration and
nothing to reset. So an exercise that closed more than 26 hours ago is not handed over by the job.
Use the button for it.

**Two hours, and why.** The gap gives the rules engine time to decide the requests that schools
submitted in the last minutes of the exercise, because the sweep only sends a request the rules
engine has decided. One that is still undecided is left waiting, and a later tick sends it.

**By exercise id.** The job sweeps by exercise id, as the Close and Send requests buttons do,
because the id is what every exercise has. It skips a data share (no kind): a
change request reaches an exercise only through its kind, so a data share never holds one. The
audit row records the exercise id beside its kind.

**Both exercise types.** A results-enquiry exercise sends nothing here — enquiries go to Zendesk
when they are submitted, and the sweep skips them — but its leftover drafts are cancelled.

**After an early close.** Close sweeps at once. The job sweeps again from two hours after the new
end date and normally finds nothing; if the close's own sweep failed, or a request slipped in
around the close, this is what picks it up.

**Two web pods.** Every pod runs the job. Each tick first takes a Postgres advisory lock
(`PostgresExerciseHandOverLock`, on a connection of its own for the reasons written up on
`PostgresAdvisoryLock`); the pod that does not get it skips the tick. Each exercise is handed over
in a dependency scope of its own, so one failure cannot affect the next. A pod that is told to
stop (every deploy does this) lets the exercise it is handing over finish and starts no other; the
next tick, on whichever pod, carries on.

**The record.** A run that sent or cancelled anything writes one audit row,
`WindowAdmin` / `RequestsSentAutomatically`, with no user (see `docs/technical/admin/audit-log.md`). A run that
did nothing writes none. The row is written after the sweep, not in one transaction with it — the
sweep commits request by request and has no single transaction to join — and it is
written even if the pod is stopping. If that write fails, the hand-over has still happened and the
application log line is the record. A sweep that fails part-way writes no row for the requests it
did send; the run that finishes the job records only what it sent.

**Extensions.** An extension of an exercise is handed over separately, from two hours
after its effective end (the later of its own end and the exercise's), and its audit row carries
`extensionId`. See `docs/technical/domain/exercise-extensions.md`.

**Settings** (`ExerciseHandOver` section; defaults in code, nothing in `appsettings.json`):

| Key | Default | Meaning |
|---|---|---|
| `ExerciseHandOver__Enabled` | `true` | `false` switches the job off in that environment. |
| `ExerciseHandOver__DelayAfterEnd` | `02:00:00` | How long after the end the first run happens. |
| `ExerciseHandOver__CatchUpWindow` | `1.00:00:00` | How long the runs are repeated. |
| `ExerciseHandOver__PollInterval` | `00:05:00` | How often the job looks. |

A value that makes no sense (a negative delay, a zero window or interval) falls back to the
default. A value that cannot be read at all (for example `5m` where `00:05:00` is meant) switches
the job off and logs an error; the site still starts.

**The clock is a UK clock**. "Two hours after the end" is measured on the clock every
exercise gate reads, so the first run is two hours after the UK end time, summer and winter.

**If the job did not run.** A stack that was down for the whole of an exercise's catch-up day
misses it. The summary page's "Send … requests for processing" button does the same thing by
hand, at any time after the exercise has closed.
