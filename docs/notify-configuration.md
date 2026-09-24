# GOV.UK Notify configuration

The service sends email through [GOV.UK Notify](https://www.notifications.service.gov.uk/). This
page covers how an environment chooses which Notify identity to use, what each setting means, and
how to add a new one.

## How the app chooses

`Notify:UseFake` (default `true`) selects between two implementations of the email client:

- **The console fake** — never contacts Notify. It logs a summary (recipient domain only, template
  id) at Information level with an `[Notify:Fake]` prefix, and logs the personalisation values
  themselves — confirmation tokens, unsubscribe links, rendered subject/body — at Debug, so a
  confirmation or unsubscribe link can still be followed locally without those values shipping at
  a deployed environment's default log level. Every notification feature works against it:
  subscribing, confirming a mailing-list signup, publish-and-notify, the outbox drain. This is the
  default everywhere a real Notify identity has not been configured, and a hosted service logs a
  warning naming the fake as the host starts. (The six existing transactional journey emails use a
  separate fake, `DevConsoleNotifyService`, which logs the full recipient address rather than the
  domain only — its emails carry no confirmation tokens or unsubscribe links.)
- **The real client** — sends through Notify using the API key and template configured for the
  environment.

The notification admin screens show which of the two is in use, and tag the fake clearly, so
nobody mistakes a logged send for a delivered one.

## Settings

| Setting | Where it lives | Required on the real path |
|---|---|---|
| `Notify:UseFake` | ConfigMap per environment; `${NOTIFY_USEFAKE}` locally | No — defaults to `true` |
| `Notify:ApiKey` | Key Vault → Secret per environment; `${NOTIFY_API_KEY}` locally | Yes |
| `Notify:GenericEmailTemplateId` | `terraform/application/config/<env>.yml`; `${NOTIFY_GENERIC_EMAIL_TEMPLATE_ID}` locally | Yes — startup fails if missing or not a valid GOV.UK Notify template id |
| `Notify:ReplyToId` | `terraform/application/config/<env>.yml`; `${NOTIFY_REPLY_TO_ID}` locally | No — blank means the service's default reply-to applies |
| `Notify:ServiceLabel` | `terraform/application/config/<env>.yml`; `${NOTIFY_SERVICE_LABEL}` locally | No — a missing label falls back to a generic display value, never to a startup failure |

`Notify:ReplyToId` is used only by the module's own mail (subscription confirmations, page-change
notices) — it does not change the handful of existing transactional emails elsewhere in the
service. `Notify:ServiceLabel` is display-only: it is never passed to Notify or read by any mail,
only shown on the notification admin screens so an operator can tell which Notify service is
configured.

## Test-send recipient hashing

Sending a test of an email template to a typed address is audited by a keyed hash of that address,
never the address itself. The key lives in `NotificationAbuse:RecipientHashKey`:

| Setting | Where it lives | Required on the real path |
|---|---|---|
| `NotificationAbuse:RecipientHashKey` | Key Vault → Secret per environment | Yes, in every deployed environment, including DEV |

Without a configured key, sending a test to a typed address is refused — "send to me" is unaffected,
because the acting administrator's own account already identifies that recipient. A committed
fallback key exists only for a local development host running with `Dev:ToolsEnabled` set; it is
never used in any deployed environment, DEV included, so DEV needs its own real key like every other
environment.

## The generic template

GOV.UK Notify has no API for creating or editing templates, so the one template this module sends
through has to be created by hand in each Notify service that will send real mail. Give it exactly
two placeholders:

- Subject: `((subject))`
- Body: `((body))`

Nothing else — every word an administrator writes travels through those two placeholders. Copy the
template's id into `Notify:GenericEmailTemplateId` for that environment.

## Adding an identity is configuration, never code

A new Notify identity — a new Notify service, or a new API key on an existing one — is added purely
through configuration:

1. Create the key in that Notify service and put it in the environment's Key Vault.
2. Create the generic template in that service (see above) and note its id.
3. Set `Notify__GenericEmailTemplateId`, `Notify__ReplyToId` (optional) and `Notify__ServiceLabel` in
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

Neither uses the shared production or pre-production allowance. Set `NOTIFY_USEFAKE=false` and the
four `NOTIFY_*` values in `.env` (see `.env.example`) to opt in.
