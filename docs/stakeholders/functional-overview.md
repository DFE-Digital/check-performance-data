# Check Performance Data — Functional Overview

> Audience: non-technical stakeholders, delivery managers and service owners.
> Plain-language description of what the service does. No technical knowledge needed.

---

## What the service is

Check Performance Data lets schools and colleges **check the pupil information the Department for Education holds about them** before it is used to calculate published performance measures. If something is wrong — a pupil is missing, shouldn't be counted, or appears twice — the school can ask for it to be corrected, with supporting evidence, all online. If everything looks right, they can confirm that instead.

Behind the scenes, every pupil data request a school submits is **automatically triaged** against a set of rules the Department controls, so straightforward cases can be pre-sorted and caseworkers can focus their attention where human judgement is genuinely needed. Requests are then turned into tickets in the Department's case-management system (Zendesk) for caseworkers to process. The rules do not check results enquiries: each one becomes a ticket when the school submits it.

## Why it matters

Checking exercises previously relied on slower, more manual channels. This service gives schools a single, secure, self-service place to review their data and raise corrections during a fixed **checking window**, and gives the Department a consistent, auditable pipeline for handling those requests — with automatic triage reducing manual effort and a live dashboard showing the health of the whole process.

## Who uses it

- **School and college staff** — sign in with their existing **DfE Sign-In** account. They only ever see their own school's data.
- **DfE administrators** — manage checking windows, the triage rules, website content and the processing pipeline through a separate admin area. What each staff member can see is controlled by their role.
- **DfE caseworkers** — receive the resulting tickets in Zendesk (outside this service).

## What school users can do

- **Sign in securely** and see the checking exercises ("windows") currently open for their school.
- **Review their pupil lists** — who is included and who isn't — with search, and download them as spreadsheets.
- **Review a summary report for their school type.** The Summary tab shows only the fields of the report for a state-funded school, an independent school, an FE college or a non-maintained special school. If the service cannot identify the type, the tab says there is no data to check.
- **Request an amendment** for a pupil: add a missing pupil, include a pupil who is not counted, remove a pupil (choosing from reasons such as permanent exclusion, leaving England, or being educated at home), or merge duplicate records. The service asks only the questions relevant to the chosen reason.
- **Report an issue with an exam result** (a results enquiry, for 16-19 and KS4 Autumn): an incorrect grade, a missing qualification, or a result that does not belong to the student.
- **Upload evidence** (PDF documents) to support a pupil data request, with an explanation of how it supports the case.
- **Check their answers before submitting**, then get an on-screen confirmation with a **reference number** and a confirmation email.
- **Save a pupil data request as a draft and come back later**, see all their requests — drafts and submitted — in one place, and submit several saved requests together.
- **Withdraw a submitted pupil data request** if it's no longer needed (a withdrawal email confirms this).
- **Confirm their data is correct** as a simple declaration — and still raise amendments afterwards if something comes up before the deadline.
- **Read guidance** and search help content without signing in.

The service follows the GOV.UK design standards used across government, works without JavaScript, and is built to meet accessibility requirements.

## What happens to a request

The diagram shows what happens to a pupil data request.

```mermaid
flowchart TD
  a["School submits a pupil data request<br/>with supporting evidence"] --> b["Service stores it securely<br/>and emails a confirmation"]
  b --> c["Automatic rules suggest<br/>a triage outcome"]
  c --> d["The exercise closes, and the service<br/>releases its requests for processing"]
  d --> e["Each request becomes a<br/>Zendesk ticket with evidence"]
  e --> f["Caseworkers process it and<br/>the outcome is applied"]
```

A results enquiry takes a shorter path. The rules do not check it, and it becomes a Zendesk ticket when the school submits it.

The automatic triage suggests one of three outcomes: **approve**, **reject**, or **needs human scrutiny**. It is deliberately cautious — if any information is missing or uncertain, or anything unexpected happens, the request is always routed to a human rather than decided automatically. Every automated decision records which rule was applied and why, so it can be audited.

For the full timeline of a window, from the supplier's files to the corrections sent back to LDS, see [the life of a checking window](checking-window-lifecycle.md).

## What DfE administrators can do

- **Set up checking windows** — name and type (e.g. Key Stage 4 June). A window holds one or more checking exercises, such as pupil data checking and results enquiries, and each exercise has its own opening and closing dates. Admins attach the supplier data files, check them, and publish them for schools to see.
- **Edit the triage rules themselves** through a built-in editor — no software release needed. Every change is versioned, can be rolled back, and takes effect within minutes.
- **See the whole pipeline live** on a dashboard: how many requests are flowing through, how fast, the mix of triage outcomes, and traffic-light health indicators. A read-only version can be shared as a wallboard link that exposes no pupil data.
- **Release submitted requests to caseworkers.** The service does this by itself two hours after each pupil data checking exercise closes. An admin can also close an exercise early, or release its requests again, with a button. A results enquiry does not wait for the close: the service sends it when the school submits it.
- **Manage website content** — guidance pages, help pages and on-page wording — through a built-in page editor with drafts, scheduled publishing and version history, and copy content safely between test and live environments.
- **Manage who can do what** — each admin section can be granted per staff role.
- **Investigate problems** — view system logs, inspect the processing queues, and retry or discard failed items.

