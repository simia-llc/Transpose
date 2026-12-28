# Using Transpose

Transpose is shared infrastructure: **one installed Transpose library, called by contract**. Apps don't copy or pin the library; `op: "version"` reports the release (`version`, e.g. `1.0.0`) and which build is installed. The browser modules (`quill/`, `ubaq-builder/`) are different: apps pin them by commit as a package dependency. How an app calls it (a library reference or REST) is the app's choice. The library comes with Inlay: Simia Setup installs and publishes it together with Inlay, so an app can count on it wherever Inlay is installed and checks the build with `op: "version"`. Installing it by hand is in the README, "Building and installing the Epicor library".

## The service

The library `Transpose` has four service Functions (and `GetTranspose`, `SelfTest` and the internal `BaqDocument`):

| Function | For | Inputs → outputs |
|---|---|---|
| `Request` | **Apps.** Every operation, with the three contracts below. Its `Notes` are `transpose.convert.v1`. | `iRequest` (JSON) → `oResponse` (JSON) |
| `Convert` | People and tools that read a signature (Browser, REST help). Converts a query. Saves nothing. | `iFrom`, `iTo`, `iQuery`, `iOptions` → `oQuery`, `oWarnings`, `oErrorCode`, `oErrorMessage` |
| `SaveBaq` | The same. Saves a query as a BAQ. | `iFrom`, `iQuery`, `iBaqId`, `iDescription`, `iOwnerMark`, `iOverwrite`, `iOptions` → `oReplaced`, `oWarnings`, `oErrorCode`, `oErrorMessage` |
| `RunBaq` | The same. Runs a query with the BAQ engine, unsaved. | `iFrom`, `iQuery`, `iMaxRows`, `iOptions` → `oRows` (a DataSet), `oTruncated`, `oWarnings`, `oErrorCode`, `oErrorMessage` |

An Inlay app declares one dependency: library `Transpose`, function `Request`, contract `transpose.convert.v1` (Inlay binds it only when the Function's `Notes` equal the declared contract). The three contracts below are the shapes of its requests and results, one per kind of request:

| Contract | Requests | What it does |
|---|---|---|
| `transpose.convert.v1` | every `op` below except the next two | Reads, writes and converts queries. Saves nothing. |
| `transpose.savebaq.v1` | `op: "savebaq"` | Converts a query to BAQ Designer's tables and saves it as a BAQ. |
| `transpose.runbaq.v1` | `op: "runbaq"` | Converts a query to a BAQ and runs it with the Epicor BAQ engine, unsaved. |

All four run **as the caller**:
- The **live catalog** is the Epicor EF model, seen from the caller's company and user (`epicor/catalog.cs`). Callers never send metadata.
- BAQs load and save through BAQ Designer, so its security applies.

### Who can do what

Any Kinetic user can call a published Function over REST; Transpose doesn't check who the caller is. It doesn't need to: it gives a caller nothing their own Epicor security doesn't already allow. Every Function reaches Epicor only through these calls, as the caller, the same ones the caller could make over REST themselves:

| Function | What it reaches in Epicor | The gate |
|---|---|---|
| `Convert`, `Request` (convert) | The EF model's metadata: table, column and key names and types. No rows. | None beyond being signed in. The metadata is what the data dictionary shows. |
| `SaveBaq`, `Request` (savebaq) | `BAQDesigner` (`ValidateQueryID`, `GetByID`, `Update`, `DeleteByID`) | BAQ Designer's own rules, run as the caller. `ownerMark` is a courtesy, not a gate. |
| `RunBaq`, `Request` (runbaq) | `DynamicQuery` (`GetQueryExecutionParameters`, `Execute`), unsaved | The BAQ engine's rules, run as the caller: their companies, table and field security. |
| `BaqDocument`, `Request` (`from: "baq"`) | `BAQDesigner.GetByID` | BAQ Designer's: a BAQ the caller can't open is `R-BAQ-NOTFOUND`. |
| `SelfTest`, `GetTranspose` | Nothing: built-in conversions over catalogs in the request. | None needed. |

Nothing runs SQL or LINQ itself, reads or writes rows through the EF context, calls another Function or library, or acts as another user. Transpose's test suite checks the shipped code keeps to that. A site that wants to stop some users saving or running BAQs restricts `Ice.BO.BAQDesigner` and `Ice.BO.DynamicQuery` for them, as it would without Transpose. Whether Epicor applies method security to a call made from inside a Function, as it does to the same call over REST, hasn't been tested.

**v1 is settled.** `v1` stays compatible: the request
fields, `to: "baq-designer"`, the result and refusal shapes, and BAQ Designer's column names. New options, fields, tables,
features and codes may be added. Anything that removes or renames is `v2`, installed next to it.

How the library is laid out: `GetTranspose` compiles the core once; the other functions take it from its carrier
(`epicor/link.cs`) and add only their Epicor parts, so the library stays small and the core is compiled once.

## Requests

`Request` takes one JSON request and gives one JSON result. Requests are `{ "op": "…", … }`. The result is `{ "output": …, "warnings": [ { code, message } ] }`, plus `"repairs"` where the BAQ writer made any. A refusal is `{ "error": { "code": "R-…", "message": "…", "span": { line, col, length }, "kind": "service" | "input" }, "warnings": [ … ] }`: the warnings found before the refusal, often none.
A warning is `{ code, message }`, sometimes with a `span`.
- **`kind: "service"`**: this Transpose can't serve the request (`R-JSON`, `R-MODEL`, `R-CATALOG`, `R-HOST`,
  `R-UNKNOWNOPTION`, `INTERNAL`). An app may fall back to something else.
