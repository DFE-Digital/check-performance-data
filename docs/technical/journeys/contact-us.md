# Contact us

> Audience: a developer who maintains or extends this feature.

## 1. Overview

The **Contact us** page (`/contact`) is the one place where a user sends a query to the Check
performance data team. It is the same form as the "Send a message" form on the Zendesk help
centre: the same questions, options, conditions and required fields. A valid submission creates a
Zendesk ticket at once.

The form is public. A signed-out user types every field. For a signed-in user, the page fills in
the email address, the name, the school or college name, the URN and the DfE number from DfE
Sign-in. The user can change these values, so they are not proof of identity. The ticket says if
the user was signed in.

Every "send us a message" and "Contact us" link in the service points to `/contact`: the footer,
the landing page and the empty states on Check your pupil data.

## 2. Architecture

```mermaid
flowchart LR
  browser["Browser"] --> ctl["ContactController (Web)"]
  ctl --> src["IContactFormDefinitionSource\n(Data/ContactForm/contact-form.json)"]
  ctl --> eval["ContactFormEvaluator\n(visibility + validation)"]
  ctl --> files["ContactAttachmentValidator"]
  ctl --> svc["IContactSubmissionService"]
  svc --> msgs["IContactMessageStore\n(contact_messages table)"]
  svc --> blobs["IContactAttachmentStore\n(contact-attachments container)"]
  svc --> builder["ContactTicketBuilder"]
  svc --> gw["IContactTicketGateway"]
  gw --> zd["Zendesk API"]
  svc -- "Zendesk fails" --> queue["contact queue"]
  queue --> worker["ContactConsumer (worker)"]
  worker --> svc2["IContactSubmissionService.SendQueuedAsync"]
  svc2 --> gw
  admin["ContactMessagesAdminController (Web)"] --> adminSvc["IContactMessageAdminService"]
  adminSvc --> msgs
  adminSvc --> blobs
```

The controller is thin. The rules, the ticket and the sending are in Application
(`Application/ContactForm/`). Infrastructure implements the Zendesk gateway, the blob store and the
file reader (`Infrastructure/ContactForm/`).

## 3. The form definition

`src/DfE.CheckPerformanceData.Web/Data/ContactForm/contact-form.json` holds the form. It ships in
the image. Nothing writes it at run time. `FileSystemContactFormDefinitionSource` reads it once.

Each field has:

| Property | Meaning |
| --- | --- |
| `id` | The input name. It is unique in the file. |
| `type` | `Text`, `TextArea`, `Email`, `Integer`, `Date`, `Radios`, `Checkboxes`, `Checkbox` or `Message`. |
| `label`, `hint` | The words on the page. A field that is not required gets "(optional)". |
| `errorLabel` | The field in an error message, for example "the DfE number". |
| `required`, `maxLength` | The validation rules. Every text, email and integer field has a `maxLength`. |
| `zendeskField` | A key in `ContactForm:ZendeskFieldIds`. The answer goes to that ticket field. |
| `role` | `RequesterEmail`, `RequesterName`, `QueryType`, `Subject` or `Description`. Each role is on one top-level field. |
| `prefill` | `UserEmail`, `UserName`, `OrganisationName`, `OrganisationUrn` or `OrganisationLaestab`. |
| `options` | For radios and checkboxes. Each option has a Zendesk option `value`, a `label` and the `fields` that show when the user selects it. |
| `hiddenWhen` | `{ "field": ..., "value": ... }`. The field hides while the other field has that value. |
| `text`, `linkText`, `linkHref`, `blocksSubmission`, `blockedError` | For a `Message`. A message that blocks the form stops the submission. |

`fixedAnswers` lists ticket fields that every ticket gets. The form sets `Type of Organisation` to
`training_provider`, as the help centre form does.

**Fail closed.** An option with an empty `value` does not show, and the server refuses it. Use an
empty value for an option whose Zendesk value is not known yet.

`ContactFormDefinitionValidator` checks the file: unique ids, labels, error labels, size limits,
known `hiddenWhen` fields, one field for each role, and a configured id for each `zendeskField`.
`ContactFormDefinitionFileTests` runs it on the shipped file and `appsettings.json`.

## 4. Showing and hiding fields

The page renders every field. The fields of an option are in a GOV.UK conditional reveal, so with
JavaScript the page shows only the fields of the selected options. Without JavaScript every reveal
shows. `wwwroot/js/contact-form.js` applies `hiddenWhen` in the browser.

The server does not trust the page. `ContactFormEvaluator` walks the definition with the posted
values. It reads and validates only the fields that show for the selected options. A value from a
hidden field does not go to the ticket.

## 5. Submitting the form