## Emails the service sends

**Request emails.** Schools receive emails (via GOV.UK Notify) when they: submit a request (one request, or several together), submit a results enquiry, confirm their data is correct, or withdraw a pupil data request or a confirmation. Emails include the reference number. All of them except the results enquiry email also include the deadline of the exercise.

**Page and list emails.** Anyone can ask for email about the service's content.

- **Follow a page.** A visitor follows one page and receives an email when an editor publishes a change to it. A signed-in person follows with one click and receives a welcome email.
- **Join a mailing list.** A list groups people who want the same news. An admin creates and names each list. A person joins a list from a published page that offers it. A signed-in person joins only when they press a join button, so a link from another site cannot add them.
- **Welcome to a list.** When an admin turns the List welcome rule on, a person who joins a list gets one welcome email. The service sends it with the other queued emails, so a person who has left the list before it goes gets nothing.
- **Confirm by email.** A visitor who is not signed in enters an email address. The service sends a link. The visitor must open the link before any email starts. This is double opt-in.
- **Stop at any time.** Every email has an unsubscribe link and a link to a preferences page. Both work without a sign-in. A stopped person receives nothing more.
- **Choose how often.** A person who follows pages chooses to get an email each time a page changes, a daily summary or a weekly summary. The preferences pages show the choice, with the London send time of each summary. A person who changes from a summary back to an email for each change still gets the changes that already wait, in one last summary email. The page tells them so.
- **Blocked addresses.** The service does not send to an address that bounced or that blocked the service.

**What admins can do.** Admins see who follows each page and remove a follower. They edit the wording of each email in a template editor. The editor checks each template before it saves. The email log lists each email, its status and its delivery result. An admin can send an email again from the log, with fresh links. If GOV.UK Notify is down or refuses the service key, page emails wait and go when Notify is back. An admin can put the failed emails of a send back in the queue from the send history.

## Current status

**Working end to end today**
- Sign-in, pupil data review and download, the amendment journeys (add / include / remove / merge, by window type), results enquiries, evidence upload, drafts, submission, withdrawal, confirmation emails.
- Automatic rules triage of every submitted pupil data request, and Zendesk ticket creation: for a pupil data request when its exercise closes (automatically, two hours after its end), and for a results enquiry when the school submits it.
- The admin area: windows, rules editing, content management, pipeline dashboard, queues, logs, role-based access.
- Usage analytics feeding the Department's data platform (being switched on environment by environment).

**Not yet built / known limitations**
- Amendment journeys exist for **Key Stage 4 June** (add, include, merge, remove), **KS4 Autumn** (add, include, merge, remove, plus three results-enquiry journeys), **Key Stage 2** (remove) and **16-19** (include, merge, remove, plus three results-enquiry journeys). New journeys are added by configuration, not code.
- The **Contact us** page is the one place to send a question to the team. It asks the same questions as the "Send a message" form on the help centre. When a user sends it, the team gets a Zendesk ticket at once, and the user sees a reference number. Users do not need to sign in. If they are signed in, the page fills in their name, email address and school details. The service keeps a copy of each message. Admins can read the messages, download them and their files, and open each Zendesk ticket from the *Contact us messages* page.
- The home page's "get email notifications" link is a placeholder.

## Risks & assumptions a manager should know about

- **The service is in Beta.** The gaps above are known and visible in places (placeholder links).
- **Human-in-the-loop is preserved**: automation only triages; people still make the final call on every request via Zendesk.
- **Pupil data is handled carefully by design**: personal pupil details are kept in secure file storage rather than spread through the database; shared dashboards contain aggregate numbers only; and every change to a request is recorded in an unchangeable audit trail.
- **Automatic hand-over depends on the service running**: pupil data requests go to caseworkers in the 24 hours after the two-hour wait. If the service is down for all of that time, an admin must press the release button. Results enquiries do not wait for this hand-over.
- **Content and rules changes are self-service**, which is powerful but means editorial and rules governance processes matter — the tooling versions everything and supports rollback.

## Glossary

| Term | Meaning |
|---|---|
| Checking window | A fixed period during which schools can review and correct their data for one exercise (e.g. Key Stage 4 June) |
| Amendment request | A school's request to add, include, remove or merge a pupil record, with evidence |
| Results enquiry | A school's report of a problem with a student's exam result |
| Triage rules / rules engine | The configurable automatic checks that suggest approve / reject / needs-human-review for each pupil data request |
| DfE Sign-In | The Department's standard secure sign-in used by schools |
| Zendesk | The ticketing system DfE caseworkers use to process requests |
| GOV.UK Notify | The government service used to send the confirmation emails |
