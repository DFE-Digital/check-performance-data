# GOV.UK Notify configuration

The service sends email through [GOV.UK Notify](https://www.notifications.service.gov.uk/). This
page covers how an environment's effective Notify configuration is decided, what an administrator
can change from the admin area without a deployment, what each environment-level setting means, and
how to add a new Notify identity.

## The admin area is the primary way to configure this

**Email settings** (`/admin/notifications/settings`) lets an administrator set the API key, the
email template id, the reply-to id, and whether the system sends email at all — all without a
deployment or a restart. A value entered here is stored encrypted in the database and takes effect
on the next request or outbox pass, on every replica, in both the web app and the worker.

An API key entered in the admin area always wins over the environment's configured key. The email
template id and reply-to id each win independently — you can, for example, enter a template id in
the admin area while still relying on the environment's configured key. Sending on/off has no
environment-level equivalent at all: it is purely an admin setting, **defaulting to off**, and it
takes precedence over every other reason emails might not be going out for real. This means a
freshly deployed environment holds every page-change email and logs every confirmation and test
email until an administrator turns sending on from the settings page.

The sending switch, and every other setting on this page, covers sign-up confirmations, page-change
emails and test emails only. Submission confirmation emails and dead-letter-queue alert emails (both
sent through the journey's own transactional mail path) are configured separately and are never
mocked or held by anything here.

If the Data Protection key ring that protects the stored API key is lost — for example after an
environment is rebuilt without preserving it — the stored key becomes unreadable rather than
disappearing outright. The settings page reports this plainly and lets the key be removed; either
way, the fix is to enter the API key again.

The settings page shows, for each value, whether it came from the admin area or from the
environment's configuration, and a "Check the API key works" button makes one read-only call to
GOV.UK Notify to confirm the key is accepted and the template exists with the right shape —
without sending anything. Reply-to ids cannot be checked this way, because GOV.UK Notify's API has
no endpoint for them.

### What happens when something is missing or sending is off

| Situation | Confirmations, test emails | Page-change emails |
|---|---|---|
| No usable key at all | Logged, not sent | Held in the queue until a key is added |
| Sending switched off | Logged, not sent | Held in the queue until sending is turned back on |
| No email template id | Logged, not sent | Held in the queue until a template id is added |
| `Notify:LinkBaseUrl` isn't a full web address | Logged, not sent | Held in the queue |

A held page-change email is never lost or silently discarded — it stays queued with its original
audience and content, and drains automatically once the missing piece is fixed. An administrator
publishing a page while sending is off, or while there's no key, sees a warning on the confirmation
screen before they publish, and the notification statistics page's stuck-sends panel explains why
a send looks stuck rather than reporting it as a fault.

The "No usable key" row is different on a host with `Notify:UseFake` set (the console fake, the
default for local work and any environment without its own Notify identity): with no usable key
there, page-change emails are simulated rather than held — marked sent and delivered without
anything actually going out. On a real host (`Notify:UseFake=false`), the same situation holds them
as the table says.

A logged confirmation or test email never claims to have delivered anything. A held page-change
email doesn't either, while it's held. A simulated one, on a `Notify:UseFake` host, does: the
statistics and send-history pages count it as sent and delivered, because nothing on the host can
tell a simulated outcome from a real one. On a real host, those pages only ever count what
genuinely went out.

## Sending a test without a real subscriber

Two admin forms let an administrator check that email actually works, both rate-limited per
administrator, per destination address and per environment so neither can be used to relay
unwanted mail:

- **A template test send**, from an email template's page — sends the template, rendered with
  sample data, to the administrator's own address or to up to ten typed addresses at once.
- **A plain test email** (`/admin/notifications/settings/test-email`, gated separately from the
  rest of the settings area) — sends a subject and body an administrator types, to up to ten
  addresses, with no template involved. The nearest thing in the service to a mail relay, which is
  why it needs its own permission on top of the settings area's.

Both report per-address results — sent, logged (with the reason sending was mocked), or refused by
a limit, naming the limit and how many the address, the administrator, or the environment has sent
already.

### The impersonation email address (development only)

Where development impersonation is available, the Email settings page has a **Development only**
section with an **Impersonation email address**. Each impersonated role (admin, editor, user, independent) is its own subscriber and otherwise uses its own synthetic
address, such as `dev-impersonation-admin@education.gov.uk`, so the emails sent to them never arrive anywhere. Entering your own address there makes
test emails you send to yourself, sign-up confirmations and emails about pages you follow come to
you instead. The address is held in a cookie, so it applies only to impersonated sessions in that
browser, and the impersonated subscriber (with their page and list subscriptions) moves to the new
address. Removing it moves them back to the role's synthetic address. It never changes anyone signed in
with DfE Sign-in, and the section is not shown on hosts without development impersonation.

## The email log

**Email log** (`/admin/notifications/email-log`, in the Notifications area) records every email
the service tries to send, whether or not it went:

- sign-up confirmations, for a mailing list or for following a page without signing in
- test emails (template test sends and plain test emails)
- page-change emails
- journey confirmation emails
- the dead-letter queue alert

Each row shows the date, recipient, subject, type and outcome, newest first, and can be filtered by
outcome. A row's detail page also shows the values handed to GOV.UK Notify (the subject and body
for a generic email), the Notify message id, and whether and by whom it was resent.

The log keeps no live link. A confirm, preferences or unsubscribe link acts for the subscriber
without a sign-in. Before a row is written, `EmailLinkRedaction` replaces the token in each of these
links with `[redacted]`. This applies to the subject, every personalisation value, the unsubscribe
link and the outcome detail. The rest of the link stays, so the detail page shows where it went.

| Outcome | Meaning |
|---|---|
| Sent | GOV.UK Notify accepted the email. |
| Not sent | The service deliberately did not hand it to Notify, and the row says why. |
| Failed | Notify was asked to send it and returned an error, which the row records. |

Not sent covers every reason the service holds back on purpose, for example sending switched off
on the Email settings page, no usable API key, no email template id, or `Notify:UseFake` on for
the host. Not sent and Failed emails are the ones to look at once the cause is fixed.

A page-change email can fail with no clear answer from Notify: a timeout, a network error or a 5xx.
Notify may still have accepted it. Before the outbox tries again, it asks Notify. If Notify has the
email, its Failed row becomes Sent, with Notify's message id and a note that it was not sent again.

**Resend** sends an email again through the route that first sent it, using that route's
configuration as it is now (for example the current key, template id and sending switch), not the
configuration it was first attempted with. The new attempt is a row of its own with its own
outcome.

Every kind of email can be resent. A resend mints fresh links, by the rules of the first send.
`IEmailLinkRenewer` makes them after the row is claimed:

- A page-change email gets a new unsubscribe token for the page. Where the email had a preferences
  link, it also gets a new preferences token.
- A page follow welcome email gets a new unsubscribe token for the page. The renewer finds the page
  from the follow that started just before the email was logged.
- A mailing list confirmation or a page follow confirmation gets a new confirm token for the same
  sign-up, as a repeated sign-up request does. The new token has the full confirmation lifetime and
  keeps the names that were typed with the request. The earlier link stays live until it expires.
  The renewer finds the sign-up from the confirm token that the first send minted.

When the row holds the list name or the page title, only that list or page can match. When more than
one sign-up or follow of the address can match, the resend is refused. The renewer does not guess.

A resend never sends a masked link. A resend is refused when:

- the email is a confirmation, and the address has already confirmed that sign-up;
- the email is a confirmation, and the sign-up no longer exists. For example, the unconfirmed
  sign-up was deleted, the list is closed or the page is deleted. The person can sign up again;
- the email is a confirmation or a welcome email, and more than one sign-up or follow of the address
  can match it;
- the email holds another masked link and is not one of the kinds above;
- the address of a page-change email belongs to more than one follower of the page;
- the email is a mailing list confirmation that uses the built-in template, and a Notify key saved in the
  admin settings is in use. The built-in template belongs to the service in the app settings, so it is
  not sent through a different key. Once the CMS template is published, a resend uses that template instead;
- the address is suppressed;
- the email is about a page, and the person no longer follows that page. This includes a welcome email;
- the admin is over the test-send rate limits, which a resend shares with the two test-send forms;
- the same row was resent less than one minute ago. This stops a double click sending twice.

The original row is marked as resent before the send. After one minute it can be resent again.

**Delivery** says whether a sent email reached the inbox, as far as Notify has told us. The worker
asks Notify about the emails every 15 minutes, up to 50 by message id on each run. Until then the
column reads Waiting. The values are Delivered, Failed: address does not exist, Failed: inbox not
accepting, Failed: technical problem, and Unknown. Unknown means Notify had no answer within its
7-day retention. An email that was not sent reads Not sent. The column is for information only: it
does not stop emails to an address, and it does not send an email again.

**Delete** removes a single row after a confirmation page. It doesn't affect anything else: the
email's send history and statistics are kept separately.

### Who can see it

The log holds recipient addresses and the full content of each email, so it is behind its own
`email-log` section grant, given to administrators by default. Other roles see it only if an
administrator grants them that section.

Resending and deleting an entry, with their confirmation pages, need a second section grant,
`email-log-manage`, as well as `email-log`. Administrators have it by default. A role with only
`email-log` can read the log; the Resend and Delete buttons are not shown to it, and the resend and
delete URLs answer 404.

### Retention and erasure

Rows older than `Notifications:EmailLogRetentionDays` (default 90, editable on the general settings
page) are deleted by an hourly worker job. A zero or negative value is refused and nothing is
purged until it is set to a positive number of days.

Erasing a subscriber also deletes every email log row for their address, whatever its case, in
the same transaction as the rest of the erasure. The erasure's audit entry records how many rows
went, never the address.

An email can be in progress when the erasure runs. When the worker records the result of that
email, it deletes the log rows for the erased address again.

## Environment-level settings

These are the fallback an environment falls back to before any admin-entered value, and the only
configuration a brand new environment needs before an administrator has visited the settings page.

| Setting | Where it lives | Required to start either host |
|---|---|---|
| `Notify:UseFake` | ConfigMap per environment; `${NOTIFY_USEFAKE}` locally | No — defaults to `true` |
| `Notify:ApiKey` | Key Vault → Secret per environment; `${NOTIFY_API_KEY}` locally | No |
| `Notify:GenericEmailTemplateId` | `terraform/application/config/<env>.yml`; `${NOTIFY_GENERIC_EMAIL_TEMPLATE_ID}` locally | No |
| `Notify:ReplyToId` | `terraform/application/config/<env>.yml`; `${NOTIFY_REPLY_TO_ID}` locally | No — blank means the service's default reply-to applies |
| `Notify:ServiceLabel` | `terraform/application/config/<env>.yml`; `${NOTIFY_SERVICE_LABEL}` locally | No — a missing label falls back to a generic display value |
| `Notify:LinkBaseUrl` | `terraform/application/config/<env>.yml` per deployed environment; `docker-compose.yaml` defaults it to `http://localhost:8080` locally, overridable with `${NOTIFY_LINK_BASE_URL}` | No — links simply can't be built until it's a full web address |

None of these stop either host from starting: a missing or malformed value here is one of the
reasons the effective configuration isn't ready to send for real, reported the same way an
incomplete admin-entered configuration is, rather than a startup failure.

`Notify:ReplyToId` is used only by the module's own mail (subscription confirmations, page-change
notices) — it does not change the handful of existing transactional emails elsewhere in the
service. `Notify:ServiceLabel` is display-only: it is never passed to Notify or read by any mail,
only shown on the notification admin screens so an operator can tell which Notify service is
configured.