```mermaid
sequenceDiagram
  participant U as Browser
  participant C as ContactController
  participant E as ContactFormEvaluator
  participant S as ContactSubmissionService
  participant Z as Zendesk
  participant Q as contact queue
  U->>C: POST /contact (antiforgery, rate limit)
  alt honeypot has a value
    C-->>U: 302 /contact/sent (no reference, no ticket)
  else
    C->>E: Evaluate(definition, values, isSignedIn)
    alt errors
      C-->>U: 200 form with the error summary
    else valid
      C->>S: SendAsync(submission, files)
      S->>S: save files to blob storage, store the message (Sending)
      S->>Z: upload files, create ticket (Idempotency-Key)
      alt Zendesk accepts
        S->>S: mark the message Sent, with the ticket id
        S-->>C: ticket id
      else Zendesk fails
        S->>Q: enqueue ContactTicketMessage, mark the message Queued
        S-->>C: queued
      end
      C-->>U: 302 /contact/sent
    end
  end
```

The confirmation page (`/contact/sent`) shows the ticket number. When the message is on the queue,
it says that an email with the reference number comes when the message reaches the team. A
honeypot rejection shows the same page, so a bot cannot see that it failed.

## 6. The Zendesk ticket

`ContactTicketBuilder` makes a ticket that matches a help centre ticket. Then the Zendesk
triggers, views and macros work on it.

| Ticket property | Value |
| --- | --- |
| Brand | `ContactForm:BrandId` |
| Ticket form | `ContactForm:TicketFormId` |
| Requester | The name and email that the user gives. Zendesk finds or creates the end user. |
| Subject | The user's subject. |
| First comment | The user's description, as a public comment, and a line that says if the user was signed in. |
| Custom fields | The answers to the fields that showed, and the fixed answers. |
| Attachments | The user's files, as upload tokens on the first comment. |
| Status, type, priority | Not sent, so Zendesk uses its defaults. |

The Zendesk ids are in configuration, not in code. `appsettings.json` holds the preprod ids. The
production configuration sets each id to 0 until the production ids are known. An answer whose
field id is 0 or not set throws, so the form sends no ticket to a wrong field.

The create call sends an `Idempotency-Key` header with the submission id. Zendesk makes one ticket
for one key, so a retry of a request that did arrive makes no second ticket.

## 7. When Zendesk fails

