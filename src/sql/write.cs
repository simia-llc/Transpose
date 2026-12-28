// SQL writer (src/sql/write.cs): the query model as canonical T-SQL (docs/languages/SQL.md, "Writing").
// Deterministic: the same model and options always give the same text. Reading the text back gives the same model.
// Company scope becomes explicit Company = @CurrentCompany predicates (the core's
// lowerScope), so a catalog is needed only for a model whose scope is "current".
// Needs: tpCore. Exposes tpSqlWrite: write(model, options, lookup, warnings) -> text; quote(name); and expr(e, hook,
// subqueryHook) -> one expression's text, for writers that print SQL expressions their own way (the BAQ writer's
// formulas): hook(node) may return a node's text (a column, a parameter), subqueryHook(query, kind) a subquery's
// ("scalar", "exists", "in", "quantified"), each instead of the SQL writer's own.
// Options: paramPrefix (default "@"); companies (a list of company IDs: company scope, and Company = @CurrentCompany,
// then read Company IN ('A', 'B'), as Fetch runs a query across the user's companies).
var tpSqlWrite = new Func<(Func<JObject, JObject, Func<string, JObject, JToken>, List<JObject>, string> write, Func<string, string> quote, Func<JToken, Func<JObject, string>, Func<JObject, string, string>, string> expr)>(() => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var reserved = new HashSet<string>(("ADD ALL ALTER AND ANY AS ASC AUTHORIZATION BACKUP BEGIN BETWEEN BREAK BROWSE BULK BY CASCADE CASE CHECK CHECKPOINT CLOSE CLUSTERED COALESCE COLLATE COLUMN COMMIT COMPUTE "
        + "CONSTRAINT CONTAINS CONTAINSTABLE CONTINUE CONVERT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER CURSOR DATABASE DBCC DEALLOCATE DECLARE DEFAULT DELETE DENY DESC DISK "
        + "DISTINCT DISTRIBUTED DOUBLE DROP DUMP ELSE END ERRLVL ESCAPE EXCEPT EXEC EXECUTE EXISTS EXIT EXTERNAL FETCH FILE FILLFACTOR FOR FOREIGN FREETEXT FREETEXTTABLE FROM FULL FUNCTION GOTO GRANT GROUP HAVING "
        + "HOLDLOCK IDENTITY IDENTITY_INSERT IDENTITYCOL IF IN INDEX INNER INSERT INTERSECT INTO IS JOIN KEY KILL LEFT LIKE LINENO LOAD MERGE NATIONAL NOCHECK NONCLUSTERED NOT NULL NULLIF OF OFF OFFSETS ON OPEN "
        + "OPENDATASOURCE OPENQUERY OPENROWSET OPENXML OPTION OR ORDER OUTER OVER PERCENT PIVOT PLAN PRECISION PRIMARY PRINT PROC PROCEDURE PUBLIC RAISERROR READ READTEXT RECONFIGURE REFERENCES REPLICATION RESTORE "
        + "RESTRICT RETURN REVERT REVOKE RIGHT ROLLBACK ROWCOUNT ROWGUIDCOL RULE SAVE SCHEMA SECURITYAUDIT SELECT SEMANTICKEYPHRASETABLE SEMANTICSIMILARITYDETAILSTABLE SEMANTICSIMILARITYTABLE SESSION_USER SET "
        + "SETUSER SHUTDOWN SOME STATISTICS SYSTEM_USER TABLE TABLESAMPLE TEXTSIZE THEN TO TOP TRAN TRANSACTION TRIGGER TRUNCATE TRY_CONVERT TSEQUAL UNION UNIQUE UNPIVOT UPDATE UPDATETEXT USE USER VALUES VARYING "
        + "VIEW WAITFOR WHEN WHERE WHILE WITH WITHIN WRITETEXT TRUE FALSE CONSTANTS").Split(' '), ci);
    var plainName = new System.Text.RegularExpressions.Regex("^[A-Za-z_][A-Za-z0-9_]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    // An identifier as SQL needs it: bare when it can be, bracketed otherwise.
    string Quote(string name) { return plainName.IsMatch(name) && !reserved.Contains(name) ? name : "[" + name.Replace("]", "]]") + "]"; }
    var callNames = new Dictionary<string, string>(StringComparer.Ordinal) {
        ["len"] = "LEN", ["left"] = "LEFT", ["right"] = "RIGHT", ["substring"] = "SUBSTRING", ["upper"] = "UPPER", ["lower"] = "LOWER", ["ltrim"] = "LTRIM", ["rtrim"] = "RTRIM",
        ["trim"] = "TRIM", ["replace"] = "REPLACE", ["charindex"] = "CHARINDEX", ["concat"] = "CONCAT", ["replicate"] = "REPLICATE", ["reverse"] = "REVERSE", ["stuff"] = "STUFF",
        ["space"] = "SPACE", ["isnull"] = "ISNULL", ["coalesce"] = "COALESCE", ["nullif"] = "NULLIF", ["getdate"] = "GETDATE", ["sysdatetime"] = "SYSDATETIME",
        ["getutcdate"] = "GETUTCDATE", ["year"] = "YEAR", ["month"] = "MONTH", ["day"] = "DAY", ["datepart"] = "DATEPART", ["dateadd"] = "DATEADD", ["datediff"] = "DATEDIFF",
        ["eomonth"] = "EOMONTH", ["datefromparts"] = "DATEFROMPARTS", ["abs"] = "ABS", ["round"] = "ROUND", ["floor"] = "FLOOR", ["ceiling"] = "CEILING", ["power"] = "POWER",
        ["sqrt"] = "SQRT", ["sign"] = "SIGN"
    };
    var aggregateNames = new Dictionary<string, string>(StringComparer.Ordinal) {
        ["count"] = "COUNT", ["countBig"] = "COUNT_BIG", ["sum"] = "SUM", ["avg"] = "AVG", ["min"] = "MIN", ["max"] = "MAX", ["stdev"] = "STDEV", ["stdevp"] = "STDEVP",
        ["var"] = "VAR", ["varp"] = "VARP", ["stringAgg"] = "STRING_AGG", ["rowNumber"] = "ROW_NUMBER", ["rank"] = "RANK", ["denseRank"] = "DENSE_RANK", ["ntile"] = "NTILE",
        ["lag"] = "LAG", ["lead"] = "LEAD", ["firstValue"] = "FIRST_VALUE", ["lastValue"] = "LAST_VALUE"
    };
    var compareOps = new Dictionary<string, string>(StringComparer.Ordinal) { ["eq"] = "=", ["ne"] = "<>", ["lt"] = "<", ["le"] = "<=", ["gt"] = ">", ["ge"] = ">=",
        ["isDistinctFrom"] = "IS DISTINCT FROM", ["isNotDistinctFrom"] = "IS NOT DISTINCT FROM" };
    var binaryOps = new Dictionary<string, (string text, int prec)>(StringComparer.Ordinal) {
        ["mul"] = ("*", 8), ["div"] = ("/", 8), ["mod"] = ("%", 8), ["add"] = ("+", 7), ["sub"] = ("-", 7), ["bitand"] = ("&", 7), ["bitor"] = ("|", 7), ["bitxor"] = ("^", 7)
    };
    // The BAQ constants the SQL reader knows, by context name (MODEL.md section 5).
    var contextNames = new Dictionary<string, string>(StringComparer.Ordinal) { ["company"] = "CurrentCompany", ["user"] = "CurrentUserID", ["plant"] = "CurrentPlant", ["today"] = "Today" };

    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    bool B(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
    // The printer: queries and expressions as text, with the hooks (null for plain SQL).
    (Func<JToken, int, string> query, Func<JToken, int, string> expr) Printer(string prefix, Func<JObject, string> hook, Func<JObject, string, string> subqueryHook, List<string> companies) {
        string Nested(JToken query, string kind, int depth) { return subqueryHook != null ? subqueryHook((JObject)query, kind) : "(" + Query(query, depth + 1) + ")"; }
        // Precedence, highest binds tightest: 10 primary, 9 unary, 8 * / %, 7 + - & ^ |, 6 predicates, 5 NOT, 4 AND, 3 OR,
        // 1 sqlText (always parenthesized as an operand, since its text can hold anything).
        (string text, int prec) Expr(JToken t, int depth) {
            tpCore.deeper(depth);
            var e = (JObject)t;
            if (hook != null) { var own = hook(e); if (own != null) return (own, 10); }
            string Sub(JToken x, int need) { var r = Expr(x, depth + 1); return r.prec >= need ? r.text : "(" + r.text + ")"; }
            string List(JToken arr, int need) { return string.Join(", ", ((arr as JArray) ?? new JArray()).Select(x => Sub(x, need))); }
            string Not(JObject x) { return B(x["not"]) ? "NOT " : ""; }
            // and/or written flat, however the model nested them, so equal models give equal text.
            List<JToken> Flat(JObject x, string kind) {
                var list = new List<JToken>(); var stack = new Stack<JToken>(); stack.Push(x);
                while (stack.Count > 0) { var y = stack.Pop(); if (S(y["kind"]) == kind) { var a = (JArray)y["args"]; for (int i = a.Count - 1; i >= 0; i--) stack.Push(a[i]); } else list.Add(y); }
                return list;
            }
            switch (S(e["kind"])) {
                case "column": return ((S(e["source"]) == null ? "" : Quote(S(e["source"])) + ".") + Quote(S(e["name"])), 10);
                case "literal": return (Literal(e), 10);
                case "param": return (prefix + S(e["name"]), 10);
                case "context":
                    if (S(e["name"]) == "baq") return (prefix + S(e["constant"]), 10);
                    if (S(e["name"]) == "now") return ("GETDATE()", 10);
                    return (prefix + contextNames[S(e["name"])], 10);
                case "keyword": return (S(e["value"]), 10);
                case "unary": {
                    var operand = Sub(e["operand"], 9);
                    var op = S(e["op"]) == "neg" ? "-" : S(e["op"]) == "plus" ? "+" : "~";
                    return (op + (operand.StartsWith("-", StringComparison.Ordinal) || operand.StartsWith("+", StringComparison.Ordinal) ? " " : "") + operand, 9);
                }
                case "binary": {
                    var op = binaryOps[S(e["op"])];
                    return (Sub(e["left"], op.prec) + " " + op.text + " " + Sub(e["right"], op.prec + 1), op.prec);
                }
                case "compare": {
                    if (companies != null && S(e["op"]) == "eq")
                        foreach (var (col, other) in new[] { (e["left"], e["right"]), (e["right"], e["left"]) })
                            if (S(col["kind"]) == "column" && ci.Equals(S(col["name"]), "Company") && S(other["kind"]) == "context" && S(other["name"]) == "company")
                                return (Sub(col, 7) + " IN (" + string.Join(", ", companies.Select(c => "'" + c.Replace("'", "''") + "'")) + ")", 6);
                    return (Sub(e["left"], 7) + " " + compareOps[S(e["op"])] + " " + Sub(e["right"], 7), 6);
                }
                case "quantified": return (Sub(e["left"], 7) + " " + compareOps[S(e["op"])] + " " + (S(e["quantifier"]) == "all" ? "ALL" : "ANY") + " " + Nested(e["query"], "quantified", depth), 6);
                case "and": return (string.Join(" AND ", Flat(e, "and").Select(x => Sub(x, 5))), 4);
                case "or": return (string.Join(" OR ", Flat(e, "or").Select(x => Sub(x, 4))), 3);
                case "not": return ("NOT (" + Expr(e["operand"], depth + 1).text + ")", 5);
                case "isNull": return (Sub(e["operand"], 7) + " IS " + Not(e) + "NULL", 6);
                case "like": return (Sub(e["operand"], 7) + " " + Not(e) + "LIKE " + Sub(e["pattern"], 7) + (e["escape"] != null ? " ESCAPE " + Sub(e["escape"], 7) : ""), 6);
                case "in": return (Sub(e["operand"], 7) + " " + Not(e) + "IN " + (e["query"] != null ? Nested(e["query"], "in", depth) : "(" + List(e["list"], 1) + ")"), 6);
                case "exists": return (Not(e) + "EXISTS " + Nested(e["query"], "exists", depth), 6);
                case "between": return (Sub(e["operand"], 7) + " " + Not(e) + "BETWEEN " + Sub(e["low"], 7) + " AND " + Sub(e["high"], 7), 6);
                case "case": {
                    var sb = new System.Text.StringBuilder("CASE");
                    if (e["operand"] != null) sb.Append(' ').Append(Sub(e["operand"], 1));
                    foreach (var w in ((JArray)e["whens"]).OfType<JObject>()) sb.Append(" WHEN ").Append(Sub(w["when"], 1)).Append(" THEN ").Append(Sub(w["then"], 1));
                    if (e["else"] != null) sb.Append(" ELSE ").Append(Sub(e["else"], 1));
                    return (sb.Append(" END").ToString(), 10);
                }
                case "cast": {
                    var type = TypeText((JObject)e["to"]);
                    var operand = Sub(e["operand"], 1);
                    if (e["style"] != null) return ((B(e["try"]) ? "TRY_CONVERT(" : "CONVERT(") + type + ", " + operand + ", " + Sub(e["style"], 1) + ")", 10);
                    return ((B(e["try"]) ? "TRY_CAST(" : "CAST(") + operand + " AS " + type + ")", 10);
                }
                case "call": return (callNames[S(e["fn"])] + "(" + List(e["args"], 1) + ")", 10);
                case "aggregate": {
                    var fn = S(e["fn"]);
                    if (e["arg"] == null) return (aggregateNames[fn] + "(*)", 10);
                    var text = aggregateNames[fn] + "(" + (B(e["distinct"]) ? "DISTINCT " : "") + Sub(e["arg"], 1) + (fn == "stringAgg" ? ", " + Sub(e["separator"], 1) : "") + ")";
                    if (fn == "stringAgg" && e["orderBy"] is JArray within && within.Count > 0) text += " WITHIN GROUP (ORDER BY " + OrderBy(within, depth) + ")";
                    return (text, 10);
                }
                case "window": {
                    var fn = S(e["fn"]);
                    var args = e["args"] as JArray;
                    var text = aggregateNames[fn] + "(" + (B(e["distinct"]) ? "DISTINCT " : "") + (args == null || args.Count == 0 ? (fn == "count" || fn == "countBig" ? "*" : "") : List(args, 1)) + ") OVER (";
                    var parts = new List<string>();
                    if (e["partitionBy"] is JArray partition && partition.Count > 0) parts.Add("PARTITION BY " + List(partition, 1));
                    if (e["orderBy"] is JArray order && order.Count > 0) parts.Add("ORDER BY " + OrderBy(order, depth));
                    if (e["frame"] is JObject frame) {
                        string Bound(JToken b) {
                            if (b.Type == JTokenType.String) return S(b) == "unboundedPreceding" ? "UNBOUNDED PRECEDING" : S(b) == "currentRow" ? "CURRENT ROW" : "UNBOUNDED FOLLOWING";
                            return b["preceding"] != null ? ((long)b["preceding"]).ToString(System.Globalization.CultureInfo.InvariantCulture) + " PRECEDING" : ((long)b["following"]).ToString(System.Globalization.CultureInfo.InvariantCulture) + " FOLLOWING";
                        }
                        var unit = S(frame["unit"]) == "rows" ? "ROWS " : "RANGE ";
                        parts.Add(frame["end"] == null ? unit + Bound(frame["start"]) : unit + "BETWEEN " + Bound(frame["start"]) + " AND " + Bound(frame["end"]));
                    }
                    return (text + string.Join(" ", parts) + ")", 10);
                }
                case "subquery": return (Nested(e["query"], "scalar", depth), 10);
                case "sqlText": {
                    var refs = (e["refs"] as JArray) ?? new JArray();
                    var text = System.Text.RegularExpressions.Regex.Replace(S(e["text"]), @"\{\{|\}\}|\{(\d+)\}", m => {
                        if (m.Value == "{{") return "{";
                        if (m.Value == "}}") return "}";
                        var r = (JObject)refs[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)];
                        return r["param"] != null ? prefix + S(r["param"]) : (S(r["source"]) == null ? "" : Quote(S(r["source"])) + ".") + Quote(S(r["name"]));
                    });
                    return (text, 1);
                }
                default: throw tpCore.refuse("INTERNAL", "Transpose bug: the SQL writer has no form for \"" + S(e["kind"]) + "\".", null);
            }
        }
        string Literal(JObject e) {
            var type = S(e["type"]); var value = e["value"];
            // A negative number is written as - and the positive one (SQL has no negative literals): -30, -CAST(5 AS bigint).
            if ((type == "int" || type == "long" || type == "decimal" || type == "double" || type == "float") && (S(value) ?? "").StartsWith("-", StringComparison.Ordinal)) {
                var positive = (JObject)e.DeepClone(); positive["value"] = S(value).Substring(1);
                return "-" + Literal(positive);
            }
            string Cast(string v, string sqlType) { return "CAST(" + v + " AS " + sqlType + ")"; }
            string Str(string v) { return "'" + v.Replace("'", "''") + "'"; }
            long n;
            switch (type) {
                case "null": return "NULL";
                case "string": return (B(e["unicode"]) ? "N" : "") + Str(S(value));
                case "bool": return Cast(B(value) ? "1" : "0", "bit");
                case "int": return S(value);
                // SQL types a bare integer as int, or as decimal past int's range, so bigint is always a CAST.
                case "long": return Cast(S(value), "bigint");
                case "decimal": {
                    var v = S(value);
                    bool isInt = long.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n) && n <= int.MaxValue;
                    return isInt ? Cast(v, "decimal") : v;
                }
                case "double": case "float": { var v = S(value); return v.IndexOf('E') >= 0 || v.IndexOf('e') >= 0 ? v : Cast(v, type == "double" ? "float" : "real"); }
                case "date": return Cast(Str(S(value)), "date");
                case "datetime": return Cast(Str(S(value)), "datetime");
                case "time": return Cast(Str(S(value)), "time");
                case "datetimeoffset": return Cast(Str(S(value)), "datetimeoffset");
                case "guid": return Cast(Str(S(value)), "uniqueidentifier");
                case "binary": return S(value);
                default: return Str(S(value));
            }
        }
        string TypeText(JObject to) {
            var text = tpCore.sqlTypeOf(to);
            if (text == null) throw tpCore.refuse("R-UNSUPPORTED", "There's no SQL type for " + S(to["type"]) + ".", null);
            return text;
        }
        string OrderBy(JArray items, int depth) {
            // A key repeated in ORDER BY can't change the order, and SQL Server refuses it: keep its first use.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var parts = new List<string>();
            foreach (var o in items.OfType<JObject>()) {
                var r = Expr(o["expr"], depth + 1);   // written once, used for both the check and the text
                if (seen.Add(r.text)) parts.Add((r.prec >= 2 ? r.text : "(" + r.text + ")") + (B(o["desc"]) ? " DESC" : ""));
            }
            return string.Join(", ", parts);
        }
        string Hints(JObject node) {
            var hints = node["annotations"]?["sql"]?["hints"] as JArray;
            return hints == null || hints.Count == 0 ? "" : " WITH (" + string.Join(", ", hints.Select(h => (string)h)) + ")";
        }
        string Source(JObject s, int depth) {
            tpCore.deeper(depth);
            string Alias(string name) { var a = S(s["alias"]); return a == null || ci.Equals(a, name) ? "" : " AS " + Quote(a); }
            switch (S(s["kind"])) {
                case "table": return (S(s["schema"]) == null ? "" : Quote(S(s["schema"])) + ".") + Quote(S(s["name"])) + Alias(S(s["name"])) + Hints(s);
                case "cte": return Quote(S(s["name"])) + Alias(S(s["name"]));
                case "derived": {
                    var cols = s["columns"] as JArray;
                    return "(" + Query(s["query"], depth + 1) + ") AS " + Quote(S(s["alias"])) + (cols != null && cols.Count > 0 ? " (" + string.Join(", ", cols.Select(c => Quote((string)c))) + ")" : "");
                }
                default: {
                    var type = S(s["type"]);
                    var right = (JObject)s["right"];
                    var rightText = Source(right, depth + 1);
                    if (S(right["kind"]) == "join") rightText = "(" + rightText + ")";
                    var hint = S(s["annotations"]?["sql"]?["joinHint"]);
                    var joinWord = (type == "inner" ? "INNER" : type == "left" ? "LEFT" : type == "right" ? "RIGHT" : type == "full" ? "FULL" : "CROSS") + (hint == null ? "" : " " + hint) + " JOIN ";
                    return Source((JObject)s["left"], depth + 1) + " " + joinWord + rightText + (s["on"] != null ? " ON " + Expr(s["on"], depth + 1).text : "");
                }
            }
        }
        string Select(JObject q, int depth) {
            var sb = new System.Text.StringBuilder("SELECT ");
            if (B(q["distinct"])) sb.Append("DISTINCT ");
            if (q["top"] is JObject top) {
                sb.Append("TOP (").Append(Expr(top["count"], depth + 1).text).Append(") ");
                if (B(top["percent"])) sb.Append("PERCENT ");
                if (B(top["withTies"])) sb.Append("WITH TIES ");
            }
            sb.Append(string.Join(", ", ((JArray)q["items"]).OfType<JObject>().Select(it => {
                if (B(it["star"])) return S(it["source"]) == null ? "*" : Quote(S(it["source"])) + ".*";
                var r = Expr(it["expr"], depth + 1);
                var name = S(it["name"]);
                bool sameName = name != null && S(it["expr"]["kind"]) == "column" && S(it["expr"]["name"]) == name;
                return r.text + (name == null || sameName ? "" : " AS " + Quote(name));
            })));
            if (q["from"] != null) sb.Append(" FROM ").Append(Source((JObject)q["from"], depth + 1));
            if (q["where"] != null) sb.Append(" WHERE ").Append(Expr(q["where"], depth + 1).text);
            if (q["groupBy"] is JArray groups && groups.Count > 0) sb.Append(" GROUP BY ").Append(string.Join(", ", groups.Select(g => Expr(g, depth + 1).text)));
            if (q["having"] != null) sb.Append(" HAVING ").Append(Expr(q["having"], depth + 1).text);
            return sb.ToString();
        }
        string Tail(JObject q, int depth) {
            var sb = new System.Text.StringBuilder();
            if (q["orderBy"] is JArray order && order.Count > 0) sb.Append(" ORDER BY ").Append(OrderBy(order, depth));
            if (q["offset"] != null) {
                sb.Append(" OFFSET ").Append(Expr(q["offset"], depth + 1).text).Append(" ROWS");
                if (q["fetch"] != null) sb.Append(" FETCH NEXT ").Append(Expr(q["fetch"], depth + 1).text).Append(" ROWS ONLY");
            }
            return sb.ToString();
        }
        string Query(JToken t, int depth) {
            tpCore.deeper(depth);
            var q = (JObject)t;
            if (S(q["kind"]) == "select") return Select(q, depth) + Tail(q, depth);
            // A set operation. INTERSECT binds tighter than UNION and EXCEPT, which are left-associative, so a left branch
            // at the same level needs no brackets; anything else, and a branch with its own ORDER BY, gets them.
            int Level(string op) { return op == "intersect" ? 2 : 1; }
            var level = Level(S(q["op"]));
            string Branch(JObject b, bool left) {
                var text = Query(b, depth + 1);
                bool sameLevelLeft = left && S(b["kind"]) == "setop" && Level(S(b["op"])) == level && b["orderBy"] == null && b["offset"] == null;
                bool plainSelect = S(b["kind"]) == "select" && b["orderBy"] == null && b["offset"] == null;
                return sameLevelLeft || plainSelect ? text : "(" + text + ")";
            }
            var word = S(q["op"]) == "union" ? (B(q["all"]) ? "UNION ALL" : "UNION") : S(q["op"]) == "except" ? "EXCEPT" : "INTERSECT";
            return Branch((JObject)q["left"], true) + " " + word + " " + Branch((JObject)q["right"], false) + Tail(q, depth);
        }
        return (Query, (x, depth) => Expr(x, depth).text);
    }
    string Write(JObject input, JObject options, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var model = tpCore.validate(input);
        var opts = options ?? new JObject();
        var prefix = opts["paramPrefix"] != null && opts["paramPrefix"].Type == JTokenType.String ? (string)opts["paramPrefix"] : "@";
        if (S(model["scope"]["company"]) == "current") {
            if (lookup == null) throw tpCore.refuse("R-CATALOG", "Writing a company-scoped query as SQL needs a catalog, to know which tables are company-keyed.", null);
            model = tpCore.lowerScope(model, lookup);
        }
        var companies = opts["companies"] is JArray list && list.Count > 0 ? list.Select(c => (string)c).ToList() : null;
        var printer = Printer(prefix, null, null, companies);
        var Query = printer.query;
        var sql = new System.Text.StringBuilder();
        if (model["with"] is JArray with && with.Count > 0)
            sql.Append("WITH ").Append(string.Join(", ", with.OfType<JObject>().Select(c => {
                var cols = c["columns"] as JArray;
                return Quote(S(c["name"])) + (cols != null && cols.Count > 0 ? " (" + string.Join(", ", cols.Select(x => Quote((string)x))) + ")" : "") + " AS (" + Query(c["query"], 2) + ")";
            }))).Append(' ');
        // A write (MODEL.md section 10): UPDATE and DELETE name their table's alias and FROM it; INSERT takes its rows' query.
        if (model["write"] is JObject wr) {
            var q = (JObject)model["query"];
            string Table(JObject s) { return (S(s["schema"]) == null ? "" : Quote(S(s["schema"])) + ".") + Quote(S(s["name"])); }
            string Where() { return q["where"] != null ? " WHERE " + printer.expr(q["where"], 2) : ""; }
            switch (S(wr["kind"])) {
                case "update": {
                    var src = (JObject)q["from"]; var alias = S(src["alias"]);
                    var items = (JArray)q["items"]; var set = (JArray)wr["set"];
                    sql.Append("UPDATE ").Append(alias != null ? Quote(alias) : Table(src)).Append(" SET ")
                       .Append(string.Join(", ", set.Select((c, i) => Quote((string)c) + " = " + printer.expr(items[i]["expr"], 2))));
                    if (alias != null) sql.Append(" FROM ").Append(Table(src)).Append(" AS ").Append(Quote(alias));
                    return sql.Append(Where()).ToString();
                }
                case "delete": {
                    var src = (JObject)q["from"]; var alias = S(src["alias"]);
                    sql.Append(alias != null ? "DELETE " + Quote(alias) + " FROM " + Table(src) + " AS " + Quote(alias) : "DELETE FROM " + Table(src));
                    return sql.Append(Where()).ToString();
                }
                default:
                    return sql.Append("INSERT INTO ").Append(Table(wr)).Append(" (").Append(string.Join(", ", ((JArray)wr["columns"]).Select(c => Quote((string)c)))).Append(") ")
                        .Append(Query(q, 1)).ToString();
            }
        }
        sql.Append(Query(model["query"], 1));
        if (model["annotations"]?["sql"]?["option"] is JArray option && option.Count > 0) sql.Append(" OPTION (").Append(string.Join(", ", option.Select(o => (string)o))).Append(')');
        return sql.ToString();
    }
    return (Write, Quote, (e, hook, subqueryHook) => Printer("@", hook, subqueryHook, null).expr(e, 1));
})();
