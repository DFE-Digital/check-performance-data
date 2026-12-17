# How the service reuses its parts

This document explains how one set of screens serves every checking window. It is for readers
with no technical knowledge.

## The main idea

The service does not have a separate set of screens for each window type. It has **one set of
screens**. Settings and files tell those screens what to show for each window.

For example, a Key Stage 2 window and a 16-19 window use the same "check your data" page, the same
request pages and the same admin pages. They look different because their settings are different.

This has three results:

- A new window, or a new year of an old window, needs no new screens.
- A fix or an improvement to a screen reaches every window at the same time.
- Each screen is built, tested and checked for accessibility one time.

## The words used here

| Word | Meaning |
|---|---|
| Checking window | One round of checking for one group of schools, for example "Key Stage 4 June". |
| Window type | The kind of window: Key Stage 2, Key Stage 4 June, Key Stage 4 Autumn or 16-19. |
| Checking exercise | One activity inside a window, with its own dates. The kinds are **pupil data checking** and **results enquiries**. An exercise can also be a **data share**, which schools can read but not change. |
| Data file | A file from the supplier, for example the list of pupils or the exam results. |
| File description | A file that goes with each data file. It gives the columns of the data file, the name of each column on screen, and how to show the data. |
| Question flow file | A file that gives the pages and the questions of one request, for one window type. For example, "remove a pupil" in Key Stage 2. |
| Rules | The checks that suggest an outcome for each request: approve, reject, or "needs a caseworker". |

## How the parts fit together

```mermaid
flowchart LR
  subgraph settings["What makes each window different"]
    t["Window type"]
    e["Exercises and their dates"]
    d["Data files and<br/>file descriptions"]
    q["Question flow files"]
    r["Rules"]
  end
  subgraph screens["One set of screens for every window"]
    s1["Start page card"]
    s2["Check your data page"]
    s3["Request pages"]
    s4["Check answers, confirmation<br/>and email"]
    s5["Close and hand-over<br/>to caseworkers"]
    s6["Admin pages"]
  end
  settings --> screens
```

## What is the same in every window

Each row below is one part of the service. Every window type uses it. The right-hand column shows
what the settings change.

| Part of the service | What the settings change |
|---|---|
| **Start page.** Each open window shows as a card on the school's start page. | The title and the dates of the window. |
| **Check your data page.** Tabs, tables, search, page numbers and downloads. | The tabs come from the exercises. The columns, their names and their order come from the file descriptions. |
| **Summary report.** One school's figures, in groups with headings. | The file description gives the groups and the fields. It also says which fields each type of school sees: state-funded, independent, FE college or non-maintained special school. |
| **"What would you like to do?"** The choices under the data. | The open exercises decide the choices. Pupil data checking gives "request a change" and "confirm the data is correct". A results enquiry gives "report a problem with a result". A closed exercise gives no choices, but the data stays on the page. |
| **Choose what to change.** Add, include, merge or remove a pupil. | A choice shows only when a question flow file exists for it and the window type. |
| **Request pages.** Find a pupil, answer questions, enter dates, upload evidence. | The question flow file gives the pages, the questions, the order and the error messages. |
| **Check your answers, confirmation and email.** | The questions that the school answered. The reference number. The deadline of the exercise. The email for a results enquiry has no deadline. |
| **Drafts, the list of requests, and withdrawal.** | Nothing. They are the same for every window. |
| **Suggested outcome.** The rules check each request. | The rules. Some rules apply to one window type only. Some rules use dates that come from the window. |
| **Close and hand-over.** The exercise closes, and requests go to Zendesk two hours later. A results enquiry does not wait: it goes when the school submits it. | The end date of each exercise. Each exercise closes on its own date. |

### The words "pupil" and "student"

Key Stage 2 and Key Stage 4 windows say "pupil". 16-19 windows say "student". The service picks the
word from the window type. The screens are the same.

## The admin pages

Admins use the same pages to set up and run every window:

- the steps to create a window and add its exercises;
- the pages to upload the data files and the file descriptions, and to check them;
- the list of releases, and the button to make an earlier release live again;
- the list of sample data schools;
- more time for named schools;
- the buttons to close an exercise and to send its requests to caseworkers;
- the page that shows the rules and the dates that apply to the window.

## Who can change what

Most changes need no new version of the software.

| Change | Who makes it | New software release? |
|---|---|---|
| A new window, or the same window for a new year | An admin, in the service | No |
| The dates of an exercise, or more time for named schools | An admin, in the service | No |
| New data files from the supplier | An admin, in the service | No |
| New columns, column names, or summary groups | An admin uploads a changed file description | No |
| A rule, or a date in a rule | An admin, in the rules editor | No. Because of a known fault ([#1013](https://github.com/DFE-Digital/check-performance-data/issues/1013)), the change can wait until the rules engine restarts |
| Guidance and wording on content pages | A content editor, in the service | No |
| A new request for a window type, or a changed question | A developer changes a question flow file | Yes, but no code change |
| A new window type, a new exercise kind, or a new type of question | A developer | Yes, with a code change |

### Example: new requests for Key Stage 4 Autumn

Key Stage 4 Autumn offers add, include, merge and remove a pupil. To give it these requests, the
team copied the Key Stage 4 June question flow files and changed what was different. The team
built no new screens. The rules for these requests already applied to every window type.

### Example: a new data file

A 16-19 window gets late results, then revised results, during the year. Each set comes with its own
file description. An admin adds the file to the exercise. Schools then see the new data in the same
tabs and tables. A results enquiry already has a place for each file that the supplier normally
sends. If the supplier sends a different results file, an admin adds it and gives it a name. Schools
see that name as the source of each result, so a new supplier file needs no code change.

## How the service stays safe when it reuses parts

When one part serves many windows, a mistake in a setting can affect a school's page. The service
guards against this:

- **Automatic checks of every file.** Tests check every question flow file and the rules file each
  time the software changes. They check that each file is valid, not what one request contains.
- **Checks before data goes live.** The service checks each data file against its file description.
  If a file has errors, the service publishes nothing, and schools keep the data they had.
- **It refuses when it cannot decide.** If a setting is unclear, the service shows nothing and allows
  no action. It does not guess. For example, if two exercises match a request equally well, the
  request finds no data, and an admin can see the problem and fix it.
- **People check each changed request by hand.** A change to the shared request pages must not
  change a request. The team checks each changed request in a browser before the change goes live.

## Limits to know about

- **A change to a shared screen affects every window.** This is the purpose of reuse, but it means
  that each change needs a check in more than one window type.
- **Copied question flow files must change together.** Some window types have their own copy of the
  same request. A change to one copy does not change the others.
- **Some code still knows about one request.** In a few places, the code names a page or a
  question from a question flow file. The team is moving these to settings, so that a change to a
  request needs no code change. Until then, some request changes need a developer.

## More information

- What the service does, and who uses it: [functional-overview.md](functional-overview.md).
- One window from start to end: [checking-window-lifecycle.md](checking-window-lifecycle.md).
- For developers:
  [question-flows.md](../technical/journeys/question-flows.md),
  [journey-config-first.md](../technical/journeys/journey-config-first.md),
  [checking-exercise-releases.md](../technical/domain/checking-exercise-releases.md) and
  [domain-model.md](../technical/domain/domain-model.md).
