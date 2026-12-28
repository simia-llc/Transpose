# Refusals and warnings

Transpose refuses anything it can't convert faithfully, rather than guessing. Every refusal has:
- a **stable code** (`R-…`), which callers match on and which never changes meaning;
- a **message** in plain English that says what to do instead, where there's something to do;
- a **span** (`{ line, col, length }`) in the input, where there is one;
- a **kind**: `"service"` when this Transpose can't serve the request (`R-JSON`, `R-MODEL`, `R-CATALOG`, `R-HOST`,
  `R-UNKNOWNOPTION`, `INTERNAL`: an app may fall back), `"input"` for everything else (an app shows it). The refusals of
  savebaq and runbaq (and the typed SaveBaq and RunBaq) are `"input"`; a server failure in them is `"service"`. The typed
  Functions give the code and message as `oErrorCode` and `oErrorMessage` (docs/USING.md).

Warnings (`W-…`) mean the conversion succeeded but something is worth knowing. They never change the output.

```jsonc
{ "error": { "code": "R-APPLY", "message": "…", "span": { "line": 3, "col": 7, "length": 12 }, "kind": "input" }, "warnings": [ … ] }
```

**Rules:**
- Codes keep their meaning forever. A code that's no longer used is marked *retired*, never reused.
- `INTERNAL` is not a refusal: it means Transpose has a bug. It carries the exception's message.

## Core (any reader or writer)

