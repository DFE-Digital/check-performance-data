# Application alerts come from named log events and Logit rules

Date: 2026-12-03

Status: Accepted

## Context

Production had an uptime and certificate check (StatusCake) and the cluster's alerts for restarts,
CPU and memory. Nothing told the team when the application failed while the site stayed up
(issue #983, Service Standard point 14).

- The cluster's Prometheus has three fixed rules for each registered deployment. A service cannot
  add a rule of its own.
- The logs of both deployments already go to Logit, and Logit can run ElastAlert rules.
- The service has no Application Insights.

## Decision

- The application logs a **named event** for each condition an alert needs. Operational events
  are in the 5000s (`Application/Logging/OperationalLog`); security events are in the 4000s
  (`AccessRefusalLog`). The message of an event carries ids, queue names and counts. The entry of
  `MessageProcessingFailed` also carries the exception, as it did before it had a name. An
  exception can hold request data. The alert texts never include it.
- An alert is a **Logit rule** that matches a named event, the web request log or the framework's
  health check log. The rules are kept in `docs/alerts/`, and a person creates them in Logit.
- The alert text is fixed words and ids. It never includes the whole log entry.
- The worker decides when a queue has a backlog (`QueueBacklogMonitor`, settings in
  `QueueBacklog`), so that the rule in Logit only has to match one event.
- `docs/runbook.md` says what each alert means and what to do.

## Consequences

- An alert needs no new infrastructure and no new package.
- The rules are not applied by a deploy. A change to a rule file does nothing until a person
  changes the rule in Logit.
- If logs do not reach Logit, no application alert is raised. StatusCake and the cluster's alerts
  do not depend on Logit.
- A change to the name of an event, or to a property that a rule reads, breaks its alert. The
  tests pin the ids, the names and the property names of the three operational events. They pin
  the names and the property names of the health check entries. For the web request log, they pin
  `StatusCode` and `RequestMethod`, which the 5xx rule reads (Logit's pipeline moves `StatusCode` to
  `http.response.status_code`). No test pins `RequestPath` (`url.path` in Logit), which the runbook
  uses in a search.
