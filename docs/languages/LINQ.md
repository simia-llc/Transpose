# C# LINQ

How the LINQ writer (`src/linq/write.cs`) writes the model as C# LINQ for EF Core 10 in Epicor, and how the LINQ reader (`src/linq/read.cs`) reads it back ("Reading", below). The writer also writes Entity Framework 6 LINQ, for the Epicor versions whose data model is EF6 (Kinetic 2024.2 and 2025.2): "EF6", below.

## Writing

The output is one C# expression: query syntax in parentheses, with method calls (`.Distinct()`, `.Take(n)`, `.Concat(…)`) after it. It compiles as C# 7.3 inside an Epicor Function, with `Db` the Function's context and `Session` its session. The rows it returns are the rows the SQL returns: SEMANTICS.md says which constructs need a guard.

**Operation:** `{ "op": "writeLinq", "model": { … }, "options": { … } }`, or `{ "op": "convert", "from": "sql", "to": "linq", "input": "SELECT …" }`. The writer needs a catalog (EF's names, types, nullability and company keys; CATALOG.md): without one it refuses `R-CATALOG`.

**Output:**

```jsonc
{ "code": "(from p in Db.Part where (p.PartNum == part) select new { PartNum = p.PartNum })",
  "parameters": [ { "name": "Part", "variable": "part", "type": "string", "csType": "string" } ],
  "columns": [ { "name": "PartNum", "type": "string", "nullable": false } ],
  "notes": [ … ] }
```

- `parameters`: each model parameter as a C# variable the caller declares. `csType` is worked out from the model's type, from what the parameter is compared with, or, for a parameter assigned straight to a column (`SET X = @p`, a row of an `INSERT`) or `CAST` straight to a type, from that column or type (`W-PARAMTYPE`). A parameter used only inside other expressions is declared a string. Note for EF Core: a function of parameters only (`LEN(@t)`, `REPLACE(@t, …)`) is worked out by EF Core in C# before the query, with C#'s rules (trailing spaces count, case matters); on EF6 a write keeps these in SQL. Such a type is the column's own type, not nullable, as for a compared parameter; to write NULL, write `NULL`. Variable names never clash with a range variable.
- `columns`: the result columns in order, with their C# types.

## Options (the dialect hooks)

| Option | Default | Meaning |
|---|---|---|
| `db` | `Db` | The context expression. Fetch passes its own. |
| `company`, `user`, `plant` | `Session.CompanyID`, `.UserID`, `.PlantID` | C# for the session values that company scope and BAQ constants become. |
| `session` | `Session` | The object whose properties are the other Epicor session values, for those BAQ constants: `CompanyName`, `CountryCode`, `DefaultUOM`, `EmployeeID`, `LanguageID`, `ProductCode`, `VersionString`, `WorkstationDescription`, `WorkstationID`, `IsMultiTenant` (the reader reads them back). |
| `scope` | `explicit` | `explicit` writes `x.Company == Session.CompanyID` for every company-keyed table (MODEL.md section 7). `guard` writes none, because the caller's guard applies company scope. |
| `noTracking` | `false` | Adds `.AsNoTracking()` to every table. On EF6, to the first table of the outermost query only ("EF6", below). |
| `ef` | the catalog's `ef`, else `core` | The dialect: `core` (EF Core) or `ef6` (Entity Framework 6). Any other value refuses `R-UNKNOWNOPTION`. The live EF6 catalog answers `ef6` (CATALOG.md), so Convert in a library built for an EF6 version writes EF6 LINQ unless asked otherwise. |

## What each construct becomes

| Model | LINQ |
|---|---|
| `table` | `from p in Db.Part` |
| inner / cross `join` | `from b in Db.PartBin.Where(b => on)` (and `from b in Db.PartBin` for cross) |
| `left join` | `from b in Db.PartBin.Where(b => on).DefaultIfEmpty()` |
| `right join` | the same, with the sides swapped |
| `derived`, non-recursive `cte` | inlined as a nested query, honoring its column list |
| `where`, `having` | `where …` |
| `groupBy` | `group oh by oh.CustNum into g` (several keys: an anonymous key, `g.Key.…`); aggregates are `g.Count()`, `g.Sum(x => …)`, `g.Select(x => …).Distinct().Count()` |
| `orderBy` | `orderby a, b descending`; a set operation's by its output names |
| `distinct`, `top`, `offset`/`fetch` | `.Distinct()`, `.Take(n)`, `.Skip(n).Take(m)` |
| `union [all]`, `except`, `intersect` | `.Union`, `.Concat`, `.Except`, `.Intersect`, with every branch cast to the same named, nullable-where-needed types |
| `exists`, `in (query)`, `in (list)` | `(…).Any()`, `(…).Contains(x)`, `new[] { … }.Contains(x)` |
| scalar subquery | `(…).FirstOrDefault()`, or the aggregate over it |
| `LIKE` | `StartsWith` / `EndsWith` / `Contains` for plain patterns, else `EF.Functions.Like` |
| `bit = 1` / `bit = 0` | `x` / `!x` |
| `ISNULL`, `COALESCE` | `a ?? b`, stopping at the first argument that can't be NULL |
| `CASE` | `cond ? a : b`, chained |
| `x IS NULL`, on a `NOT NULL` value column of an outer join's missing side | `b == null` (the row is missing) |

Functions follow FUNCTIONS.md.

## Guards

These are added so the rows match SQL (SEMANTICS.md):

- `a = b` where both sides can be NULL: `a == b && a != null`. EF would match NULL with NULL.
- `a <> b`: `&& a != null` for each side that can be NULL. EF would add `OR a IS NULL`.
- `SUM(x)` over a nullable value: `g.Count(x => x != null) == 0 ? (decimal?)null : g.Sum(x => (decimal?)x)`. EF's `Sum` gives 0 where SQL gives NULL.
- `COUNT(x)` over a value that can be NULL: `g.Count(x => x != null)`.

## Workarounds

These are what LINQ can't say directly. Before writing, the writer rewrites each one into model that LINQ can say, with SQL's rows (SEMANTICS.md).

| SQL | LINQ |
|---|---|
| `a FULL JOIN b ON c` | a derived table: `(a LEFT JOIN b ON c).Concat(b rows where !(a rows where c).Any())`, projecting the columns the query uses; references become that table's columns |
| `ROW_NUMBER() OVER (PARTITION BY k ORDER BY o) AS rn` in a derived table or CTE, filtered to `rn = 1` | `from grp in (… select new { K1 = k }).Distinct() from top in (… where k == grp.K1 select row).OrderBy(o).Take(1) select new { … }`; other uses of `rn` are `1L` |
| `SUM`/`COUNT`/`MIN`/`MAX`/`AVG` `OVER (…)`, `RANK()`, `DENSE_RANK()`, a unique `ROW_NUMBER()` | a correlated subquery over the query's FROM and WHERE again (fresh aliases), restricted to the same partition and to the rows up to this one (`RANK`: strictly before, plus 1) |
| `FORMAT(d, 'yyyy-MM')` and other numeric date patterns | the parts, zero-padded and joined, NULL for NULL (FUNCTIONS.md) |
| `TOP p PERCENT` | `q.Take((int)Math.Ceiling(q.Count() * (decimal)p / 100m))` |

The window rewrite costs a subquery per row, so on large tables it's slow even though the rows are right.

## Refused

`R-LINQ-TOTAL` (only without `Erp.Company` in the catalog), `-WINDOW`, `-FULLJOIN`, `-TOPPERCENT`, `-SQLTEXT`, `-RECURSIVE`, `-TYPE`, `-FUNCTION`, `-STYLE`, `-NOTIN-NULL` and `-NOPROPERTY` (REFUSALS.md); the reader adds `-PARAMNAME`. Among windows these still refuse:
- `LAG`, `LEAD`, `NTILE` and `FIRST_VALUE`;
- `ROW_NUMBER` and `ROWS` frames whose order isn't provably unique, because SQL orders tied rows arbitrarily (the proof uses the catalog's `keys`);
- windows in grouped queries.

