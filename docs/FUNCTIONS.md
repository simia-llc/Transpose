# Functions

The model's `call` node names a scalar function from this fixed catalog, by its canonical lower-case name. A function that isn't here isn't in the model: the SQL reader keeps it as `sqlText` (MODEL.md section 5), which the SQL and BAQ writers can emit and the LINQ writer refuses.

Aggregates (`count`, `sum`, …) and window functions have their own node kinds and are covered in [SEMANTICS.md](SEMANTICS.md).

**Columns:**
- **SQL** is how SQL Server spells it; the SQL reader accepts exactly these spellings (case-insensitive) and the SQL writer emits them.
- **Result** is the result's logical type; `T` means "the type of the first argument".
- **LINQ** is what the LINQ writer emits and the LINQ reader accepts, and what EF Core 10 translates it back into. "—" means the LINQ writer refuses it with `R-LINQ-FUNCTION`.
- **BAQ** says whether a BAQ calculated field can hold it (BAQ formulas are SQL, so almost everything can).

## Strings

| Name | SQL | Result | LINQ | BAQ | Notes |
|---|---|---|---|---|---|
| `len` | `LEN(s)` | `int` | `s.Length` | yes | EF emits `CAST(LEN(s) AS int)`. SQL's `LEN` ignores trailing spaces, and so does EF's translation, so the rows agree for a column. C# in memory would not, and EF Core works out `LEN` of parameters only in C# before the query (trailing spaces count), a known difference. |
| `left` | `LEFT(s, n)` | `string` | `s.Substring(0, n)` | yes | SQL returns the whole string when `n` exceeds its length; EF's `SUBSTRING` does the same once translated. Worked out in C# (a value with no row in it) it is `(s.Length <= n ? s : s.Substring(0, n))`, SQL's result, so an EF6 write may compute it in the prelude. `RIGHT` likewise: `(s.Length <= n ? s : s.Substring(s.Length - n))`. |
| `right` | `RIGHT(s, n)` | `string` | `s.Substring(s.Length - n, n)` | yes | `SUBSTRING(s, LEN(s) - n + 1, n)` once translated: all of `s` when `n` is longer, as `RIGHT`. `LEN` ignores trailing spaces, so a value ending in spaces gives other characters than `RIGHT`'s: warned as `W-LINQ-RIGHT`. |
| `substring` | `SUBSTRING(s, start, n)` | `string` | `s.Substring(start - 1, n)` | yes | 1-based in SQL, 0-based in C#. EF emits `SUBSTRING(s, x + 1, n)`. |
| `upper` / `lower` | `UPPER(s)` / `LOWER(s)` | `string` | `s.ToUpper()` / `s.ToLower()` | yes | |
| `ltrim` / `rtrim` / `trim` | `LTRIM(s)` / `RTRIM(s)` / `TRIM(s)` | `string` | `s.TrimStart()` / `s.TrimEnd()` / `s.Trim()` | yes | EF emits `LTRIM(RTRIM(s))` for `Trim()`. Only the one-argument forms. |
| `replace` | `REPLACE(s, a, b)` | `string` | `s.Replace(a, b)` | yes | Comparison follows the collation (case-insensitive) in SQL. Of parameters only, EF Core works it out in C# (case-sensitive), a known difference. |
| `charindex` | `CHARINDEX(find, s)` | `int` | `s.IndexOf(find) + 1` | yes | Argument order is reversed. Only the two-argument form. |
| `concat` | `CONCAT(a, b, …)` | `string` | `a + b + …` | yes | `CONCAT` treats NULL as empty, and so does EF's `+`, so this one is safe. SQL's `+` is not: see SEMANTICS.md. |
| `replicate` | `REPLICATE(s, n)` | `string` | — | yes | |
| `reverse` | `REVERSE(s)` | `string` | — | yes | |
| `stuff` | `STUFF(s, start, n, t)` | `string` | — | yes | |
| `space` | `SPACE(n)` | `string` | — | yes | |

## Null handling