`ContactSubmissionService.SendAsync` stores the message and its files before it calls Zendesk
(see [Stored messages](#8-stored-messages)). When Zendesk fails, it puts a `ContactTicketMessage`
on the `contact` queue and marks the message `Queued`. The queue message holds the built ticket
and the blob names of the files.

`ContactConsumer` in the worker reads the queue. `SendQueuedAsync` uploads the files, creates the
ticket with the same idempotency key, and marks the message `Sent`. A failure throws, so the queue
retries the message. After the last attempt, the queue dead-letters it and the consumer marks the
message `Failed` (`ConsumerBase.OnDeadLetteredAsync`). The queue admin pages show the queue message
with the ticket and the file names masked (`PayloadRedactor`).

If the message cannot be stored, or the queue also fails, the user sees the error page.

## 8. Stored messages

The portal keeps a copy of every message that passes validation, so an admin can read it. A
honeypot submission is not stored.

- `contact_messages` has one row for each message: when it was sent, the query type, the requester
  name and email, the subject, whether the user was signed in, the status, the Zendesk ticket id
  and when the ticket was created.
- The `questions` column (jsonb) holds each answered question as its label and a readable answer,
  in page order. `ContactFormEvaluator` makes this list. A later change to `contact-form.json`
  does not change a stored message.
- The `attachments` column (jsonb) holds the file name, size and blob name of each file. The files
  stay in the `contact-attachments` container.
- The automatic audit (`PortalDbContext`) does not copy this table, because the audit would hold a
  second copy of the personal data.
- There is no retention rule. Messages and files stay until someone deletes them.

| Status | Meaning |
| --- | --- |
| `Sending` | The message is stored and the portal is sending it now. A message that stays here stopped during the send. |
| `Sent` | Zendesk has the ticket. A sent message stays sent. |
| `Queued` | Zendesk failed at submit time. The message waits on the `contact` queue. |
| `Failed` | The worker gave up. The queue message is on the dead-letter list. |

### The admin pages

`ContactMessagesAdminController` is gated on the `contact-messages` section. The seed grants the
section to the Admin role. Other roles get it only in Role settings. The pages are in the Messages
group of the admin side menu.

| Route | Shows |
| --- | --- |
| `/admin/contact-messages` | The messages, newest first, 20 to a page. Filters for query type and status. A link to each Zendesk ticket. |
| `/admin/contact-messages/{id}` | The status, the ticket, the times, every answer and the files. |
| `/admin/contact-messages/{id}/json` | The message as a JSON file. It names the files but not their blob names. |
| `/admin/contact-messages/{id}/attachments/{attachmentId}` | One file, as a download (`application/octet-stream`). |

Every page is `no-store`. Each view and download is logged with the admin's user id and the message
id only. The Zendesk link uses `IZendeskTicketLinks`, so it is plain text when the fake Zendesk is
on.

## 9. Attachments

`ContactAttachmentValidator` checks the files before anything is sent:

- the number of files (`ContactForm:MaxFiles`);
- the size of each file (`ContactForm:MaxFileBytes`);
- the extension (`ContactForm:AllowedExtensions`);
- that the first bytes match the extension. A CSV must have no NUL bytes. An extension without a
  known signature is refused.

The file name loses its path and is cut to 200 characters. The portal does not scan files for
malware. Zendesk scans each attachment when it receives it. The admin page downloads a file as an
attachment, never inline.

## 10. Spam and abuse

- **Honeypot.** The `website` input is hidden by the `app-contact-website` class. It has
  `aria-hidden`, `tabindex="-1"` and `autocomplete="off"`. A submission with a value creates no
  ticket. The controller logs a security event with the client IP and no field values.
- **Rate limit.** The `contact-form` policy is on the POST action only. It is a fixed window for
  each client IP: `ContactForm:RateLimitPermits` submissions in `ContactForm:RateLimitWindowMinutes`
  minutes. The limit is in memory, so it applies to each replica. A refused request gets a 429. The
  status code page middleware re-executes it to `HomeController.NotFound`, which shows "You have
  sent too many messages". The refusal is logged with the client IP and the policy name.
- **Size.** The POST action accepts at most 60 MB. Each field has a size limit.

## 11. Personal data

The form accepts personal data about children: names, dates of birth, UPNs and ULNs. The logs hold
the ticket id, the submission id, the query type and the number of files, never a field value. The
analytics event `ContactUsSubmittedEvent` holds the query type and the signed-in flag only. The
form and the confirmation page are `no-store`. The portal stores each message (see
[Stored messages](#8-stored-messages)), and only admins with the `contact-messages` section can
read it.

## 12. Configuration

| Setting | Meaning |
| --- | --- |
| `ContactForm:BrandId`, `ContactForm:TicketFormId` | The Zendesk brand and ticket form. |
| `ContactForm:ZendeskFieldIds:{key}` | The ticket field id for each `zendeskField` key. |
| `ContactForm:MaxFiles`, `ContactForm:MaxFileBytes`, `ContactForm:AllowedExtensions` | The attachment limits. |
| `ContactForm:RateLimitPermits`, `ContactForm:RateLimitWindowMinutes` | The rate limit. |
| `Zendesk:UseFake` | True (the default when not set): tickets go to the dev outbox table (`DevOutboxContactTicketGateway`). False: they go to the real Zendesk. The web app and the worker each read it. |

Content blocks: `contact-highlight` (hidden from visitors while it is empty) and
`contact-form-intro`.

## 13. Testing

| Test class | Covers |
| --- | --- |
| `ContactFormEvaluatorTests` | Visibility, validation, value types, `hiddenWhen`, blocking messages, prefill. |
| `ContactFormDefinitionFileTests` | The shipped file and its Zendesk ids are valid. |
| `ContactTicketBuilderTests` | Brand, form, requester, comment and custom fields. |
| `ContactAttachmentValidatorTests` | File count, size, type and content checks. |
| `ContactSubmissionServiceTests` | Direct send, the stored message and its status, the queue fallback and the queued send. |
| `ContactMessageAdminServiceTests` | The admin list, details, JSON download and file download. |
| `ContactMessageStoreTests` (integration) | The table, paging, filters, status rules, and no audit copy. |
| `ContactMessagesAdminControllerTests` | The admin actions and downloads. |
| `ZendeskContactTicketGatewayTests` | The request that goes to Zendesk, and the idempotency key. |
| `ContactConsumerTests` | The worker reads a queued message, and marks a dead-lettered one failed. |
| `ContactControllerTests` | Honeypot, validation, send, confirmation, prefill. |
| `AccessibilityAuditViewTests` | The honeypot is hidden from assistive technology. |
| `ContactUsTests` (E2E) | The form, the error summary, a submission and the DfE Sign-in block. |

The tests do not pin the questions or the wording of the form. Check the form by hand in the
browser after a change to `contact-form.json`.

## 14. Changing the form

- **Add or change a question:** edit `contact-form.json`. Add the Zendesk field key to
  `ContactForm:ZendeskFieldIds` in `appsettings.json` and in each environment's configuration.
- **Add an option value that was not known:** put the value in the empty `value` of the option.
  The option then shows.
- **Do not name a field id in code.** Code reads a field by its `role` or `prefill`.
- **Do not hand-write a second error summary.** The view writes the one summary.
