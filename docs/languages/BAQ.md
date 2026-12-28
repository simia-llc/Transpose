# BAQ

How Transpose writes a BAQ ("Writing") and reads one back into the model ("Reading").

## Writing

`src/baq/write.cs` (`tpBaqWrite`) turns the query model into the **neutral BAQ model**: subquery rows, each with its tables, relations, fields, criteria, group-by and sort rows, plus value sets, parameters and execution settings. An app's adapter turns it into BAQ Designer's tableset, to save it or run it.

It works on the model, not on SQL text, so a BAQ can come from any reader: SQL, LINQ, or a model an app builds.

- **Formulas** are the model's expressions, written as SQL by the SQL writer's printer. The BAQ writer supplies the BAQ parts: `Table.Field` references, `@Parameter`, BAQ constants (`@CurrentCompany`, `@Today`, …) and `{Subquery}` placeholders.
- **Company scope** is left to the BAQ: a BAQ always reads only the current company's rows. A query *without* company scope gets `W-BAQCOMPANY`, because the BAQ can't read every company the way the SQL does.
- **Table aliases** are unique across the whole BAQ and never `Calculated`, `Constants` or another table's name. The writer renames and says so in `repairs`.
- **Brackets.** The model keeps none from the source. The writer brackets every nested AND/OR group and the whole group under a `NOT`. That keeps the meaning and reads the way people write conditions.
- **SysRevID** (a rowversion) is left out of a BAQ's result (`W-SYSREVID`), as BAQ Designer does.
- **Types** come from the catalog's `describe` where there is one (the live catalog never answers it), else from static inference over the model.
- Subquery IDs are deterministic (`00000000-0000-4000-8000-<n>`), so the same model always gives the same BAQ.
- A self-check runs on every BAQ. A failure is `INTERNAL`: a Transpose bug, never a problem with the query.

Operations: `writeBaq` (a model), and `convert` with `to: "baq"` (from SQL, the typed SQL is the BAQ's DisplayPhrase).

## Reading

`src/baq/read.cs` (`tpBaqRead.read`) reads a BAQ into the query model. It takes the neutral BAQ model (what the writer writes), or BAQ Designer's tables as JSON: `DynamicQuery`, `QuerySubQuery`, `QueryTable`, `QueryField`, … (with or without the `Designer` suffix), with BAQ Designer's defaults filled in.

It doesn't interpret the rows one by one. It renders the SQL the Epicor engine runs for the BAQ, then reads that SQL with the SQL reader. So a formula means what it means to Epicor, and every construct the SQL reader knows comes for free. `renderBaq` returns that SQL. The rendering follows the engine, as BAQ Designer's own query phrase (`DisplayPhrase`) shows it:

- **Formulas:** `Table.Field` is a column, `Constants.Today` is the BAQ constant `@Today`, `{SubQuery}` is the subquery, and a calculated field's name is its formula, inlined. A calculated field's own name inside its own formula is a column (SQL can't see a SELECT item's alias there), and a date part (`DATEADD(MONTH, …)`) is never a calculated field named `Month`.
- **Values:** text, numbers, `yes`/`no`, dates as Epicor keeps them (month/day/year), and relative dates: `today - 2 years` is `DATEADD(year, -2, @Today)`, worked out from the session's date when the query runs.
- **Criteria operators:** `BEGINS` (a `LIKE` with its wildcards escaped), `IN` and `NOT IN` (a subquery, a value set, or a list), `EXISTS`, `BETWEEN`, `ANY`/`ALL`, `ISNULL`, and the comparisons. `MATCHES` and unknown operators are refused (`R-BAQ-OP`).
- **Set operations.** An inner subquery whose opening bracket is set heads the set-operation subqueries after it, until one closes the bracket. Any other set-operation subquery belongs to the top-level subquery or CTE before it. An inner subquery without a bracket is one some other subquery uses, never a head, even when it comes right before a set operation. A BAQ that breaks the rule fails in Epicor too.
- **Brackets** BAQ Designer left unbalanced, which Epicor still runs, are read the natural way: a closing bracket with nothing to close closes a group opened at the start, and an unclosed one closes at the end (`W-BAQ-BRACKETS`).
- **Company:** a BAQ reads the current company's rows (`scope.company: "current"`), or every company's if it's cross-company.
- **Parameters** take the BAQ's types. A "skip if empty" parameter gets `W-BAQ-SKIPIFEMPTY`: Epicor drops its conditions when it's empty, the model always applies them.
- **BAQ extras** go in `annotations.baq`: the query ID, description, and each result column's label, format and type. An updatable BAQ's update settings aren't read (`W-BAQ-UPDATABLE`).
- **UD tables** (type `UD`, `PartLot_UD`): BAQs read UD fields through one, joined on `SysRowID = ForeignSysRowID`. They're ordinary tables to the reader (the catalog lists them, CATALOG.md "UD tables"); as LINQ, the join folds into the row (`PartLot.MyJobNum_c`), and the UD table's criteria move to `where`.
- **Refused:** external BAQs (`R-BAQ-EXTERNAL`), table-valued functions (`R-BAQ-TABLETYPE`), and malformed BAQs (`R-BAQ-DOCUMENT`: no columns, a missing subquery, a calculated field that really does refer to itself).

Operations: `readBaq`, `renderBaq`, and `convert` with `from: "baq"`.

**Inside Epicor**, the tableset edge (`epicor/baq-tableset.cs`, `tpBaqTableset`) turns BAQ Designer's typed tableset (`BAQDesigner.GetByID`) into those tables as JSON, copying only the fields the reader uses, with no reflection. An app inlines it after the shared fragments, with the service reference `ICE:BO:BAQDesigner` (Fetch's "Open BAQ"). The library's `BaqDocument` function does the same for a caller with its own catalog: a BAQ ID in, the JSON out, to pass to `Convert` as `readBaq`'s `baq`.

## What the writer changes

None of these changes a result:

- Brackets are the writer's (above), not the source's.
- `CONVERT` without a style is `CAST`.
- `IIF` is `CASE WHEN`.
- A money literal `$5.25` is the decimal `5.25`.
- `Company = @CurrentCompany` becomes company scope, which the BAQ applies itself, so there's no criterion for it.
- A WHERE condition on an expression that's also a calculated field names the field instead of repeating the formula.
- Column names are spelled as the catalog spells them.
- The SQL reader drops a repeated `ORDER BY` key and the current database's name itself, so the writer reports no repair for them.

## Known gaps

- **Shared rows.** The Epicor BAQ company filter also returns the shared rows of system tables, whose Company is blank. For `Ice.UDCodes` a BAQ returns the company's rows and the shared ones together. The catalog doesn't say which tables have shared rows, so the SQL writer's company scope and the BAQ disagree there.
- **`SELECT *`** expands to the database's columns. A few Part columns (such as `LocationIDNumReq`) come back NULL from a BAQ.
- **The reader's SQL gaps** show up in BAQs too: `DATENAME`, and the Epicor scalar functions (`Erp.FiscalPeriod(@CurrentCompany, …)`) with a BAQ constant inside.