| Code | Meaning |
|---|---|
| `R-MODEL` | The input isn't a `transpose/query/1` model (wrong or missing `$model`). |
| `R-INVALID` | The model breaks a rule in MODEL.md section 9. The message names the path, such as `query.items[2].expr`. |
| `R-JSON` | The input JSON doesn't parse. |
| `R-LIMIT-DEPTH` | The input nests deeper than the server's stack can safely take (the SQL reader: brackets nested more than 35,000 deep, or more than 50,000 operators at one level). Checked before any recursion. There are no size limits. |
| `R-UNKNOWNTABLE` | A table the catalog doesn't know. |
| `R-AMBIGTABLE` | A table name without a schema that matches more than one schema. |
| `R-UNKNOWNCOLUMN` | A column no source in scope has. |
| `R-AMBIGUOUS` | An unqualified column more than one source has. |
| `R-UNKNOWNPARAM` | A `param` node whose parameter isn't declared. |
| `R-DUPALIAS` | Two sources in one FROM with the same alias. |
| `R-UNKNOWNOPTION` | An option or operation the called reader, writer or API doesn't have. |
| `R-CATALOG` | The operation needs a catalog and none is available where it was called. |
| `R-HOST` | The operation needs Epicor (BAQ Designer's templates, a BAQ by ID, the session) and it isn't available where it was called. |
| `R-BAQ-NOTFOUND` | No BAQ with that ID the caller can open (BAQ Designer says so, or its security hides it). |
| `R-BAQ-ID` | SaveBaq: the BAQ ID isn't one BAQ Designer takes (a letter first; letters, digits, `_` or `-`; not ending in `_` or `-`; at most 30 characters). |
| `R-BAQ-EXISTS` | SaveBaq: a BAQ with that ID exists and its Comment doesn't start with the caller's `ownerMark`. |
| `R-BAQ-OWNED` | SaveBaq: a BAQ with that ID exists and this app made it; the caller asks the user, then sends `overwrite: true`. |
| `R-BAQ-SYSTEM` | SaveBaq: a BAQ with that ID exists and is a system or global BAQ, which SaveBaq never replaces, whatever its Comment says. |
| `R-BAQ-SAVE` | SaveBaq: BAQ Designer refused the save; the message is its own. When a replacement failed after the old BAQ was deleted, the message also says whether the old BAQ was restored. `kind` is `input` when BAQ Designer refused the query, `service` when the server failed. |
| `R-BAQ-RUN` | RunBaq: the BAQ engine (DynamicQuery.Execute) refused to run the query, or returned no rows table; the message is its own. |

## SQL reader

| Code | Meaning |
|---|---|
| `R-EMPTY` | No statement. |
| `R-PARSE` | The SQL doesn't parse (the message is ScriptDom's). |
| `R-MULTI` | More than one statement. |
| `R-NOTSELECT` | The statement isn't a SELECT (or WITH … SELECT), an UPDATE, a DELETE or an INSERT. |
| `R-WRITE-NUMBER` | A number literal in a write that a C# decimal can't hold exactly (more than 28 places, or more than 29 significant digits within its 96 bits), anywhere in the statement. The same digits in quotes are text, converted exactly. |
| `R-WRITE-SHAPE` | A write Transpose can't take: an UPDATE or DELETE joining other tables, TOP or OUTPUT on a write, WITH before it, an INSERT without its column list or from EXEC, a LINQ write not in the writer's forms (MODEL.md section 10). |
| `R-INTO` | `SELECT … INTO`. |
| `R-ASSIGN` | `SELECT @v = …`. |
| `R-XMLNS` | `WITH XMLNAMESPACES`. |
| `R-FORCLAUSE` | `FOR XML`, `FOR JSON`, `FOR BROWSE`, `COMPUTE`. |
| `R-APPLY` | `CROSS APPLY` / `OUTER APPLY`. |
| `R-PIVOT` | `PIVOT` / `UNPIVOT`. |
| `R-TVF` | A table-valued function in FROM. |
| `R-TEMP` | A temporary table or table variable. |
| `R-TEMPORAL` | `FOR SYSTEM_TIME`, `TABLESAMPLE`. |
| `R-ROLLUP` | `ROLLUP`, `CUBE`, `GROUPING SETS`. |
| `R-GROUPBYALL` | `GROUP BY ALL`. |
| `R-CURSOR` | `WHERE CURRENT OF`. |
| `R-SEQUENCE` | `NEXT VALUE FOR`. |
| `R-FULLTEXT` | `CONTAINS`, `FREETEXT` and their table forms. |
| `R-PSEUDOCOL` | `$ACTION`, `$IDENTITY`, `$ROWGUID`. |
| `R-CROSSDB` | A linked server, or a database other than the current one. |
| `R-RECURSIVE` | *Retired*: the model holds recursive CTEs; LINQ refuses them with `R-LINQ-RECURSIVE`. |
| `R-VALUES` | A `VALUES` table without column names. |
| `R-COLLIST` | `VALUES` rows of different widths. |
| `R-UNIONCOLS` | Set-operation branches with different column counts. |
| `R-UNSUPPORTED` | Any other construct outside the model. The message names it in SQL terms, with its span. |

## SQL writer

| Code | Meaning |
|---|---|
| `R-SQL-UNNAMED` | *Reserved.* |

The SQL writer can say everything the model can, so it has no refusals of its own today.

## LINQ writer

