# The query model (`transpose/query/1`)

Every reader produces this model and every writer consumes it. It is plain JSON (a Newtonsoft `JObject` in C#), so it crosses every boundary: the C# core and JavaScript, Epicor carriers and REST, storage, diffs and hashes.

The machine-checkable version is [`model.schema.json`](model.schema.json). The core's `validate` checks the same rules in C#, with limits (section 9).

## 1. The document

```jsonc
{
  "$model": "transpose/query/1",
  "scope": { "company": "current" },        // or "any"
  "parameters": [ { "name": "Part", "type": "string" } ],
  "with": [ /* CTEs, section 3 */ ],
  "query": { /* a query expression, section 2 */ },
  "annotations": { /* per-language extras, section 8 */ }
}
```

| Field | Required | Meaning |
|---|---|---|
| `$model` | yes | Always `"transpose/query/1"`. A reader or writer given any other value refuses with `R-MODEL`. |
| `scope` | yes | `{ "company": "current" }`: every company-keyed table is limited to the caller's company. `{ "company": "any" }`: no company limit beyond what the query itself says. See section 7. |
| `parameters` | no | The query's parameters, in declaration order. |
| `with` | no | Common table expressions, in declaration order. |
| `query` | yes | The query expression that produces the result. |
| `annotations` | no | Extras for one language. Ignored by other writers and by equality. |

### Parameters

```jsonc
{ "name": "Part", "type": "string", "value": "ABC", "lifted": true }
```

- `name`: without any prefix (`@` in SQL, a C# variable name in LINQ). Unique, compared case-insensitively.
- `type`: a logical type (section 6), when known.
- `value`: only on parameters made by lifting literals (section 10). It's the literal's value, so the query can still run.
- `lifted`: true when the core's `liftLiterals` made the parameter.

## 2. Query expressions

A query expression is a `select` or a `setop`. Both may carry `orderBy`, `offset` and `fetch`; in SQL terms those belong to the query expression they're attached to.

### `select`

```jsonc
{
  "kind": "select",
  "distinct": false,
  "top": { "count": <expr>, "percent": false, "withTies": false },
  "items": [ <item>, ... ],
  "from": <source>,
  "where": <expr>,
  "groupBy": [ <expr>, ... ],
  "having": <expr>,
  "orderBy": [ { "expr": <expr>, "desc": false }, ... ],
  "offset": <expr>,
  "fetch": <expr>
}
```

Only `kind` and `items` are required. `from` is a single source; several comma-separated tables become `cross` joins.

**Items** (the select list):

```jsonc
{ "name": "OnHand", "expr": <expr> }       // an expression, with its output name
{ "star": true, "source": "pw" }           // pw.*   (source omitted for *)
```

- `name` is the output column name. Readers set it whenever the source language gives one (an alias, or a bare column's own name). An item with no name is allowed in the model, but writers that need a name (BAQ, LINQ) supply one and warn `W-UNNAMED`.
- A star survives only until binding, which expands it into one item per column.

**Order items:** `{ "expr": <expr>, "desc": true }`. Readers resolve `ORDER BY 2` and `ORDER BY OutputName` into the item's expression, so the model never holds ordinals or output-name references.

### `setop`

```jsonc
{ "kind": "setop", "op": "union", "all": true, "left": <query>, "right": <query>, "orderBy": [...] }
```

`op` is `union`, `except` or `intersect`; `all` is only meaningful for `union`. The tree keeps the source's grouping: `a UNION b EXCEPT c` is `setop(except, setop(union, a, b), c)`.

## 3. CTEs

```jsonc
"with": [ { "name": "Open", "columns": ["OrderNum", "Amt"], "query": <query> } ]
```

A CTE may refer to CTEs declared before it. A source refers to a CTE with `{ "kind": "cte", "name": "Open", "alias": "o" }`.

A **recursive** CTE has `"recursive": true` and may also refer to itself. Its query is an anchor `UNION ALL` the recursive part (`setop` with `op: "union"`, `all: true`); the anchor's columns are the CTE's. SQL and BAQ can say it; the LINQ writer refuses it (`R-LINQ-RECURSIVE`).

## 4. Sources

| Kind | Shape | Notes |
|---|---|---|
| `table` | `{ "kind": "table", "schema": "Erp", "name": "Part", "alias": "p" }` | `schema` and `alias` optional. Readers keep the name as written; binding fills in the catalog's spelling. |
| `join` | `{ "kind": "join", "type": "left", "left": <source>, "right": <source>, "on": <expr> }` | `type`: `inner`, `left`, `right`, `full` or `cross`. `on` is absent only for `cross`. |
| `derived` | `{ "kind": "derived", "query": <query>, "alias": "d", "columns": ["A", "B"] }` | A subquery in FROM. `columns` optional. |
| `cte` | `{ "kind": "cte", "name": "Open", "alias": "o" }` | A reference to a CTE in `with`. |

Every table, derived table and CTE reference has an alias after binding (binding assigns the table's own name when the source gave none). Aliases are unique within a `select`'s FROM.

## 5. Expressions

Every expression is an object with a `kind`. Any expression may also carry `type`, `sqlType` and `nullable` (filled in by binding, section 6), `span` (section 8) and `annotations`.

| Kind | Shape | Notes |
|---|---|---|
| `column` | `{ "source": "p", "name": "PartNum" }` | `source` is the alias of a source in scope (this `select` or an enclosing one, for correlation). Readers may leave it out when the source language did; binding fills it in or refuses (`R-AMBIGUOUS`, `R-UNKNOWNCOLUMN`). |
| `literal` | `{ "type": "string", "value": "MAIN" }` | See below. |
| `param` | `{ "name": "Part" }` | Must be declared in `parameters`. |
| `context` | `{ "name": "company" }` | A value from the caller's session: `company`, `user`, `plant`, `today` (date) or `now` (date and time). `{ "name": "baq", "constant": "FirstDayOfMonth" }` is any other BAQ constant, with its `type`. SQL writes the BAQ constant as a parameter (`@CurrentCompany`, `@CurrentUserID`, `@CurrentPlant`, `@Today`), and `now` as `GETDATE()`; BAQ writes a constant; LINQ a session property. |
| `unary` | `{ "op": "neg", "operand": <expr> }` | `neg`, `plus`, `bitnot`. |
| `binary` | `{ "op": "add", "left": <expr>, "right": <expr> }` | `add`, `sub`, `mul`, `div`, `mod`, `bitand`, `bitor`, `bitxor`. In SQL `+` is also string concatenation: readers write `add` and binding decides by type (a string `add` is concatenation). |
| `compare` | `{ "op": "eq", "left": <expr>, "right": <expr> }` | `eq`, `ne`, `lt`, `le`, `gt`, `ge`, and `isDistinctFrom` / `isNotDistinctFrom` (SQL's `IS [NOT] DISTINCT FROM`, which treats two NULLs as equal). |
| `quantified` | `{ "op": "gt", "quantifier": "all", "left": <expr>, "query": <query> }` | `x > ALL (subquery)`; `quantifier` is `all` or `any` (SQL's `SOME` is `any`). The query returns one column. |
| `and`, `or` | `{ "args": [<expr>, <expr>, ...] }` | **Flat lists**, at least two arguments. Canonical form flattens `and(and(a, b), c)` to `and(a, b, c)`. |
| `not` | `{ "operand": <expr> }` | |
| `isNull` | `{ "operand": <expr>, "not": false }` | `x IS NULL` / `x IS NOT NULL`. |
| `like` | `{ "operand": <expr>, "pattern": <expr>, "escape": <expr>, "not": false }` | `escape` optional. |
| `in` | `{ "operand": <expr>, "list": [<expr>, ...], "not": false }` or `{ "operand": <expr>, "query": <query>, "not": false }` | Exactly one of `list` and `query`. |
| `exists` | `{ "query": <query>, "not": false }` | |
| `between` | `{ "operand": <expr>, "low": <expr>, "high": <expr>, "not": false }` | |
| `case` | `{ "operand": <expr>, "whens": [ { "when": <expr>, "then": <expr> } ], "else": <expr> }` | `operand` present for a simple CASE, absent for a searched CASE. `else` optional. |
| `cast` | `{ "operand": <expr>, "to": <type>, "style": <expr>, "try": false }` | `CAST`, `CONVERT` (with `style`) and `TRY_CAST`/`TRY_CONVERT` (`try: true`). `to` is a type object (section 6). |
| `call` | `{ "fn": "left", "args": [<expr>, ...] }` | A scalar function from the fixed catalog in [`FUNCTIONS.md`](FUNCTIONS.md), by its canonical lower-case name. |
| `keyword` | `{ "value": "day" }` | A bare word an argument needs, such as a `DATEADD` unit. Only valid as a `call` argument. |
| `aggregate` | `{ "fn": "sum", "arg": <expr>, "distinct": false }` | `count`, `countBig`, `sum`, `avg`, `min`, `max`, `stdev`, `stdevp`, `var`, `varp`, `stringAgg`. `COUNT(*)` has no `arg`. `stringAgg` takes `separator` and optional `orderBy`. |
| `window` | `{ "fn": "rowNumber", "args": [...], "partitionBy": [...], "orderBy": [...], "frame": {...} }` | Ranking (`rowNumber`, `rank`, `denseRank`, `ntile`), offset (`lag`, `lead`, `firstValue`, `lastValue`) and aggregate functions with `OVER`. `frame`: `{ "unit": "rows", "start": "unboundedPreceding", "end": "currentRow" }`, bounds as `unboundedPreceding`, `currentRow`, `unboundedFollowing`, or `{ "preceding": n }` / `{ "following": n }`. |
| `subquery` | `{ "query": <query> }` | A scalar subquery: one column, at most one row. |
| `sqlText` | `{ "text": "FORMAT({0}, 'yyyy-MM')", "refs": [ { "source": "o", "name": "OrderDate" } ] }` | The escape hatch (below). |

### Literals

| `type` | `value` | Example |
|---|---|---|
| `string` | the text, unescaped | `{ "type": "string", "value": "O'Brien", "unicode": true }` (`unicode` is SQL's `N'…'`) |
| `int`, `long` | the digits, as a string | `{ "type": "int", "value": "42" }` |
| `decimal` | the exact digits, as a string | `{ "type": "decimal", "value": "10.50" }` |
| `double` | as written, as a string | `{ "type": "double", "value": "1E3" }` |
| `bool` | `true` or `false` | from `bit` constants in BAQ and `true`/`false` in LINQ; SQL has no boolean literal and writes `1`/`0` |
| `date`, `datetime` | ISO 8601 text | `{ "type": "date", "value": "2026-09-29" }` |
| `guid` | canonical lower-case text | |
| `null` | absent | `{ "type": "null" }` |

Numbers are strings so that no precision is lost and output stays deterministic.

### The `sqlText` escape hatch

Some SQL expressions have no structured form in the model, such as `FORMAT(o.OrderDate, 'yyyy-MM')` or `x COLLATE Latin1_General_CS_AS`. The SQL reader keeps them as text:
- each qualified column reference and each parameter becomes a placeholder `{0}`, `{1}`, … for the matching entry in `refs`: a column `{ "source": "o", "name": "OrderDate" }` or a parameter `{ "param": "Fmt" }`. So binding and alias renaming reach them, and writers substitute their own spelling;
- `{` and `}` in the text itself are doubled;
- keywords are upper case and whitespace is one space, so the text doesn't depend on how the SQL was typed;
- an unqualified name stays in the text as written, because the reader can't tell a column from a keyword-like argument (`DATENAME(month, …)`);
- an expression holding a subquery can't be `sqlText` (its tables would escape binding and company scope), so it's refused.

A boolean `sqlText` (such as `CONTAINS(…)`) has `"type": "bool"`.

- The SQL and BAQ writers emit the text as it is (after renaming aliases).
- The LINQ writer refuses it (`R-LINQ-SQLTEXT`), so it can never reach Fetch.

## 6. Types

A **logical type** is one of:

`string`, `int`, `long`, `short`, `byte`, `decimal`, `double`, `float`, `bool`, `date`, `datetime`, `datetimeoffset`, `time`, `guid`, `binary`, `null`.

| SQL Server type | Logical type |
|---|---|
| `nvarchar`, `varchar`, `nchar`, `char`, `ntext`, `text`, `xml` | `string` |
| `int` / `bigint` / `smallint` / `tinyint` | `int` / `long` / `short` / `byte` |
| `decimal`, `numeric`, `money`, `smallmoney` | `decimal` |
| `float` / `real` | `double` / `float` |
| `bit` | `bool` |
| `date` | `date` |
| `datetime`, `datetime2`, `smalldatetime` | `datetime` |
| `datetimeoffset` / `time` | `datetimeoffset` / `time` |
| `uniqueidentifier` | `guid` |
| `varbinary`, `binary`, `image`, `timestamp`, `rowversion` | `binary` |

Binding sets, on each expression it can type:
- `type`: the logical type;
- `sqlType`: the full SQL Server type where known, such as `nvarchar(50)` or `decimal(17,5)`;
- `nullable`: whether the **database** column (or expression) can be NULL. This is the database's answer, not EF's: the Epicor EF model marks many `NOT NULL` key columns as nullable.

A **type object** (a `cast` target) is `{ "type": "decimal", "precision": 18, "scale": 2 }`, `{ "type": "string", "length": 30, "unicode": true }` (`length: -1` is `max`), or just `{ "type": "int" }`.

## 7. Company scope

Company scope is explicit and is never inferred from a stray predicate.

**What `current` means:** every company-keyed table the query names behaves as if it held only the caller's company's rows, as if `Erp.Part` were `(SELECT * FROM Erp.Part WHERE Company = <current company>)`. That definition fixes where an explicit predicate has to go to say the same thing:
- a table reached only through inner and cross joins: in `WHERE` (or an inner join's `ON`);
- a table on the null side of an outer join: in that join's `ON`, because a `WHERE` predicate would also drop the rows the outer join adds;
- a table under a `FULL` join: in a derived table around it, because neither `ON` nor `WHERE` can say it.

The core calls these places *regions*: a query's own region, plus one for each outer join's null side.

- **Readers** turn `Company = <the current company>` into `scope.company = "current"` only when it's provably equivalent: every company-keyed table instance in every `select` (subqueries included) is constrained to the current company, directly or through a chain of `Company = Company` equalities, by a condition in its own region (a correlated subquery may lean on its outer query's tables). Otherwise the predicates stay as they are and scope is `any`. The core's `liftScope` does this for every reader; an inner join whose `ON` held only company predicates becomes a cross join, and an outer join's becomes `1 = 1`.
- "The current company" is the `context` node `company`, or a string literal equal to the caller's company (the reader then warns `W-COMPANYLITERAL`).
- **Writers** express scope their own way: BAQ implicitly, SQL with a predicate per table in its region (the core's `lowerScope`), LINQ per dialect. `liftScope(lowerScope(m))` equals `m`.

A company-keyed table is one whose catalog entry has `"companyKeyed": true` (it has a `Company` column that's part of its key).

## 8. Positions and annotations

- `span`: `{ "line": 3, "col": 7, "length": 12 }`, 1-based line and column in the reader's input. Any node may have one. Messages use it.
- `annotations`: `{ "baq": { … }, "linq": { … } }`, on the document or any node. Each language's extras (BAQ labels, display formats, subquery names) live under its own key. They make round trips through that language lossless; other writers ignore them.
- The SQL extras are written into SQL (and a BAQ) as they are, so the core checks them: `sql.hints` (a table's `WITH (…)`) and `sql.option` (the query's `OPTION (…)`) are lists of hint text made of words, numbers, `@names`, `[names]`, `'text'`, whitespace and `( ) , = . -`, with brackets that balance and no `;` or comment outside quotes; `sql.joinHint` is `LOOP`, `HASH`, `MERGE` or `REMOTE`. Anything else is `R-INVALID`. The LINQ writer's own `linq.top1` mark is never taken from its input.

## 9. Validity and limits

A model is valid when it matches `model.schema.json` and also:
- every `param` is declared in `parameters`;
- every `cte` source names an earlier CTE;
- a `keyword` appears only as a `call` argument;
- `and` and `or` have at least two arguments;
- a `context` node's `constant` is a BAQ constant from the catalog, since writers put it after `@`;
- text written into SQL or C# as it is (number literals, parameter names, `sqlType`, the SQL hints of section 8) has the form its kind allows;
- a function's number arguments (LEFT's and RIGHT's length, SUBSTRING's start and length, REPLICATE's count, STUFF's start and length, SPACE's count, ROUND's places, DATEADD's amount, DATEFROMPARTS's parts) hold no text, date, bit or other non-number literal;
- a type object's `length`, `precision` and `scale`, when it also has `sqlType`, say what `sqlType` says (`varchar(3)` with `length` 30 is refused).

There are no size limits. The core refuses, before any recursion, only a model nested too deep for the stack (`R-LIMIT-DEPTH`), because a stack overflow can't be caught and ends the app server's process.

## 10. Equality, canonical form and utilities

**Canonical form** is what Fetch hashes and what round trips compare. It is the model with:
- `span` and `annotations` removed;
- optional fields at their default removed: `false`, `null`, empty arrays, and `"all": false`, `"desc": false` and so on;
- nested `and`/`or` flattened;
- `not` over `exists`, `in`, `like`, `isNull` or `between` folded into that node's own `not` (so `NOT EXISTS` has one form), and `not not x` is `x`;
- a negated numeric literal folded into a negative literal (`unary neg` of `30` is the literal `-30`);
- keys sorted (ordinal), and written as JSON with no whitespace.

**Equality:** two models are equal when their canonical forms are equal after aliases are renamed by position (`t1`, `t2`, … in the order sources are declared, walking the query depth-first; CTEs `c1`, `c2`, …). Output column names are compared as they are, since they're part of the result.

**Utilities in the core** (all pure; each returns a new model and never changes its input):

| Utility | What it does |
|---|---|
| `validate` | Checks the model against section 9. Returns the first problem as a refusal. |
| `canonical` | The canonical form, as text. |
| `equal` | Equality, as above. |
| `bind` | Resolves every column to its source, expands stars, spells tables as the catalog does, assigns missing aliases and fills in types. Refuses unknown or ambiguous names. |
| `liftLiterals` | Returns the canonical form with each literal (except `null`, and `CONVERT` styles) replaced by a parameter `p0`, `p1`, … in canonical order, carrying the literal's value. Equal literals share one parameter, so a `GROUP BY` expression still matches its select-list twin. A literal compared with a boolean (`OpenLine = 1`) stays: it decides the query's shape (LINQ writes `x` or `!x`), not a value. Two queries that differ only in literals then have the same form apart from the parameters' values. |
| `liftScope` / `lowerScope` | Section 7, in each direction. |
| `renameAliases` | Renames aliases, given a map or by position. |

## 10. Writes

A write is a query plus a `write` header. The query gives the rows; the header says what happens to them. Transpose's binding, scope and literal lifting work on the query as on any other.

| `write.kind` | The query | The header |
|---|---|---|
| `update` | `SELECT <new values> FROM <the target table> WHERE …`: one item per column set, in order, named by the column | `set`: the columns |
| `delete` | `SELECT 1 FROM <the target table> WHERE …` | |
| `insert` | The rows: a `SELECT` (or `UNION ALL` of no-FROM `SELECT`s for `VALUES`), one item per column, in order | `schema`, `name`: the target table; `columns`: the columns |

An UPDATE or DELETE writes one table: its FROM is that table alone. Company scope on the query is company scope on the write.

- **SQL** reads `UPDATE T SET … WHERE …`, `UPDATE a SET … FROM T a WHERE …` (and `+=`, `-=`, …), `DELETE FROM T WHERE …`, `DELETE a FROM T a WHERE …`, `INSERT INTO T (cols) VALUES (…), …` and `INSERT INTO T (cols) SELECT …`, and writes the same forms.
- **LINQ** (EF Core's set-based statements) writes and reads `(from a in Db.T where … select a).ExecuteUpdate(s => s.SetProperty(a => a.X, a => value)…)`, `(…).ExecuteDelete()`, `Db.T.AddRange((rows).AsEnumerable().Select(r => new Erp.Tables.T { X = r.M, … }))` and reads `Db.T.Add(new T { X = value, … })`. The writer's output also has `write`: `rows` (the target's rows), `execute` (EF Core only), `set` (column, EF property and `value`) or `columns` (column, EF property and the row's member), `alias`, `entity`, `unfiltered` (UPDATE and DELETE: no WHERE, so every row of the table), and for an insert `clrType` and `create` (the lambda making an entity of a row).
- **LINQ on Entity Framework 6** (the `ef6` dialect) has no set-based statement and no `AddRange`, so a write is its parts, which the caller carries out row by row: `code` is the rows (UPDATE, DELETE) or the entities to add (INSERT); there is no `execute`. Each `set` value is either EF6 over the row (or a constant), or a local computed in the `prelude`, which EF6 sends as a parameter (docs/languages/LINQ.md, "Writes on EF6").
- **Assignment** (SET values and an INSERT's rows), one rule in both dialects. Where the value comes from decides how it may be converted; a value is never rounded, wrapped or given a default silently:
  - **From the row or an expression** (a column, arithmetic, a function, a union of row sources, an INSERT … SELECT): only the column's own type or a widening that is exact for every value (a wider whole number; any whole number into a decimal; a whole number of up to 32 bits into a float, of up to 16 into a real; a real into a float; a date into a datetime). Also a whole number or a decimal into a bit (0 is false, any other value true) and a bit into a number (1 or 0). A nullable value goes into a NOT NULL column and fails on a NULL row, as SQL does. Anything else is refused, asking for a `CAST` (`R-LINQ-TYPE`).
  - **Typed by the user** (a literal, or a bare parameter: Fetch lifts every literal into one): converted only when the result is exact. A literal is checked at conversion and refused when it isn't; a parameter is converted when the query runs and fails loudly when it isn't (a `FormatException` that names the value, or an `OverflowException`). Text into a date is read only in forms read the same everywhere (`yyyyMMdd`, `yyyy-MM-dd`, and ISO 8601 with a time, a time-zone mark keeping the clock time); text into a number only as invariant digits; text into a bit as `true`, `false` or digits; text into a GUID with hyphens or in braces; empty text is refused (never 0, false or 1900-01-01). Into a whole-number column only an integral value in range (`1.5` is refused; `2.0` is 2). A float literal into a decimal only when its value is exactly a decimal's; a decimal or whole literal into a float takes the nearest value, as SQL does. A whole number or a decimal into text is its invariant digits; NULL stays NULL.
  - Arithmetic or a minus of parameters is computed under `checked(...)` as a whole when the whole value is known before the query; inside a value from the row, or in an INSERT's rows, it is refused (C# would work it out without SQL's overflow check). A `CAST` the user writes is checked where it narrows.
  - An INSERT's column has the type its rows were written with: the union's, as SQL types a UNION (the highest precedence), nullable when any row can be NULL; it is the NULL constant only when every row source gives NULL. On EF6, INSERT … SELECT is written as on EF Core.
  - A parameter assigned straight to a column, or `CAST` straight to a type, takes that type (`W-PARAMTYPE`), not nullable; a value whose type nothing says is refused with a message asking for a `CAST`.
- A write is never a BAQ (`R-NOTSELECT`).