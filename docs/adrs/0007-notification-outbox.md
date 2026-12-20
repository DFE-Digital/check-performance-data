# Email updates go out through a table-backed outbox that the worker drains

Date: 2026-12-16

Status: Accepted

## Context

People can follow a page or join a mailing list, and get an email when a page changes, a summary
each day or week, or a welcome when they join. One page change can reach thousands of people.

The service already sent one email per request (a submission confirmation) through an in-process
channel that the web app drains. That is right for one email. For a fan-out it is wrong: a pod
restart part-way through drops the rest without trace, and nothing records who was reached.

GOV.UK Notify can be slow, rate-limited or down for hours, and the service runs two web replicas
and two worker replicas.

## Decision

1. **A send is rows in a table.** Queuing a page change writes one `notification_sends` row and
   one `notification_send_recipients` row for each address, in the publish transaction. The rows
   survive a restart, and they are the record of who was sent what.
2. **The worker drains the outbox, not the web app** (`NotificationOutboxJob`). A fan-out in a
   request-serving process competes with requests and dies with the pod.
3. **Each recipient row is claimed with a lease.** The claim takes rows `FOR UPDATE SKIP LOCKED`,
   oldest first, and stamps `claimed_at_utc`. A row still `Sending` after the lease
   (`NotificationOutbox.SendingLease`, 10 minutes) belongs to a dead worker and is taken back. Both
   worker replicas drain safely at once.
4. **One lock order for the module.** A `notification_sends` row, then
   `notification_send_recipients` rows, then `subscribers` rows, each `ORDER BY id`. Every path
   that needs more than one of these tables follows it (see `NotificationOutbox`). Some multi-row
   statements lock in scan order: the Pending sweep of a stop, the settle, and the expiry sweep of
   the delivery reconciler. They can deadlock with a sign-in merge. PostgreSQL then ends one side
   with error 40P01, and the execution strategy (`EnableRetryOnFailure`) runs that side again. The
   class comment of `NotificationOutbox` lists each path and its retry.
5. **Two emails are not in the outbox.** The sign-up confirmation email goes through an in-process
   queue (`ISignupConfirmationQueue`) so the open sign-up form takes the same time for a known
   address (no email) and a new one (an email). Its token records whether the email went
   (`EmailedAtUtc`, `EmailFailedAtUtc`), so a lost email is sent again on the next sign-up. The
   welcome email for following a page goes through its own in-process queue
   (`IPageFollowWelcomeQueue`), so a slow GOV.UK Notify call cannot delay the redirect. That
   welcome is optional: when the queue is full or closed it is logged and not sent again.
6. **Summaries are gathered, then sent through the same outbox.** `NotificationDigestJob` turns the
   held changes into one summary send for each cadence and period. The run row
   (`notification_digest_runs`, unique on cadence and period) makes it happen once. A summary
   recipient row keeps the address it was gathered for in `sent_to_email`. If the subscriber has
   another address when the row is claimed or checked again before the send, the summary is not
   sent. The row becomes Skipped with the reason `AddressChanged`, and its address is cleared. This
   fails closed: the old mailbox may now belong to someone else. The changes of that summary stay
   with the skipped row, so the next summary does not gather them again.
7. **Delivery status is reconciled by polling Notify** (`NotificationStatusReconcileJob`), for
   display and for suppressing an address that bounces.

## Consequences

- The worker now runs, besides the change-request queue: the outbox drain, the summary gather, the
  delivery status reconciler, and the retention jobs below.
- Production never uses the console fake for Notify. With the fake, the outbox simulates: rows are
  marked sent and nothing is emailed. Production ignores `Notify:UseFake`. The API key is optional
  in every environment: an admin can enter it on the Email settings page. With no key, the hosts
  start, page-change emails wait in the queue, and the admin pages say that a key is needed.
- The notification tables are excluded from the automatic audit in
  `PortalDbContext.CollectAuditEntries`, because they are high-volume: sends (the outbox writes its
  own "Queue" entry), recipient rows, digest items and runs. A subscriber row whose only change is
  `LastSeenAtUtc` (every sign-in) is not audited either. Protected keys write their own entries.
- The summary gather runs in one transaction for each cadence. It checks for held items and a live
  template before it reads the backlog. Splitting it into batches would let the drain start a
  half-gathered summary and leave items behind after a crash, so it stays one transaction.

### How long each table keeps its rows

Every table that grows has a retention job in the worker (`RulesEngineWorker/Maintenance`).

| Table | Kept for | Job |
|---|---|---|
| `email_log_entries` | `Notifications:EmailLogRetentionDays` (90 days) | `EmailLogRetentionJob` |
| `notification_send_recipients`, `notification_digest_items` | `Notifications:SendRecipientRetentionDays` (400 days) after the send finishes | `SendRecipientPurgeJob` |
| `subscriber_tokens` | until the link expires (`Notifications:LinkLifetimeMonths` for an emailed link) | `SubscriberTokenPurgeJob` |
| `notification_rate_limits` | their window | `RateLimitPurgeJob` |
| Unconfirmed anonymous `subscribers` | `Notifications:UnconfirmedSignupPurgeDays`, when the admin turns it on | `UnconfirmedSignupPurgeJob` |
| Other `subscribers` with nothing left to receive | 30 days after the last activity (`LapsedSubscriberPurgeJob.RetentionDays`, stated in the privacy notice) | `LapsedSubscriberPurgeJob` |
| `notification_sends` (headers) | `Notifications:HistoryRetentionDays` (730 days) after the send finishes or stops, and only once no recipient row or digest item points at it | `NotificationHistoryPurgeJob` |
| `subscription_events` (ledger) | `Notifications:HistoryRetentionDays` (730 days) after the event | `NotificationHistoryPurgeJob` |

The send headers and the ledger are the send history and the subscription statistics, so they
stay longer than the recipient rows. The default of 730 days keeps a send in the history for about
a year after its recipient rows go. The least value is 400 days, longer than the widest range of
the statistics page (365 days). So the page never shows a period whose headers or events are
deleted, and its "Data no longer held" note still covers only the recipient rows. The purge
deletes in batches, one transaction for each batch, and writes a `PurgeHistory` audit entry with
the count for each batch. `notification_digest_runs` keeps the id of a deleted send. Nothing reads
that id, and the table grows by two rows a day at most. The headers and the ledger hold no
personal data once the subscriber row is gone. An erasure or
the lapsed purge clears `subscriber_id` on ledger rows and on recipient rows. It also clears
`sent_to_email`, the address a recipient row was sent to, except on a row that a worker holds. The
settle pass clears that one when the worker records the result, or once the lease has passed. A
send header names only the admin who queued it.

### Replacing the recipient-hash key

The key that hashes a test-send recipient (`protected_keys`, purpose
`notification-recipient-hash`) is protected with the shared Data Protection key ring. A process
that cannot read it has the wrong key ring, so it fails closed and logs an error. It never writes
a new key, because the other processes would keep the old one. Fix the key ring first. To replace
the key on purpose: delete the row, then restart every web and worker pod. Rate-limit windows for
test sends start again, and older audit hashes no longer match.

### Not done in code

- The Data Protection key ring is plain XML in blob storage. It now protects the stored Notify API
  key and the recipient-hash key. Protecting the ring with Key Vault
  (`ProtectKeysWithAzureKeyVault`) needs a Key Vault key and an identity for both hosts in each
  environment. That is infrastructure work for the platform team.
