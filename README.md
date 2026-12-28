# Transpose

Converts a query from one form to another. The same piece, played in a different key.

Anything that can't be converted faithfully is refused with a reason, never translated wrongly.

## How it works

Every language gets one **reader** (into a shared query model) and one **writer** (out of it), so every direction works, including backwards:

```
 SQL  ──read──┐                ┌──write──► SQL
 LINQ ──read──┼──► query model ┼──write──► LINQ (Fetch dialect, EFx dialect)
 BAQ  ──read──┘                └──write──► BAQ
```

Six parts give all six directions (SQL↔LINQ, SQL↔BAQ, LINQ↔BAQ). Reading, writing and reading again gives the same model.

The core is C# written to compile cleanly inside an Epicor Function, because the apps that use it need the conversion on the server.

## What's here

The query model, the SQL reader and writer, the LINQ reader and writer, and the BAQ reader and writer. So every direction between SQL, LINQ and BAQs works, and the service saves and runs BAQs. The library compiles in Epicor with zero diagnostics. What LINQ the reader accepts is in [LINQ](docs/languages/LINQ.md), "Reading".

| Path | What it is |
|---|---|
| `src/core/core.cs` | The core: validation, canonical form and equality, binding, literal lifting, company scope, alias renaming, limits and refusals. An Epicor Function body fragment. |
| `epicor/` | The Epicor edge: `api.cs` (one JSON request surface), the live catalog, BAQ Designer's tables both ways, and the library's functions: `GetTranspose` (the core), the service `Request` (for apps), `Convert`, `SaveBaq` and `RunBaq` ([USING](docs/USING.md)), `SelfTest`, and the internal `BaqDocument`. |
| `src/sql/`, `src/linq/`, `src/baq/` | The SQL, LINQ and BAQ readers and writers, and BAQ Designer's row mapping (`src/baq/designer.cs`). Language notes: [SQL](docs/languages/SQL.md), [LINQ](docs/languages/LINQ.md), [BAQ](docs/languages/BAQ.md). |
| `docs/` | The reference: [MODEL](docs/MODEL.md), [CATALOG](docs/CATALOG.md), [FUNCTIONS](docs/FUNCTIONS.md), [REFUSALS](docs/REFUSALS.md), [SEMANTICS](docs/SEMANTICS.md). |

## Installing the Epicor library

The library comes with Inlay: Simia Setup installs it together with Inlay, from neutral packages (below), and publishes it. Install it by hand only where Simia Setup isn't used.

A library package (`Transpose.efxj`, the `Transpose` Epicor Function library) is built for one Epicor version:

| Epicor | Package version | Data model |
|---|---|---|
| Epicor Kinetic 2026.100 or later | 5.2.100 | EF Core |
| Epicor Kinetic 2025.2 | 5.1.100 | Entity Framework 6 |
| Epicor Kinetic 2024.2 | 4.3.200 | Entity Framework 6 |

A library for an EF6 version uses the EF6 live catalog (`epicor/catalog-ef6.cs`), writes EF6 LINQ by default (`docs/languages/LINQ.md`, "EF6"; writes are not available there yet) and references `EntityFramework.dll` and `EntityFramework.SqlServer.dll` in place of EF Core's assembly. Each version's library has its own code hash.

**Neutral packages** are what Simia Setup ships, and what each release carries as release assets: one per package version, built with the sample company `TPDEMO` and owner `TPOWNER`. Simia Setup sets the real owner and company mapping when it installs; never create the sample company. A neutral package's code, and its code hash, are the same as any other build of the same commit and Epicor version; only the owning company, owner and company mapping differ. Packages are built from a commit of this repository, so the build commit that `op: "version"` and the library's Description report can be looked up here.

Install it as a user with Epicor Function rights: import the package for your Epicor version as the library `Transpose`, then publish it. Check it first under a throwaway ID: 0 errors, 0 warnings, and its `SelfTest` passes. `op: "version"` on `Convert` then says which build is installed.

## Quill: the query editor

`quill/` is the browser query editor Fetch and ReBAQ share: colors for SQL, LINQ and C#, completion that offers what Transpose's readers accept, and the editor itself. It's plain ES modules with types, no build step. See [quill/README.md](quill/README.md).

## The UBAQ Builder

`ubaq-builder/` is ReBAQ's updatable-BAQ builder: it turns an Epicor Function's signature, or a JSON store, into BAQ Designer's rows and the BPM directives' C#. Browser-side only; it isn't in the Epicor library. See [ubaq-builder/README.md](ubaq-builder/README.md).

## Known issues

- **BAQs also return shared rows.** The Epicor BAQ company filter includes the blank-Company rows of system tables such as `Ice.UDCodes`; the catalog doesn't say which tables have them ([BAQ](docs/languages/BAQ.md), "Known gaps").
- **LINQ can be much slower than the SQL.** The Epicor EF model calls key columns nullable, so EF adds null checks that stop SQL Server using its indexes well. The rows are right; some queries are slow ([SEMANTICS](docs/SEMANTICS.md), "Performance").
- Window functions in LINQ become a subquery per row: right, but slow on big tables.

## Using it

Two ways ([USING](docs/USING.md)):
- **The Epicor library** is shared: one installed `Transpose` library. Apps call its `Request` Function (JSON in, JSON out; contract `transpose.convert.v1`, with `savebaq` and `runbaq` requests under `transpose.savebaq.v1` and `transpose.runbaq.v1`); `Convert`, `SaveBaq` and `RunBaq` do the same with plain inputs and outputs, for a person or a REST call ([docs/USING.md](docs/USING.md)). Apps don't copy it; `op: "version"` says which build is installed.
- **The browser modules** (`quill/`, `ubaq-builder/`) are a package dependency in each app's `package.json` (Fetch takes a Transpose checkout beside it).

Transpose holds conversion code only, so sharing it doesn't tie the apps that use it together.

`skills/transpose/` is an agent skill for AI coding agents that call or install Transpose: copy the folder into the agent's skills folder.

## Tests

Every release package is built only from sources that passed Transpose's full test suite. The suite and the build tooling aren't published.

## License

Copyright 2026 Simia LLC. Licensed under the Apache License, Version 2.0: see [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).

## Trademarks

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
