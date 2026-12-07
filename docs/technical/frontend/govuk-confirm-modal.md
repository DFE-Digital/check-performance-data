# GOV.UK confirm modal (`<govuk-confirm-modal>`)

A reusable, focus-trapped, GOV.UK Design System-styled confirmation dialog used for destructive actions in the admin and editor pages (for example, revert a version, clear logs, purge a dead letter). Replaces inline `confirm()` JavaScript dialogs.

API reference (attributes, DOM order, JS contract): see [`src/DfE.CheckPerformanceData.Web/TagHelpers/README.md`](../../../src/DfE.CheckPerformanceData.Web/TagHelpers/README.md). This document covers the design rationale and how to use it across the codebase.

## What it is

A Razor TagHelper that wraps a real HTML form in a native `<dialog>` element opened via `.showModal()`. The dialog body uses canonical GDS components throughout — heading phrased as a question, `govuk-warning-text` for the irreversible-action warning, link-style Cancel per GDS button-page guidance, and the red `govuk-button--warning` for the confirm action.

Rendered example (revert a content block version):

> **Are you sure you want to revert to version 3?**
>
> ⓘ Warning &nbsp; This will replace the current published content.
>
> [ **Yes, revert** ] &nbsp; Cancel

The trigger button lives in the parent view; the dialog markup lives inside the TagHelper invocation; the JS module (`wwwroot/js/confirm-modal.js`) auto-binds them via `[data-confirm-trigger]`.

## Why we built it

The official GOV.UK Design System ships **no** modal/dialog component. Its canonical destructive-action pattern is a server-rendered interruption page ("Are you sure you want to delete X? [Yes, delete] [Cancel]"). We deliberately diverge from this guidance — and **only** in the modal-vs-confirm-page choice. Inside the modal, the rendered markup conforms to canonical GDS patterns.

Three reasons drove the deviation:

1. **Audience is admin/editor only.** The destructive-confirm modal is reached only by signed-in admins and editors. School readers — the public service audience for GOV.UK Service Standard purposes — never see it.
2. **Bulk operations are common.** Reverting versions, purging dead letters and clearing staging sessions are often done many times in a row. A full-page interruption + redirect cycle for every confirmation slows that work and trains admins to click through interruption pages without reading them.
3. **In-page modal keeps context.** The modal surfaces the confirmation next to the originating row, letting the admin verify they clicked the right thing without losing place.

The deviation is logged for the GOV.UK Service Standard audit. Inner-markup conformance narrows the audit scrutiny target to the component-level decision, not the markup.

## Where it's used today

Every site is admin-only. Search for `<govuk-confirm-modal` under `Views/` to get the current list.

| View | Action | Confirm label |
|------|--------|---------------|
| `Views/ContentBlock/Versions.cshtml` | Revert a content block to an earlier version | `Yes, revert` |
| `Views/ContentPage/Edit.cshtml` | Change a page's URL | `Yes, change URL` |
| `Views/ContentStaging/Index.cshtml` | Clear every staging session | `Yes, clear everything` |
| `Views/AppLogs/Index.cshtml` | Clear the application logs | `Yes, clear all logs` |
| `Views/Admin/Search/Session.cshtml` | Delete one search session's data | `Yes, delete this session's data` |
| `Views/QueueAdmin/Dlq.cshtml` | Requeue or purge one dead letter, or the selected ones | `Yes, requeue`, `Yes, purge`, `Yes, requeue selected`, `Yes, purge selected` |

A regression-guard test (`tests/.../Web/TagHelpers/ConfirmSweepTests.cs`) checks that `ContentBlock/Versions.cshtml` uses the TagHelper and has no inline `confirm()`. Project-wide ripgrep for `onclick="return confirm(` should always return zero matches under `Views/`.

## When to use it

Adopt `<govuk-confirm-modal>` for any new destructive action behind admin authentication. The reusable contract is intentionally narrow — it expects:

- A trigger button somewhere in the parent view
- A real form action on the destination controller (the modal owns the form, not the trigger)
- An `@Html.AntiForgeryToken()` and any hidden inputs the action needs, passed as TagHelper child content
- A heading phrased as a question
- A one-sentence warning describing what the user is about to do irreversibly

If your action is **not** behind admin authentication — i.e. anonymous or low-privilege users can reach it — prefer the canonical GDS server-rendered confirm page instead. The deviation rationale only holds for admin-only audiences.

