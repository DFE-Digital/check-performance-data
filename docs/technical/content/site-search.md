# Site search

How the site search finds and ranks CMS pages and content blocks. Search analytics (what the
service records about each search) is in [search-analytics.md](../analytics/search-analytics.md). The
editor's view of the search widget is in the CMS guide, [search.md](../../user-guides/cms/pages/search.md).

## What it searches

Search uses PostgreSQL full-text search. Each searchable row has a stored, generated `tsvector`
column, `SearchVector`, with a GIN index. The `'english'` configuration builds each vector.

| Row | Fields and weights | Configuration |
|---|---|---|
| `PageNode` | `Keywords` (A), `Title` (B), `Subtitle` (C) | `PageNodeConfiguration` |
| `PageNodeVersion` | `BodyPlainText` (D) | `PageNodeVersionConfiguration` |
| `ContentBlock` | `Keywords` (A), `ValuePlainText` (B) | `ContentBlockConfiguration` |

A page matches when its `PageNode` vector or its live version's vector matches. The rank is the
sum of the two `ts_rank` values, so a page with a title hit and a body hit ranks above a page with
only one of them. The repository also returns one rank for each field, for the search telemetry.

`BodyPlainText` is the text of the page's widgets with the tags removed. `PageNodeContentEditor`
writes it. [content-page-builder.md](content-page-builder.md) says which widgets add text.

## The flow of one search

1. `SiteSearchService.SearchAsync` (Application) trims the term and removes null characters. A
   term shorter than two characters (`MinTermLength`) returns no results. It does not throw.
2. `SearchScope` resolves the scope. A search widget can limit results to a subtree, or to chosen
   pages.
3. `SearchTermNormalizer.OrJoinWhitespace` joins plain words with `OR`, so one unknown word does not
   remove every result. A term that already uses a web-search operator (`OR`, `"phrase"`,
   `-word`) is not changed.
4. `PageNodeRepository` and `ContentBlockRepository` run the query with `websearch_to_tsquery`.
5. When a term with a hyphen finds nothing, the service searches again with spaces in place of the
   hyphens.
6. `SearchSnippet.BuildWindow` makes the snippet in C#. It HTML-encodes the text, then wraps the
   first match in `<mark>`. The views render it with `Html.Raw`. This is safe because `<mark>` is
   the only markup in the string. Do not add other markup to the snippet without encoding it.

The query also returns the rows that a filter removed (a page with `AppearInSearch` false, or a
page with no live version), with the reason. Search telemetry uses them. A deleted page, a folder
page and a page outside the scope are never returned.

## Rules that are easy to break

- **Write `EF.Functions.WebSearchToTsQuery("english", term)` inline at each call site.** Its
  `config` argument is `[NotParameterized]`. When you move the call into a local variable, EF
  cannot translate it, evaluates it on the client, and throws. The repeated calls in
  `PageNodeRepository` and `ContentBlockRepository` are on purpose. Do not refactor them.
- **`websearch_to_tsquery` never throws on user input.** It accepts empty strings, punctuation and
  unbalanced quotes. Do not change to `to_tsquery`, which raises syntax errors on such input.
- **Static assets are anonymous.** `RequestPipelineExtensions` calls
  `app.MapStaticAssets().AllowAnonymous()`. Without it, the fallback "signed-in user" policy sends
  `/css/site.css` to DfE Sign-in, and the sign-in and search pages show no styles.
- **The HTML sanitiser keeps GOV.UK attributes.** `HtmlRenderingService.CreateSanitizer()` adds
  `class`, `role`, `data-module`, a list of `aria-*` attributes and the media library's
  `data-media-*` attributes to the allow-list, because the default `HtmlSanitizer` removes them. Scripts, `on*` handlers and `javascript:` links are still removed.

## Stemming and stop words

The `'english'` configuration uses the Snowball English stemmer, the default English stop-word
list and a tokeniser that removes punctuation.

- **Stemming applies to the index and to the query.** `school`, `schools` and `schooling` all
  become `school`. `managing` finds a page that has only "management", because both become `manag`.
- **Stop words are removed.** Words such as `the`, `a`, `is` and `of` are not indexed or searched.
  A search for `the` alone has an empty query, so it finds nothing. The service does not show an
  error for it, because its length check runs before PostgreSQL.
- **A weight changes the rank only.** A title hit and a body hit both match. The title hit ranks
  higher.
- **There are no synonyms and no fuzzy match.** `pupil` does not find `student`, and `scool` does
  not find `school`. To add synonyms, make a custom text search configuration with
  `CREATE TEXT SEARCH CONFIGURATION` and use its name in place of `'english'`.

To see what PostgreSQL makes of a phrase, query the local database:

```sh
docker compose exec db psql -U postgres -d cypd -c \
  "SELECT to_tsvector('english', 'The schools were managed effectively');"
-- ⇒ 'effect':5 'manag':4 'school':2
```

The numbers are word positions.