## Test-send recipient hashing

Every test send — a template test or a plain test email, to a typed address — is audited by a
keyed hash of that address, never the address itself. Unlike every setting above, this key needs
no configuration at all: it is generated automatically the first time it's needed, encrypted with
the same Data Protection key ring the admin-entered API key uses, and stored in the database, where
both hosts read the same value. If the stored value is ever unreadable — for example after a key
ring is rotated without carrying the old keys forward — a fresh key is generated automatically
rather than the feature breaking.

## The generic template

GOV.UK Notify has no API for creating or editing templates, so the one template this module sends
through has to be created by hand in each Notify service that will send real mail. Give it exactly
two placeholders:

- Subject: `((subject))`
- Body: `((body))`

Nothing else — every word an administrator writes, whether from the email-template admin area or
the plain test-email form, travels through those two placeholders. Copy the template's id into the
admin area's Email settings page (or, as a fallback, `Notify:GenericEmailTemplateId` for that
environment).

### Keep "Add an unsubscribe link" off

In the Notify template settings, do not select **Add an unsubscribe link**. The service adds its
own link:

- Each page-change email has one unsubscribe link in its footer. If the template places the link with
  `{{UnsubscribeUrl}}`, the service uses that. If it does not, the service adds the footer line
  "Stop getting emails about this page" at the end of the email. The email never has two links.
  Previews and template test sends show the same footer.