If your action is **not** destructive (a non-warning confirm), the TagHelper supports `destructive="false"` which omits the `govuk-warning-text` component and uses a standard primary button. This variant has no shipped callsite today but is wired in.

## Security considerations

| Concern | How it's handled |
|---------|------------------|
| XSS via TagHelper attribute output | Every string attribute (Title, WarningText, Body, ConfirmLabel, Id, FormAction, FormMethod) routes through `WebUtility.HtmlEncode` inside `GovukConfirmModalTagHelper.ProcessAsync`. Unit-test guard: `ProcessAsync_TitleAndBody_AreHtmlEncoded` — `Title="<evil>"` produces `&lt;evil&gt;` literally. |
| CSRF on the destructive POST | Modal owns the form. Always include `@Html.AntiForgeryToken()` as TagHelper child content. Destination controller actions carry `[ValidateAntiForgeryToken]`. |
| Open redirect via `form-action` | `form-action` is server-set in the parent Razor view from trusted model data — never user-influenced. The TagHelper does not validate `form-action`. Don't pass user input to it. |
| Clickjacking / cross-window overlay | App-level `X-Frame-Options` / `Content-Security-Policy` are the correct mitigation. Native `<dialog>` top-layer rendering doesn't change the picture. |

## Browser support

Native `<dialog>` + `.showModal()` + `::backdrop` is "Baseline Widely available" since March 2022 (Chrome 37+, Firefox 98+, Safari 15.4+). The component is admin-tooling-only — JavaScript is a hard requirement, no progressive enhancement fallback ships.

## How to test it

### Unit (TagHelper rendering, sweep guard)

```sh
cd check-performance-data
dotnet test tests/DfE.CheckPerformanceData.UnitTests \
  --filter "FullyQualifiedName~Web.TagHelpers"
```

Covers:

- `GovukConfirmModalTagHelperTests` — 7 `[Fact]`s pinning the rendered DOM contract, including XSS encoding
- `ConfirmSweepTests` — 6 `[Fact]`s guarding against re-introduction of inline `confirm()` and confirming each swept site invokes the TagHelper

### E2E (open / close / focus-trap / submit)

```sh
make test-e2e-fast
```

Native E2E suite. The 4 tests in `tests/.../E2ETests/Wiki/ConfirmModalContentBlockRevertTests.cs` cover the content block revert:

- The Revert button opens the dialog with the expected text
- The Cancel link closes the dialog and reverts nothing
- Confirm posts the form and restores the earlier value
- The current version shows no Revert button

### Manual

In a dev session:

```sh
docker compose --profile web --profile database --profile storage up -d
```

Then open `http://localhost:8080/admin/content-blocks`, open a block's version history (`/content-block/versions/{key}`), and click Revert on an earlier version. Tab cycling, Esc, backdrop, Cancel, and Confirm all work without reload.

## Files at a glance

| Path | Role |
|------|------|
| `src/.../Web/TagHelpers/GovukConfirmModalTagHelper.cs` | The TagHelper class — encoding, dialog markup, button-group composition |
| `src/.../Web/TagHelpers/README.md` | API reference (attributes, DOM order, ARIA contract, JS module dependency) |
| `src/.../Web/wwwroot/js/confirm-modal.js` | Trigger/cancel/backdrop/Tab-trap event wiring (auto-binds on DOMContentLoaded) |
| `src/.../Web/wwwroot/css/site.css` | Confirm-modal CSS block (dialog dimensions, `::backdrop` colour, button-group spacing, mobile clamp) |
| `src/.../Web/Views/_ViewImports.cshtml` | Registers the TagHelper assembly so `<govuk-confirm-modal>` resolves in any view |
| `src/.../Web/Views/Shared/_Layout.cshtml`, `_AdminLayout.cshtml` | Load `confirm-modal.js` with a deferred script tag |
| `tests/.../UnitTests/Web/TagHelpers/GovukConfirmModalTagHelperTests.cs` | TagHelper rendering + XSS-encoding regression tests |
| `tests/.../UnitTests/Web/TagHelpers/ConfirmSweepTests.cs` | Sweep regression guard (no inline `confirm()`, every swept site uses the TagHelper) |
| `tests/.../E2ETests/Wiki/ConfirmModalContentBlockRevertTests.cs` | Playwright tests of the content block revert modal |
