# T-SQL

What the SQL reader (`src/sql/read.cs`) reads and what it turns each construct into, and how the SQL writer (`src/sql/write.cs`) writes the model back out.

The reader takes one statement: a `SELECT`, optionally with `WITH` CTEs. ScriptDom (`TSql160Parser`, the parser Epicor ships) parses it; a typed walk turns every node type below into the model and refuses the rest with a stable code (REFUSALS.md) and the span it came from. The core then binds the model to the catalog (names, stars, types) and lifts company scope (MODEL.md section 7).

**Operation:** `{ "op": "readSql", "sql": "…", "options": { "paramTypes": { "Part": "text" } } }` → the bound model. `paramTypes` values are `text`, `int`, `decimal`, `date`, `bool`, or any logical type. A declared type is kept as SQL Server keeps it: a BAQ parameter takes the declared type even when it's compared with a column of another type (text beside a decimal is converted in each comparison, as in SQL).

## Before parsing

ScriptDom recurses as it parses, and a stack overflow ends the app server's process, so the reader first scans ScriptDom's own token stream (which doesn't recurse): brackets nested more than 35,000 deep, or more than 50,000 operators chained at one bracket level, are refused with `R-LIMIT-DEPTH`. Both are half of what overflows the 16 MB stack an Epicor Function has.

## Statements and queries

| SQL | Model |
|---|---|
| `SELECT …` | `select` |
| `WITH a AS (…), b (x, y) AS (…) SELECT …` | `with`, and `cte` sources |
| A CTE that refers to itself | `recursive: true` |
| `UNION [ALL]`, `EXCEPT`, `INTERSECT` | `setop`, keeping the grouping |
| `(query)` | the query |
| `DISTINCT`, `TOP (n) [PERCENT] [WITH TIES]` | `distinct`, `top` |
| `ORDER BY`, `OFFSET … FETCH` | `orderBy`, `offset`, `fetch` on the query they belong to |
| `ORDER BY 2`, `ORDER BY Alias` | the select-list item's expression (a set operation's ordinals become its first branch's column names) |
| `GROUP BY x, y`, `HAVING` | `groupBy`, `having` |
| `GROUP BY ()` | no `groupBy` (the same meaning) |
| `OPTION (…)` | `annotations.sql.option`, as text |

Refused: several statements (`R-MULTI`), anything but `SELECT` (`R-NOTSELECT`), `SELECT … INTO` (`R-INTO`), `WITH XMLNAMESPACES` (`R-XMLNS`), `FOR XML/JSON/BROWSE` and `COMPUTE` (`R-FORCLAUSE`), `SELECT @v = …` (`R-ASSIGN`), `ROLLUP`/`CUBE`/`GROUPING SETS` (`R-ROLLUP`), `GROUP BY ALL` (`R-GROUPBYALL`), `WHERE CURRENT OF` (`R-CURSOR`), named `WINDOW`s (`R-UNSUPPORTED`).

## FROM

| SQL | Model |
|---|---|
| `Erp.Part p`, `Part`, `db.Erp.Part` (the current database) | `table` (binding fills in the schema and alias) |
| `WITH (NOLOCK)` and other table hints | `annotations.sql.hints`, as text |
| `JOIN`, `LEFT/RIGHT/FULL [OUTER] JOIN … ON` | `join` (join hints in `annotations.sql.joinHint`) |
| `CROSS JOIN`, or a comma between tables | `join` with `type: "cross"` |
| `(SELECT …) d (a, b)` | `derived` |
| `(VALUES (…), (…)) v (a, b)` | `derived` over one-row `SELECT`s joined by `UNION ALL`, balanced so a long list doesn't nest deeply |

Refused: `APPLY` (`R-APPLY`), `PIVOT`/`UNPIVOT` (`R-PIVOT`), table-valued functions and `OPENJSON`/`OPENROWSET`/`OPENQUERY` (`R-TVF`), temporary tables and table variables (`R-TEMP`), `FOR SYSTEM_TIME` and `TABLESAMPLE` (`R-TEMPORAL`), other databases and linked servers (`R-CROSSDB`), `VALUES` without column names (`R-VALUES`) or with uneven rows (`R-COLLIST`).

## Expressions

| SQL | Model |
|---|---|
| `p.PartNum`, `PartNum`, `Erp.Part.PartNum` | `column` |
| `42`, `10.5`, `1E3`, `$5`, `'x'`, `N'x'`, `NULL`, `0x1F` | `literal` (`int`/`long`, `decimal`, `double`, `decimal`, `string`, `string` + `unicode`, `null`, `binary`) |
| `true`, `false` (bare) | `bool` literal |
| `@Part` | `param`, declared in `parameters` in order of first use |
| `@CurrentCompany`, `Constants.Today`, … (BAQ constants) | `context` (`W-CONSTANT` for the `@` form). `Constants.X` is a column when a source is called `Constants` |
| `+ - * / %`, `& \| ^`, unary `- + ~` | `binary`, `unary` |
| `= <> != < <= > >= !< !>` | `compare` |
| `IS [NOT] DISTINCT FROM` | `compare` with `isDistinctFrom` / `isNotDistinctFrom` |
| `AND`, `OR` | `and`, `or`, flat (a chain of any length is one node) |
| `NOT`, `IS [NOT] NULL`, `[NOT] LIKE … [ESCAPE]`, `[NOT] IN (…)`, `[NOT] EXISTS`, `[NOT] BETWEEN` | `not`, `isNull`, `like`, `in`, `exists`, `between` |
| `x > ALL/ANY/SOME (subquery)` | `quantified` |
| `CASE … END` (both forms), `IIF(c, a, b)` | `case` |
| `CAST`, `CONVERT` (with style), `TRY_CAST`, `TRY_CONVERT` | `cast` |
| `COALESCE`, `NULLIF`, `LEFT`, `RIGHT` and the functions in FUNCTIONS.md | `call` (`DATEADD(dd, …)` units are `keyword`s, spelled canonically: `day`) |
| `COUNT(*)`, `COUNT([DISTINCT] x)`, `SUM`, `AVG`, `MIN`, `MAX`, `STDEV[P]`, `VAR[P]`, `STRING_AGG(x, sep) [WITHIN GROUP (ORDER BY …)]` | `aggregate` |
| Ranking, `LAG`/`LEAD`/`FIRST_VALUE`/`LAST_VALUE` and aggregates with `OVER (PARTITION BY … ORDER BY … [ROWS/RANGE …])` | `window` |
| `(SELECT …)` | `subquery` |
| Anything else scalar: `FORMAT(…)`, `x COLLATE …`, user functions, `CONTAINS(…)`, a function with the wrong number of arguments | `sqlText` (MODEL.md section 5) |

Warned: `= NULL` / `<> NULL`, which is never true (`W-EQNULL`).

Refused: `NEXT VALUE FOR` (`R-SEQUENCE`), `FREETEXT` (`R-FULLTEXT`), pseudo-columns such as `$ACTION` (`R-PSEUDOCOL`), system variables such as `@@ROWCOUNT` (`R-UNSUPPORTED`), `*=` outer joins (`R-UNSUPPORTED`), and a would-be `sqlText` that holds a subquery (`R-UNSUPPORTED`).

## After the walk

Binding refuses unknown and ambiguous names (`R-UNKNOWNTABLE`, `R-AMBIGTABLE`, `R-UNKNOWNCOLUMN`, `R-AMBIGUOUS`) and set operations with uneven columns (`R-UNIONCOLS`). Company scope then becomes `current` when every company-keyed table is limited to the caller's company (`W-COMPANYLITERAL` when that was written as a literal).

Refusals about what a BAQ can hold, such as `R-SORTEXPR` or `R-ONSUBQUERY`, aren't the reader's: it accepts those queries, and the BAQ writer refuses them.

## Writing

**Operations:** `{ "op": "writeSql", "model": { … } }` → the text, and `{ "op": "convert", "from": "sql", "to": "sql", "input": "…" }` → SQL through the model and back out (a canonical rewrite).

The writer produces one line of canonical T-SQL: keywords in upper case, `AS` before every alias, brackets only where a name needs them (reserved words, spaces, `Constants`, `true`, `false`), and brackets around subexpressions only where precedence needs them (`INTERSECT` binds tighter than `UNION`/`EXCEPT`; `AND` tighter than `OR`). Deterministic: the same model always gives the same text.

What the model holds that SQL has no direct syntax for:

| Model | SQL |
|---|---|
| Company scope `current` | `Company = @CurrentCompany` on every company-keyed table, where scope says it goes (MODEL.md section 7). Needs a catalog. |
| `context` | `@CurrentCompany`, `@CurrentUserID`, `@CurrentPlant`, `@Today`, or the BAQ constant's name; `now` is `GETDATE()` |
| `bool` literal | `CAST(1 AS bit)` / `CAST(0 AS bit)` |
| `long` literal | `CAST(5 AS bigint)` (a bare integer is `int`, or `decimal` past `int`'s range) |
| `decimal` literal with no point | `CAST(10 AS decimal)` |
| `double` literal with no exponent | `CAST(1.5 AS float)` |
| `date`, `datetime`, `time`, `datetimeoffset`, `guid` literals | `CAST('2026-09-30' AS date)`, and so on |
| A negative number | `-` and the positive one: `-30`, `-CAST(5 AS bigint)` |
| `sqlText` | its text, with each placeholder replaced by the column or parameter |
| Annotations `sql.hints`, `sql.joinHint`, `sql.option` | `WITH (…)`, `INNER HASH JOIN`, `OPTION (…)` |

The reader reads every one of these back as the same model: the casts above fold back into typed literals.

**Round trips:** SQL → model → SQL → model gives the same model, the output always reads back, and writing the re-read model gives the same text.