| Code | Meaning |
|---|---|
| `R-LINQ-SQLTEXT` | The model holds a `sqlText` expression; LINQ has no way to say raw SQL. |
| `R-LINQ-RECURSIVE` | A recursive CTE. |
| `R-LINQ-TOTAL` | An aggregate over a whole query with no `GROUP BY` (`SELECT COUNT(*) FROM t`) when the catalog has no `Erp.Company` to make the one row from (EF returns no row for an empty table, where SQL returns one), or one that mixes aggregates with bare columns (SQL Server refuses that too). With `Erp.Company` (the live Epicor catalog has it) the query is written as the current company's row with each total as a scalar subquery. As a scalar subquery it's always translated. |
| `R-LINQ-WINDOW` | A window function the writer can't rewrite faithfully (EF Core 10 has no LINQ form for `OVER`): `LAG`, `LEAD`, `NTILE`, `FIRST_VALUE`, frames other than up to the current row or the whole partition, `ROW_NUMBER` or a `ROWS` frame whose order isn't provably unique, `AVG` of whole numbers, and windows in a grouped query (SEMANTICS.md). |
| `R-LINQ-FULLJOIN` | A `FULL` join with a bracketed join on one side. |
| `R-LINQ-TOPPERCENT` | `WITH TIES`. (`TOP … PERCENT` alone is translated.) |
| `R-LINQ-FUNCTION` | A function with no EF translation (FUNCTIONS.md, "—"). |
| `R-LINQ-STYLE` | `CONVERT` with a style. |
| `R-LINQ-NOPROPERTY` | A column with no EF property (CATALOG.md, `entity`). |
| `R-LINQ-PARAMNAME` | LINQ reader: a declared parameter (`options.parameters`) whose `name` or `variable` isn't a C# identifier (a letter or `_`, then letters, digits or `_`; a leading `@` is allowed). |
| `R-LINQ-NOTIN-NULL` | `NOT IN (subquery)` whose value can be NULL, when the subquery isn't a plain `SELECT` of one value (it has `GROUP BY`, `TOP`, an aggregate, or is a `UNION`): SQL returns no rows once any value is NULL, and the writer says that as a NOT EXISTS over the subquery's NULLs, which needs the plain form. Filter the NULLs out in the subquery, or use `NOT EXISTS`. |
| `R-LINQ-NULLCONCAT` | *Retired*: string `+` on a side that can be NULL is written with an IS NULL test, so the whole is NULL as in SQL (SEMANTICS.md). |
| `R-LINQ-TYPE` | An operation whose meaning depends on SQL type rules C# can't express (see SEMANTICS.md). |
| `R-LINQ-EF6` | Something with an EF Core form but no Entity Framework 6 form, in the `ef6` dialect (docs/languages/LINQ.md, "EF6"): a write's `SET` value from a column that needs a conversion EF6 can't translate (text to a number or a date, a number to text); `STRING_AGG`; `TOP … PERCENT`; `CONVERT` of binary to hex text (style 2); text from the row read as a number, a date or a bit; an `IN` list mixing text read as a number with a row's values; a NULL test or text of a value whose type isn't known. |

## LINQ reader

| Code | Meaning |
|---|---|
| `R-LINQ-PARSE` | The text isn't in the LINQ grammar (docs/languages/LINQ.md). |
| `R-LINQ-CALL` | A method call outside the grammar, including every call with side effects. |
| `R-LINQ-CLIENT` | Something EF would evaluate in C# instead of in the database. |

## BAQ writer

These are for things the model can hold but a BAQ can't.

| Code | Meaning |
|---|---|
| `R-UPDATABLE` | An updatable BAQ was asked for. |
| `R-UNREGISTERED` | A table that isn't in the data dictionary. |
| `R-SPECIAL` | A table a BAQ can't use. |
| `R-HINT` | An index hint. |
| `R-LEFTSUBQ` | A subquery on one side of a comparison whose other side isn't a column. |
| `R-LEFTCONST` | A BAQ constant alone on the left of a condition. |
| `R-ONSUBQUERY` | A subquery or `EXISTS` in an outer join's `ON`, or inside `OR`. |
| `R-JOINPAREN` | Parenthesized or right-nested joins involving an outer join. |
| `R-OFFSETEXPR` | `OFFSET`/`FETCH` that isn't a number or a single parameter. |
| `R-SORTEXPR` | An `ORDER BY` a BAQ can't sort by. |
| `R-TOPEXPR` | `TOP` that isn't a number (`TOP (@n)`, `TOP (SELECT …)`). Always refused. |
| `R-KEYWORD` | A formula containing a word BAQ formulas can't hold (`SELECT`, `INTO`, `JOIN`, `BACKUP`), even inside text. |

## BAQ reader

A BAQ is read as the SQL the Epicor engine runs for it, so a formula or criterion that isn't valid SQL is refused with the SQL reader's code (`R-PARSE`, `R-UNKNOWNCOLUMN`, …).