- The service also sends the same link to Notify as the one-click unsubscribe URL. Notify puts it in
  the `List-Unsubscribe` email header, so mail clients show an **Unsubscribe** button.
- That button sends a POST with no body, or with `List-Unsubscribe=One-Click`, to
  `/notifications/unsubscribe/{token}`. The service removes the subscription at once, with no
  confirmation page. It returns 200, and 200 again for a link that was already used. It returns
  404 for an unknown link.

Notify cannot tell the service when someone uses the Notify link. If that option is on, the email
shows two unsubscribe links, and the service does not know about one of them. Confirmation, test
and preview emails do not have an unsubscribe link.

## Adding an identity

A new Notify identity — a new Notify service, or a new API key on an existing one — can be added
two ways:

- **From the admin area**, with no deployment at all: create the key and the generic template in
  the new Notify service, then enter the key and the template id on the Email settings page. This
  is the quicker path and the one to prefer.
- **Through configuration**, when the identity is meant to be an environment's baseline rather than
  something entered by hand: create the key in that Notify service and put it in the environment's
  Key Vault, create the generic template and note its id, then set
  `Notify__GenericEmailTemplateId`, `Notify__ReplyToId` (optional) and `Notify__ServiceLabel` in
  `terraform/application/config/<env>.yml`.

