---
name: transpose
description: Convert, save, run, explain or install queries with Transpose, the query conversion library for Epicor Kinetic (SQL, LINQ and BAQs in every direction). Use when calling its Request, Convert, SaveBaq or RunBaq Functions, reading its refusals, gating on its features, installing its Epicor Function library, or embedding its browser modules (the Quill query editor and the UBAQ Builder). Not for BAQ work that doesn't go through Transpose.
---

# Transpose

Transpose converts a query from one form to another: SQL, LINQ and Epicor BAQs, in every direction. Anything it can't convert faithfully is **refused with a reason**, never translated wrongly. Treat a refusal as an answer: show its message, don't work around it.

## Version and maintenance

This skill matches **Transpose 1.0.0** (`version` in `package.json`) and is licensed under **Apache-2.0**, as in `LICENSE`. It ships in the same repository as the library, under `skills/transpose/`, and its version is checked against `package.json` before every release; update this skill with every release that changes a contract, an option or a workflow below. An installed library can be another build: `op: "version"` is authoritative for that installation.

## Orient once

Find the user's Transpose checkout (it has `src/`, `epicor/`, `docs/` and `skills/transpose/`). With only an installed library, use `op: "version"` and the matching public docs; ask for the docs rather than guessing a request shape. Read only what the task needs:

| Need | Read |
|---|---|
| Call the library (requests, results, refusals) | `docs/USING.md` |
| What a refusal code means | `docs/REFUSALS.md` |
| The query model a request carries | `docs/MODEL.md`, `docs/model.schema.json` |
| Catalog lookups and what "the live catalog" is | `docs/CATALOG.md` |
| SQL functions and their LINQ forms | `docs/FUNCTIONS.md` |
| Where LINQ and SQL can differ (NULLs, collation, rounding) | `docs/SEMANTICS.md` |
| One language's reader or writer | `docs/languages/SQL.md`, `LINQ.md`, `BAQ.md` |
| Install the Epicor library | `README.md`, "Installing the Epicor library" |
| The browser query editor | `quill/README.md` |
| Build an updatable BAQ from a Function or a JSON store | `ubaq-builder/README.md` |

## The service

One installed library, `Transpose`, serves every app by contract. Apps don't copy it.

- **`Request`** is the app API: JSON in (`iRequest`), JSON out (`oResponse`), every operation. Its `Notes` are `transpose.convert.v1`, the one contract an Inlay app declares for it. Its requests come in three contracts:

  | Contract | Requests | What it does |
  |---|---|---|
  | `transpose.convert.v1` | every `op` except the next two | Reads, writes and converts. Saves nothing. |
  | `transpose.savebaq.v1` | `op: "savebaq"` | Converts a query to BAQ Designer's tables and saves it as a BAQ. |
  | `transpose.runbaq.v1` | `op: "runbaq"` | Converts a query to a BAQ and runs it with the BAQ engine, unsaved. |

