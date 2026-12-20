# GOV.UK Notify configuration

The service sends email through [GOV.UK Notify](https://www.notifications.service.gov.uk/). This
page explains how the service decides the effective Notify configuration. It lists what an
administrator can change from the admin area without a deployment. It explains each
environment-level setting and how to add a new Notify identity.

## The admin area is the primary way to configure this

**Email settings** (`/admin/notifications/settings`) lets an administrator set four values. They are the API
key, the email template id, the reply-to id, and whether the system sends email at all. No
deployment or restart is needed. The service stores each value encrypted in the database. A value
takes effect on the next request, or on the next email of an outbox pass that is already running.
This holds on every replica, in the web app and in the worker.

An API key entered in the admin area always wins over the environment's configured key. To use the
configured key again, an administrator removes the entered key. The API key page tells the
administrator which key is in use and the last 4 characters of each key. It never shows a key, and
its field is always empty. The email
template id and the reply-to id each win independently. For example, you can enter a template id in
the admin area and still use the environment's configured key. Sending on/off has no
environment-level equivalent. It is an admin setting only, and it **defaults to off**. It takes
precedence over every other reason that emails might not go out for real. A freshly deployed
environment therefore holds every page-change email. It also logs every confirmation and test email.
This continues until an administrator turns sending on from the settings page.

The sending switch covers sign-up confirmations, page-change emails and test emails only. This is
also true of every other setting on this page. Submission confirmation emails and dead-letter-queue
alert emails use the journey's own transactional mail path. They are configured separately. Nothing
here mocks or holds them.

The Data Protection key ring protects the stored API key. If the key ring is lost, the stored key
becomes unreadable. This can happen when an environment is rebuilt without the key ring. The key
does not disappear outright. The settings page reports the problem plainly and lets an administrator
remove the key. In either case, the fix is to enter the API key again.

The settings page shows, for each value, whether it came from the admin area or from the
environment's configuration. A "Check the API key works" button makes one read-only call to GOV.UK
Notify. The call confirms that Notify accepts the key and that the template exists with the right
shape. It sends nothing. A reply-to id cannot be checked this way, because the GOV.UK Notify API has
no endpoint for it.

### What happens when something is missing or sending is off

| Situation | Confirmations, test emails | Page-change emails |
|---|---|---|
| No usable key at all | Logged, not sent | Held in the queue until a key is added |
| Sending switched off | Logged, not sent | Held in the queue until sending is turned back on |
| No email template id | Logged, not sent | Held in the queue until a template id is added |
| `Notify:LinkBaseUrl` is not a full web address | Logged, not sent | Held in the queue |

The service never loses or silently discards a held page-change email. The email stays queued with
its original audience and content. It drains automatically when the missing piece is fixed. An
administrator sees a warning on the confirmation screen before a page publishes. This happens when
sending is off or when there is no key. The "Should the system send emails?" page says how many
emails are waiting, because they all go out at once when sending is turned on. The stuck-sends panel on the notification
statistics page explains why a send looks stuck. It does not report a fault.

The "No usable key" row is different on a host with `Notify:UseFake` set. This is the console fake.
It is the default for local work and for any environment without its own Notify identity. With no
usable key on such a host, the service simulates page-change emails instead of holding them. It
marks them sent and delivered, and nothing goes out. On a real host (`Notify:UseFake=false`), the
same situation holds them, as the table says.

When the console fake is in use, the service line shows a purple tag, "Console fake: emails are
logged, not sent", next to the "Not sending" tag. The service line is on the statistics page health
panel and on the test email pages. The banner at the top of a template test email and of a plain test
email names the service label and says the same words. When Notify is live, the banner names the
service label and has no fake wording.

A logged confirmation or test email never claims to have delivered anything. A held page-change
email does not claim it either, while it is held. A simulated email on a `Notify:UseFake` host does
claim it. The statistics and send-history pages count it as sent and delivered. This is because
nothing on the host can tell a simulated outcome from a real one. On a real host, those pages count
only what genuinely went out.

## Sending a test without a real subscriber

Two admin forms let an administrator check that email works. Both are rate-limited per
administrator, per destination address and per environment. This stops anyone using them to relay
unwanted mail.

- **A template test send**, from an email template's page. It sends the template, rendered with
  sample data. It goes to the administrator's own address or to up to ten typed addresses at once.
- **A plain test email** (`/admin/notifications/settings/test-email`). It has its own permission,
  separate from the rest of the settings area. An administrator types a subject and a body. The
  service sends them to up to ten addresses, with no template. This is the nearest thing in the
  service to a mail relay. For this reason it needs its own permission on top of the settings
  area's.

Both forms report a result for each address. The result is sent, logged, or refused by a limit. A
logged result gives the reason that sending was mocked. A refusal names the limit. It also says how
many emails the address, the administrator or the environment has sent already.
After a send, the service redirects to the form page, which shows the result once. A refresh of the
page does not send the email again. A form with an input error shows the error and sends nothing.

### The impersonation email address (development only)

Where development impersonation is available, the Email settings page has a **Development only**
section with an **Impersonation email address**. Each impersonated role (admin, editor, user,
independent) is its own subscriber. By default it uses its own synthetic address, such as
`dev-impersonation-admin@dev.test`. Emails to that address never arrive anywhere. Enter your own
address to receive the test emails you send to yourself. You also receive sign-up confirmations and
emails about pages you follow.

The address is held in a cookie. It applies only to impersonated sessions in that browser. The
impersonated subscriber moves to the new address, with its page and list subscriptions. Removing the
address moves the subscriber back to the role's synthetic address. The setting never changes anyone
who is signed in with DfE Sign-in. The section is not shown on hosts without development
impersonation.

### The development capture

The email log hides each token in a link. An end-to-end test must follow the real links. For this
reason, the console fake also keeps the emails it receives in a development capture. Use
`GET /dev/notify/emails?address=` to read the emails for an address, newest first. Each email has
its personalisation values, its client reference and its one-click unsubscribe link.

The capture keeps live links, so it has these limits:

- It is on only when `Dev:ToolsEnabled` is on, the host is not Production, and `Notify:UseFake`
  is on.
- It is off while a real Notify key is in use. A key typed in the admin area counts as a real key.
- It keeps only addresses on the reserved `.test` domain. It never keeps an email to a real person.
- It keeps the last 10 emails for each address, for one hour after the newest.
- The endpoint is for administrators with the email settings section. It returns 404 when the
  capture is off.

The web app sends the confirmation emails and the worker sends the page-change emails. Both hosts
write to the PostgreSQL cache table that the web app uses for sessions (`session_cache`). So turn
on `Dev:ToolsEnabled` for the worker too. A host with the capture off does not use that cache.

### Send a summary now

A daily or weekly summary goes at its due time. To test a summary without a wait, use
`POST /dev/notify/digest?cadence=Daily` or `POST /dev/notify/digest?cadence=Weekly`. The POST must
carry an antiforgery token, which `GET /dev/antiforgery-token` gives. The endpoint runs the summary
gather for that cadence now:

1. It removes the recorded summary runs of that cadence. The other cadence keeps its runs.
2. It runs the same gather as the worker, for the period that is due now.
3. It returns the result as JSON: the cadence, the status, the summary send id, and the number of
   recipients and items.

The status is `Queued` when a summary send was queued. It is `NoItems` when no change was held, and
`TemplateNotLive` when no version of the summary template is live. The worker's outbox then sends
the summary, as it sends a scheduled summary.

The endpoint has these limits:

- It has the same gate as `GET /dev/notify/emails` (`DevNotifyGate`). It is on only when
  `Dev:ToolsEnabled` is on, the host is not Production, the development capture is on, and no real
  Notify key is in use. A key typed in the admin area counts as a real key. Otherwise it returns 404.
- It is for administrators with the email settings section.
- A cadence other than `Daily` or `Weekly` gets 400.

## The email log

**Email log** (`/admin/notifications/email-log`, in the Notifications area) records every email
the service tries to send, whether or not it went:

- sign-up confirmations, for a mailing list or for following a page without signing in
- test emails (template test sends and plain test emails)
- page-change emails
- journey confirmation emails
- the dead-letter queue alert

Each row shows the date, recipient, subject, type and outcome, newest first. An admin can filter by
outcome. A row's detail page also shows the values that the service gave to GOV.UK Notify. For a
generic email these are the subject and the body. The page also shows the Notify message id. It
shows whether an admin resent the email, and who.

The log keeps no live link. A confirm, preferences or unsubscribe link acts for the subscriber
without a sign-in. Before a row is written, `EmailLinkRedaction` replaces the token in each of these
links with `[redacted]`. This applies to the subject, every personalisation value, the unsubscribe
link and the outcome detail. The rest of the link stays, so the detail page shows where it went.
Every sender builds these links with the path builders in `EmailLinkRedaction`, so each link
matches the prefix that the redaction looks for.

The log keeps no personal data about anyone but the recipient. A journey confirmation email goes
to Notify with all its values, but its log row keeps only the keys on the list in `NotifyService`.
A new key stays out of the log until it is added to that list. The bulk submission confirmation
lists pupil names in `references`, so its row keeps the reference number and the number of
requests, but not the list. That email cannot be resent from the log, because the log cannot
rebuild the list.

| Outcome | Meaning |
|---|---|
| Sent | GOV.UK Notify accepted the email. |
| Not sent | The service deliberately did not hand it to Notify, and the row says why. |
| Failed | Notify was asked to send it and returned an error, which the row records. |

Not sent covers every reason that the service holds an email back on purpose. Examples are sending
switched off on the Email settings page, no usable API key, no email template id, or
`Notify:UseFake` on for the host. Not sent and Failed emails are the ones to look at once the cause is fixed.

A page-change email can fail with no clear answer from Notify: a timeout, a network error or a 5xx.
Notify may still have accepted it. Before the outbox tries again, it asks Notify. If Notify has the
email, its Failed row becomes Sent, with Notify's message id and a note that it was not sent again.

The outbox does not fail page-change emails because Notify is unavailable or refuses the key. It
pauses, and sends them when Notify answers again. The email log shows one Failed row for each
attempt that reached Notify. See `docs/technical/domain/domain-model.md` for the rules. To send a
send's Failed emails again, use **Retry failed emails** on its send history page.

**Resend** sends an email again through the route that first sent it. It uses the configuration
of that route as it is now. Examples are the current key, template id and sending switch. It does
not use the configuration of the first attempt. The new attempt is a row of its own with its own
outcome.

A resend mints fresh links, by the rules of the first send. `IEmailLinkRenewer` makes them after
the row is claimed. It can make them for these kinds of email:

- A page-change email gets a new unsubscribe token for the page. Where the email had a preferences
  link, it also gets a new preferences token.
- A page follow welcome email gets a new unsubscribe token for the page. The renewer finds the page
  from the follow that started just before the email was logged.
- A mailing list confirmation or a page follow confirmation gets a new confirm token for the same
  sign-up, as a repeated sign-up request does. The new token has the full confirmation lifetime and
  keeps the names that were typed with the request. The earlier link stays live until it expires.
  The email log row keeps the row id of the confirm token that the first send carried, and the
  renewer renews that sign-up. It never looks for a sign-up by address and time.

When the row holds the page title or the page address, only that page can match a welcome email. When
more than one follow of the address can match a welcome or page-change email, the resend is refused.
The renewer does not guess.

After a resend that went out, the earlier preferences links of the follower end, as they do after a
first send that Notify accepted. A resend that did not go ends none.

Sometimes the resend stops after the renewer made the fresh links: a link is still masked, or no
sender can rebuild the renewed row. Then nothing is sent, the claim is given back, and the fresh
links are revoked, because no email holds them. A fresh confirm link is revoked as an unsent first
confirmation is, so a repeat sign-up request sends a new one.

A resend never sends a masked link. A resend is refused when:

- the email is a confirmation, and the address has already confirmed that sign-up;
- the email is a confirmation, and the sign-up no longer exists. For example, the unconfirmed
  sign-up was deleted, the list is closed or the page is deleted. The person can sign up again;
- the email is a confirmation, and its confirm token is gone or no longer belongs to the address;
- the email is a welcome email, and more than one follow of the address can match it;
- the email holds another masked link and is not one of the kinds above;
- the address of a page-change email belongs to more than one follower of the page;
- the email is a mailing list confirmation that uses the built-in template, and a Notify key saved in
  the admin settings is in use. The built-in template belongs to the service in the app settings. The
  service does not send it through a different key. After an editor publishes the CMS template, a
  resend uses that template instead;
- the address is suppressed;
- the person no longer wants the email, by the rule the first send used. A confirmed subscriber
  row on the address must still hold what the email is about. An unconfirmed row does not count:
  - a page-change email or a welcome email: the row follows the page;
  - a mailing list welcome: the row is on the list, and the list is not deleted. A closed list
    keeps its members, so a closed list does not stop a resend;
  - a daily or weekly summary: the row still follows a page of the summary, and still gets
    summaries at that frequency. A person who changed to another frequency, or to an email for
    each change, does not get the old summary again.

  A list welcome or a summary from the outbox always holds a masked unsubscribe link, so the
  renewer refuses it first. The list and summary rules are a second check;
- the email came from a send, and the outbox still holds the row for that address as Pending,
  Sending or Sent. A resend would deliver the email twice. A Failed or Skipped row can be resent;
- the admin is over the test-send rate limits. A resend shares these limits with the two test-send
  forms;
- the same row was resent less than one minute ago. This stops a double click sending twice.

The original row is marked as resent before the send. After one minute it can be resent again.

**Delivery** says whether a sent email reached the inbox, as far as Notify has told us. The worker
asks Notify about the emails every 15 minutes. It asks for up to 50 by message id on each run. Until
then the column reads Waiting. The values are Delivered, Failed: address does not exist, Failed:
inbox not accepting, Failed: technical problem, and Unknown. Unknown means Notify had no answer
within its 7-day retention. An email that was not sent reads Not sent. The column is for information
only. It does not stop emails to an address, and it does not send an email again.

**Delete** removes a single row after a confirmation page. It does not affect anything else: the
email's send history and statistics are kept separately.

### Who can see it

The log holds recipient addresses and the full content of each email. It is therefore behind its
own `email-log` section grant. Administrators have it by default. Other roles see the log only if an
administrator grants them that section.

Resending and deleting an entry, with their confirmation pages, need a second section grant,
`email-log-manage`, as well as `email-log`. Administrators have it by default. A role with only
`email-log` can read the log. The Resend and Delete buttons are not shown to it. The resend and
delete URLs answer 404.

### Retention and erasure

Rows older than `Notifications:EmailLogRetentionDays` (default 90, editable on the general settings
page) are deleted by an hourly worker job. A zero or negative value is refused and nothing is
purged until it is set to a positive number of days.

The recipient rows of a notification send are deleted by a daily worker job when the send
finished more than `Notifications:SendRecipientRetentionDays` ago (default 400, at least 30). The
send stays in the send history, which then says that the recipient details were deleted.

The send itself, and each sign-up and unsubscribe event, is deleted by another daily worker job
after `Notifications:HistoryRetentionDays` (default 730, at least 400). A send stays while any
recipient row or digest item points at it.

Erasing a subscriber also deletes every email log row for their address in
the same transaction as the rest of the erasure. The erasure's audit entry records how many rows
went, never the address. The erasure also forgets the sign-up rate limits of the address. Sign-up
counts against the mailbox in two windows, and `SignupRateLimitKeys` builds the keys for both the
sign-up and the erasure.

An email can be in progress when the erasure runs. When the worker records the result of that
email, it deletes the log rows for the erased address again.

## Sign-up rate limits

The open sign-up forms (join a list, follow a page) send a confirmation email to an address that
anyone can type. Four fixed-window limits control them, in this order: the per-client limit, the
per-mailbox limit, the daily per-mailbox cap, and the service-wide limit. The settings are in the
`NotificationAbuse` section. `docs/technical/domain/domain-model.md` gives the defaults.

A refused request spends nothing in the limits checked before the one that refused it. The service
gives those attempts back. So a person whom the service-wide limit refuses can still try again when
the window ends, with all their own attempts.

When the service-wide limit is reached, every sign-up is refused until the window ends. The first
refused request in the window logs one warning:

- the event is `SignupServiceWideLimitReached`, id 4004;
- the message starts "Sign-up limit reached";
- it holds the limit and the window, never an address or a client key.

To alert on it, match `EventId.Name = SignupServiceWideLimitReached` in Logit. On the admin App logs
page, search for "Sign-up limit reached". If it happens often for real sign-ups, raise
`NotificationAbuse:SignupsServiceWidePerWindow`.

## Environment-level settings

An environment uses these values until an administrator enters a value in the admin area. They are
also the only configuration that a brand new environment needs. An administrator has not yet
visited the settings page.

| Setting | Where it lives | Required to start either host |
|---|---|---|
| `Notify:UseFake` | ConfigMap per environment; `${NOTIFY_USEFAKE}` locally | No. Defaults to `true`. Production ignores it and never uses the console fake |
| `Notify:ApiKey` | Key Vault → Secret per environment; `${NOTIFY_API_KEY}` locally | No. An admin can enter the key on the Email settings page instead |
| `Notify:GenericEmailTemplateId` | `terraform/application/config/<env>.yml`; `${NOTIFY_GENERIC_EMAIL_TEMPLATE_ID}` locally | No |
| `Notify:ReplyToId` | `terraform/application/config/<env>.yml`; `${NOTIFY_REPLY_TO_ID}` locally | No — blank means the service's default reply-to applies |
| `Notify:ServiceLabel` | `terraform/application/config/<env>.yml`; `${NOTIFY_SERVICE_LABEL}` locally | No — a missing label falls back to a generic display value |
| `Notify:LinkBaseUrl` | `terraform/application/config/<env>.yml` per deployed environment; `docker-compose.yaml` defaults it to `http://localhost:8080` locally, overridable with `${NOTIFY_LINK_BASE_URL}` | No — links simply cannot be built until it is a full web address |

None of these stop either host from starting. A missing or malformed value is one reason why the
effective configuration is not ready to send for real. The service reports it in the same way as an
incomplete admin-entered configuration. It is not a startup failure. Production never runs the
console fake, because the outbox would then mark emails sent without sending them. With no key,
page-change emails wait in the queue, and the admin pages say that an API key is needed.

`Notify:ReplyToId` is used only by the module's own mail (subscription confirmations, page-change
notices). It does not change the few existing transactional emails elsewhere in the service.
`Notify:ServiceLabel` is display-only. The service never passes it to Notify and no mail reads it.
The notification admin screens show it, so an operator can tell which Notify service is configured.

