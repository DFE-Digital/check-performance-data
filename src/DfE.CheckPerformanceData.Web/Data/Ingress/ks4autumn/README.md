# KS4 Autumn schemas

This folder holds the KS4 Autumn supplier (LDS) schemas, named `{name}_schema.json`. Each one transcribes a tab of the LDS Data Spec workbook. It holds no CSVs: the dev seed (`SeedKs4AutumnSamples`) generates the sample files.

| Schema | Spec tab | Exercise and slot |
|---|---|---|
| `pupils_schema.json` | KS4 Pupil Autumn Data (Restruc) | Pupil data checking, `pupils` |
| `results_schema.json` | KS4 Results Data (Restructured) | Results enquiry, `KS4_MAIN` |
| `results-late_schema.json` | KS4&1618 Late Results (KS4 names) | Results enquiry, `KS4_LR1` |
| `summary_schema.json` | KS4 Summary Data report | "Summary" data share, `summary` |

The schemas read the spec as the other supplier schemas do (see `../post16/README.md`):

- The **field reference** is the CSV header. Ingress matches headers to property names with case, so a property has the spec's own spelling: `Sex`, not `SEX`. The read models are not case-sensitive.
- The **column heading** is the heading of the CSV a school downloads (`x-csv.heading`), in the spec's column order (`x-csv.columns`).
- **Lengths and SQL types** were written for SQL tables. The schemas set no `maxLength`, because one long value would stop the whole ingress run.
- A field the spec marks **removed (2026)** (the EBacc fields) has no column and is left out. The LDS ingress file has every field. `MATCHREF` is not in the school's download, so it has an empty `x-csv.columns`.

## Pupils

`P_INCL` decides inclusion through `x-ingress.inclusion`. The included codes are the spec's annex: 401, 403, 414, 421 and 431. The descriptions also name the not-included codes, which add 411, 412, 425 and 427 to the KS4 June list. The words for 411 and 427 come from the 2026 KS4 Autumn amendment rules (#750).

`x-ingress.includable` names the codes a school may ask to include (#750): 402, 404, 407, 408, 410, 411, 412, 413, 422, 425, 427 and 430. A pupil with another code does not show in the Include journey. The rules engine's `Inclusion` outcome decides each code: auto accept, auto reject or scrutiny. `P_INCL_DESC` has no field reference in the spec; the name is the one the KS4 June file uses.

The spec gives dates (`DOB`, `ENTRYDAT`) as DD/MM/YYYY. The schema sets no date pattern, so YYYY-MM-DD is also read. The page shows both as DD/MM/YYYY.

## Results

`results_schema.json` adds the values the enquiry journey reads, which are not CSV columns. `x-ingress.source` fills them from the supplier's columns: `QAN` from `GNUMBER`, `QUAL_NAME` from `QUALIFICATION_DESCRIPTION`, `SYLLABUS` from `BRDSUBNO` and `SESSION` from `SEASON_AND_YEAR`. The slot stamps `SOURCE`. The `ACADEMIC` heading is spelt "qualifcation", as in the spec.

## Summary

The fields are the state schools summary CSV, in its order, with `LAESTAB` first. The summary CSVs for independent schools, FE colleges and non-maintained special schools are subsets, and each field's description names the summary CSVs it is in (`x-summary-csv`). The label schools see is the spec's "Summary Report CE website description". Values are strings, because a suppressed value is sent as `NA` or `+`.

The summary tab shows the fields in groups. Each group is a "Summary Report Heading" from the spec, in the spec's order (`x-display.groups`). Each field names its group in `x-display.group`. `LAESTAB` has no group, so it shows above the first heading.