| Name | SQL | Result | LINQ | BAQ | Notes |
|---|---|---|---|---|---|
| `isnull` | `ISNULL(a, b)` | `T` | `a ?? b` | yes | `ISNULL` takes the first argument's type and length (it can truncate `b`); `??` becomes `COALESCE`, which takes the higher-precedence type. Flagged `W-ISNULL-TYPE` when the types differ, or for text when the second isn't known to fit the first's length (a literal no longer than it, or a value of the same SQL type). |
| `coalesce` | `COALESCE(a, b, …)` | common type | `a ?? b ?? …` | yes | |
| `nullif` | `NULLIF(a, b)` | `T` | `a == b ? null : a` | yes | |
| `iif` | `IIF(c, a, b)` | common type | `c ? a : b` | yes | Stored in the model as a `case`, not a `call`: readers rewrite it. |

## Dates and times

| Name | SQL | Result | LINQ | BAQ | Notes |
|---|---|---|---|---|---|
| `getdate` | `GETDATE()` | `datetime` | `DateTime.Now` | yes | Both are the database clock once translated. It stays a call; the `context` node `now` is for BAQ's `Constants.Now`, which the SQL writer also writes as `GETDATE()`. |
| `sysdatetime` | `SYSDATETIME()` | `datetime` | `DateTime.Now` | yes | Precision differs (`datetime2`); flagged when compared with `datetime` columns. |
| `getutcdate` | `GETUTCDATE()` | `datetime` | `DateTime.UtcNow` | yes | |
| `year` / `month` / `day` | `YEAR(d)` / `MONTH(d)` / `DAY(d)` | `int` | `d.Year` / `d.Month` / `d.Day` (`d.Value.Year` when nullable) | yes | EF emits `DATEPART(year, d)`. |
| `datepart` | `DATEPART(unit, d)` | `int` | `d.Year` … for `year`, `month`, `day`, `hour`, `minute`, `second`, `millisecond`, `dayofyear`; `quarter` as `(d.Month - 1) / 3 + 1`; `weekday` as `EF.Functions.DateDiffDay(new DateTime(1900, 1, 7), d) % 7 + 1` | yes | `unit` is a `keyword`. `weekday` assumes SQL Server's default `DATEFIRST 7` (Sunday is 1). `week` and `iso_week`: —. |
| `dateadd` | `DATEADD(unit, n, d)` | type of `d` | `d.AddDays(n)`, `AddMonths`, `AddYears`, `AddHours`, `AddMinutes`, `AddSeconds`, `AddMilliseconds`; `week` as `AddDays(7 * n)`, `quarter` as `AddMonths(3 * n)` | yes | EF emits `DATEADD(day, CAST(n AS int), d)`. A nullable or decimal `n` is cast to the method's parameter type. On `CONVERT(varchar, date, <date style>)` (SQL reads the text back as that date) it is `d.Date`. |
| `datediff` | `DATEDIFF(unit, a, b)` | `int` | `EF.Functions.DateDiffDay(a, b)` and siblings (year, month, week, day, hour, minute, second, millisecond) | yes | Needs `Microsoft.EntityFrameworkCore.SqlServer` in the consumer (Fetch's FetchTransient references it). Both arguments must be dates. |
| `eomonth` | `EOMONTH(d)` | `date` | — | yes | |
| `datefromparts` | `DATEFROMPARTS(y, m, d)` | `date` | `new DateTime(y, m, d)` | yes | |

## Numbers

| Name | SQL | Result | LINQ | BAQ | Notes |
|---|---|---|---|---|---|
| `abs` | `ABS(x)` | `T` | `Math.Abs(x)` | yes | |
| `round` | `ROUND(x, n)` | `T` | `Math.Round(x, n)` over the row; `Math.Round(x, n, MidpointRounding.AwayFromZero)` for a value worked out in C# | yes | SQL rounds half away from zero (`ROUND(2.345, 2)` is 2.35). Over the row EF translates `Math.Round(x, n)` to `ROUND`. A value with no row in it is worked out in C# (EF Core before the query, EF6 in the prelude), so it is written with SQL's midpoint rule. The three-argument (truncating) form is —. |
| `floor` / `ceiling` | `FLOOR(x)` / `CEILING(x)` | `T` | `Math.Floor(x)` / `Math.Ceiling(x)` | yes | |
| `power` | `POWER(x, y)` | `x`'s type | `Math.Pow(x, y)` | yes | SQL's result takes `x`'s type; `Math.Pow` is `double`. |
| (`CHAR`) | `CHAR(n)`, `NCHAR(n)` with a number 0–127 | `string` | a text literal | — | Read as the character itself (`CHAR(10)` is a line break); any other `CHAR` stays SQL text. |
| (`STRING_AGG`) | `STRING_AGG(x, sep) [WITHIN GROUP (ORDER BY k)]` | `string` | `string.Join(sep, g.Where(r => x != null)[.OrderBy(r => k)].Select(r => x))` | yes | An aggregate; text values only. A group whose values are all NULL is NULL, as in SQL: a value that can be NULL is guarded with `g.Count(r => x != null) == 0 ? (string)null : …`. |
| `sqrt` | `SQRT(x)` | `double` | `Math.Sqrt(x)` | yes | |
| `sign` | `SIGN(x)` | `T` | `Math.Sign(x)` | yes | |

## Conversions

`CAST`, `CONVERT`, `TRY_CAST` and `TRY_CONVERT` are `cast` nodes, not calls. `CONVERT`'s style argument is kept (`style`). The LINQ writer:
- ignores a style between types that aren't text (SQL does too);
- writes a date to text with styles 1, 3, 8, 10, 20, 23, 24, 101, 102, 103, 108, 110, 111, 112 and 120 from the date's parts, each zero-padded (`d.Month < 10 ? "0" : ""` and `ToString()`, all translated);
- writes binary to text with style 2 (hex, the Epicor "LobVersion" fields over `SysRevID`) as `Convert.ToHexString(b)`, which EF evaluates in the final projection only, and which the LINQ reader reads back as style 2;
- refuses other styles and reading text with a style (`R-LINQ-STYLE`);
- keeps SQL's overflow error for `decimal(p, s)` and SQL's length for a number written as text: a CAST that can overflow, or a number whose longest text doesn't fit the length, is refused (`R-LINQ-TYPE`) unless the value is known before the query (SEMANTICS.md, "Numbers and types").

The string functions written as instance methods (`len`, `left`, `right`, `substring`, `upper`, `lower`, `ltrim`, `rtrim`, `trim`, `replace`, `charindex`) test a NULL first when C# works them out itself, over parameters and session values only: `(p == null ? (string)null : p.TrimStart())`, so the result is SQL's NULL rather than an exception. A NULL literal argument makes any of them NULL outright.

A number argument (a length, a count of places, DATEADD's amount) is written from a number literal's validated digits, cast to `int` when it isn't an int literal (SQL truncates it too); any other literal there is refused.

`CONVERT(int, datetime)` is days since 1900-01-01 rounded to the nearest day: `EF.Functions.DateDiffDay(1900-01-01, d.AddHours(12))`. A number and a bit convert as `x != 0` and `b ? 1 : 0`.

The Epicor `Ice.StringTime(seconds, 'HH:MM:SS' | 'HH:MM')` (a time of day kept as seconds since midnight) is read as the padded hours, minutes and seconds written out, so every language can say it.

## Not in the catalog

Everything else, including `FORMAT`, `STRING_SPLIT`, `JSON_VALUE`, `ISNUMERIC`, `ISDATE`, `NEWID` and user-defined functions, is `sqlText` or a refusal:
- `sqlText` when the function is a plain scalar call whose arguments bind (the SQL reader lists its column references);
- `R-UNSUPPORTED` otherwise (table-valued functions are `R-TVF`).

### `FORMAT` in LINQ

`FORMAT(d, 'pattern')` stays `sqlText` in the model. The LINQ writer rebuilds it from the date's parts when `d` is a `date` or `datetime` column and the pattern holds only these:

| In the pattern | Written as |
|---|---|
| `yyyy`, `yy`, `y` | the year (four digits, zero-padded), the year mod 100 (two digits, zero-padded), the year mod 100 |
| `MM`, `M`, `dd`, `d` | month and day, zero-padded to two digits or not |
| `HH`, `H`, `mm`, `m`, `ss`, `s` | hour (24-hour), minute and second, zero-padded or not; zeros for a `date` |
| `-`, ` `, `.`, `,`, `_` | themselves |

The result is NULL when `d` is. Anything else refuses `R-LINQ-SQLTEXT`, because its output depends on the server's culture: month and day names, `/` and `:` (the culture's separators), 12-hour clocks, one-letter standard formats, number formats and a culture argument.