## Test-send recipient hashing

The audit entry for every test send holds a keyed hash of the typed address, never the address
itself. This applies to a template test and to a plain test email. Unlike every setting above, this
key needs no configuration. The service generates it the first time it is needed. It encrypts the
key with the Data Protection key ring that the admin-entered API key also uses. It stores the key in
the database, and both hosts read the same value. If the stored value becomes unreadable, the
service does not write a new key. A new key on one host would split the value between the hosts,
so audit hashes would stop matching. The test send fails and the log names the key. This can happen
when a key ring is rotated without the old keys. To replace the key on purpose, delete its row in
`protected_keys` and restart every host.

## The generic template

GOV.UK Notify has no API for creating or editing templates. Create the one template that this module
sends through by hand. Do this in each Notify service that will send real mail. Give it exactly two
placeholders:

- Subject: `((subject))`
- Body: `((body))`

Add nothing else. Every word that an administrator writes goes through those two placeholders. This
holds for the email-template admin area and for the plain test-email form. Copy the template's id
into the admin area's Email settings page. As a fallback, use `Notify:GenericEmailTemplateId` for
that environment.

### Where a link placeholder can go

A link placeholder, such as `{{UnsubscribeUrl}}`, `{{ManageUrl}}` or `{{ConfirmUrl}}`, carries a
live token. It must stand on its own: as the whole address of a Markdown link,
`[Manage your emails]({{ManageUrl}})`, or as a word in a sentence, "Go to {{ManageUrl}}.".
The template editor refuses a placeholder that is joined to other characters, such as
`https://example.com/r?u={{ManageUrl}}`, because that sends the token to another site. The service
also refuses to send a saved version that breaks the rule.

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
- A person who opens a link in a browser sees a confirmation page. A link that was already used, and a
  link that is unknown, revoked or expired, all show the same "This link has already been used or is no longer valid" page.