| Code | Meaning |
|---|---|
| `R-BAQ-DOCUMENT` | The BAQ is malformed: no subqueries, no top-level subquery, a set operation with nothing to join, a table or condition pointing at a subquery or calculated field that isn't there, a subquery that refers to itself. |
| `R-BAQ-EMPTY` | There's no BAQ, or it has no subqueries. |
| `R-BAQ-EXTERNAL` | An external BAQ: it reads another data source. |
| `R-BAQ-TABLETYPE` | A table-valued function (table type FN) in the BAQ. |
| `R-BAQ-OP` | A criterion operator the reader doesn't know (for example `MATCHES`). |
| `R-BAQ-NOTFOUND` | `BaqDocument`: BAQ Designer has no BAQ by that ID that the caller can open. |

## Warnings

| Code | Meaning |
|---|---|
| `W-COMPANYLITERAL` | The query compares `Company` with the current company as a literal; it became company scope. |
| `W-XCOMPANY` | A join between company-keyed tables that doesn't match `Company`. |
| `W-BAQ-UPDATABLE` | An updatable BAQ was read: its query is in the model, its update settings aren't. |
| `W-BAQ-BRACKETS` | A BAQ's brackets (in conditions, a join, or a set operation) didn't balance. BAQ Designer can leave them so, and Epicor runs such BAQs. They're read the natural way: a closing bracket with nothing to close closes a group opened at the start, and an unclosed one closes at the end. |
| `W-BAQ-SKIPIFEMPTY` | A BAQ parameter is "skip if empty": Epicor drops its conditions when it's empty, the model always applies them. |
| `W-BAQCOMPANY` | A query without company scope became a BAQ, which only ever sees the current company's rows (and the shared, blank-Company rows of the Epicor system tables). |
| `W-EQNULL` | `= NULL` or `<> NULL`, which is never true. |
| `W-CONSTANT` | A parameter recognized as a BAQ constant. |
| `W-PARAMTYPE` | A parameter's type was worked out, not declared. |
| `W-UNTYPED` | An expression's type couldn't be worked out. |
| `W-UNNAMED` | A result column with no name was given one. |
| `W-ALIASCHANGED` | Result columns were renamed to fit the target. |
| `W-SCHEMA` | A table without a schema was resolved to one. |
| `W-HINT` | A hint was dropped. |
| `W-TOPDROP` | *Retired*: a `TOP` the BAQ writer can't say is refused with `R-TOPEXPR`. |
| `W-HOSTFEATURES` | `op: "version"`: the host (Epicor) couldn't list its own features (`savebaq`, `runbaq`, …); only the core's are listed. |
| `W-BAQ-SCRATCH` | SaveBaq: the trial copy of a replacement (`TP_TMP_…`) couldn't be deleted; delete it in BAQ Designer. |
| `W-SORTCOL` | An `ORDER BY` needed an extra hidden column. |
| `W-SYSREVID` | `SELECT *` left out a rowversion column. |
| `W-ISNULL-TYPE` | LINQ writer: `ISNULL` whose second argument may not fit the first's type or length (types differ, or text not known to fit): SQL converts or cuts it, LINQ's `??` doesn't (FUNCTIONS.md). |
| `W-LINQ-RIGHT` | LINQ writer: `RIGHT` is written as `Substring` from `Length`, which ignores trailing spaces as SQL's `LEN` does, so a value ending in spaces gives other characters than SQL's `RIGHT` (FUNCTIONS.md). Once per query. |
| `W-TOP-NOORDER` | `TOP` or `OFFSET` without `ORDER BY`: which rows come back isn't defined. |
| `W-NULLCOMPARE` | Not emitted: the LINQ writer guards every comparison where EF's null compensation would change the rows (SEMANTICS.md), so there is nothing to warn about. Reserved. |