`WITH TIES` also still refuses.

## EF6

Kinetic 2024.2 and 2025.2 (`TRANSPOSE_EPICOR` `11.3` and `12.1`) run Entity Framework 6: an `ObjectContext` whose tables are `ObjectSet`s, with C# null semantics on (`UseCSharpNullComparisonBehavior`), so `==`, `!=` and string `+` mean what they mean on EF Core and every guard above applies unchanged. What EF6 lacks is `EF.Functions`, `EF.Constant` and `EF.Parameter`, and EF Core's habit of working out in C# any part of the query that reads no row. The `ef6` dialect writes the same queries without them.

**Output** adds two fields:

```jsonc
{ "code": "(from oh in Db.OrderHed where (oh.OrderDate >= tpV1) select new { OrderNum = oh.OrderNum })",
  "parameters": [ … ], "columns": [ … ], "notes": [ … ],
  "ef": "ef6",
  "prelude": "var tpV1 = new DateTime(2026, 1, 15);" }
```

- `prelude`: C# statements, one per line, that the caller runs before the query, in the same scope (empty when none). Each declares a local `tpV1`, `tpV2`, …, which the query uses; EF6 sends a local as a parameter typed from its value, so a decimal keeps every place. A method that holds several queries puts each prelude and query in its own block, since the names repeat. The locals' names never clash with an alias, a parameter's variable or the writer's lambdas.
- What goes in the prelude: what EF Core works out in C# before the query, with the same C# (so the same result, and the same exception for text that isn't a number): a text parameter read as a number, date or GUID; a `CAST` of a value known before the query (rounded and checked as on EF Core); date and GUID literals (EF6 doesn't translate a constructor); a function of parameters (`LTRIM(@p)`); an `IN` list known before the query (as an array: EF6 writes `IN` with its values). Comparisons and arithmetic of variables stay in the query. Nothing that reads the database's clock goes there: `GETDATE()`, `DateTime.Now` and the BAQ date constants stay in SQL, as on EF Core.