Notify cannot tell the service when someone uses the Notify link. If that option is on, the email
shows two unsubscribe links, and the service does not know about one of them. Confirmation, test
and preview emails do not have an unsubscribe link.

## Adding an identity

A new Notify identity is a new Notify service, or a new API key on an existing one. Add it in
one of two ways:

- **From the admin area**, with no deployment. Create the key and the generic template in the new
  Notify service. Then enter the key and the template id on the Email settings page. This way is
  quicker. Prefer it.
- **Through configuration**, when the identity is the baseline of an environment. Create the key in
  that Notify service and put it in the environment's Key Vault. Create the generic template and
  note its id. Then set `Notify__GenericEmailTemplateId`, `Notify__ReplyToId` (optional) and
  `Notify__ServiceLabel` in `terraform/application/config/<env>.yml`.

In practice there are two identities: a live production service, and a pre-production trial
service. QA also uses the trial service, unless QA has its own. More identities are allowed. The
code does not assume a fixed number.

## Your own service for local work

The console fake needs no Notify account. It is the right default for most local work. Set up
your own Notify service for one of two reasons:

- **A test key** gives realistic API responses and delivers nothing. Use it to exercise the outbox,
  the response parsing or the delivery-status reconciliation. It is closer to the real API than the
  fake.
- **A team-and-guest-list key** on a trial service delivers real email to your team and to up to five
  guest addresses. Your own Outlook, Gmail or Hotmail address works well. Use it to see a rendered
  email arrive in an inbox.

