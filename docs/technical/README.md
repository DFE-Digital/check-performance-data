# Technical documentation

Detailed documents for developers. They explain how the service works and why it works that way.
Rules for coding agents and contributors are in [AGENTS.md](../../AGENTS.md).

New to the service? Start with the [solution overview](architecture/solution-overview.md). It is a
tour of the whole solution, and links to the detail.

## Folders

| Folder | What it holds |
|---|---|
| `architecture/` | The solution overview and the C4 diagrams |
| `domain/` | The domain model, blob storage, exercises, releases and extensions |
| `journeys/` | The school journeys, the question flow format and the rules engine |
| `admin/` | Admin features: dashboard, audit log and data egress |
| `content/` | The CMS: page builder, media library, search, guidance pages and content staging |
| `analytics/` | BigQuery events and search analytics |
| `frontend/` | Accessibility and shared page components |
| `security/` | Dependabot, the SBOM, the ZAP scan and TLS cipher suites |
| `testing/` | The end-to-end suite and manual test guides |
| `local-development/` | Running the service on your machine |
| `samples/` | Sample supplier files and schemas |

## architecture/

| Document | What it covers |
|---|---|
| [solution-overview.md](architecture/solution-overview.md) | A tour of the whole solution: projects, journeys, queue, rules engine, admin, data, hosting, tests and known gaps. Start here if you are new. |
| [c4-container.md](architecture/c4-container.md) | C4 level 2: the containers, and which ones exist today |

The Lucidchart sources of the diagrams are `architecture/HLD.json` and `architecture/CYPMD Solution Design Diagram.json`. The decisions behind the design are in the [architecture decision records](../adrs/README.md).

## domain/

| Document | What it covers |
|---|---|
| [domain-model.md](domain/domain-model.md) | Entities, features and Application services |
| [blob-storage.md](domain/blob-storage.md) | Where pupil, results and exercise files live in blob storage |
| [checking-exercise-releases.md](domain/checking-exercise-releases.md) | Releases: how new supplier files replace an exercise's data and keep the old data |
| [exercise-extensions.md](domain/exercise-extensions.md) | Extra time on an exercise for named schools |
| [exercise-close-and-hand-over.md](domain/exercise-close-and-hand-over.md) | How an exercise closes, early close, and the automatic hand-over to Zendesk |

## journeys/

| Document | What it covers |
|---|---|
| [request-journey.md](journeys/request-journey.md) | A change request from start to submission, drafts, and the blobs it writes |
| [question-flows.md](journeys/question-flows.md) | The JSON format of the question flow files |
| [journey-rules.md](journeys/journey-rules.md) | How rules show or hide options, pages and questions |
| [journey-config-first.md](journeys/journey-config-first.md) | Journeys as configuration: the patterns that keep page and question ids out of code |
| [question-flow-deployment.md](journeys/question-flow-deployment.md) | How question flow files reach an environment |
| [add-pupil-journey.md](journeys/add-pupil-journey.md) | The Add a pupil journey |
| [ks2-journeys.md](journeys/ks2-journeys.md) | The decisions and assumptions behind the KS2 journeys |
| [results-enquiry.md](journeys/results-enquiry.md) | The results enquiry journeys |
| [contact-us.md](journeys/contact-us.md) | The Contact us form and its Zendesk tickets |
| [rules-engine.md](journeys/rules-engine.md) | How the rules engine decides a request, and how it becomes a Zendesk ticket |

## admin/

| Document | What it covers |
|---|---|
| [admin-dashboard.md](admin/admin-dashboard.md) | The admin dashboard: engagement and amendment figures |
| [audit-log.md](admin/audit-log.md) | What the audit log records, and the admin page that shows it |
| [data-egress.md](admin/data-egress.md) | Sending approved Add and Remove requests to LDS |

## content/

| Document | What it covers |
|---|---|
| [content-page-builder.md](content/content-page-builder.md) | The CMS page tree, widgets, versions and publishing |
| [media-library.md](content/media-library.md) | The images that pages use: storage, upload, use and serving |
| [site-search.md](content/site-search.md) | How site search finds and ranks pages and content blocks |
| [guidance-and-content-staging.md](content/guidance-and-content-staging.md) | Guidance pages, and CMS export and import between environments |

## analytics/

| Document | What it covers |
|---|---|
| [bigquery-analytics.md](analytics/bigquery-analytics.md) | The events the service sends to BigQuery |
| [search-analytics.md](analytics/search-analytics.md) | What the service records about each search, and the admin dashboard |

## frontend/

| Document | What it covers |
|---|---|
| [accessibility.md](frontend/accessibility.md) | The accessibility rules for views, and the defects already fixed |
| [govuk-confirm-modal.md](frontend/govuk-confirm-modal.md) | The confirmation dialog for destructive admin actions |

## security/

| Document | What it covers |
|---|---|
| [dependabot.md](security/dependabot.md) | Dependency alerts and update pull requests, and how images are pinned |
| [sbom.md](security/sbom.md) | The software bill of materials for each image |
| [tls-cipher-suites.md](security/tls-cipher-suites.md) | Where TLS ends, and the check for CBC cipher suites |
| [zap-baseline.md](security/zap-baseline.md) | The OWASP ZAP scan of each review app |

## testing/

| Document | What it covers |
|---|---|
| [E2E-Playwright.md](testing/E2E-Playwright.md) | The Playwright end-to-end suite: how it runs, what it covers, test data and auth |
| [E2E-Robustness.md](testing/E2E-Robustness.md) | Why the end-to-end suite is built the way it is: the fixes for flaky and slow tests |
| [testing-late-results-2.md](testing/testing-late-results-2.md) | Manual test guide: add the second late results file |
| [testing-revised-results.md](testing/testing-revised-results.md) | Manual test guide: add the revised results files |

## local-development/

| Document | What it covers |
|---|---|
| [dev-seed-data.md](local-development/dev-seed-data.md) | What the dev seeders create, and in what order |
| [mockoon.md](local-development/mockoon.md) | A mock DfE Sign-in for `dotnet run` and Docker |
| [dsi.json](local-development/dsi.json) | The Mockoon environment file for `dotnet run` |
| [dsi-docker.json](local-development/dsi-docker.json) | The Mockoon environment file for Docker |
| [zendesk.md](local-development/zendesk.md) | The fake and the real Zendesk client on your machine |
| [notify-configuration.md](local-development/notify-configuration.md) | The GOV.UK Notify settings for each environment, the fake Notify client on your machine, and summary email repairs by hand |

## samples/

| Document | What it covers |
|---|---|
| [README.md](samples/data-share-favourites/README.md) | A sample data share (pupil favourites): a supplier file and its schema, for demos |

## Add a document

1. Put it in the folder for its subject. Only this `README.md` goes in the root of `docs/technical/`.
2. Add a row to that folder's table above. For a new folder, add a row to the Folders table and a section.
3. Write it in Simplified Technical English (see [AGENTS.md](../../AGENTS.md#writing-style)).
