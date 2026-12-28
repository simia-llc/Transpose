# Semantics

"Same meaning" means **the database returns the same rows**. For LINQ that means what EF Core 10 in Epicor translates the LINQ into, not what C# would do in memory: nothing may fall back to running in C# (`R-LINQ-CLIENT`).

The aim is to support as much as can be done faithfully: a guard beats a refusal, and a refusal is only for constructs no guard or rewrite can make give the same rows. For each construct this table decides one of:
- **translate**: same rows, always;
- **note**: same rows, but something is worth saying (a warning);
- **guard**: same rows only if the writer adds something (a cast, a null check), which it does;
- **refuse**: no faithful form; a refusal code.

## Nulls

| Construct | LINQ | Decision |
|---|---|---|
| `a = b`, both columns `NOT NULL` in the database | `a == b` | translate. EF adds null compensation because the Epicor EF model says these columns are nullable; the extra terms can't match when the columns are really `NOT NULL`. They do cost speed (Performance, below). |
| `a = b`, both sides can be NULL | `a == b && a != null` | **guard**: SQL drops rows where both are NULL; EF keeps them. |
| `a <> b` with a nullable side | `a != b && a != null` | **guard**: EF adds `OR a IS NULL`; SQL doesn't. One `!= null` per nullable side. |
| `x = NULL` | `false` | never true in SQL; the reader warns `W-EQNULL` and keeps it. |
| `x IS NULL` | `x == null` | translate. On a `NOT NULL` value column of an outer join's missing side, `b == null` (C# can't compare a `decimal` with null; the row itself is what's missing). |
| `SUM(x)` over no rows, or only NULLs | `Count(x => x != null) == 0 ? null : Sum(…)` | **guard**: EF's `Sum` is `COALESCE(SUM(x), 0)` even over a nullable, so SQL's NULL (as over an outer join's missing rows) would come back 0. |
| An aggregate over a whole query, no `GROUP BY` | `from One in Db.Company where One.Company == Session.CompanyID select new { N = (…).Count() }` | translate as one row (the current company's own `Erp.Company` row, which always exists) with each total a scalar subquery, which SQL Server answers as SQL would; **refuse** `R-LINQ-TOTAL` when the catalog has no `Erp.Company`. As a scalar subquery it's always translated. |
| `AVG`, `MIN`, `MAX` over no rows | on a nullable (`(decimal?)x`) | **guard**: an empty set gives NULL, as in SQL, instead of EF throwing. |
| `COUNT(x)`, `x` nullable | `Count(x => x != null)` | translate. |
| `a + b` on strings, either nullable | `(a == null \|\| b == null ? (string)null : a + b)` | translate with an IS NULL test on each side that can be NULL: EF treats NULL as empty (`COALESCE(a, '')`), SQL gives NULL. Both `NOT NULL`: plain `+`. |
| A value of another type assigned to a column (`SET`, `INSERT`'s rows): text into a date, number, bit or GUID column; a number into a text column | a value known before the query (a parameter, Fetch's lifted literals) and INSERT's rows: dates `yyyyMMdd` by `DateTime.ParseExact`, else `DateTimeOffset.Parse(t.Trim(), InvariantCulture).DateTime`; `decimal.Parse(…)`; a bit from true/false or a whole number (non-zero is 1); `Guid.ParseExact(…, "D" or "B")`; `Convert.ToString(n, InvariantCulture)`; a value from the row in `SET`: `Convert.ToInt32` / `ToInt64` / `ToInt16` / `ToByte` / `ToDouble` (EF's exact `CONVERT`) | translate with SQL Server's rules: spaces ignored; `''` is 0 for whole numbers and float, false for a bit, 1900-01-01 for a date; dates as en-US text; a time-zone mark (`Z`, `+05:00`) keeps the clock time, as SQL does for `date` and `datetime2` (never moved to the server's zone); NaN and Infinity, bare 32-digit GUIDs and anything else SQL refuses fail; NULL stays NULL. **Refuse** `R-LINQ-TYPE` for text from the row into a decimal (EF's `CONVERT(decimal(18, 2))` would round), a date (EF has no SQL for `Convert.ToDateTime`), a bit or a GUID, and a date, bit, GUID or float into text (SQL's text for those differs from C#'s). A text literal becomes the typed literal itself, read by the same rule; so does text compared with a date anywhere else (a literal, a lifted parameter, an `IN` list), on any machine. |
| `NOT p`, `NOT LIKE`, `NOT IN`, `NOT BETWEEN` | the negation pushed down to each condition | translate: C#'s `!` (and EF) is true where SQL's NOT of an unknown is still unknown, so NOT is pushed down (comparisons flip and keep their guards, De Morgan, the `not` of LIKE/IN/BETWEEN/EXISTS/IS NULL), `NOT LIKE` tests the operand outside the negation, `NOT IN` with a NULL item is false and one over a subquery whose value can be NULL adds NOT EXISTS over the NULLs (or refuses `R-LINQ-NOTIN-NULL`), `NOT BETWEEN` is `x < low \|\| x > high`. |
| `CONCAT(a, b)` | `a + b` | translate: both treat NULL as empty. |
| `ISNULL(a, b)`, `COALESCE` | `a ?? b` | translate, stopping at the first argument that can't be NULL; note `W-ISNULL-TYPE` when types differ. |

## Strings

| Construct | LINQ | Decision |
|---|---|---|
| `=`, `<`, … on strings | `==`, `string.Compare(a, b) < 0` | translate: the comparison runs in SQL, so it follows the database collation (case-insensitive, trailing spaces ignored). |
| `LIKE 'abc%'` | `StartsWith("abc")` | translate. EF escapes `%` and `_` in the argument, so the writer passes the unescaped prefix. |
| `LIKE '%abc'` / `'%abc%'` | `EndsWith` / `Contains` | translate, as above. |
| any other `LIKE` | `EF.Functions.Like(x, pattern)` | translate: passes the pattern through unchanged. |
| `LIKE … ESCAPE` | `EF.Functions.Like(x, p, esc)` | translate. |
| `LEN(s)` | `s.Length` | translate: EF emits `LEN`. |

## Numbers and types

| Construct | LINQ | Decision |
|---|---|---|
| `bit` columns | `bool` | translate: `x = 1` becomes `x`, `x = 0` becomes `!x`. |
| `int / int` | `a / b` | translate: integer division in both. |
| `decimal` arithmetic | `a * b` | translate: the arithmetic runs in SQL, so SQL's precision rules apply either way. |
| text against a whole number or float (`t.Code = 1`, `t.Code + 1`) | `Convert.ToInt32(t.Code)` | translate, as SQL converts it: EF writes `CONVERT(int, …)`. Text known before the query (parameters, session values, literals) is parsed in C# with SQL's rules (NULL stays NULL, `''` is 0). |
| text against a decimal (`t.Code = 1.2345`) | | **refuse** `R-LINQ-TYPE` for text from the row: EF writes `Convert.ToDecimal` as `CONVERT(decimal(18, 2), …)`, which would round. Text known before the query is read in C# and sent as a literal (`EF.Constant`), rounded to the decimal's own type, half away from zero, as SQL Server converts it in a comparison, an `IN` list and arithmetic (measured: `CAST(1.3 AS decimal(5,1)) = '1.25'` is true; `1.30 = '1.25'` is false). A text literal in the query (`od.UnitPrice = '1.234567'`, also in `IN`, `BETWEEN` and arithmetic) is written as that rounded decimal (`1.23457m` beside a `decimal(17,5)`). A `BETWEEN` with a text bound beside another type is written as its two comparisons, each converted as above. On EF Core an `IN` list holding such converted text is written as `=` per item (EF Core 10 can't map an inline array of computed decimals). Text with more whole digits than that type holds fails, as in SQL. **refuse** `R-LINQ-TYPE` when the decimal's SQL type isn't known (a calculation or a parameter); a text literal without places can't round and is kept. |
| `CAST(x AS decimal(p, s))` | `Math.Round(x, s)` | translate: rounds to `s` places, half away from zero, as SQL does; a bare `decimal` is `decimal(18, 0)`; `money` keeps 4. A float refuses (EF converts it to `decimal(18, 2)` first). Only a CAST written in SQL: a C# cast read from LINQ keeps C#'s meaning. |
| `CAST(x AS decimal(p, s))` that can overflow (`CAST(1000.00 AS decimal(5, 2))`) | a value known before the query: `EF.Constant(Math.Abs(v) < 10^(p-s) ? v : …)`, which throws `OverflowException` | SQL fails with an arithmetic overflow error. A value from the row passes only when its own type always fits after rounding (`decimal(p0, s0)` with `p0 - s0 <= p - s`, one digit less when rounding to fewer places can carry; tinyint 3, smallint 5, int 10, bigint 19 digits; `money` fits 14, `smallmoney` 5); otherwise, or when its type isn't known (arithmetic, a CASE), **refuse** `R-LINQ-TYPE`. Only a catalog column's type or a CAST's proves a range; a `sqlType` on a parameter or other node proves nothing. A parameter or session value is always checked in C#: a value that doesn't fit throws `OverflowException` before the query runs, where SQL would fail the query. A literal is checked now: one that doesn't fit refuses `R-LINQ-TYPE`. |
| `CAST(text AS varchar(n))` | `t.Code.Substring(0, n)` | translate: the first `n` characters, as SQL truncates. |
| `CAST(number AS varchar(n))` | `Convert.ToString(x)` | translate only when the number's longest text fits `n`: tinyint 3, smallint 6, int 11, bigint 20, `decimal(p, s)` `p + 2` (`p + 1` when `s` is 0), a date part or `x / k`, `x % k` by its range (`~x` has no known range), a literal by its own text. The length is the target's `sqlType` (`varchar(3)` is 3, a bare `varchar` 30). **Refuse** `R-LINQ-TYPE` otherwise, and for a float or a decimal of unknown type: SQL writes `*` or fails with an overflow error, which LINQ can't say. A length of `(max)` always fits. |
| A string function of a value known before the query (`LTRIM(@p)`, `UPPER(@p)`, …) | `(p == null ? (string)null : p.TrimStart())` | translate: C# works the function out before EF sends the query, where `p.TrimStart()` of a NULL `p` throws. Each argument that can be NULL is tested first, and a NULL literal argument makes the result NULL outright (C#'s `s.Replace("x", null)` would remove the text), so the result is NULL as in SQL, also when it is then read as a number (`CAST(LTRIM(@p) AS int)`) or compared. Over a row's value the function runs in SQL. |
| `CAST(text AS smallint)`, `CAST(text AS tinyint)` | text known before the query: `(t == null ? (short?)null : t.Trim().Length == 0 ? (short?)0 : short.Parse(…))` | translate, as for int: NULL stays NULL, `''` is 0, and a value out of the type's range fails, as SQL's conversion does. Text from the row: `Convert.ToInt16` / `Convert.ToByte` (EF's `CONVERT`). |
| simple `CASE x WHEN y` | | translate with each nullable side tested first: NULL never matches, as in SQL (`WHEN NULL` never does). |

## Dates

| Construct | LINQ | Decision |
|---|---|---|
| `GETDATE()` | `DateTime.Now` | translate: both the database clock. |
| `CAST(GETDATE() AS date)` | `DateTime.Today` | translate. |
| `date` vs `datetime` comparisons | | translate: the comparison runs in SQL, with SQL's conversion. |

## Query shape

| Construct | LINQ | Decision |
|---|---|---|
| `INNER JOIN` | `from x in Db.X.Where(x => on)` | translate: any `ON`, not only equalities. |
| `LEFT JOIN` | `from x in Db.X.Where(x => on).DefaultIfEmpty()` | translate. |
| `RIGHT JOIN` | swapped `LEFT JOIN` | translate. |
| `FULL JOIN` | a derived table: the left join `Concat` the right rows no left row matches (`!(…).Any()`), with the columns the query uses | translate. A side that is itself a bracketed join refuses `R-LINQ-FULLJOIN`. |
| `CROSS JOIN` | `from … from …` | translate. |
| `EXISTS` | `Any(…)` | translate. |
| `IN (subquery)` | `subquery.Contains(x)` | translate: EF writes `EXISTS`; same rows. |
| `IN (list)` | `new[] { … }.Contains(x)` | translate. |
| `UNION` / `UNION ALL` / `EXCEPT` / `INTERSECT` | `Union` / `Concat` / `Except` / `Intersect` | translate, every branch cast to the same types. `EXCEPT ALL`/`INTERSECT ALL` refuse `R-LINQ-TYPE`. |
| `DISTINCT` | `Distinct()` | translate. |
| `GROUP BY` / `HAVING` | `group … into g`, `where` on `g` | translate. |
| `COUNT(DISTINCT x)` | `g.Select(r => x).Distinct().Count()` | translate. |
| `ROW_NUMBER() OVER (PARTITION BY k ORDER BY o)` filtered to `rn = 1` (top 1 per group) | `from grp in (… select new { K1 = k }).Distinct() from top in (… where k == grp.K1 …).OrderBy(o).Take(1)` | translate: EF writes the `ROW_NUMBER` SQL back. Ties pick an arbitrary row in both. Only where the numbered table is reached through inner joins, since the filter would also drop an outer join's missing rows. |
| `SUM`, `COUNT`, `MIN`, `MAX`, `AVG` `OVER (PARTITION BY k [ORDER BY o])` (partition and running totals) | a correlated aggregate over the same rows: the query's FROM and WHERE again, the same `k`, the rows up to this one in `o` | translate: same rows, slower (a subquery per row). The default frame and `RANGE` include tied rows, as SQL does. A `ROWS` frame needs `o` unique (a catalog key it covers), since SQL adds tied rows in an arbitrary order; otherwise refuse. `AVG` of whole numbers refuses. Not in a grouped query. |
| `RANK()`, `DENSE_RANK()` | `1 +` a correlated count of the rows strictly before (`DENSE_RANK`: of their distinct values) | translate. `DENSE_RANK` only over one value that can't be NULL. |
| `ROW_NUMBER()` | `1 +` a correlated count of the rows strictly before | translate only when the ORDER BY is unique: it covers a catalog key, counting the partition and the columns WHERE fixes. SQL numbers tied rows arbitrarily. Otherwise refuse, except as top 1 per group (above). |
| other window functions (`LAG`, `LEAD`, `NTILE`, `FIRST_VALUE`, other frames) | — | **refuse** `R-LINQ-WINDOW`. |
| `TOP n` | `Take(n)` | translate; `W-TOP-NOORDER` without `ORDER BY`. |
| `TOP p PERCENT` | `q.Take((int)Math.Ceiling(q.Count() * p / 100m))` (SQL Server rounds up) | translate: EF renders it as one query. |
| `WITH TIES` | — | **refuse** `R-LINQ-TOPPERCENT`. |
| `FORMAT(d, 'yyyy-MM')` and other known `sqlText` patterns | rebuilt from parts (`Year`, `Month`, padding) | translate the numeric date patterns (FUNCTIONS.md, `FORMAT`): each part zero-padded, NULL for NULL. Patterns whose output depends on the server's culture (month and day names, `/`, `:`, one-letter standard formats) and other `sqlText` refuse `R-LINQ-SQLTEXT`. |
| `OFFSET … FETCH` | `Skip(…).Take(…)` | translate. |
| scalar subquery | correlated `FirstOrDefault()` or an aggregate | translate; see `SUM` above. |
| CTE, derived table | the query, inlined where it's used | translate. Recursive CTEs refuse `R-LINQ-RECURSIVE`. |
| duplicate `ORDER BY` keys | the first only | translate: a repeated key can't change the order. The SQL reader and writer drop them too. |

## Company scope and parameters

Company scope is MODEL.md section 7. Parameters are C# variables in LINQ: EF sends them as SQL parameters, and literals the writer lifts stay literals.

## Row order

Only `ORDER BY` guarantees an order. Writers keep `ORDER BY` exactly; they never add one. `TOP` or `OFFSET` without `ORDER BY` warns `W-TOP-NOORDER`, because which rows come back isn't defined in any language.

## Performance

Same rows isn't the same speed. The Epicor EF model marks key columns nullable even where the database has them `NOT NULL`, so EF adds null compensation (`OR (a IS NULL AND b IS NULL)`) to comparisons between columns. The rows can't change, because the columns are never NULL, but SQL Server uses its indexes less well. LINQ that compares nullable keys can therefore be slow on large tables, most of all in correlated subqueries and in joins on an expression (`UPPER(…)`).

This is a known hazard, not a wrong answer.
