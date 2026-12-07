# A checking window holds checking exercises, each on its own dates

Date: 2026-08-19

Status: Accepted

## Context

A checking window used to mean one activity over one date range. Some window types run two
activities, on two different ranges, behind one card on the landing page.

| Activity | Example dates | What a school can do |
|---|---|---|
| Results enquiry | 7 October to 31 March | Results enquiry journeys |
| Pupil data checking | 7 October to 18 October | Pupil data change journeys |

The 16-19 window and the KS4 Autumn window have this shape. KS2 and KS4 June have one activity.

The service must close the pupil data journeys on 18 October and keep results enquiries open to
March, inside one window. One date pair on the window cannot express that.

## Decision

**A window holds a collection of checking exercises.** A `CheckingExercise` is one activity, on its
own start and end dates. Its kind (`ExerciseType`) is `PupilData`, `ResultsEnquiry`, or null for a
display-only data share. A window holds at most one exercise of each kind. A new activity is a new
row, not a new column or a migration.

**The window's dates are derived.** The window's start and end dates are the union of its exercise
dates (`CheckingWindowDto.DeriveDatesFromExercises`). The admin sets dates on exercises only, so the
two can never disagree. The window's dates decide only whether the card shows.

**Datasets belong to an exercise.** A dataset slot (`CheckingWindowDataset`) is an input to one
activity, so it has a `CheckingExerciseId`. Ingress, validation and releases run for each exercise.
A run for one exercise never touches another exercise's output. Each exercise stores its blobs under
its own id (see [blob-storage.md](../technical/domain/blob-storage.md)).

**One service compares exercise dates with the clock.** `ICheckingExerciseService` answers "is
this exercise open". It gets the time from an injected `TimeProvider`. No caller passes its own
time, and no other code compares dates.

**A closed exercise removes actions, never content.** When pupil data closes, the pupil list, the
search and the downloads stay. Only the change journeys go. A window with no open exercise still
shows its card and its content.

**Fail closed for actions.** A window with no exercise of a kind is closed for that kind. Every
journey entry and every POST checks that the journey's exercise is open. A rejected request goes
back to Check your pupil data with a message. It never returns 404.

**A journey's exercise comes from its change type.** `WhatToChangeCheckingExerciseMap` maps each
`WhatToChange` member to its exercise. The session does not store the exercise, so it cannot
disagree with the change type. A `ChangeRequest` stores `CheckingExerciseId`, which the service
writes through the same map when it saves the request.

**The flow file name does not name the exercise.** It stays
`{WhatToChange}_{CheckingWindowType}.json`. The exercise joins the name only when two exercises
need the same `WhatToChange` for the same window type, for example a pupil data `Remove` and a
results enquiry `Remove`. Then:

1. Rename each flow file to `{Exercise}_{WhatToChange}_{CheckingWindowType}.json`.
2. Remove `WhatToChangeCheckingExerciseMap`. The page that starts the journey supplies the exercise.
3. Pass the exercise from that page to the journey gate. Do not store it in `RequestState`.

## Options considered

- **A second date pair on `CheckingWindow`** (for example `PupilDataEndDate`). This fixes the
  number of activities at two, and one of them must be pupil data. A third activity needs a
  migration. The window's shape must be inferred from which columns are null. Rejected.
- **Two linked `CheckingWindow` rows** (`ParentWindowId`). This reuses the window code for each
  activity. But every item keyed by window id must then choose a row: the session state, the blob
  container, `ChangeRequest` and the pupil blobs. Large change, no gain. Rejected.
- **A child collection of exercises.** This follows the pattern that `Datasets` already used on the
  window. Accepted.

## Consequences

- Code that reads pupil data or results asks the storage resolver for the exercise. The resolver
  fails closed when two exercises match equally.
- The Check your pupil data page offers only the options of the open exercises. One option shows as
  a button. No option shows no form.
- Deadlines on school pages come from the exercise, not the window. On a 16-19 window, the pupil
  data deadline is in October, not March.
- The Amendment requests page keeps one list for all exercises. It shows one deadline sentence for
  each exercise.
- A draft for a closed exercise cannot be resumed.
- A 16-19 window calls a learner a "student". Other window types say "pupil". `LearnerNoun` derives
  the word from the window type. Routes, blob paths and type names keep "pupil".
- How an exercise closes, and how its requests go to Zendesk, is in
  [exercise-close-and-hand-over.md](../technical/domain/exercise-close-and-hand-over.md).
