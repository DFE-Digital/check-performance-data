# The life of a checking window

This document follows one checking window from start to end: from the supplier's data files to
the corrected data that goes back to the Department's data system. It is for readers with no
technical knowledge.

## The words used here

| Word | Meaning |
|---|---|
| Checking window | One round of checking for one group of schools, for example "Key Stage 4 June". Schools see it as one card on their start page. |
| Checking exercise | One activity inside a window, with its own start and end dates. There are two kinds: **pupil data checking** and **results enquiries**. |
| Supplier | The organisation that sends the data files that schools check. |
| LDS | The Department's system of record for learner and school data. |
| Release | One published set of data for an exercise. A new set of files makes a new release. |
| Caseworker | A Department member of staff who decides a request in Zendesk. |

## The steps

```mermaid
flowchart TD
  a["1. An admin sets up the window<br/>and its exercises"] --> b["2. The supplier's files are loaded<br/>and checked"]
  b --> c["3. The window opens<br/>and schools check their data"]
  c --> d["4. Schools send requests;<br/>the rules suggest an outcome"]
  d --> e["5. New data can arrive<br/>during the window"]
  e --> f["6. The exercise closes"]
  f --> g["7. Pupil data requests go to caseworkers<br/>two hours after the close"]
  g --> h["8. Caseworkers decide<br/>each request in Zendesk"]
  h --> i["9. Approved changes<br/>go back to LDS"]
```

### 1. An admin sets up the window

A Department admin creates the window and gives it a title and a type, for example KS4 June. Then
the admin adds the window's exercises. For each exercise, the admin sets:

- the start date and the end date;
- the data files the exercise needs;
- an optional "visible until" date, so that schools can still read their data after the exercise
  closes.

The window's own dates come from its exercises. The admin does not set them.

The admin can also name schools that see made-up sample data in place of their real data, for
example for user research.

### 2. The supplier's files are loaded and checked

The supplier sends the data files. An admin uploads each file to the exercise, then selects
**Validate data**.

The service checks each file against the rules for that file. If a file has errors, the service
shows them and publishes nothing. Schools continue to see the data they had before.

When every file is correct, the service publishes a **release**. Schools see the new data the next
time they open a page. The service keeps every earlier release. An admin can make an earlier
release live again, with no new upload.

### 3. The window opens and schools check their data

On the start date of the window's first exercise, the window appears on the start page of each
school in it. A school user signs in with DfE Sign-in, and sees the data for their own school only.

The school can:

- read its pupil lists, search them, and download them;
- in a results enquiry exercise, read its students' exam results.

### 4. Schools send requests, and the rules suggest an outcome

While an exercise is open, a school can:

- **in pupil data checking:** ask to add, include, remove or merge a pupil, or confirm that the
  data is correct;
- **in a results enquiry:** report an incorrect grade, a missing qualification, or a result that
  does not belong to the student.

In pupil data checking, a school can save a request as a draft and come back to it. A results
enquiry cannot be saved as a draft. When the school submits a request, it gets a reference number on
screen and by email.

Soon after each submission, the service's rules suggest an outcome: **approve**, **reject** or
**needs a caseworker to look at it**. When information is missing or uncertain, the rules always
choose "needs a caseworker". The rules make a suggestion only. A caseworker makes each final
decision. The rules do not check results enquiries.

### 5. New data can arrive during the window

Some exercises get new data while they are open. For example, a 16-19 results enquiry gets its first
results, then late results, then revised results later in the year. Each new set of files makes a
new release, as in step 2.

Schools see the newest release. The service keeps the earlier ones, because a school may have
sent a request about the data it saw at that time. Each request records which release the school
saw.

An admin can give named schools more time on an exercise. Those schools see a later end date.
Every other school sees the normal end date.

### 6. The exercise closes

At the end of its end date, an exercise closes. An admin can also close an exercise early.

When an exercise closes:

- schools can no longer start, change or submit requests for it, or resume a draft;
- schools can still read their data and download it.

The window stays on the school's start page while any of its exercises is open, or until the
"visible until" date. Then it goes.

### 7. Requests go to caseworkers

Two hours after a pupil data checking exercise closes, the service sends its submitted requests to
Zendesk, the caseworkers' ticket system. It does this by itself. If an admin closes the exercise
early, the service sends them at once. Each request becomes a ticket, with the school's evidence and
the suggested outcome. Drafts that were never submitted are cancelled.

A results enquiry does not wait for the close. The service sends it to Zendesk when the school
submits it.

The service checks every five minutes for exercises that are due, for 24 hours after the two-hour
wait. If the service is down for all of that time, an admin sends the requests with a button. An
admin can use the button at any time after the close. A request from a sample data
school is marked as sample data on its ticket.

### 8. Caseworkers decide each request

Caseworkers work on the tickets in Zendesk, outside this service. They approve or reject each
request. They can change the details on a ticket when they find an error.

### 9. Approved changes go back to LDS

An admin collects the decisions from Zendesk for the window's **add** and **remove** requests. The
service keeps the approved ones, makes the data files that LDS expects, and sends them to LDS.
LDS then applies the corrections. The service records each transfer in its audit log.

Include and merge requests, and results enquiries, are not in these files.

## The window types

| Window type | Exercises | What schools can ask for |
|---|---|---|
| Key Stage 2 | Pupil data checking | Remove a pupil |
| Key Stage 4 June | Pupil data checking | Add, include, merge or remove a pupil |
| Key Stage 4 Autumn | Pupil data checking, and results enquiries | Add, include, merge or remove a pupil; report a problem with an exam result |
| 16-19 | Pupil data checking, and results enquiries | Include, merge or remove a student; report a problem with an exam result |

In a window with two exercises, the dates of the two can differ. For example, pupil data checking
can close in October while results enquiries stay open until March. Each exercise closes on its
own date.

## More information

- What the service does, and who uses it: [functional-overview.md](functional-overview.md).
- The service and the systems it works with: [system-context.md](system-context.md).
- For developers, the detail of each step:
  [checking-exercise-releases.md](../technical/domain/checking-exercise-releases.md),
  [exercise-extensions.md](../technical/domain/exercise-extensions.md),
  [exercise-close-and-hand-over.md](../technical/domain/exercise-close-and-hand-over.md),
  [rules-engine.md](../technical/journeys/rules-engine.md) and
  [data-egress.md](../technical/admin/data-egress.md).
