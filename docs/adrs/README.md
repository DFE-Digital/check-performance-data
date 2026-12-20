# Architecture decision records

An architecture decision record (ADR) records one significant decision: the context, the decision,
the options considered and the consequences. An ADR is a record of its date. The other documents in
`docs/` describe the code as it is now.

| ADR | Decision | Status |
|---|---|---|
| [0001](0001-use-of-pre-release-data.md) | Use of data in the checking process | Under review |
| [0002](0002-egress-reads-values-from-zendesk.md) | Egress reads its values from the Zendesk ticket | Accepted |
| [0003](0003-media-library-storage-and-serving.md) | Media library images are stored once and served through signed URLs | Accepted |
| [0004](0004-sample-data-for-chosen-schools-at-ingress.md) | Sample data for chosen schools is made at ingress | Accepted |
| [0005](0005-checking-exercises-inside-a-window.md) | A checking window holds checking exercises, each on its own dates | Accepted |
| [0006](0006-admin-users-sign-in-with-entra-id.md) | Admin users sign in with Entra ID, school users with DfE Sign-in | Proposed |
| [0007](0007-notification-outbox.md) | Email updates go out through a table-backed outbox that the worker drains | Accepted |

## Add an ADR

1. Copy the format of the newest ADR: title, `Date`, `Status`, then Context, Decision and
   Consequences.
2. Give it the next number.
3. Add a row to the table above.
4. To replace a decision, write a new ADR. Set the old ADR's status to "Superseded by" the new one.