- **`kind: "input"`**: the input can't be converted faithfully (an unknown column, an unsupported construct, …). An app shows
  the message. Codes stay as they are; `kind` only classifies them.

| op | Request | Output |
|---|---|---|
| `convert` | `from`: `sql` \| `linq` \| `baq` \| `model`; `to`: `sql` \| `linq` \| `baq` \| `baq-designer` \| `model`; `input` (text, a model, BAQ tables, or `id` for a BAQ by ID); `options` | The written query |
| `readSql` / `readLinq` | `sql` / `linq`, `options` (`parameters` for LINQ) | The query model |
| `writeSql` / `writeLinq` / `writeBaq` | `model`, `options` | SQL text / `{ code, parameters, columns, notes }` / the neutral BAQ model |
| `readBaq` / `renderBaq` / `baqDocument` | `baq` (the neutral model or BAQ Designer's tables) or `id` | The model / the SQL Epicor runs / BAQ Designer's tables |
| `liftLiterals`, `validate`, `canonical`, `bind`, … | `model` | As in [MODEL](MODEL.md) |
| `lookup` | `kind`, `args` (docs/CATALOG.md) | The catalog's answer, e.g. `columns` of `Erp.Part` |
| `savebaq` / `runbaq` | as `convert` (`from`, `input`, `options`), without `to` | See "savebaq" and "runbaq" below |
| `version` | | `{ version, contract, api: "transpose.convert.v1", model, features, build }`. `build` is `{ commit, dirty, efxjSha256 }`: the commit the installed library was built from, whether its inputs had uncommitted changes, and the SHA-256 of the library built without the stamp (a rebuild of the same commit gives the same hash). The library's Description ends with the same, shortened. `features` are plain strings, only ever added to: `convert:<from>><to>` for every pair, `op:<op>` for the other operations, `error.kind`, and in Epicor the library's own `savebaq`, `runbaq`, `runbaq:rowLimit`, `runbaq:tables`, `baqdocument`. Gate on them instead of trying a call. |

**`to: "baq-designer"`** returns BAQ Designer's tables as JSON: `DynamicQueryDesigner`, `QuerySubQueryDesigner`, `QueryTableDesigner`, …, ready to open as a new, unsaved query. Options: `queryId`, `description`, plus the BAQ writer's own (`topLevelName`, `distinctFrom`, which defaults to `rewrite` because BAQ Designer caps an operation at 8 characters, `strict`, …).
- The header, parameter, control and execute-setting rows start from BAQ Designer's own `GetNew*` rows.
- The mapping lives once, in `src/baq/designer.cs`.

## savebaq

`{ "op": "savebaq", "from": …, "input": …, "options": { … } }`: the request is `convert`'s (`from`, `input`), with these `options`:
- `queryId`
- `description`
- `overwrite` (default false)
- `ownerMark`: what the Comment of a BAQ this app made starts with, e.g. `Created by Fetch`
- `comment`: defaults to `<ownerMark> for <user> on <time>.`
- `shared` (default true)
- the BAQ writer's options

The rules:
- **Who:** anyone BAQ Designer's security lets. That is the only real gate: savebaq runs BAQ Designer as the caller.
- **Which IDs:** a letter first; letters, digits, `_` or `-`; not ending in `_` or `-`; at most 30 characters (`R-BAQ-ID`; BAQ Designer's QueryID column is 30 characters wide). Any new ID. An existing BAQ is refused (`R-BAQ-EXISTS`) unless its Comment starts with `ownerMark`. Then it needs `overwrite: true`; without it the answer is `R-BAQ-OWNED`, which an app shows as "Replace it?". A system or global BAQ is never replaced (`R-BAQ-SYSTEM`).
- **`ownerMark` is a courtesy, not security.** It stops an app replacing a BAQ it didn't make by mistake. The caller chooses the mark, so anyone who can call Transpose can name any mark; use a distinctive one (`Created by Fetch`, not `C`).
- **Replacing:** the new version is saved under a scratch ID first, and the scratch deleted again (a scratch that won't delete is reported as warning `W-BAQ-SCRATCH`), so a version BAQ Designer refuses leaves the old BAQ untouched. Then the old BAQ is deleted and the new one saved. There is no transaction around BAQ Designer: if the new one still fails to save, the old one's tables (kept in memory) are saved back, and the `R-BAQ-SAVE` message says whether that worked. The replacement keeps the old BAQ's security code when the new tables don't set one.
- **The result:** `{ "output": { "queryId", "replaced" }, "repairs", "warnings" }`.
- **Errors** carry Convert's warnings (not an empty list). `kind` is `input` for the refusals above and for BAQ Designer refusing the query, `service` for bad JSON or a server failure.

## runbaq

`{ "op": "runbaq", "from": …, "input": …, "options": { … } }`: the request is `convert`'s (`from`, `input`, `options`), plus:
- `options.parameters`: `{ "Part": "ABC" }`, the values as text (a missing one is empty).
- `options.rowLimit`: at most that many rows, for a cheap preview. The top-level subquery's TOP becomes `rowLimit + 1`
  (unless it has a smaller TOP or a TOP PERCENT), and `truncated` says whether there were more. A query with OFFSET/FETCH
  or a set operation (UNION, EXCEPT, INTERSECT) gets no TOP (SQL Server refuses TOP with OFFSET, and a TOP would limit one
  branch only): its rows are all read, then trimmed to the limit.
- **No `rowLimit` means no limit:** every row the query returns comes back in one reply. Send one whenever the result
  might be large.
- The query becomes BAQ Designer's tables (the same mapping as savebaq), copied into DynamicQuery's own tableset, and runs with
  `DynamicQuery.Execute`. Nothing is saved.
- BAQ security and the BAQ's company filter apply. SQL's NULLs come back as NULL: EF's model can turn a NULL in a column it
  calls non-nullable into 0, and the BAQ engine doesn't.
- The result: `{ "output": { "columns": [ { name, type } ], "rows": [ [ … ] ], "truncated", "tables" }, "repairs", "warnings" }`.
  `tables` are the BAQ Designer tables it ran (Convert's `to: "baq-designer"` output, without the row limit), so an app can
  open exactly what it previewed. `repairs` and `warnings` are Convert's. The columns are the
  BAQ's (`Part_PartNum`, `Calculated_Total`), in the query's order, and may end with the engine's own (`RowIdent`, …). Values:
  NULL as null, a date as `yyyy-MM-dd` (or with its time), a GUID as text, bytes as base64.
- `R-BAQ-RUN` when the engine refuses it, with its message (`kind: "input"`), or fails (`kind: "service"`). Errors carry
  Convert's warnings.

## The typed Functions

`Convert`, `SaveBaq` and `RunBaq` do what `convert`, `savebaq` and `runbaq` do, with plain inputs and outputs that read well in Browser and the REST help. Apps use `Request`, which gives the whole result.

The inputs:
- `iFrom`: `sql`, `linq`, `baq` or `model`. `iTo` (Convert only): `sql`, `linq`, `baq`, `baq-designer` or `model`.
- `iQuery`: the query. From `model` it is the model's JSON. From `baq` it is BAQ Designer's tables or the neutral BAQ model as JSON when it starts with `{`, and a BAQ ID otherwise.
- `iOptions`: the request's `options` as a JSON object, or empty. Anything not covered by the other inputs goes here, such as `paramTypes`, or RunBaq's `parameters`.
- SaveBaq: `iBaqId`, `iDescription`, `iOwnerMark` and `iOverwrite` are savebaq's `queryId`, `description`, `ownerMark` and `overwrite`. They win over the same names in `iOptions`. An empty description or owner mark is left out.
- RunBaq: `iMaxRows` is runbaq's `rowLimit`; 0 means every row.

The outputs:
- `oQuery` (Convert): the converted query as text. LINQ is its code, after its prelude when it has one. A model or BAQ Designer's tables come back as indented JSON. For LINQ's parameters and columns, or a write's parts, use `Request`.
- `oReplaced` (SaveBaq): whether an existing BAQ was replaced.
- `oRows` (RunBaq): a DataSet with one table, `Results`, as the BAQ engine returned it, cut to `iMaxRows`. `oTruncated` says whether there were more.
- `oWarnings`: one line each. A warning is `code: message`, a BAQ writer repair is `Repaired: …`, a LINQ note is `Note: …`.
- `oErrorCode` and `oErrorMessage`: the refusal's code and message, empty when it worked. On a refusal `oQuery` is empty and `oRows` has no table. `iOptions` that isn't a JSON object is refused with `R-JSON`.