In practice there are two identities: a production live service, and a pre-production trial service
that QA also uses unless it gets its own. More are allowed — nothing in the code assumes a fixed
number of identities.

## Your own service for local work

The console fake needs no Notify account at all and is the right default for most local work. Two
reasons to set up your own Notify service instead:

- **A test key** gives realistic API responses without delivering anything — useful for exercising
  the outbox, response parsing, or delivery-status reconciliation against something closer to the
  real API than the fake.
- **A team-and-guest-list key** on a trial service delivers real email to your team plus up to five
  guest addresses (your own Outlook, Gmail, Hotmail, etc. work well) — useful for seeing an actual
  rendered email land in an inbox.

Neither uses the shared production or pre-production allowance. Either set `NOTIFY_USEFAKE=false`
and the Notify values in `.env` (see `.env.example`) before the containers start, or enter the key
and template id on the Email settings page once they're running — the admin route takes effect
immediately, with no restart.

### Unconfirmed sign-ups

Somebody who is not signed in can ask to join a mailing list or follow a page. Nothing starts
until they click the link in the confirmation email, and that link stops working after 7 days. A
daily worker job deletes the requests that nobody confirmed. The Email settings page has two
settings for it:

- **Delete unconfirmed sign-ups automatically.** On by default. When it is off, the job deletes
  nothing. The privacy notice says unconfirmed sign-ups are deleted, so tell the data protection
  officer before you turn it off.
- **Days to wait before deleting.** A whole number from 7 to 365. The default is 7. The minimum is the life of the confirmation link, so a request is never deleted while its link still works. A saved value below 7 is treated as 7.

Confirmed, signed-in and suppressed subscribers are never deleted. A new request for the same
address starts the wait again. The job logs how many rows it deleted, never an address.
