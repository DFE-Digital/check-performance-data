# Runbook: production alerts and incidents

What to do when production raises an alert, and how to do the tasks an incident needs.

This repository is public. Do not add a person's name, an email address, a phone number or a
webhook address to this file.

## Who receives alerts

- The alerts on this page are meant to go to the team's alert channel in Microsoft Teams.
- The cluster's alerts for the web app go to the platform receiver `TEAMS_WEBHOOK_CYPD`.
- The deploy, backup and replication monitor workflows pass the repository secret
  `TEAMS_WEBHOOK_URL` to the platform's shared actions. Those actions can post to Teams.
- StatusCake alerts go to the contact groups in `statuscake_contact_groups`
  (`terraform/application/config/production.tfvars.json`).
- The dead-letter depth email goes to the addresses in the admin setting `Dlq:AlertRecipients`.
  With no address, the worker sends no email.
- **In working hours** the team reads the alert channel.
- **Out of working hours** nobody is on call. Cover out of hours is not agreed: the service owner
  decides it (issue #983). Until then, the team handles an alert on the next working day.

## Alerts

| Alert | What it reads | Rule | State |
| --- | --- | --- | --- |
| [Web app errors](#web-app-errors) | The web request log, status code 500 or more | `docs/alerts/web-5xx.yaml` | Not yet created in Logit |
| [Worker not ready](#worker-not-ready) | The health check log of `/healthz/ready` | `docs/alerts/worker-not-ready.yaml` | Not yet created in Logit |
| [Dead letters](#dead-letters) | Event `MessageDeadLettered` (5002) | `docs/alerts/dead-letter.yaml` | Not yet created in Logit |
| [Zendesk failures](#zendesk-failures) | Event `MessageProcessingFailed` (5001) on the `zendesk` queue | `docs/alerts/zendesk-failures.yaml` | Not yet created in Logit |
| [Queue backlog](#queue-backlog) | Event `QueueBacklogSustained` (5003) | `docs/alerts/queue-backlog.yaml` | Not yet created in Logit |
| [StatusCake](#statuscake-alerts) | The site's `/healthcheck` page and its certificate | `terraform/application/statuscake.tf` | Set in Terraform for production |
| Restarts, CPU and memory of the web app | The cluster's Prometheus | The platform's cluster configuration | Registered for the web app, not for the worker |
| Dead-letter depth email | The worker counts dead letters each hour | Admin settings `Dlq:AlertThreshold`, `Dlq:AlertRecipients` | Sends only when an address is set |

When you create, change or test an alert, update its state here.

## Where to look

- **Logit** holds the logs of both deployments. Filter on `kubernetes.deployment.name`:
  `check-performance-data-production` (web) or `check-performance-data-worker-production`
  (worker). The application's fields are under `app`, for example `app.EventId.Name`. The
  platform's [Logit page](https://github.com/DFE-Digital/teacher-services-cloud/blob/main/documentation/logit-io.md)
  says how to ask for access.
  The logs are in the `filebeat-*` indices. Logit's pipeline moves two fields of the web
  request log: `StatusCode` to `http.response.status_code` and `RequestPath` to `url.path`.
- **Admin pages** (sign in as an administrator):
  - `/admin/queues`: how many messages each queue holds, and the oldest.
  - `/admin/queues/dlq`: the dead letters.
  - `/admin/observability`: throughput and decisions over time.
  - `/admin/system-administration/logs`: the web app's log entries.
- **The cluster.** You need access to the production cluster. The platform's
  [developer onboarding](https://github.com/DFE-Digital/teacher-services-cloud/blob/main/documentation/developer-onboarding.md)
  says how to get it.

  ```sh
  make production get-cluster-credentials CONFIRM_PRODUCTION=yes
  kubectl -n schoolstandards-production get pods
  kubectl -n schoolstandards-production logs deployment/check-performance-data-worker-production --tail 150
  ```

- **GitHub Actions**: the last "Build and Deploy" run on `main` shows what was deployed, and when.

## Web app errors

**What it means.** The web app answered 10 or more requests with a 5xx status in 5 minutes.
They can be users who saw the error page, or the health probes of Kubernetes and StatusCake.
Probes have `url.path` `/healthcheck`. The rule reads the web app's own log. If no web pod
runs, the app logs nothing and this alert stays silent. StatusCake covers that case.

**Find the cause.**

1. In Logit, search the web deployment for `_exists_:app.RequestMethod AND http.response.status_code:>=500`.
   In the application's code, only the request log writes both `RequestMethod` and `StatusCode`.
   The entry for a failed antiforgery check (`AntiforgeryValidationFailed`, 4003) writes
   `RequestMethod` and no status code. DfE Sign-in lookups write a `StatusCode`, for the response
   of DfE Sign-in, and no `RequestMethod`. Logit moves that `StatusCode` to the same field.
   `url.path` shows which pages fail. Read the entries logged at the same time for the exception.
2. Check if a deploy finished just before the errors started.
3. Open `/healthcheck`. If it fails, see [StatusCake alerts](#statuscake-alerts).
4. If every page that reads the database fails, check the database server in the Azure portal.

**Fix it or reduce the effect.**

- If a deploy caused it, revert the pull request on `main`. The deploy of the revert goes to all
  four environments.
- If the database does not answer, check Azure service health and tell the platform team. Use the
  platform's
  [disaster recovery](https://github.com/DFE-Digital/teacher-services-cloud/blob/main/documentation/disaster-recovery.md)
  page only if the server or its data is lost.
- If users cannot use the service and the fix will take time, [put up the maintenance page](#put-up-the-maintenance-page).

**Who to tell.** Tell the service owner as soon as users are affected. In an open checking window,
the service owner decides if schools must be told.

## Worker not ready

**What it means.** One part of the worker's `/healthz/ready` check failed 5 or more times in 2
minutes. The alert names the part. The rule counts each part on its own, and counts the failures
of both worker pods together. The check has two parts:

- `queue`: that pod cannot reach the database, or cannot read the queues. It cannot take
  messages. Requests wait on the queue until a pod can take them.
- `rules-readiness`: that pod has no copy of the rules. It still takes messages, and it sends
  every request to Scrutiny. Zendesk tickets are still created, but each request needs a manual
  check.

Kubernetes restarts a pod after 5 failed checks, 5 seconds apart. Each part of the check fails if
it takes more than `WorkerHealth:CheckTimeout` (2 seconds by default). So a database that does not
answer also makes the check fail. Schools can still submit requests while the web app works.

Each readiness check also logs `HealthCheckEnd` for a part that is `Degraded`. For
`rules-readiness`, `Degraded` means the pod runs on its last good copy of the rules because a
refresh is failing. The rule does not count `Degraded`.

**Find the cause.**

1. In Logit, search the worker deployment for
   `app.EventId.Name:"HealthCheckEnd" AND app.HealthStatus:"Unhealthy"` or
   `app.EventId.Name:"HealthCheckError"`. `app.HealthCheckName` names the part that failed.
2. Run `kubectl -n schoolstandards-production get pods` and look at the restart count of the
   worker pods.
3. For `queue`, check the database server in the Azure portal.
4. For `rules-readiness`, read the worker's start-up log entries and `docs/technical/journeys/rules-engine.md`.

**Fix it or reduce the effect.**

- If the database is down, see [Web app errors](#web-app-errors).
- If the pods are stuck, restart them:
  `kubectl -n schoolstandards-production rollout restart deployment/check-performance-data-worker-production`
- When a pod is ready again, it takes the waiting messages. Check `/admin/queues`.
- After a `rules-readiness` failure, the requests that pod took in that time went to Scrutiny
  without rules. Tell the service owner. `/admin/observability` shows the decisions over time.

**Who to tell.** Tell the service owner if requests have waited for more than an hour in an open
checking window.

## Dead letters

**What it means.** The worker tried a message 5 times (`QueueOptions.MaxAttempts`) and the last
try failed. The worker then moved the message to the dead-letter store. The request it carries is
stuck:

- on the `rules-engine` queue, the request has no decision
- on the `zendesk` queue, the request has no Zendesk ticket

The school still sees its request as submitted. Nothing is lost: the message stays in the store
for `Dlq:RetentionDays` days (90 by default).

**Find the cause.**

1. Open `/admin/queues/dlq`. Each row shows the queue, the reason (the type of the exception) and
   the time.
2. In Logit, search the worker deployment for the message id from the alert:
   `app.MessageId:"<id>"`. The `MessageProcessingFailed` entries hold the exception.
   The alert names one message. After it, other dead letters on the same queue raise no alert for
   5 minutes, so check `/admin/queues/dlq` for all of them.

**Fix it or reduce the effect.** Correct the cause, then
[replay the message](#replay-dead-lettered-messages). Do not purge a dead letter unless the
request has been handled in another way.

**Who to tell.** Tell the service owner if you cannot replay the message on the same working day.

## Zendesk failures

**What it means.** The worker failed 6 or more times in 10 minutes on the `zendesk` queue. Those
attempts did not create a ticket. The worker tries each message up to 5 times, then moves it to
the dead-letter store. So this alert usually means that more than one message is failing. One
message can also raise it, if it fails again after a replay.

**Find the cause.**

1. In Logit, search the worker deployment for
   `app.EventId.Name:"MessageProcessingFailed" AND app.Queue:"zendesk"` and read the exception.
2. If many requests fail, check the [Zendesk status page](https://status.zendesk.com/) and the
   Zendesk settings and secrets of the environment (`ZendeskSettings`).
3. If one request fails with a 422 response, Zendesk refused a field value. Check the ids in
   `ZendeskTicketFields`.

**Fix it or reduce the effect.**

- When Zendesk works again, the worker retries the messages that are still on the queue.
- [Replay](#replay-dead-lettered-messages) the messages that became dead letters.

**If a replay fails with "Could not claim ticket creation".** The worker took the request for ticket
creation but could not finish or hand it back. This happens when the pod stops during a call to
Zendesk (for example in a deploy), when a call to Zendesk times out, or when a database write fails
after the call. The request stays in the `TicketCreating` state, so each try and each replay fails.
In Logit, the `MessageProcessingFailed` entry shows `Could not claim ticket creation for
Reference=<reference>: ProcessingStatus=TicketCreating, row found=True.` To clear it:

1. In Zendesk, search for the reference. The stopped call can have created the ticket.
2. If there is no ticket, a developer with access to the production database sets the request back
   to `TicketQueued`. Then replay the message.

   ```sql
   UPDATE "ChangeRequests" SET "ProcessingStatus" = 'TicketQueued'
   WHERE "ReferenceNumber" = '<reference>' AND "CrmId" IS NULL
     AND "ProcessingStatus" = 'TicketCreating';
   ```

3. If there is a ticket, do not replay the message. A developer records the ticket id on the
   request, then you purge the dead letter. The call can have stopped before it added the
   attachments, so check the ticket has them.

   ```sql
   UPDATE "ChangeRequests" SET "CrmId" = '<ticket id>', "ProcessingStatus" = 'TicketCreated'
   WHERE "ReferenceNumber" = '<reference>' AND "CrmId" IS NULL
     AND "ProcessingStatus" = 'TicketCreating';
   ```

**Who to tell.** Tell the service owner if tickets have not been created for more than an hour in
an open checking window.

## Queue backlog

**What it means.** A queue has held more than 50 messages for 15 minutes. The worker is stuck,
slow, or has more work than it can clear. The numbers are the worker settings
`QueueBacklog:DepthThreshold` and `QueueBacklog:SustainedFor`. The worker raises this event
itself. If no worker pod runs, nothing raises it. Each queue raises its own alert, at most once an
hour while its backlog lasts.

**Find the cause.**

1. Open `/admin/queues`: which queue, how many messages, and how old the oldest is.
2. Check that the worker pods run: `kubectl -n schoolstandards-production get pods`.
3. In Logit, search the worker deployment for `app.EventId.Name:"MessageProcessingFailed"`. Many
   failures mean the worker retries the same messages.
4. Open `/admin/observability` to see if more requests than usual arrive.

**Fix it or reduce the effect.**

- If the worker is not ready, see [Worker not ready](#worker-not-ready).
- If the worker is healthy and the load is high, raise `worker_replicas` in
  `terraform/application/config/production.tfvars.json` and deploy.

**Who to tell.** Tell the service owner if the backlog lasts more than an hour in an open checking
window. Schools wait longer for a decision.

## StatusCake alerts

**Uptime.** StatusCake requests `https://check-performance-data.education.gov.uk/healthcheck`.
The alert means that this check failed. `/healthcheck`
checks that the web app runs and has its rules; it does not check the database.

1. Open the site in a browser.
2. Check the web pods: `kubectl -n schoolstandards-production get pods`.
3. Check if a deploy or the maintenance page is the cause.
4. If the pods are healthy and the site still does not answer, tell the platform team: the cause
   may be the cluster or Azure Front Door.

**Who to tell (uptime).** Tell the service owner at once. The site may be down for every user.

**Certificate.** StatusCake checks the certificate of
`https://check-performance-data.education.gov.uk`. An alert can be a reminder up to 30 days
before the certificate expires, while the site still works. The domain is managed in
`terraform/domains`. Tell the platform team. Tell the service owner if the certificate has
expired or is broken.

## Put up the maintenance page

1. In GitHub Actions, run the workflow **Set maintenance mode** with environment `production`
   and mode `enable`.
2. To take the page down, run it again with mode `disable`.

From a computer with cluster access, these commands do the same:

```sh
make production enable-maintenance CONFIRM_PRODUCTION=yes GITHUB_TOKEN=<token>
make production disable-maintenance CONFIRM_PRODUCTION=yes
```

`enable-maintenance` needs Docker, and a GitHub token with `write:packages`. The platform's
[maintenance page](https://github.com/DFE-Digital/teacher-services-cloud/blob/main/documentation/maintenance-page.md)
document says how to stop a deploy from taking the page down.

## Restore the database

Use one of these workflows. Put up the maintenance page before you restore to the live server or
recover a deleted server. The platform's
[disaster recovery](https://github.com/DFE-Digital/teacher-services-cloud/blob/main/documentation/disaster-recovery.md)
page says which one fits.

| Workflow | File | Use it when |
| --- | --- | --- |
| Backup database to Azure storage | `.github/workflows/backup-db.yml` | It runs each night. Run it by hand before a risky change. |
| Restore database from Azure storage | `.github/workflows/postgres-restore.yml` | You restore a backup file from Azure storage to the database of that environment. The default is today's backup. |
| Restore database from point in time to new database server | `.github/workflows/postgres-ptr.yml` | You need the data as it was at a set time. It restores to a new server and does not change the live one. |
| Recover deleted postgres database server | `.github/workflows/restore-deleted-postgres.yml` | The server was deleted. |

For production, each restore workflow needs `confirm-production` set to `true`.

## Replay dead-lettered messages

1. Correct the cause first. A replayed message that still fails becomes a dead letter again.
2. Open `/admin/queues/dlq`.
3. Open a message to see its queue and its reason. The payload is redacted unless the admin
   setting `Dlq:FullPayloadEnabled` is on.
4. Select **Redrive** on a row, or tick several rows and select **Redrive selected**. Confirm.
5. The message goes back on its queue with its attempt count at 0. Open `/admin/queues` to
   see it processed.

The audit log records each redrive and each purge.

## Set up and test the alerts

The five rule files in `docs/alerts/` are ElastAlert rules. Nobody has created them in Logit yet. To create
them you need access to the production Logit stack.

1. On 4 Dec 2026 the fields and indices were checked, read-only, in the production stack.
   `kubernetes.deployment.name`, `app.EventId.Name`, `app.RequestMethod`, `app.Queue`,
   `app.HealthCheckName` and `app.HealthStatus` are keyword fields, so they work for
   `query_key`. The status code is in `http.response.status_code`. On a review app, events 5001
   and 5002 were checked too: `app.Queue`, `app.MessageId` and `app.FailureType` are keyword
   fields, and `app.Attempt` and `app.Attempts` are numbers. The fields of event 5003
   (`app.Depth`, `app.DepthThreshold`, `app.SustainedMinutes`) are not in Logit until it is first
   logged. Check them then, and correct the files in a pull request if they differ.
2. Get a webhook address for the alert channel. Logit documents two destinations for Teams:
   [Microsoft Teams](https://logit.io/docs/log-management/alerting/destinations/ms-teams/) and
   [Microsoft Power Automate](https://logit.io/docs/log-management/alerting/destinations/ms-power-automate/).
   Use the one the channel supports. Put the address in the rule in Logit only.
3. In the production stack's alerting page, add a rule for each file. The add page asks only
   for a file name; the YAML box and the **Test only** button appear once the rule is created.
   Paste the file into the box, press **Test only**, then save it with **Apply Changes**.
4. Test each rule once.
   - **Web app errors** and **Worker not ready** read entries that may already exist. Set
     `num_events` to 1, see the message in the channel, then put the number back.
   - **Dead letters**, **Zendesk failures** and **Queue backlog** read events that exist only
     after a failure. Test them in an environment where you can make a failure, such as
     development. Copy the rule and change the deployment name to that environment's worker.
     Review apps and development log to the Test stack, so create the copy there. A review app
     is enough for the dead-letter rule: its E2E test of the dead-letter replay makes one
     message fail 5 times on `rules-engine`.
   - There, 5 failed tries of one message log `MessageProcessingFailed` 5 times and then
     `MessageDeadLettered`. For the Zendesk rule, set `num_events` to 5 for the test.
   - There, set the worker's `QueueBacklog__DepthThreshold` to 1 and `QueueBacklog__SustainedFor`
     low. Once the worker has restarted, keep 2 or more messages on one queue for that time plus
     2 sample intervals. An interval is `QueueBacklog__SampleInterval`, 1 minute by default. In
     that time the worker logs `QueueBacklogSustained`.
5. Ask the platform team to add the worker deployment to `alertable_apps` in the cluster
   configuration, with the receiver `TEAMS_WEBHOOK_CYPD`. Then a worker that restarts raises an
   alert, as the web app does.
6. Update the table in [Alerts](#alerts).

The numbers in the rules, and the worker's `QueueBacklog` settings, are starting values. Agree
them with the team.