- **`Convert`, `SaveBaq` and `RunBaq`** do the same with plain inputs and outputs (`iFrom`, `iTo`, `iQuery`, `iOptions`, …; `oQuery`, `oWarnings`, `oErrorCode`, `oErrorMessage`; RunBaq's rows as a DataSet). Use them for a one-off call through REST or Browser; an app that needs the whole result uses `Request`. Their inputs and outputs are in `docs/USING.md`, "The typed Functions".

All four run **as the caller**. The catalog is the Epicor data model seen from the caller's company and user, so a request never sends table or column metadata. BAQ Designer's security applies to saves and runs.

Call them through the user's own authenticated Function client: a library reference from another Epicor Function, the Epicor REST route for Functions, or an Inlay app's bindings. Never invent a host, a credential, a company or a library name.

### Requests and results

- A request to `Request` is `{ "op": "…", … }`. The usual one is `{ "op": "convert", "from": "sql", "to": "linq", "input": "SELECT …", "options": { } }`. `from` is `sql`, `linq`, `baq` or `model`; `to` adds `baq-designer`. `savebaq` and `runbaq` take `from`, `input` and `options` the same way.
- A result is `{ "output": …, "warnings": [ { code, message } ] }`, plus `repairs` when the BAQ writer changed something.
- A refusal is `{ "error": { code, message, span, kind }, "warnings": [ … ] }`.
  - `kind: "input"`: the query can't be converted faithfully. Show the message; the user changes the query.
  - `kind: "service"`: this installation can't serve the request (bad JSON, no catalog, an unknown option, an internal fault). An app may fall back to something else.
- **Gate on features, not on trial calls.** `op: "version"` returns `{ version, contract, api, model, features, build }`; `version` is the Transpose release (`1.0.0`). `features` only ever grows: `convert:<from>><to>`, `op:<op>`, `error.kind`, and in Epicor `savebaq`, `runbaq`, `runbaq:rowLimit`, `runbaq:tables`, `baqdocument`. `build.commit` says which source the installed library came from.

### savebaq rules (and SaveBaq's)

- The ID starts with a letter, uses letters, digits, `_` or `-`, doesn't end in `_` or `-`, and is at most 30 characters.
- An existing BAQ is replaced only when its Comment starts with the caller's `ownerMark` **and** the request says `overwrite: true` (otherwise `R-BAQ-OWNED`; an app asks "Replace it?"). A BAQ it didn't make is `R-BAQ-EXISTS`; a system BAQ is never replaced (`R-BAQ-SYSTEM`).
- `ownerMark` is a courtesy against accidents, not security. Use a distinctive one (`Created by MyApp`).
- A replacement is saved under a scratch ID first, so a version BAQ Designer refuses leaves the old BAQ untouched.
- **A save whose outcome is unknown** (a timeout, a dropped connection) is not retried blindly: read the BAQ back by ID first and compare.

### runbaq rules (and RunBaq's)

- Send `options.rowLimit` (RunBaq: `iMaxRows`) whenever the result might be large. **No `rowLimit` means every row**, in one reply. `truncated` says whether there were more.
- Parameters are text: `options.parameters: { "Part": "ABC" }`.
- The result has the BAQ's own column names (`Part_PartNum`), NULLs as null, dates as `yyyy-MM-dd`, and `tables`: the BAQ Designer tables it ran, so an app can open exactly what it previewed.
- The BAQ company filter applies, and it also returns blank-Company rows of shared system tables. That is Epicor behavior, not a Transpose fault.

## LINQ: what to expect

- The LINQ writer has two dialects: EF Core (Epicor Kinetic 2026.100 and later) and Entity Framework 6 (Kinetic 2025.2 and 2024.2). A library is built for one Epicor version and writes its dialect by default.
- Writes (UPDATE, INSERT, DELETE) store exactly what SQL Server would store, or are refused. Never "fix" a refused write by hand-editing the generated code: the refusal is there because the values would differ.
- LINQ over the Epicor model can be much slower than the same SQL (nullable key columns stop SQL Server using its indexes well). The rows are right. Say so when a user compares timings.

## Installing

- The library normally comes with Inlay: Simia Setup installs and publishes it from neutral packages (sample company `TPDEMO`, owner `TPOWNER`, remapped on install). Check what is installed with `op: "version"` before installing anything. The steps below are for installing by hand.
- Each release carries one neutral package (`Transpose.efxj`) per Epicor version: package version 5.2.100 for Kinetic 2026.100 and later, 5.1.100 for 2025.2, 4.3.200 for 2024.2. Use the one for the user's version.
- Import it as the library `Transpose` with a user who has Epicor Function rights, then publish it. Check a new package under a throwaway ID first: 0 errors, 0 warnings, and its `SelfTest` passes. Then `op: "version"` confirms the build.
- Installing, replacing or publishing a library on a shared environment needs the user's explicit go for that environment. This skill gives no environment permission. After an import that timed out, read the library back before importing again.

## The browser modules

- `quill/`: the query editor (colors for SQL, LINQ and C#, completion that offers what the readers accept). Plain ES modules with types, no build step.
- `ubaq-builder/`: turns an Epicor Function's signature, or a JSON store, into an updatable BAQ: BAQ Designer's rows and the BPM directive's C#. The host supplies every Epicor call through `ubaq-builder/host.d.mts`. The recipe is kept in the query's comment, so a built query can be reopened, checked for drift and regenerated.
- Queries built before the builder's rename keep their old names forever; the builder recognizes and regenerates them as they were (`ubaq-builder/markers.mjs`). Never rename an existing query's directives or store document by hand: that disconnects its rows.
- Apps take these modules as a package dependency pinned by commit.

## Reporting

Report what was converted, saved or run, and where. Quote refusals with their code and message. Keep local checks (tests, a build) apart from checks on an installation, and say which installation. A refusal or warning is a result to show, not a failure to hide.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