**Compiling it on Kinetic 2025.2** (`TRANSPOSE_EPICOR=12.1`)**.** Its code analyzer gives warning ECF9003 ("Usage of DbFunctions is not supported in EF Core … wrap any DbFunctions usage in conditional compilation directives") for some `DbFunctions` calls: measured on 2026-11-14, `Like`, `AddHours` and `DiffMonths` warn; `TruncateTime`, `AddDays`, `AddMonths`, `DiffDays` and `SqlFunctions` don't. Kinetic 2024.2 (`11.3`) has no such analyzer. A caller that treats warnings as failures puts the prelude and the query in the `#else` branch of `#if USE_EF_CORE` (the symbol the Epicor EF Core compile defines); the same calls there compile with no warning. Fetch does this for every EF6 read.

**Forms that differ:**

| EF Core | EF6 |
|---|---|
| `EF.Functions.Like(x, p)` | `System.Data.Entity.DbFunctions.Like(x, p)` |
| `EF.Functions.DateDiffDay(a, b)` (and Year, Month, Hour, Minute, Second, Millisecond) | `System.Data.Entity.DbFunctions.DiffDays(a, b)` (DiffYears, …); cast back to `int` where both dates can't be NULL |
| `EF.Functions.DateDiffWeek(a, b)` | `System.Data.Entity.SqlServer.SqlFunctions.DateDiff("week", a, b)` |
| `d.AddDays(n)` (and the other units) | `((DateTime)System.Data.Entity.DbFunctions.AddDays(d, n))`, the amount as `int` (EF Core casts it to `int` too) |
| `d.Date` | `((DateTime)System.Data.Entity.DbFunctions.TruncateTime(d))` |
| `d.DayOfYear` | `((int)System.Data.Entity.SqlServer.SqlFunctions.DatePart("dayofyear", d))` |
| `DateTime.Today` and the BAQ dates (`Tomorrow`, `FirstDayOfMonth`, …) | `TruncateTime(DateTime.Now)`, with `AddDays` / `AddMonths` from it: the database's date |
| `Math.Sqrt(x)`, `Math.Sign(x)` | `SqlFunctions.SquareRoot`, `SqlFunctions.Sign`, cast back to EF Core's types |
| `Convert.ToString(x)` (a number, date or GUID as text) | `((T)x).ToString()`, which EF6 writes as a CAST to text; a bit is `'1'` or `'0'`, as SQL writes it |
| `(object)x != null` (a NULL test C# would otherwise warn about) | `((T?)x).HasValue` |
| `EF.Constant(v)`, `EF.Parameter(v)` | a prelude local, or the literal itself (EF6 writes a decimal literal exactly) |
| `Db.Part.AsNoTracking()` | `System.Data.Entity.QueryableExtensions.AsNoTracking(Db.Part)`, on the first table of the outermost query only, where it runs before EF6 translates the query (a projection is never tracked anyway) |
| `new[] { a, b }.Contains(x)` with a row's value in the list | `(x == a \|\| x == b)` |

`ef6` output never contains `EF.`, `Microsoft.EntityFrameworkCore`, `ExecuteUpdate`, `ExecuteDelete`, `AddRange`, `.AsNoTracking()`, `Convert.ToHexString`, `(object)`, `DateTime.Today` or `string.Join` outside string literals: the writer refuses such output itself (`Ef6Guard`, under "Writes on EF6"), and a regression test sweeps the test corpus for them.

**Writes on EF6.** EF6 has no `ExecuteUpdate` or `ExecuteDelete`, and the Epicor EF6 context (an `ObjectContext`) has no `AddRange`. So an EF6 write comes as its parts, and the caller carries it out row by row: for `UPDATE` and `DELETE`, `write.rows` (the target's rows; `code` is the same); for `UPDATE`, each `SET` column's `value`; for `INSERT`, `write.rows`, `write.create` (the entity each row becomes, run in C# over the rows after `AsEnumerable`) and `code` (the entities to add). There is no `write.execute`.

- **A `SET` value is one of two kinds.** A value made from the row (a column, an expression of one) is EF6 over the row, which EF6 translates when it reads the rows with that value projected beside them. A value known before the query (a literal, a parameter, or functions and conversions of them, with no clock and nothing that compares) is worked out in C# in the `prelude`, conversions included, and the value is that local (`tpV1`), which EF6 sends as a parameter. So no `SET` value holds a C#-only conversion. Two kinds of value stay in the query, in a write, even when they use only parameters, because C# would give a different answer: the text functions whose result follows SQL's collation, trailing-space or whitespace rules (`REPLACE`, `CHARINDEX`, `LEN`, `LEFT`, `RIGHT`, `SUBSTRING`, `PATINDEX`, `LTRIM`, `RTRIM`, `TRIM`, `UPPER`, `LOWER`), and `ANY` / `ALL` subqueries. A read keeps them in the prelude (`CAST(LEFT(@Period, 4) AS int)` in a WHERE), as EF Core works them out.
- **Assignment** follows the one rule in `docs/MODEL.md` section 10, both dialects: a value from the row or an expression only as the column's type or an exact widening; a value the user typed converted exactly, or refused (a literal) or failing loudly (a parameter).
- **INSERT … SELECT** (an INSERT that reads a table) is written as on EF Core: `write.rows` is an EF6 read, and `write.create` makes each entity from its rows in C#, through the same assignment rule.
- **Refused:** a `SET` or an INSERT column of `SysRowID` or `SysRevID` (by column or by property: a UD table's `ForeignSysRowID` maps to `SysRowID`): the Epicor EF6 entities have no public setter for them (CS0272 against the Kinetic 2025.2 and 2024.2 assemblies), and they are the row's identity and version.
- **The writer checks its own EF6 output** before returning it (`Ef6Guard`): no EF Core form anywhere a caller runs as code (`code`, `prelude`, `create`, `set` values, an INSERT's `rows`), and no C#-only conversion (`Parse`, `Convert.To…(`, `new DateTime(`, `checked(`, …) in what runs inside the query (`code` and `rows`, `set` values). It matches forms (`EF.Functions`, `.SetProperty(`, `Convert.ToInt32(`), not bare words, so a query's own names (an alias `EF`, a column `SetProperty`) pass; string literals and comments are left out. A hit is refused (`R-LINQ-EF6`) as a writer fault. It is a regression guard over the writer's own output, not a parser.
- **Compiled offline:** a compile check builds a write set of 21 statements, plain and with literals lifted (42 compiles): SET of literals, dates, numbers, bits, floats, a GUID filter, NULL, parameters typed and untyped, a CASE, a nullable value into a NOT NULL column, a narrowing CAST of a known value, compound arithmetic, a minus of a parameter, a number parameter into text and a float literal into a decimal; DELETE with and without WHERE; INSERT … VALUES (with a NULL first row, and with rows of two number types). Of three INSERT … SELECT statements, two are written and compiled, and the third (a bigint from the row into an int column) is refused by the assignment rule (`R-LINQ-TYPE`). Each `SET` value is assigned to the entity's own property, as a caller does. All compile with no warning against the Kinetic 2025.2 and 2024.2 assemblies (2026-11-17). Whether EF6 translates each at run time is for a server run.

**Refused on EF6** (`R-LINQ-EF6`, REFUSALS.md): a `SET` value from a column that needs a conversion EF6 can't translate; `STRING_AGG`; `TOP … PERCENT`; `CONVERT` of binary to hex text (style 2); text from the row read as a number, a date or a bit (EF6 has no conversion from text); an `IN` list mixing text read as a number with a row's values; a NULL test or text of a value of unknown type.

**Limits:**
- UD columns work as on EF Core ("UD columns", below): a regenerated EF6 model splits the entity across its table and the `_UD` table, and a UD column is the row's property (`p.MyField_c`). The writer never uses the row's indexer or `UDField<T>`, which EF6 can't translate. A model not regenerated for UD columns has none to offer. Checked offline against a hand-written split mapping only.
- `keys` is the primary key only, so a `ROW_NUMBER` or `ROWS` frame refuses (`R-LINQ-WINDOW`) more often than on EF Core.
- Checked offline only: every form above compiles against the EF6 assemblies of Kinetic 2024.2 and 2025.2, and SQL Server translation of `DbFunctions.Like`, `DiffDays`, `SqlFunctions.DateDiff("week")`, `Contains` over an array and `Take` of a local was observed on those versions. The rest (`ToString()`, `TruncateTime`, `AddDays`, `DatePart`, `SquareRoot`, `Sign`, `HasValue`, `Skip` after a projection) still needs a run on a server.
- The LINQ reader reads EF Core's spellings only; reading EF6 LINQ is not done yet.

## UD columns

The Epicor EF model (Kinetic 2026.100's, and the EF6 model of Kinetic 2024.2 and 2025.2 once regenerated for UD columns) splits an entity across its table and the table's `_UD` table (entity splitting; CATALOG.md, "UD tables"). LINQ has no `Db.PartLot_UD`: a UD column is a property of the row, `p.MyJobNum_c`, and EF joins `Erp.PartLot_UD` on `SysRowID = ForeignSysRowID` itself. The model says what the SQL does: the `_UD` table is its own source.

- **Writing:** an inner join of a table and its `_UD` table on the split key is one row: no range variable for the `_UD` table, its columns written as the row's properties. Other conditions in that join's `ON` move to `where`, where they mean the same for an inner join. Any other join to a `_UD` table (a LEFT JOIN, another key, or a row already on the null side of a LEFT JOIN, whose NULL rows the inner join drops) is an ordinary join on the entity's DbSet: `from u in Db.PartLot.Where(u => p.SysRowID == u.SysRowID)`.
- **Reading:** `p.MyJobNum_c` makes the row's table `(Erp.PartLot AS p INNER JOIN Erp.PartLot_UD AS p_UD ON p.SysRowID = p_UD.ForeignSysRowID)`, once per row, in the query that has the row (also when a subquery uses the column). Joined next to the table, a row on the null side of a LEFT JOIN stays there. LINQ → model → LINQ gives the LINQ back.
- **EF's meaning:** EF reads a split entity with an inner join, so a row whose `_UD` row is missing is invisible to LINQ, on every query of that table and not just ones that use UD columns. Epicor keeps a `_UD` row for every row.

## Performance

The Epicor EF model marks key columns nullable even where the database has them `NOT NULL`. EF therefore adds null compensation (`OR (a IS NULL AND b IS NULL)`) to comparisons between columns, in joins and correlated subqueries. The rows are the same, but SQL Server can't use its indexes as well, so LINQ from nullable keys can be slow on large tables, most of all in correlated subqueries and in joins on an expression (`UPPER(…)`). The writer doesn't work around this (SEMANTICS.md).

## Reading

The grammar is everything the writer produces, so round trips work, plus what people commonly type. Adding to it never breaks a query that already reads.

The reader takes **one C# expression that is a query, or a single value over one** (`Db.Part.Count()`), over the context (`Db`, or the `db` option). It returns the bound model, with company scope lifted (MODEL.md section 7), or with scope `current` when the caller's guard applies it (`scope: "guard"`, Fetch's case). The meaning is EF Core's, not C#'s in memory and not SQL's (see "What it means", below). Every construct outside the grammar is refused: syntax with `R-LINQ-PARSE` and its position, a method or call it doesn't know with `R-LINQ-CALL`, and anything EF would run in C# with `R-LINQ-CLIENT`.

The parser is hand-written: Epicor won't let a Function call Roslyn. Bracket nesting is checked before parsing, iteratively. Chains of `&&` or `||` are read without recursion, and anything else nested too deep for the stack is refused with `R-LIMIT-DEPTH`.

**Operation:** `{ "op": "readLinq", "linq": "…", "options": { "parameters": [ { "name": "Part", "variable": "part", "type": "string" } ] } }`, or `convert` with `from: "linq"`. The options are the writer's dialect hooks: `db`, `company`, `user`, `plant`, and `scope`.

### Grammar

**Lexical:** C# identifiers, including `@verbatim` ones; integer, `L`, `m`, `d` and `f` numbers; `"…"` and `@"…"` strings; `//` and `/* */` comments. Not supported: interpolated strings (`$"…"`), character literals, `?.`, indexers and generic method calls.

**Queries:**
- `Db.Table`. `.AsNoTracking()` and `.AsQueryable()` are ignored.
- **Query syntax:** `from x in q` followed by any number of clauses, then `select e` or `group e by k`, optionally continued with `into y …`. The clauses are:
  - `from y in q` (`q.Where(…)` and `.DefaultIfEmpty()` make it a join);
  - `join y in q on a equals b`;
  - `join … into g`, where `g` is the matching rows: `from z in g.DefaultIfEmpty()` (a left join), `from z in g`, or totals (`g.Count()`, `g.Sum(o => …)`);
  - `from y in q.Where(r => r.k == x.k).OrderBy(…).Take(n)` (`.DefaultIfEmpty()` to keep rows with none): the first `n` rows per outer row, SQL's APPLY;
  - `let n = e`;
  - `where c`;
  - `orderby k [descending], …`.
- **Methods:**
  - `Where`, `Select`, `OrderBy`, `OrderByDescending`, `ThenBy`, `ThenByDescending`;
  - `Take`, `Skip`, `Distinct`;
  - `GroupBy(k)` and `GroupBy(k, e)`;
  - `Concat`, `Union`, `Except`, `Intersect`;
  - `Join(inner, o => key, i => key, (o, i) => …)`, `GroupJoin(…, (o, rows) => …)`, `SelectMany(x => rows[, (x, y) => …])`, including the left-join pattern `GroupJoin` + `SelectMany(x => x.rows.DefaultIfEmpty(), …)`;
  - `DefaultIfEmpty` (only as a join's right side).
- **Values over a query:**
  - `Count`, `LongCount` and `Any`, each with an optional condition;
  - `Sum`, `Min`, `Max` and `Average`, each with an optional selector;
  - `All(c)`, `Contains(v)`;
  - `FirstOrDefault`, `First`, `SingleOrDefault` and `Single` (a scalar subquery; only a query of one column).
- **Over a group `g`:**
  - `g.Key` (or `g.Key.Member`);
  - `g.Count(…)`, `g.LongCount(…)`, `g.Sum(x => …)`, `g.Min`, `g.Max`, `g.Average`;
  - `g.Select(x => …).Distinct().Count()` and the other aggregates over it;
  - `g.Any(c)`, `g.All(c)`.
- **A single value as the whole query:** `Db.Part.Count(…)`, `.Sum(…)`, `.Any(…)`, … read as a one-row result.

**Expressions:**
- literals, parameters, and `Session.CompanyID` / `UserID` / `PlantID` and Session's other values (`Session.WorkstationID`, …);
- `new { … }` and `new[] { … }` or `new T[] { … }` (only for `.Contains`);
- `new DateTime(y, m, d[, h, mi, s])`, `new Guid("…")`;
- `DateTime.Today`, `DateTime.Now`, `DateTime.UtcNow`, `string.Empty`;
- operators: `== != < <= > >= && || ! + - * / % & | ^ ?: ??`;
- casts to `int`, `long`, `short`, `byte`, `decimal`, `double`, `float`, `bool`, `string`, `DateTime` and `Guid`, nullable or not;
- `row == null` for an outer join's missing row.

**Methods and properties on values:**
- **Strings:** `ToUpper`, `ToLower`, `Trim`, `TrimStart`, `TrimEnd`, `Substring`, `Replace`, `IndexOf`, `StartsWith`, `EndsWith`, `Contains`, `CompareTo`, `Equals`, `Length`, `string.Compare`, `string.IsNullOrEmpty`, `string.IsNullOrWhiteSpace`, `string.Concat`.
- **Dates:** `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Date`, `AddDays`, `AddMonths`, `AddYears`, `AddHours`, `AddMinutes`, `AddSeconds`.
- **Nullables:** `Value`, `HasValue`, `GetValueOrDefault()`, `GetValueOrDefault(x)`.
- **Everything:** `ToString()`.
- **Static:** `Math.Abs`, `Round`, `Floor`, `Ceiling`, `Pow`, `Sqrt`, `Sign`; `Convert.ToString` and the other `Convert.ToX`; `EF.Functions.Like`.

### What it means

The model says what EF Core makes of the LINQ:

| LINQ | Model (as SQL) | Why |
|---|---|---|
| `a == b`, both can be NULL | `a IS NOT DISTINCT FROM b` | EF matches NULL with NULL. With a side that can't be NULL, it's `=`. |
| `a != b` (a side can be NULL) | `a IS DISTINCT FROM b` | True when one side is NULL. |
| `!c` | `NOT c`, or where a NULL makes `c` unknown, the C# answer: `!(x < 5)` is `x >= 5 OR x IS NULL` | EF follows C#: a condition on NULL is false, so its negation is true. |
| `!list.Contains(x)`, `x` can be NULL | `x NOT IN (…) OR x IS NULL` | The same rule. |
| `q.Sum(…)`, `g.Sum(…)` (values that can be NULL) | `COALESCE(SUM(…), 0)` | EF's `Sum` is 0 over no rows and over only NULLs. |
| `g.Average(x => intValue)` | `AVG(CAST(x AS float))` | EF averages whole numbers as float. |
| `s + t`, a side can be NULL | `CONCAT(s, t)` | EF's string `+` treats NULL as empty. |
| `x.Flag` as a condition | `x.Flag = 1` | |
| a condition as a value | `CASE WHEN c THEN 1 ELSE 0 END` | Unknown is false, as in EF. |
| `StartsWith("a%")` | `LIKE 'a[%]%'` | EF escapes the wildcards in the text. |
| `join … on a equals b` | `ON a = b` | EF's join keys never match NULL with NULL. |
| `row == null` | `row.<a NOT NULL column> IS NULL` | The outer join found no row. |
| `from o in X.Where(r => r.k == c.k).OrderBy(s).Take(n)` | a join to `X` numbered `ROW_NUMBER() OVER (PARTITION BY k ORDER BY s)`, up to `n` | SQL's APPLY; ties pick arbitrary rows in both. |
| `join … into g` then `g.Sum(o => …)` | `COALESCE((SELECT SUM(…) … WHERE keys match), 0)` | A correlated total, 0 when there are none. |
| `g.Any(c)` / `g.All(c)` | `COUNT(CASE WHEN c THEN 1 END) > 0` / `COUNT(CASE WHEN !c THEN 1 END) = 0` | |

The reader also recognizes the writer's own idioms so round trips come back unchanged:
- the null guards (`a != b && a != null` is `<>`);
- the `SUM` guard (`Count(…) == 0 ? null : Sum(…)` is SQL's `SUM`);
- the whole-number `AVG` cast;
- `NULLIF`, `BETWEEN`, `TOP … PERCENT`;
- the BAQ constants (`DateTime.Today.AddDays(1)`).

### Not supported

- An APPLY other than "the first n rows by an order, met with ==" (`R-APPLY`): a correlated `Distinct`, `GroupBy` or `Skip`, or a correlation that isn't an equality.
- Nested collections: a query as a value inside `Select` (Fetch returns flat rows).
- `let` over a query.
- The writer can't write a single-value query back as LINQ (`R-LINQ-TOTAL`).

## One row, and text SQL converts

- **One row.** SQL answers a `SELECT` with no `FROM`, and an aggregate over the whole query (no `GROUP BY`), with exactly one row. LINQ has no source for the first, and EF returns no row for the second when nothing matches. The writer reads them over the current company's own `Erp.Company` row, which always exists: `from One in Db.Company where One.Company1 == Session.CompanyID select new { … }`. Each whole-query aggregate becomes a scalar subquery over the query's `FROM` and `WHERE`, so SQL Server answers as SQL would (`COUNT` 0, `SUM` NULL over nothing). A query that mixes aggregates with columns outside them and has no `GROUP BY` is refused (`R-LINQ-TOTAL`); SQL Server refuses it too.
- **Text SQL converts.** Text compared with a date, used in `DATEADD`, or in an `IN` list against a date or number is `Convert.ToDateTime` / `Convert.ToInt32` / … (EF's `CONVERT`). A text parameter against a date or GUID is `DateTime.Parse(p, CultureInfo.InvariantCulture)` / `Guid.Parse(p)`, worked out before the query runs; the reader reads both back as casts. A text literal against a GUID is `new Guid("…")`.