Neither key uses the shared production or pre-production allowance. Do one of two things. Set
`NOTIFY_USEFAKE=false` and the Notify values in `.env` (see `.env.example`) before the containers
start. Or enter the key and the template id on the Email settings page after the containers run. The
admin route takes effect at once, with no restart.

### Unconfirmed sign-ups

Somebody who is not signed in can ask to join a mailing list or follow a page. Nothing starts
until they click the link in the confirmation email. That link stops working after 7 days. A daily
worker job deletes the requests that nobody confirmed. The Email settings page has two settings for
it:

- **Delete unconfirmed sign-ups automatically.** On by default. When it is off, the job deletes
  nothing. The privacy notice says unconfirmed sign-ups are deleted, so tell the data protection
  officer before you turn it off.
- **Days to wait before deleting.** A whole number from 7 to 365. The default is 7. The minimum is the life of the confirmation link. The job never deletes a request while its link
  still works. The job treats a saved value below 7 as 7.

Confirmed, signed-in and suppressed subscribers are never deleted. A new request for the same
address starts the wait again. The job logs how many rows it deleted, never an address.

## Summary emails: repairs by hand

These steps change the database directly. Do them in one transaction, on a copy first if you can.
The tables and the gather are described in `docs/technical/domain/domain-model.md`.

### Gather a summary period again

When an admin stops a summary send, its rows that were not sent become `Skipped` with the reason
`SendCancelled`. Their changes stay with the stopped summary and do not go out again by
themselves. To send them in a new summary:

1. Find the id of the stopped summary send (kind `DailyDigest` or `WeeklyDigest`) in send history.
2. Release the changes of the rows that were not sent. The gather then sees them as waiting. Do
   not release the changes of a row that was sent: that person has them already.

   ```sql
   UPDATE notification_digest_items
   SET digest_recipient_id = NULL
   WHERE digest_recipient_id IN (
       SELECT id FROM notification_send_recipients
       WHERE notification_send_id = '<summary send id>'
         AND status = 'Skipped' AND skip_reason = 'SendCancelled');
   ```

3. The released changes go out in the next summary of the cadence, at its usual due time. To send
   them now, delete the latest run of the cadence. A period counts as done when a run exists for
   it or for a later period, so the latest run is the one that stops the gather.

   ```sql
   DELETE FROM notification_digest_runs
   WHERE cadence = '<Daily or Weekly>'
     AND period_date = (SELECT max(period_date) FROM notification_digest_runs
                        WHERE cadence = '<Daily or Weekly>');
   ```

4. If you deleted the run, the next pass of `NotificationDigestJob`, within 5 minutes, gathers the
   most recent due period again. The new summary holds the released changes and every change that waits.

A change that came from a stopped page-change send does not go out. The gather ignores it.

### Roll back the summary tables

The `Down` step of the `AddPageDigests` migration drops `notification_digest_items` and
`notification_digest_runs`. It does not finish the page-change sends that wait only for held
changes. Those sends show "in progress" and never finish. The held changes are lost: the people
who chose a summary do not get them.

After the rollback, finish those sends:

```sql
UPDATE notification_sends s
SET completed_at_utc = now()
WHERE s.completed_at_utc IS NULL
  AND s.cancelled_at_utc IS NULL
  AND EXISTS (SELECT 1 FROM notification_send_recipients r
              WHERE r.notification_send_id = s.id AND r.skip_reason = 'HeldForDigest')
  AND NOT EXISTS (SELECT 1 FROM notification_send_recipients r
                  WHERE r.notification_send_id = s.id AND r.status IN ('Pending', 'Sending'));
```

A send that still has a `Pending` or `Sending` row finishes in the usual way, when the outbox
drains it.
