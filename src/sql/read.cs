// SQL reader (src/sql/read.cs): T-SQL text into the query model (docs/MODEL.md, docs/languages/SQL.md).
// ScriptDom parses; a typed walk (no reflection) turns the node types Transpose supports into the model and refuses the
// rest with a stable code and the span it came from. The core then binds the model to the catalog and lifts company
// scope. Needs: tpCore. Exposes tpSqlRead: read(sql, options, lookup, warnings) -> the bound model.
// Options: paramTypes { name: text|int|decimal|date|bool or a logical type }.
var tpSqlRead = new Func<(Func<string, JObject, Func<string, JObject, JToken>, List<JObject>, JObject> read, int maxOperatorRun)>(() => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    // ScriptDom recurses once per term of an operator chain; on an Epicor Function's 16 MB stack it overflows near 104,000 terms, so a
    // run of operators at one bracket level is refused past half that.
    var maxOperatorRun = 50000;
    // The BAQ constants SQL may name as @Name or Constants.Name, with their context names: the core's table.
    var constants = tpCore.baqConstants;
    // Scalar functions with a model form (docs/FUNCTIONS.md); anything else becomes sqlText.
    var calls = new Dictionary<string, string>(ci) {
        ["LEN"] = "len", ["SUBSTRING"] = "substring", ["UPPER"] = "upper", ["LOWER"] = "lower", ["LTRIM"] = "ltrim", ["RTRIM"] = "rtrim", ["TRIM"] = "trim",
        ["REPLACE"] = "replace", ["CHARINDEX"] = "charindex", ["CONCAT"] = "concat", ["REPLICATE"] = "replicate", ["REVERSE"] = "reverse", ["STUFF"] = "stuff", ["SPACE"] = "space",
        ["ISNULL"] = "isnull", ["GETDATE"] = "getdate", ["SYSDATETIME"] = "sysdatetime", ["GETUTCDATE"] = "getutcdate",
        ["YEAR"] = "year", ["MONTH"] = "month", ["DAY"] = "day", ["DATEPART"] = "datepart", ["DATEADD"] = "dateadd", ["DATEDIFF"] = "datediff",
        ["EOMONTH"] = "eomonth", ["DATEFROMPARTS"] = "datefromparts", ["ABS"] = "abs", ["ROUND"] = "round", ["FLOOR"] = "floor", ["CEILING"] = "ceiling",
        ["POWER"] = "power", ["SQRT"] = "sqrt", ["SIGN"] = "sign", ["SYSUTCDATETIME"] = "getutcdate"
    };
    var aggregates = new Dictionary<string, string>(ci) { ["COUNT"] = "count", ["COUNT_BIG"] = "countBig", ["SUM"] = "sum", ["AVG"] = "avg", ["MIN"] = "min", ["MAX"] = "max",
        ["STDEV"] = "stdev", ["STDEVP"] = "stdevp", ["VAR"] = "var", ["VARP"] = "varp", ["STRING_AGG"] = "stringAgg" };
    var windowOnly = new Dictionary<string, string>(ci) { ["ROW_NUMBER"] = "rowNumber", ["RANK"] = "rank", ["DENSE_RANK"] = "denseRank", ["NTILE"] = "ntile",
        ["LAG"] = "lag", ["LEAD"] = "lead", ["FIRST_VALUE"] = "firstValue", ["LAST_VALUE"] = "lastValue" };
    var units = new Dictionary<string, string>(ci) {
        ["year"] = "year", ["yy"] = "year", ["yyyy"] = "year", ["quarter"] = "quarter", ["qq"] = "quarter", ["q"] = "quarter", ["month"] = "month", ["mm"] = "month", ["m"] = "month",
        ["dayofyear"] = "dayofyear", ["dy"] = "dayofyear", ["y"] = "dayofyear", ["day"] = "day", ["dd"] = "day", ["d"] = "day", ["week"] = "week", ["wk"] = "week", ["ww"] = "week",
        ["weekday"] = "weekday", ["dw"] = "weekday", ["w"] = "weekday", ["hour"] = "hour", ["hh"] = "hour", ["minute"] = "minute", ["mi"] = "minute", ["n"] = "minute",
        ["second"] = "second", ["ss"] = "second", ["s"] = "second", ["millisecond"] = "millisecond", ["ms"] = "millisecond", ["microsecond"] = "microsecond", ["mcs"] = "microsecond",
        ["nanosecond"] = "nanosecond", ["ns"] = "nanosecond"
    };

    JObject Read(string sqlText, JObject options, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var text = sqlText ?? "";
        var opts = options ?? new JObject();
        var paramTypes = opts["paramTypes"] as JObject;
        if (text.Trim().TrimEnd(';').Trim().Length == 0) throw tpCore.refuse("R-EMPTY", "Enter a SELECT statement.", null);

        JObject Span(int line, int col, int length) { return line > 0 ? new JObject { ["line"] = line, ["col"] = col, ["length"] = length } : null; }
        JObject SpanOf(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment f) { return f == null ? null : Span(f.StartLine, f.StartColumn, Math.Max(0, f.FragmentLength)); }
        Exception Fail(string code, string message, Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment at) { return tpCore.refuse(code, message, SpanOf(at)); }
        string SourceOf(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment f) {
            if (f == null || f.StartOffset < 0 || f.FragmentLength <= 0 || f.StartOffset + f.FragmentLength > text.Length) return "";
            return System.Text.RegularExpressions.Regex.Replace(text.Substring(f.StartOffset, f.FragmentLength), @"\s+", " ").Trim();
        }
        JObject At(JObject node, Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment f) { var s = SpanOf(f); if (s != null) node["span"] = s; return node; }

        // ---------- crash safety, before ScriptDom recurses ----------
        IList<Microsoft.SqlServer.TransactSql.ScriptDom.ParseError> tokenErrors;
        IList<Microsoft.SqlServer.TransactSql.ScriptDom.TSqlParserToken> tokens;
        using (var reader = new System.IO.StringReader(text)) tokens = new Microsoft.SqlServer.TransactSql.ScriptDom.TSql160Parser(true).GetTokenStream(reader, out tokenErrors);
        {
            int depth = 0; var runs = new List<int> { 0 };
            foreach (var t in tokens) {
                switch (t.TokenType) {
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.LeftParenthesis:
                        if (++depth > tpCore.limits.maxBrackets)
                            throw tpCore.refuse("R-LIMIT-DEPTH", "The SQL nests brackets more than " + tpCore.limits.maxBrackets.ToString(inv) + " deep, deeper than the server can parse safely.", Span(t.Line, t.Column, 1));
                        if (runs.Count <= depth) runs.Add(0); else runs[depth] = 0;
                        break;
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.RightParenthesis: if (depth > 0) depth--; break;
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Or: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.And:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Plus: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Minus:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Star: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Divide:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.PercentSign: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Ampersand:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.VerticalLine: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Circumflex:
                        if (++runs[depth] > maxOperatorRun)
                            throw tpCore.refuse("R-LIMIT-DEPTH", "The SQL chains more than " + maxOperatorRun.ToString(inv) + " operators in one expression, more than the server can parse safely.", Span(t.Line, t.Column, 1));
                        break;
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Comma: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Select:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.From: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Where:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.On: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.When:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Then: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Else:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Group: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Having:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Order: case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Union:
                    case Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Semicolon:
                        runs[depth] = 0; break;
                }
            }
        }

        // ---------- parse and statement shape ----------
        IList<Microsoft.SqlServer.TransactSql.ScriptDom.ParseError> parseErrors;
        Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment root;
        using (var reader = new System.IO.StringReader(text)) root = new Microsoft.SqlServer.TransactSql.ScriptDom.TSql160Parser(true).Parse(reader, out parseErrors);
        if (parseErrors.Count > 0) {
            var first = parseErrors[0];
            // Common mistakes get a sentence that says what to write; the parser's own text follows it.
            var before = text.Substring(0, Math.Max(0, Math.Min(first.Offset, text.Length)));
            var after = text.Substring(before.Length);
            string hint = null;
            if (System.Text.RegularExpressions.Regex.IsMatch(before, @"\bSELECT(\s+DISTINCT)?(\s+TOP\s*(\(\s*\d+\s*\)|\d+)(\s+PERCENT)?)?\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                && System.Text.RegularExpressions.Regex.IsMatch(after, @"^\s*FROM\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                hint = "SELECT needs a column list before FROM; use * for all columns (SELECT TOP 10 * FROM …).";
            else if (System.Text.RegularExpressions.Regex.IsMatch(before, @",\s*$") && System.Text.RegularExpressions.Regex.IsMatch(after, @"^\s*((FROM|WHERE|GROUP|ORDER|HAVING)\b|\))", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                hint = "There's a comma with nothing after it; remove the last comma.";
            else if (after.Trim().Length == 0)
                hint = "The statement ends too early; something is missing at the end.";
            else if (System.Text.RegularExpressions.Regex.IsMatch(after, @"^\s*WHERE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(before, @"\b(GROUP\s+BY|ORDER\s+BY)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                hint = "WHERE comes before GROUP BY and ORDER BY.";
            throw tpCore.refuse("R-PARSE", (hint == null ? "" : hint + " ") + "The SQL doesn't parse: " + string.Join("; ", parseErrors.Take(3).Select(pe => "line " + pe.Line.ToString(inv) + ", col " + pe.Column.ToString(inv) + ": " + pe.Message)), Span(first.Line, first.Column, 1));
        }
        var script = root as Microsoft.SqlServer.TransactSql.ScriptDom.TSqlScript;
        var statements = script == null ? new List<Microsoft.SqlServer.TransactSql.ScriptDom.TSqlStatement>() : script.Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count == 0) throw tpCore.refuse("R-EMPTY", "Enter a SELECT statement (the text holds only comments or whitespace).", null);
        if (script.Batches.Count > 1 || statements.Count > 1) {
            bool declares = statements.Any(st => st is Microsoft.SqlServer.TransactSql.ScriptDom.DeclareVariableStatement || st is Microsoft.SqlServer.TransactSql.ScriptDom.SetVariableStatement);
            throw Fail("R-MULTI", declares ? "Give exactly one SELECT. Remove the DECLARE/SET lines: every @variable becomes a parameter."
                : "Give exactly one SELECT statement (found " + statements.Count.ToString(inv) + (script.Batches.Count > 1 ? " in " + script.Batches.Count.ToString(inv) + " batches" : "") + ").", statements[1]);
        }
        var statement = statements[0];
        var select = statement as Microsoft.SqlServer.TransactSql.ScriptDom.SelectStatement;
        // Writes (MODEL.md section 10): UPDATE, DELETE and INSERT, read as their rows' query plus a write header.
        var upd = statement as Microsoft.SqlServer.TransactSql.ScriptDom.UpdateStatement;
        var del = statement as Microsoft.SqlServer.TransactSql.ScriptDom.DeleteStatement;
        var ins = statement as Microsoft.SqlServer.TransactSql.ScriptDom.InsertStatement;
        bool writing = upd != null || del != null || ins != null;
        if (select == null && !writing) {
            string what = statement is Microsoft.SqlServer.TransactSql.ScriptDom.InsertStatement ? "an INSERT" : statement is Microsoft.SqlServer.TransactSql.ScriptDom.UpdateStatement ? "an UPDATE"
                : statement is Microsoft.SqlServer.TransactSql.ScriptDom.DeleteStatement ? "a DELETE" : statement is Microsoft.SqlServer.TransactSql.ScriptDom.MergeStatement ? "a MERGE"
                : statement is Microsoft.SqlServer.TransactSql.ScriptDom.ExecuteStatement ? "an EXEC" : statement is Microsoft.SqlServer.TransactSql.ScriptDom.DeclareVariableStatement ? "a DECLARE"
                : statement is Microsoft.SqlServer.TransactSql.ScriptDom.SetVariableStatement ? "a SET" : "a different kind of statement";
            throw Fail("R-NOTSELECT", "Only a SELECT (or WITH … SELECT), an UPDATE, a DELETE or an INSERT can be read; this is " + what + ".", statement);
        }
        if (select != null && select.Into != null) throw Fail("R-INTO", "SELECT … INTO creates a table. Remove the INTO.", select.Into);
        if (select != null && select.ComputeClauses != null && select.ComputeClauses.Count > 0) throw Fail("R-FORCLAUSE", "COMPUTE isn't supported.", select.ComputeClauses[0]);

        // ---------- the typed walk ----------
        var parameters = new List<JObject>();
        var paramIndex = new Dictionary<string, JObject>(ci);
        var cteNames = new List<string>();
        string recursing = null; bool recursive = false;
        var sourceNames = new HashSet<string>(ci);   // every source name in the statement: a table aliased Constants isn't BAQ constants
        string database = null; bool databaseAsked = false;
        string LogicalOf(string declared) {
            switch ((declared ?? "").ToLowerInvariant()) {
                case "text": case "nvarchar": case "varchar": return "string";
                case "": return null;
                default: return tpCore.logicalType(declared) ?? declared.ToLowerInvariant();
            }
        }
        JObject Param(string name, Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment at) {
            JObject p;
            if (!paramIndex.TryGetValue(name, out p)) {
                p = new JObject { ["name"] = name };
                var declared = paramTypes == null ? null : paramTypes[name] as JValue;
                var type = declared != null && declared.Type == JTokenType.String ? LogicalOf((string)declared) : null;
                if (type != null) p["type"] = type;
                parameters.Add(p); paramIndex[name] = p;
            }
            return At(new JObject { ["kind"] = "param", ["name"] = (string)p["name"] }, at);
        }
        JObject Constant(string name, Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment at) {
            var c = constants[name];
            var node = new JObject { ["kind"] = "context", ["name"] = c.context };
            if (c.context == "baq") { node["constant"] = constants.Keys.First(k => ci.Equals(k, name)); node["type"] = c.type; }
            return At(node, at);
        }
        string Unquote(string token) {
            if (token.Length >= 2 && token[0] == '[' && token[token.Length - 1] == ']') return token.Substring(1, token.Length - 2).Replace("]]", "]");
            if (token.Length >= 2 && token[0] == '"' && token[token.Length - 1] == '"') return token.Substring(1, token.Length - 2).Replace("\"\"", "\"");
            return token;
        }

        // An expression with no structured form, kept as text with {n} placeholders for its column and parameter
        // references (MODEL.md section 5). Built from the tokens, so it needs no knowledge of the node's type.
        JObject SqlText(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment f, string type) {
            var toks = f.ScriptTokenStream;
            if (toks == null || f.FirstTokenIndex < 0 || f.LastTokenIndex >= toks.Count) throw Fail("R-UNSUPPORTED", "This expression isn't supported: " + SourceOf(f) + ".", f);
            var sb = new System.Text.StringBuilder(); var refs = new JArray(); bool space = false;
            bool Skip(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType k) {
                return k == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.WhiteSpace || k == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.SingleLineComment || k == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.MultilineComment;
            }
            bool Name(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType k) {
                return k == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Identifier || k == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.QuotedIdentifier;
            }
            int Next(int j) { j++; while (j <= f.LastTokenIndex && Skip(toks[j].TokenType)) j++; return j; }
            for (int i = f.FirstTokenIndex; i <= f.LastTokenIndex; i++) {
                var t = toks[i];
                if (Skip(t.TokenType)) { space = true; continue; }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                if (t.TokenType == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Select) throw Fail("R-UNSUPPORTED", "This expression holds a subquery that Transpose can only carry as text, which it can't do safely: " + SourceOf(f) + ".", f);
                if (t.TokenType == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Variable) {
                    var name = t.Text.TrimStart('@');
                    if (constants.ContainsKey(name)) throw Fail("R-UNSUPPORTED", "A BAQ constant (@" + name + ") inside this expression isn't supported: " + SourceOf(f) + ".", f);
                    Param(name, null);
                    sb.Append('{').Append(refs.Count.ToString(inv)).Append('}');
                    refs.Add(new JObject { ["param"] = (string)paramIndex[name]["name"] });
                    continue;
                }
                if (Name(t.TokenType)) {
                    // A dotted chain a.b(.c) that isn't a function name is a column reference.
                    var parts = new List<string> { Unquote(t.Text) }; int j = i, k = Next(i);
                    while (k <= f.LastTokenIndex && toks[k].TokenType == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.Dot) {
                        var n = Next(k);
                        if (n > f.LastTokenIndex || !Name(toks[n].TokenType)) break;
                        parts.Add(Unquote(toks[n].Text)); j = n; k = Next(n);
                    }
                    bool isCall = k <= f.LastTokenIndex && toks[k].TokenType == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.LeftParenthesis;
                    if (parts.Count >= 2 && parts.Count <= 4 && !isCall) {
                        sb.Append('{').Append(refs.Count.ToString(inv)).Append('}');
                        refs.Add(new JObject { ["source"] = parts[parts.Count - 2], ["name"] = parts[parts.Count - 1] });
                        i = j;
                        continue;
                    }
                }
                // Keywords in upper case, so the text doesn't depend on how the SQL was typed.
                bool keyword = !Name(t.TokenType) && !string.IsNullOrEmpty(t.Text) && t.Text.All(char.IsLetter)
                    && t.TokenType != Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.AsciiStringOrQuotedIdentifier && t.TokenType != Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.AsciiStringLiteral
                    && t.TokenType != Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.UnicodeStringLiteral;
                sb.Append((keyword ? t.Text.ToUpperInvariant() : t.Text).Replace("{", "{{").Replace("}", "}}"));
            }
            var node = new JObject { ["kind"] = "sqlText", ["text"] = sb.ToString() };
            if (refs.Count > 0) node["refs"] = refs;
            if (type != null) node["type"] = type;
            return At(node, f);
        }

        JObject Literal(Microsoft.SqlServer.TransactSql.ScriptDom.Literal l) {
            switch (l) {
                case Microsoft.SqlServer.TransactSql.ScriptDom.IntegerLiteral i: {
                    // SQL Server types an integer constant too big for int as decimal (numeric), not bigint.
                    long n; var big = !long.TryParse(i.Value, System.Globalization.NumberStyles.None, inv, out n) || n > int.MaxValue;
                    return At(new JObject { ["kind"] = "literal", ["type"] = big ? "decimal" : "int", ["value"] = i.Value }, l);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.NumericLiteral d: return At(new JObject { ["kind"] = "literal", ["type"] = "decimal", ["value"] = d.Value }, l);
                case Microsoft.SqlServer.TransactSql.ScriptDom.MoneyLiteral d: return At(new JObject { ["kind"] = "literal", ["type"] = "decimal", ["value"] = d.Value.TrimStart('$'), ["annotations"] = new JObject { ["sql"] = new JObject { ["money"] = true } } }, l);
                case Microsoft.SqlServer.TransactSql.ScriptDom.RealLiteral r: return At(new JObject { ["kind"] = "literal", ["type"] = "double", ["value"] = r.Value }, l);
                case Microsoft.SqlServer.TransactSql.ScriptDom.StringLiteral s: {
                    var node = new JObject { ["kind"] = "literal", ["type"] = "string", ["value"] = s.Value };
                    if (s.IsNational) node["unicode"] = true;
                    return At(node, l);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.NullLiteral _: return At(new JObject { ["kind"] = "literal", ["type"] = "null" }, l);
                case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryLiteral b: return At(new JObject { ["kind"] = "literal", ["type"] = "binary", ["value"] = b.Value }, l);
                default: return SqlText(l, null);
            }
        }

        Func<Microsoft.SqlServer.TransactSql.ScriptDom.ScalarExpression, int, JObject> expr = null;
        Func<Microsoft.SqlServer.TransactSql.ScriptDom.BooleanExpression, int, JObject> cond = null;
        Func<Microsoft.SqlServer.TransactSql.ScriptDom.QueryExpression, int, JObject> query = null;

        JObject Column(Microsoft.SqlServer.TransactSql.ScriptDom.ColumnReferenceExpression c) {
            if (c.ColumnType != Microsoft.SqlServer.TransactSql.ScriptDom.ColumnType.Regular)
                throw Fail(c.ColumnType == Microsoft.SqlServer.TransactSql.ScriptDom.ColumnType.Wildcard ? "R-UNSUPPORTED" : "R-PSEUDOCOL",
                    c.ColumnType == Microsoft.SqlServer.TransactSql.ScriptDom.ColumnType.Wildcard ? "* isn't allowed here." : "Pseudo-columns such as $ACTION, $IDENTITY and $ROWGUID aren't supported.", c);
            var ids = c.MultiPartIdentifier.Identifiers.Select(x => x.Value).ToList();
            var name = ids[ids.Count - 1];
            if (ids.Count == 1 && (ci.Equals(name, "true") || ci.Equals(name, "false"))) return At(new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = ci.Equals(name, "true") }, c);
            // Constants.X is a BAQ constant unless a source is called Constants; that's only known once the whole
            // statement is walked, so it's marked here and settled at the end.
            if (ids.Count == 2 && ci.Equals(ids[0], "Constants")) return At(new JObject { ["kind"] = "column", ["source"] = ids[0], ["name"] = name, ["constantCandidate"] = true }, c);
            if (ids.Count >= 4) CheckDatabase(ids[ids.Count - 4], c);
            var node = new JObject { ["kind"] = "column" };
            if (ids.Count >= 2) node["source"] = ids[ids.Count - 2];
            node["name"] = name;
            return At(node, c);
        }
        void CheckDatabase(string db, Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment at) {
            if (!databaseAsked) { databaseAsked = true; var answer = lookup == null ? null : lookup("database", new JObject()); database = answer != null && answer.Type == JTokenType.String && ((string)answer).Length > 0 ? (string)answer : null; }
            if (database == null) throw Fail("R-CROSSDB", "A name with a database part (" + db + ".…) can't be checked here: the current database's name isn't known. Leave the database part out.", at);
            if (!ci.Equals(db, database)) throw Fail("R-CROSSDB", "Only the current database's tables can be read (" + database + "); this names " + db + ".", at);
        }
        JObject TypeOf(Microsoft.SqlServer.TransactSql.ScriptDom.DataTypeReference dt) {
            var sql = dt as Microsoft.SqlServer.TransactSql.ScriptDom.SqlDataTypeReference;
            if (sql == null) return null;
            var baseName = sql.SqlDataTypeOption.ToString().ToLowerInvariant();
            var args = sql.Parameters.Select(p => p is Microsoft.SqlServer.TransactSql.ScriptDom.MaxLiteral ? "max" : p.Value).ToList();
            var sqlType = baseName + (args.Count > 0 ? "(" + string.Join(",", args) + ")" : "");
            var logical = tpCore.logicalType(baseName);
            if (logical == null) return null;
            var t = new JObject { ["type"] = logical };
            int n;
            if (logical == "string") {
                if (args.Count > 0) t["length"] = args[0] == "max" ? -1 : int.TryParse(args[0], System.Globalization.NumberStyles.None, inv, out n) ? n : -1;
                t["unicode"] = baseName.StartsWith("n", StringComparison.Ordinal);
            }
            if (logical == "decimal" && (baseName == "decimal" || baseName == "numeric")) {
                if (args.Count > 0 && int.TryParse(args[0], System.Globalization.NumberStyles.None, inv, out n)) t["precision"] = n;
                if (args.Count > 1 && int.TryParse(args[1], System.Globalization.NumberStyles.None, inv, out n)) t["scale"] = n;
            }
            t["sqlType"] = sqlType;
            return t;
        }
        JArray OrderItems(Microsoft.SqlServer.TransactSql.ScriptDom.OrderByClause ob, int depth, Func<Microsoft.SqlServer.TransactSql.ScriptDom.ScalarExpression, JObject> resolve) {
            return new JArray(ob.OrderByElements.Select(o => {
                var item = new JObject { ["expr"] = resolve != null ? resolve(o.Expression) : expr(o.Expression, depth + 1) };
                if (o.SortOrder == Microsoft.SqlServer.TransactSql.ScriptDom.SortOrder.Descending) item["desc"] = true;
                return (JToken)At(item, o);
            }));
        }
        JObject Frame(Microsoft.SqlServer.TransactSql.ScriptDom.WindowFrameClause f) {
            JToken Bound(Microsoft.SqlServer.TransactSql.ScriptDom.WindowDelimiter d) {
                switch (d.WindowDelimiterType) {
                    case Microsoft.SqlServer.TransactSql.ScriptDom.WindowDelimiterType.UnboundedPreceding: return "unboundedPreceding";
                    case Microsoft.SqlServer.TransactSql.ScriptDom.WindowDelimiterType.CurrentRow: return "currentRow";
                    case Microsoft.SqlServer.TransactSql.ScriptDom.WindowDelimiterType.UnboundedFollowing: return "unboundedFollowing";
                }
                var lit = d.OffsetValue as Microsoft.SqlServer.TransactSql.ScriptDom.IntegerLiteral; int n;
                if (lit == null || !int.TryParse(lit.Value, System.Globalization.NumberStyles.None, inv, out n)) return null;
                return new JObject { [d.WindowDelimiterType == Microsoft.SqlServer.TransactSql.ScriptDom.WindowDelimiterType.ValuePreceding ? "preceding" : "following"] = n };
            }
            var start = Bound(f.Top); if (start == null) return null;
            var frame = new JObject { ["unit"] = f.WindowFrameType == Microsoft.SqlServer.TransactSql.ScriptDom.WindowFrameType.Rows ? "rows" : "range", ["start"] = start };
            if (f.Bottom != null) { var end = Bound(f.Bottom); if (end == null) return null; frame["end"] = end; }
            return frame;
        }
        JObject Call(Microsoft.SqlServer.TransactSql.ScriptDom.FunctionCall fc, int depth) {
            var name = fc.FunctionName.Value;
            var ps = fc.Parameters.ToList();
            // The Epicor function Ice.StringTime(seconds, 'HH:MM:SS' | 'HH:MM'): a time of day kept as seconds since midnight, as
            // zero-padded text. Written out so every language can say it: hours, minutes and seconds, each padded to 2.
            if (fc.CallTarget is Microsoft.SqlServer.TransactSql.ScriptDom.MultiPartIdentifierCallTarget ct && ct.MultiPartIdentifier.Identifiers.Count == 1
                && string.Equals(ct.MultiPartIdentifier.Identifiers[0].Value, "Ice", StringComparison.OrdinalIgnoreCase) && string.Equals(name, "StringTime", StringComparison.OrdinalIgnoreCase)
                && ps.Count == 2 && ps[1] is Microsoft.SqlServer.TransactSql.ScriptDom.StringLiteral fmt && (fmt.Value == "HH:MM:SS" || fmt.Value == "HH:MM")) {
                var secs = expr(ps[0], depth + 1);
                JObject L(string t, string v) { return new JObject { ["kind"] = "literal", ["type"] = t, ["value"] = v }; }
                JObject Bin(string op, JToken l, JToken r) { return new JObject { ["kind"] = "binary", ["op"] = op, ["left"] = l, ["right"] = r }; }
                JObject Pad(JToken v) {
                    var zero = new JObject { ["kind"] = "case", ["whens"] = new JArray(new JObject { ["when"] = new JObject { ["kind"] = "compare", ["op"] = "lt", ["left"] = v, ["right"] = L("int", "10") }, ["then"] = L("string", "0") }), ["else"] = L("string", "") };
                    return Bin("add", zero, new JObject { ["kind"] = "cast", ["operand"] = v.DeepClone(), ["to"] = new JObject { ["type"] = "string", ["length"] = 10 } });
                }
                var hh = Pad(Bin("div", secs, L("int", "3600")));
                var mm = Pad(Bin("div", Bin("mod", secs.DeepClone(), L("int", "3600")), L("int", "60")));
                var timeText = Bin("add", Bin("add", hh, L("string", ":")), mm);
                if (fmt.Value == "HH:MM:SS") timeText = Bin("add", Bin("add", timeText, L("string", ":")), Pad(Bin("mod", secs.DeepClone(), L("int", "60"))));
                return timeText;
            }
            if (fc.CallTarget != null || fc.IgnoreRespectNulls != null && fc.IgnoreRespectNulls.Count > 0) return SqlText(fc, null);
            bool star = ps.Count == 1 && ps[0] is Microsoft.SqlServer.TransactSql.ScriptDom.ColumnReferenceExpression c0 && c0.ColumnType == Microsoft.SqlServer.TransactSql.ScriptDom.ColumnType.Wildcard;
            bool distinct = fc.UniqueRowFilter == Microsoft.SqlServer.TransactSql.ScriptDom.UniqueRowFilter.Distinct;
            JArray Args() { return new JArray(ps.Select(p => (JToken)expr(p, depth + 1))); }
            if (fc.OverClause != null) {
                string fn;
                if (fc.OverClause.WindowName != null || !(windowOnly.TryGetValue(name, out fn) || aggregates.TryGetValue(name, out fn)) || fn == "stringAgg") return SqlText(fc, null);
                var node = new JObject { ["kind"] = "window", ["fn"] = fn };
                if (!star && ps.Count > 0) node["args"] = Args();
                if (distinct) node["distinct"] = true;
                if (fc.OverClause.Partitions != null && fc.OverClause.Partitions.Count > 0) node["partitionBy"] = new JArray(fc.OverClause.Partitions.Select(p => (JToken)expr(p, depth + 1)));
                if (fc.OverClause.OrderByClause != null) node["orderBy"] = OrderItems(fc.OverClause.OrderByClause, depth, null);
                if (fc.OverClause.WindowFrameClause != null) { var frame = Frame(fc.OverClause.WindowFrameClause); if (frame == null) return SqlText(fc, null); node["frame"] = frame; }
                return At(node, fc);
            }
            string agg;
            if (aggregates.TryGetValue(name, out agg)) {
                var node = new JObject { ["kind"] = "aggregate", ["fn"] = agg };
                if (agg == "stringAgg") {
                    if (ps.Count != 2) return SqlText(fc, null);
                    node["arg"] = expr(ps[0], depth + 1); node["separator"] = expr(ps[1], depth + 1);
                    if (fc.WithinGroupClause != null) node["orderBy"] = OrderItems(fc.WithinGroupClause.OrderByClause, depth, null);
                }
                else if (star) { if (agg != "count" && agg != "countBig") return SqlText(fc, null); }
                else { if (ps.Count != 1 || fc.WithinGroupClause != null) return SqlText(fc, null); node["arg"] = expr(ps[0], depth + 1); }
                if (distinct) node["distinct"] = true;
                return At(node, fc);
            }
            // CHAR(10), NCHAR(13), …: a character code that's a number is that character, as text (a line break in a
            // STRING_AGG separator, say).
            if ((string.Equals(name, "CHAR", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "NCHAR", StringComparison.OrdinalIgnoreCase)) && ps.Count == 1
                && ps[0] is Microsoft.SqlServer.TransactSql.ScriptDom.IntegerLiteral code && int.TryParse(code.Value, System.Globalization.NumberStyles.None, inv, out var cc) && cc >= 0 && cc <= 127) {
                var ch = new JObject { ["kind"] = "literal", ["type"] = "string", ["value"] = ((char)cc).ToString() };
                if (string.Equals(name, "NCHAR", StringComparison.OrdinalIgnoreCase)) ch["unicode"] = true;
                return At(ch, fc);
            }
            string mapped;
            if (!calls.TryGetValue(name, out mapped) || windowOnly.ContainsKey(name) || fc.WithinGroupClause != null || distinct) return SqlText(fc, null);
            var arity = tpCore.functions[mapped];
            if (ps.Count < arity.min || ps.Count > arity.max) return SqlText(fc, null);
            var args = new JArray();
            for (int i = 0; i < ps.Count; i++) {
                if (i == 0 && (mapped == "datepart" || mapped == "dateadd" || mapped == "datediff")) {
                    var u = ps[0] as Microsoft.SqlServer.TransactSql.ScriptDom.ColumnReferenceExpression; string unit;
                    if (u == null || u.MultiPartIdentifier == null || u.MultiPartIdentifier.Identifiers.Count != 1 || !units.TryGetValue(u.MultiPartIdentifier.Identifiers[0].Value, out unit)) return SqlText(fc, null);
                    args.Add(At(new JObject { ["kind"] = "keyword", ["value"] = unit }, u));
                    continue;
                }
                args.Add(expr(ps[i], depth + 1));
            }
            var call = new JObject { ["kind"] = "call", ["fn"] = mapped };
            if (args.Count > 0) call["args"] = args;
            // SYSUTCDATETIME shares GETUTCDATE's model form (the UTC clock), but its SQL type is datetime2(7), not
            // datetime: kept on the node, so a write's assignment check sees the right type.
            if (string.Equals(name, "SYSUTCDATETIME", StringComparison.OrdinalIgnoreCase)) call["sqlType"] = "datetime2(7)";
            return At(call, fc);
        }

        expr = (e, depth) => {
            tpCore.deeper(depth);
            if (e is Microsoft.SqlServer.TransactSql.ScriptDom.PrimaryExpression pe && pe.Collation != null) return SqlText(e, null);
            switch (e) {
                case Microsoft.SqlServer.TransactSql.ScriptDom.ColumnReferenceExpression c: return Column(c);
                case Microsoft.SqlServer.TransactSql.ScriptDom.Literal l: return Literal(l);
                case Microsoft.SqlServer.TransactSql.ScriptDom.VariableReference v: {
                    var name = v.Name.TrimStart('@');
                    if (constants.ContainsKey(name)) {
                        tpCore.warn(warnings, "W-CONSTANT", "@" + name + " is a BAQ constant: it's the caller's session value, not a value you pass in.", SpanOf(v));
                        return Constant(name, v);
                    }
                    return Param(name, v);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.ParenthesisExpression p: return expr(p.Expression, depth + 1);
                case Microsoft.SqlServer.TransactSql.ScriptDom.UnaryExpression u: {
                    string op = u.UnaryExpressionType == Microsoft.SqlServer.TransactSql.ScriptDom.UnaryExpressionType.Negative ? "neg"
                        : u.UnaryExpressionType == Microsoft.SqlServer.TransactSql.ScriptDom.UnaryExpressionType.Positive ? "plus" : "bitnot";
                    return At(new JObject { ["kind"] = "unary", ["op"] = op, ["operand"] = expr(u.Expression, depth + 1) }, u);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpression b: {
                    string op;
                    switch (b.BinaryExpressionType) {
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.Add: op = "add"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.Subtract: op = "sub"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.Multiply: op = "mul"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.Divide: op = "div"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.Modulo: op = "mod"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.BitwiseAnd: op = "bitand"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.BitwiseOr: op = "bitor"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryExpressionType.BitwiseXor: op = "bitxor"; break;
                        default: return SqlText(b, null);
                    }
                    return At(new JObject { ["kind"] = "binary", ["op"] = op, ["left"] = expr(b.FirstExpression, depth + 1), ["right"] = expr(b.SecondExpression, depth + 1) }, b);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.FunctionCall fc: return Call(fc, depth);
                case Microsoft.SqlServer.TransactSql.ScriptDom.LeftFunctionCall lf:
                    return lf.Parameters.Count == 2 ? At(new JObject { ["kind"] = "call", ["fn"] = "left", ["args"] = new JArray(lf.Parameters.Select(p => (JToken)expr(p, depth + 1))) }, lf) : SqlText(lf, null);
                case Microsoft.SqlServer.TransactSql.ScriptDom.RightFunctionCall rf:
                    return rf.Parameters.Count == 2 ? At(new JObject { ["kind"] = "call", ["fn"] = "right", ["args"] = new JArray(rf.Parameters.Select(p => (JToken)expr(p, depth + 1))) }, rf) : SqlText(rf, null);
                case Microsoft.SqlServer.TransactSql.ScriptDom.CoalesceExpression co:
                    return co.Expressions.Count >= 2 ? At(new JObject { ["kind"] = "call", ["fn"] = "coalesce", ["args"] = new JArray(co.Expressions.Select(p => (JToken)expr(p, depth + 1))) }, co) : SqlText(co, null);
                case Microsoft.SqlServer.TransactSql.ScriptDom.NullIfExpression ni:
                    return At(new JObject { ["kind"] = "call", ["fn"] = "nullif", ["args"] = new JArray(expr(ni.FirstExpression, depth + 1), expr(ni.SecondExpression, depth + 1)) }, ni);
                case Microsoft.SqlServer.TransactSql.ScriptDom.IIfCall ii:
                    return At(new JObject { ["kind"] = "case", ["whens"] = new JArray(new JObject { ["when"] = cond(ii.Predicate, depth + 1), ["then"] = expr(ii.ThenExpression, depth + 1) }), ["else"] = expr(ii.ElseExpression, depth + 1) }, ii);
                case Microsoft.SqlServer.TransactSql.ScriptDom.CastCall cc: {
                    var to = TypeOf(cc.DataType);
                    if (to == null) return SqlText(cc, null);
                    var operand = expr(cc.Parameter, depth + 1);
                    // SQL has no literal for these types, so CAST(literal AS type) is how SQL writes one (the SQL writer
                    // does exactly this): CAST(1 AS bit), CAST(5 AS bigint), CAST(5 AS decimal), CAST(1.5 AS float),
                    // CAST('2026-09-30' AS date), and datetime, time, datetimeoffset and uniqueidentifier alike.
                    if (S(operand["kind"]) == "literal") {
                        var fromType = S(operand["type"]); var value = S(operand["value"]); var target = S(to["type"]);
                        string folded = null;
                        if (target == "bool" && fromType == "int" && (value == "1" || value == "0")) return At(new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = value == "1" }, cc);
                        if (target == "long" && (fromType == "int" || (fromType == "decimal" && value.All(char.IsDigit)))) folded = "long";
                        if (target == "decimal" && to["precision"] == null && fromType == "int") folded = "decimal";
                        if (target == "double" && (fromType == "int" || fromType == "decimal")) folded = "double";
                        if ((target == "date" || target == "datetime" || target == "time" || target == "datetimeoffset" || target == "guid") && fromType == "string" && operand["unicode"] == null) folded = target;
                        if (folded != null) {
                            var lit = new JObject { ["kind"] = "literal", ["type"] = folded, ["value"] = value };
                            // A date or time keeps the CAST's own SQL type (datetime, smalldatetime, datetime2(3),
                            // date): its range, precision and the forms it accepts are that type's.
                            if ((folded == "date" || folded == "datetime") && S(to["sqlType"]) != null) lit["sqlType"] = S(to["sqlType"]);
                            return At(lit, cc);
                        }
                    }
                    return At(new JObject { ["kind"] = "cast", ["operand"] = operand, ["to"] = to }, cc);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.TryCastCall tc: { var to = TypeOf(tc.DataType); return to == null ? SqlText(tc, null) : At(new JObject { ["kind"] = "cast", ["operand"] = expr(tc.Parameter, depth + 1), ["to"] = to, ["try"] = true }, tc); }
                case Microsoft.SqlServer.TransactSql.ScriptDom.ConvertCall cv: {
                    var to = TypeOf(cv.DataType); if (to == null) return SqlText(cv, null);
                    var node = new JObject { ["kind"] = "cast", ["operand"] = expr(cv.Parameter, depth + 1), ["to"] = to };
                    if (cv.Style != null) node["style"] = expr(cv.Style, depth + 1);
                    return At(node, cv);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.TryConvertCall tv: {
                    var to = TypeOf(tv.DataType); if (to == null) return SqlText(tv, null);
                    var node = new JObject { ["kind"] = "cast", ["operand"] = expr(tv.Parameter, depth + 1), ["to"] = to, ["try"] = true };
                    if (tv.Style != null) node["style"] = expr(tv.Style, depth + 1);
                    return At(node, tv);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.SearchedCaseExpression sc: {
                    var node = new JObject { ["kind"] = "case", ["whens"] = new JArray(sc.WhenClauses.Select(w => (JToken)new JObject { ["when"] = cond(w.WhenExpression, depth + 1), ["then"] = expr(w.ThenExpression, depth + 1) })) };
                    if (sc.ElseExpression != null) node["else"] = expr(sc.ElseExpression, depth + 1);
                    return At(node, sc);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.SimpleCaseExpression sc: {
                    var node = new JObject { ["kind"] = "case", ["operand"] = expr(sc.InputExpression, depth + 1),
                        ["whens"] = new JArray(sc.WhenClauses.Select(w => (JToken)new JObject { ["when"] = expr(w.WhenExpression, depth + 1), ["then"] = expr(w.ThenExpression, depth + 1) })) };
                    if (sc.ElseExpression != null) node["else"] = expr(sc.ElseExpression, depth + 1);
                    return At(node, sc);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.ScalarSubquery sq: return At(new JObject { ["kind"] = "subquery", ["query"] = query(sq.QueryExpression, depth + 1) }, sq);
                case Microsoft.SqlServer.TransactSql.ScriptDom.NextValueForExpression nv: throw Fail("R-SEQUENCE", "NEXT VALUE FOR isn't supported.", nv);
                case Microsoft.SqlServer.TransactSql.ScriptDom.GlobalVariableExpression gv: throw Fail("R-UNSUPPORTED", "System variables such as " + gv.Name + " aren't supported.", gv);
                default: return SqlText(e, null);
            }
        };

        string CompareOp(Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType t) {
            switch (t) {
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.Equals: return "eq";
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.NotEqualToBrackets: case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.NotEqualToExclamation: return "ne";
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.LessThan: return "lt";
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.LessThanOrEqualTo: case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.NotGreaterThan: return "le";
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.GreaterThan: return "gt";
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.GreaterThanOrEqualTo: case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonType.NotLessThan: return "ge";
                default: return null;
            }
        }
        void Flatten(Microsoft.SqlServer.TransactSql.ScriptDom.BooleanBinaryExpression b, Microsoft.SqlServer.TransactSql.ScriptDom.BooleanBinaryExpressionType type, List<Microsoft.SqlServer.TransactSql.ScriptDom.BooleanExpression> into) {
            // Left-deep chains iteratively, so a long AND/OR list costs no recursion here.
            var stack = new Stack<Microsoft.SqlServer.TransactSql.ScriptDom.BooleanExpression>(); stack.Push(b);
            while (stack.Count > 0) {
                var x = stack.Pop();
                var y = x;   // x without its brackets, however many
                while (y is Microsoft.SqlServer.TransactSql.ScriptDom.BooleanParenthesisExpression bp) y = bp.Expression;
                if (y is Microsoft.SqlServer.TransactSql.ScriptDom.BooleanBinaryExpression bb && bb.BinaryExpressionType == type) { stack.Push(bb.SecondExpression); stack.Push(bb.FirstExpression); }
                else into.Add(x);
            }
        }
        cond = (b, depth) => {
            tpCore.deeper(depth);
            switch (b) {
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanParenthesisExpression p: return cond(p.Expression, depth + 1);
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanBinaryExpression bb: {
                    var parts = new List<Microsoft.SqlServer.TransactSql.ScriptDom.BooleanExpression>();
                    Flatten(bb, bb.BinaryExpressionType, parts);
                    var kind = bb.BinaryExpressionType == Microsoft.SqlServer.TransactSql.ScriptDom.BooleanBinaryExpressionType.And ? "and" : "or";
                    return At(new JObject { ["kind"] = kind, ["args"] = new JArray(parts.Select(x => (JToken)cond(x, depth + 1))) }, bb);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanNotExpression n: return At(new JObject { ["kind"] = "not", ["operand"] = cond(n.Expression, depth + 1) }, n);
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanComparisonExpression c: {
                    var op = CompareOp(c.ComparisonType);
                    if (op == null) throw Fail("R-UNSUPPORTED", "The comparison " + SourceOf(c) + " isn't supported (old-style outer joins such as *= aren't).", c);
                    if ((op == "eq" || op == "ne") && (c.FirstExpression is Microsoft.SqlServer.TransactSql.ScriptDom.NullLiteral || c.SecondExpression is Microsoft.SqlServer.TransactSql.ScriptDom.NullLiteral))
                        tpCore.warn(warnings, "W-EQNULL", "= NULL / <> NULL is never true (ANSI_NULLS); use IS NULL / IS NOT NULL.", SpanOf(c));
                    return At(new JObject { ["kind"] = "compare", ["op"] = op, ["left"] = expr(c.FirstExpression, depth + 1), ["right"] = expr(c.SecondExpression, depth + 1) }, c);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanIsNullExpression n: {
                    var node = new JObject { ["kind"] = "isNull", ["operand"] = expr(n.Expression, depth + 1) };
                    if (n.IsNot) node["not"] = true;
                    return At(node, n);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.LikePredicate l: {
                    if (l.OdbcEscape) return SqlText(l, "bool");
                    var node = new JObject { ["kind"] = "like", ["operand"] = expr(l.FirstExpression, depth + 1), ["pattern"] = expr(l.SecondExpression, depth + 1) };
                    if (l.EscapeExpression != null) node["escape"] = expr(l.EscapeExpression, depth + 1);
                    if (l.NotDefined) node["not"] = true;
                    return At(node, l);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.InPredicate i: {
                    var node = new JObject { ["kind"] = "in", ["operand"] = expr(i.Expression, depth + 1) };
                    if (i.Subquery != null) node["query"] = query(i.Subquery.QueryExpression, depth + 1);
                    else node["list"] = new JArray(i.Values.Select(v => (JToken)expr(v, depth + 1)));
                    if (i.NotDefined) node["not"] = true;
                    return At(node, i);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.ExistsPredicate x: return At(new JObject { ["kind"] = "exists", ["query"] = query(x.Subquery.QueryExpression, depth + 1) }, x);
                case Microsoft.SqlServer.TransactSql.ScriptDom.BooleanTernaryExpression t: {
                    if (t.TernaryExpressionType != Microsoft.SqlServer.TransactSql.ScriptDom.BooleanTernaryExpressionType.Between && t.TernaryExpressionType != Microsoft.SqlServer.TransactSql.ScriptDom.BooleanTernaryExpressionType.NotBetween) return SqlText(t, "bool");
                    var node = new JObject { ["kind"] = "between", ["operand"] = expr(t.FirstExpression, depth + 1), ["low"] = expr(t.SecondExpression, depth + 1), ["high"] = expr(t.ThirdExpression, depth + 1) };
                    if (t.TernaryExpressionType == Microsoft.SqlServer.TransactSql.ScriptDom.BooleanTernaryExpressionType.NotBetween) node["not"] = true;
                    return At(node, t);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.SubqueryComparisonPredicate s: {
                    var op = CompareOp(s.ComparisonType);
                    if (op == null) throw Fail("R-UNSUPPORTED", "The comparison " + SourceOf(s) + " isn't supported.", s);
                    return At(new JObject { ["kind"] = "quantified", ["op"] = op, ["quantifier"] = s.SubqueryComparisonPredicateType == Microsoft.SqlServer.TransactSql.ScriptDom.SubqueryComparisonPredicateType.All ? "all" : "any",
                        ["left"] = expr(s.Expression, depth + 1), ["query"] = query(s.Subquery.QueryExpression, depth + 1) }, s);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.DistinctPredicate d:
                    return At(new JObject { ["kind"] = "compare", ["op"] = d.IsNot ? "isNotDistinctFrom" : "isDistinctFrom", ["left"] = expr(d.FirstExpression, depth + 1), ["right"] = expr(d.SecondExpression, depth + 1) }, d);
                case Microsoft.SqlServer.TransactSql.ScriptDom.FullTextPredicate ft:
                    if (ft.FullTextFunctionType != Microsoft.SqlServer.TransactSql.ScriptDom.FullTextFunctionType.Contains) throw Fail("R-FULLTEXT", "FREETEXT isn't supported.", ft);
                    return SqlText(ft, "bool");
                default: throw Fail("R-UNSUPPORTED", "This kind of condition isn't supported: " + SourceOf(b) + ".", b);
            }
        };

        // A FROM item.
        JObject Source(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference t, int depth) {
            tpCore.deeper(depth);
            switch (t) {
                case Microsoft.SqlServer.TransactSql.ScriptDom.NamedTableReference n: {
                    var so = n.SchemaObject;
                    if (so.ServerIdentifier != null) throw Fail("R-CROSSDB", "Linked-server names can't be read (" + SourceOf(so) + ").", n);
                    if (so.DatabaseIdentifier != null) CheckDatabase(so.DatabaseIdentifier.Value, n);
                    var name = so.BaseIdentifier.Value;
                    if (name.StartsWith("#", StringComparison.Ordinal)) throw Fail("R-TEMP", "Temporary tables and table variables can't be read (" + name + ").", n);
                    if (n.TemporalClause != null || n.TableSampleClause != null) throw Fail("R-TEMPORAL", "FOR SYSTEM_TIME and TABLESAMPLE aren't supported.", n);
                    JObject node;
                    sourceNames.Add(n.Alias?.Value ?? name);
                    if (so.SchemaIdentifier == null && cteNames.Any(c => ci.Equals(c, name))) {
                        node = new JObject { ["kind"] = "cte", ["name"] = cteNames.First(c => ci.Equals(c, name)) };
                    }
                    else if (so.SchemaIdentifier == null && recursing != null && ci.Equals(recursing, name)) {
                        // A CTE that refers to itself (MODEL.md section 3).
                        recursive = true;
                        node = new JObject { ["kind"] = "cte", ["name"] = recursing };
                    }
                    else {
                        node = new JObject { ["kind"] = "table" };
                        if (so.SchemaIdentifier != null) node["schema"] = so.SchemaIdentifier.Value;
                        node["name"] = name;
                    }
                    if (n.Alias != null) node["alias"] = n.Alias.Value;
                    if (n.TableHints != null && n.TableHints.Count > 0) node["annotations"] = new JObject { ["sql"] = new JObject { ["hints"] = new JArray(n.TableHints.Select(h => (JToken)SourceOf(h))) } };
                    return At(node, n);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.QualifiedJoin j: {
                    string type;
                    switch (j.QualifiedJoinType) {
                        case Microsoft.SqlServer.TransactSql.ScriptDom.QualifiedJoinType.Inner: type = "inner"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.QualifiedJoinType.LeftOuter: type = "left"; break;
                        case Microsoft.SqlServer.TransactSql.ScriptDom.QualifiedJoinType.RightOuter: type = "right"; break;
                        default: type = "full"; break;
                    }
                    var node = new JObject { ["kind"] = "join", ["type"] = type, ["left"] = Source(j.FirstTableReference, depth + 1), ["right"] = Source(j.SecondTableReference, depth + 1), ["on"] = cond(j.SearchCondition, depth + 1) };
                    if (j.JoinHint != Microsoft.SqlServer.TransactSql.ScriptDom.JoinHint.None) node["annotations"] = new JObject { ["sql"] = new JObject { ["joinHint"] = j.JoinHint.ToString().ToUpperInvariant() } };
                    return At(node, j);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.UnqualifiedJoin u:
                    if (u.UnqualifiedJoinType != Microsoft.SqlServer.TransactSql.ScriptDom.UnqualifiedJoinType.CrossJoin)
                        throw Fail("R-APPLY", "CROSS APPLY / OUTER APPLY isn't supported. Rewrite it as a JOIN to a derived table (or CTE) on explicit keys.", u);
                    return At(new JObject { ["kind"] = "join", ["type"] = "cross", ["left"] = Source(u.FirstTableReference, depth + 1), ["right"] = Source(u.SecondTableReference, depth + 1) }, u);
                case Microsoft.SqlServer.TransactSql.ScriptDom.JoinParenthesisTableReference p: return Source(p.Join, depth + 1);
                case Microsoft.SqlServer.TransactSql.ScriptDom.QueryDerivedTable d: {
                    if (d.Alias == null) throw Fail("R-UNSUPPORTED", "A derived table needs an alias.", d);
                    sourceNames.Add(d.Alias.Value);
                    var node = new JObject { ["kind"] = "derived", ["query"] = query(d.QueryExpression, depth + 1), ["alias"] = d.Alias.Value };
                    if (d.Columns != null && d.Columns.Count > 0) node["columns"] = new JArray(d.Columns.Select(c => (JToken)c.Value));
                    return At(node, d);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.InlineDerivedTable v: {
                    // (VALUES (...), (...)) AS v(a, b): a derived table of one-row SELECTs joined by UNION ALL, balanced so a
                    // long list doesn't nest deeply.
                    if (v.Alias == null) throw Fail("R-UNSUPPORTED", "A VALUES table needs an alias.", v);
                    sourceNames.Add(v.Alias.Value);
                    if (v.Columns == null || v.Columns.Count == 0) throw Fail("R-VALUES", "Name the VALUES columns: (VALUES …) AS " + (v.Alias?.Value ?? "v") + "(a, b).", v);
                    var names = v.Columns.Select(c => c.Value).ToList();
                    var rows = new List<JObject>();
                    foreach (var row in v.RowValues) {
                        if (row.ColumnValues.Count != names.Count) throw Fail("R-COLLIST", "Every VALUES row needs " + names.Count.ToString(inv) + " values.", row);
                        rows.Add(At(new JObject { ["kind"] = "select", ["items"] = new JArray(row.ColumnValues.Select((x, i) => (JToken)new JObject { ["name"] = names[i], ["expr"] = expr(x, depth + 2) })) }, row));
                    }
                    JObject Union(int lo, int hi) { if (lo == hi) return rows[lo]; var mid = (lo + hi) / 2; return new JObject { ["kind"] = "setop", ["op"] = "union", ["all"] = true, ["left"] = Union(lo, mid), ["right"] = Union(mid + 1, hi) }; }
                    return At(new JObject { ["kind"] = "derived", ["query"] = Union(0, rows.Count - 1), ["alias"] = v.Alias.Value }, v);
                }
                case Microsoft.SqlServer.TransactSql.ScriptDom.PivotedTableReference _:
                case Microsoft.SqlServer.TransactSql.ScriptDom.UnpivotedTableReference _:
                    throw Fail("R-PIVOT", "PIVOT/UNPIVOT isn't supported. Use conditional aggregates instead, e.g. SUM(CASE WHEN s.WarehouseCode = 'MAIN' THEN s.OnhandQty END) AS MAIN.", t);
                case Microsoft.SqlServer.TransactSql.ScriptDom.VariableTableReference _: throw Fail("R-TEMP", "Temporary tables and table variables can't be read.", t);
                default: throw Fail("R-TVF", "Table-valued functions (STRING_SPLIT, OPENJSON, OPENROWSET, OPENQUERY, GENERATE_SERIES, user functions) can't be read: " + SourceOf(t) + ".", t);
            }
        }

        JObject Select(Microsoft.SqlServer.TransactSql.ScriptDom.QuerySpecification s, int depth) {
            var node = new JObject { ["kind"] = "select" };
            if (s.UniqueRowFilter == Microsoft.SqlServer.TransactSql.ScriptDom.UniqueRowFilter.Distinct) node["distinct"] = true;
            if (s.TopRowFilter != null) {
                var top = new JObject { ["count"] = expr(s.TopRowFilter.Expression, depth + 1) };
                if (s.TopRowFilter.Percent) top["percent"] = true;
                if (s.TopRowFilter.WithTies) top["withTies"] = true;
                node["top"] = top;
            }
            var items = new JArray();
            foreach (var el in s.SelectElements) {
                switch (el) {
                    case Microsoft.SqlServer.TransactSql.ScriptDom.SelectScalarExpression x: {
                        var item = new JObject();
                        if (x.ColumnName != null) item["name"] = x.ColumnName.Value;
                        item["expr"] = expr(x.Expression, depth + 1);
                        items.Add(At(item, x));
                        break;
                    }
                    case Microsoft.SqlServer.TransactSql.ScriptDom.SelectStarExpression st: {
                        var item = new JObject { ["star"] = true };
                        if (st.Qualifier != null) item["source"] = st.Qualifier.Identifiers[st.Qualifier.Identifiers.Count - 1].Value;
                        items.Add(At(item, st));
                        break;
                    }
                    case Microsoft.SqlServer.TransactSql.ScriptDom.SelectSetVariable sv: throw Fail("R-ASSIGN", "SELECT @variable = … assigns a variable; that isn't a query.", sv);
                    default: throw Fail("R-UNSUPPORTED", "This select-list item isn't supported: " + SourceOf(el) + ".", el);
                }
            }
            node["items"] = items;
            if (s.FromClause != null) {
                JObject from = null;
                foreach (var t in s.FromClause.TableReferences) {
                    var src = Source(t, depth + 1);
                    from = from == null ? src : new JObject { ["kind"] = "join", ["type"] = "cross", ["left"] = from, ["right"] = src };
                }
                node["from"] = from;
            }
            if (s.WhereClause != null) {
                if (s.WhereClause.Cursor != null) throw Fail("R-CURSOR", "WHERE CURRENT OF isn't supported.", s.WhereClause);
                node["where"] = cond(s.WhereClause.SearchCondition, depth + 1);
            }
            if (s.GroupByClause != null) {
                if (s.GroupByClause.All) throw Fail("R-GROUPBYALL", "GROUP BY ALL isn't supported.", s.GroupByClause);
                var groups = new JArray();
                foreach (var g in s.GroupByClause.GroupingSpecifications) {
                    // GROUP BY () alone is one group of every row: exactly what no GROUP BY means.
                    if (g is Microsoft.SqlServer.TransactSql.ScriptDom.GrandTotalGroupingSpecification && s.GroupByClause.GroupingSpecifications.Count == 1) continue;
                    var eg = g as Microsoft.SqlServer.TransactSql.ScriptDom.ExpressionGroupingSpecification;
                    if (eg == null) throw Fail("R-ROLLUP", "GROUP BY ROLLUP / CUBE / GROUPING SETS isn't supported.", g);
                    groups.Add(expr(eg.Expression, depth + 1));
                }
                if (groups.Count > 0) node["groupBy"] = groups;
            }
            if (s.HavingClause != null) node["having"] = cond(s.HavingClause.SearchCondition, depth + 1);
            if (s.WindowClause != null) throw Fail("R-UNSUPPORTED", "Named windows (WINDOW …) aren't supported.", s.WindowClause);
            return At(node, s);
        }
        // ORDER BY in a SELECT: a select-list name or ordinal stands for that item's expression.
        JObject Resolve(Microsoft.SqlServer.TransactSql.ScriptDom.ScalarExpression e, JObject node, int depth) {
            var items = node["items"] as JArray;
            if (S(node["kind"]) == "select") {
                if (e is Microsoft.SqlServer.TransactSql.ScriptDom.IntegerLiteral ordinal) {
                    int n;
                    if (!int.TryParse(ordinal.Value, System.Globalization.NumberStyles.None, inv, out n) || n < 1 || n > items.Count || items[n - 1]["expr"] == null)
                        throw Fail("R-UNSUPPORTED", "ORDER BY " + ordinal.Value + " doesn't name a result column Transpose can sort by.", e);
                    return (JObject)items[n - 1]["expr"].DeepClone();
                }
                if (e is Microsoft.SqlServer.TransactSql.ScriptDom.ColumnReferenceExpression c && c.ColumnType == Microsoft.SqlServer.TransactSql.ScriptDom.ColumnType.Regular && c.MultiPartIdentifier.Identifiers.Count == 1) {
                    var hit = items.OfType<JObject>().FirstOrDefault(i => i["expr"] != null && ci.Equals(S(i["name"]), c.MultiPartIdentifier.Identifiers[0].Value));
                    if (hit != null) return (JObject)hit["expr"].DeepClone();
                }
                return expr(e, depth + 1);
            }
            // A set operation: ordinals name the first branch's columns.
            if (e is Microsoft.SqlServer.TransactSql.ScriptDom.IntegerLiteral ord) {
                var first = node; while (S(first["kind"]) == "setop") first = (JObject)first["left"];
                var list = (JArray)first["items"]; int n;
                if (!int.TryParse(ord.Value, System.Globalization.NumberStyles.None, inv, out n) || n < 1 || n > list.Count) throw Fail("R-UNSUPPORTED", "ORDER BY " + ord.Value + " doesn't name a result column.", e);
                var it = (JObject)list[n - 1];
                var name = S(it["name"]) ?? (S(it["expr"]?["kind"]) == "column" ? S(it["expr"]["name"]) : null);
                if (name == null) throw Fail("R-UNSUPPORTED", "ORDER BY " + ord.Value + " names a result column with no name.", e);
                return At(new JObject { ["kind"] = "column", ["name"] = name }, e);
            }
            return expr(e, depth + 1);
        }
        string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
        JToken StripSpans(JToken t) {
            if (t is JObject o) return new JObject(o.Properties().Where(p => p.Name != "span").Select(p => new JProperty(p.Name, StripSpans(p.Value))));
            if (t is JArray a) return new JArray(a.Select(StripSpans));
            return t.DeepClone();
        }

        var bracketed = new HashSet<JObject>();   // set operations that were in brackets in the SQL
        query = (q, depth) => {
            tpCore.deeper(depth);
            if (q.ForClause != null) throw Fail("R-FORCLAUSE", "FOR XML / FOR JSON / FOR BROWSE isn't supported; remove the FOR clause.", q.ForClause);
            JObject node;
            switch (q) {
                case Microsoft.SqlServer.TransactSql.ScriptDom.QuerySpecification s: node = Select(s, depth); break;
                case Microsoft.SqlServer.TransactSql.ScriptDom.QueryParenthesisExpression p: node = query(p.QueryExpression, depth + 1); bracketed.Add(node); break;
                case Microsoft.SqlServer.TransactSql.ScriptDom.BinaryQueryExpression b: {
                    string op = b.BinaryQueryExpressionType == Microsoft.SqlServer.TransactSql.ScriptDom.BinaryQueryExpressionType.Union ? "union"
                        : b.BinaryQueryExpressionType == Microsoft.SqlServer.TransactSql.ScriptDom.BinaryQueryExpressionType.Except ? "except" : "intersect";
                    node = new JObject { ["kind"] = "setop", ["op"] = op };
                    if (b.All) node["all"] = true;
                    node["left"] = query(b.FirstQueryExpression, depth + 1);
                    node["right"] = query(b.SecondQueryExpression, depth + 1);
                    At(node, b);
                    // ScriptDom builds set operations left-deep, so "A UNION B INTERSECT C" arrives as (A UNION B) INTERSECT C.
                    // SQL Server runs INTERSECT first: A UNION (B INTERSECT C). Rotate, unless the left side was in brackets.
                    if (op == "intersect" && !(b.FirstQueryExpression is Microsoft.SqlServer.TransactSql.ScriptDom.QueryParenthesisExpression)) {
                        JObject Rotate(JObject n, int d) {
                            tpCore.deeper(d);
                            var l = n["left"] as JObject;
                            if (S(n["op"]) != "intersect" || l == null || S(l["kind"]) != "setop" || S(l["op"]) == "intersect" || l["orderBy"] != null || l["offset"] != null || bracketed.Contains(l)) return n;
                            var inner = new JObject { ["kind"] = "setop", ["op"] = "intersect" }; if (n["all"] != null) inner["all"] = true;
                            inner["left"] = l["right"]; inner["right"] = n["right"];
                            var outer = new JObject { ["kind"] = "setop", ["op"] = S(l["op"]) }; if (l["all"] != null) outer["all"] = true;
                            outer["left"] = l["left"]; outer["right"] = Rotate(inner, d + 1);
                            if (n["span"] != null) outer["span"] = n["span"];
                            return outer;
                        }
                        node = Rotate(node, depth + 1);
                    }
                    break;
                }
                default: throw Fail("R-UNSUPPORTED", "This kind of query isn't supported: " + SourceOf(q) + ".", q);
            }
            if (q.OrderByClause != null || q.OffsetClause != null) {
                if (node["orderBy"] != null || node["offset"] != null) throw Fail("R-UNSUPPORTED", "Two ORDER BY clauses for the same query aren't supported.", q);
                if (q.OrderByClause != null) {
                    // A key repeated in ORDER BY can't change the order (SQL Server refuses it): keep its first use.
                    var items = OrderItems(q.OrderByClause, depth, e => Resolve(e, node, depth));
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    node["orderBy"] = new JArray(items.OfType<JObject>().Where(o => seen.Add(StripSpans(o["expr"]).ToString(Newtonsoft.Json.Formatting.None))));
                }
                if (q.OffsetClause != null) {
                    node["offset"] = expr(q.OffsetClause.OffsetExpression, depth + 1);
                    if (q.OffsetClause.FetchExpression != null) node["fetch"] = expr(q.OffsetClause.FetchExpression, depth + 1);
                }
            }
            return node;
        };

        // ---------- the statement ----------
        var model = new JObject { ["$model"] = tpCore.modelVersion, ["scope"] = new JObject { ["company"] = "any" } };
        var with = new JArray();
        if (writing) {
            var dm = (Microsoft.SqlServer.TransactSql.ScriptDom.DataModificationStatement)statement;
            if (dm.WithCtesAndXmlNamespaces != null) throw Fail("R-WRITE-SHAPE", "A WITH before an UPDATE, DELETE or INSERT isn't supported; write it as one statement.", dm.WithCtesAndXmlNamespaces);
            if (dm.OptimizerHints != null && dm.OptimizerHints.Count > 0) throw Fail("R-WRITE-SHAPE", "OPTION hints on a write aren't supported.", statement);
            var write = new JObject();
            JObject wquery;
            // The target: a table, named directly or by the alias of the one table in FROM (UPDATE p SET … FROM Erp.Part p).
            JObject Target(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference target, Microsoft.SqlServer.TransactSql.ScriptDom.FromClause from) {
                if (!(target is Microsoft.SqlServer.TransactSql.ScriptDom.NamedTableReference nt)) throw Fail("R-WRITE-SHAPE", "The target of a write is a table.", target);
                if (from == null) {
                    var t = Source(nt, 2);
                    if (S(t["kind"]) != "table") throw Fail("R-WRITE-SHAPE", "The target of a write is a table, not a CTE.", target);
                    return t;
                }
                if (from.TableReferences.Count != 1 || !(from.TableReferences[0] is Microsoft.SqlServer.TransactSql.ScriptDom.NamedTableReference fnt))
                    throw Fail("R-WRITE-SHAPE", "A write's FROM may name only its own table (UPDATE p … FROM Erp.Part p); joins in a write aren't supported.", from);
                var src = Source(fnt, 2);
                var targetName = nt.SchemaObject.BaseIdentifier.Value;
                if (S(src["kind"]) != "table" || !(ci.Equals(S(src["alias"]) ?? "", targetName) || nt.SchemaObject.SchemaIdentifier == null && src["alias"] == null && ci.Equals(S(src["name"]), targetName)))
                    throw Fail("R-WRITE-SHAPE", "A write's FROM may name only its own table (UPDATE p … FROM Erp.Part p); joins in a write aren't supported.", from);
                return src;
            }
            if (upd != null) {
                var us = upd.UpdateSpecification;
                if (us.TopRowFilter != null || us.OutputClause != null || us.OutputIntoClause != null) throw Fail("R-WRITE-SHAPE", "TOP and OUTPUT on an UPDATE aren't supported.", us);
                if (us.WhereClause?.Cursor != null) throw Fail("R-CURSOR", "WHERE CURRENT OF isn't supported.", us.WhereClause);
                var target = Target(us.Target, us.FromClause);
                var items = new JArray(); var set = new JArray();
                foreach (var sc in us.SetClauses) {
                    var asg = sc as Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentSetClause;
                    if (asg == null || asg.Column == null || asg.Variable != null) throw Fail("R-WRITE-SHAPE", "SET gives columns new values (SET Col = value).", sc);
                    var colName = asg.Column.MultiPartIdentifier.Identifiers.Last().Value;
                    JToken value = expr(asg.NewValue, 2);
                    if (asg.AssignmentKind != Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind.Equals) {
                        // SET Col += v is SET Col = Col + v (and -=, *=, /=, %=).
                        var ops = new Dictionary<Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind, string> {
                            [Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind.AddEquals] = "add", [Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind.SubtractEquals] = "sub",
                            [Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind.MultiplyEquals] = "mul", [Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind.DivideEquals] = "div",
                            [Microsoft.SqlServer.TransactSql.ScriptDom.AssignmentKind.ModEquals] = "mod" };
                        string op;
                        if (!ops.TryGetValue(asg.AssignmentKind, out op)) throw Fail("R-WRITE-SHAPE", "That compound assignment isn't supported.", sc);
                        var self = new JObject { ["kind"] = "column", ["name"] = colName };
                        if (target["alias"] != null) self["source"] = S(target["alias"]);
                        value = new JObject { ["kind"] = "binary", ["op"] = op, ["left"] = self, ["right"] = value };
                    }
                    if (set.Any(x => ci.Equals((string)x, colName))) throw Fail("R-WRITE-SHAPE", "Column " + colName + " is set twice.", sc);
                    set.Add(colName);
                    items.Add(new JObject { ["name"] = colName, ["expr"] = value });
                }
                wquery = new JObject { ["kind"] = "select", ["items"] = items, ["from"] = target };
                if (us.WhereClause != null) wquery["where"] = cond(us.WhereClause.SearchCondition, 2);
                write["kind"] = "update"; write["set"] = set;
            }
            else if (del != null) {
                var ds = del.DeleteSpecification;
                if (ds.TopRowFilter != null || ds.OutputClause != null || ds.OutputIntoClause != null) throw Fail("R-WRITE-SHAPE", "TOP and OUTPUT on a DELETE aren't supported.", ds);
                if (ds.WhereClause?.Cursor != null) throw Fail("R-CURSOR", "WHERE CURRENT OF isn't supported.", ds.WhereClause);
                var target = Target(ds.Target, ds.FromClause);
                wquery = new JObject { ["kind"] = "select", ["items"] = new JArray(new JObject { ["name"] = "one", ["expr"] = new JObject { ["kind"] = "literal", ["type"] = "int", ["value"] = "1" } }), ["from"] = target };
                if (ds.WhereClause != null) wquery["where"] = cond(ds.WhereClause.SearchCondition, 2);
                write["kind"] = "delete";
            }
            else {
                var isp = ins.InsertSpecification;
                if (isp.OutputClause != null || isp.OutputIntoClause != null || isp.TopRowFilter != null) throw Fail("R-WRITE-SHAPE", "TOP and OUTPUT on an INSERT aren't supported.", isp);
                if (!(isp.Target is Microsoft.SqlServer.TransactSql.ScriptDom.NamedTableReference tnt)) throw Fail("R-WRITE-SHAPE", "An INSERT's target is a table.", isp.Target);
                if (isp.Columns == null || isp.Columns.Count == 0) throw Fail("R-WRITE-SHAPE", "Name the columns an INSERT fills: INSERT INTO Ice.UD01 (Company, Key1, …) VALUES (…).", isp);
                var cols = new JArray(isp.Columns.Select(c => (JToken)c.MultiPartIdentifier.Identifiers.Last().Value));
                switch (isp.InsertSource) {
                    case Microsoft.SqlServer.TransactSql.ScriptDom.ValuesInsertSource vs: {
                        JObject rows = null;
                        foreach (var row in vs.RowValues) {
                            if (row.ColumnValues.Count != cols.Count) throw Fail("R-COLLIST", "Each VALUES row gives " + cols.Count.ToString(inv) + " values, one for each column named.", row);
                            var one = new JObject { ["kind"] = "select", ["items"] = new JArray(row.ColumnValues.Select((v, i) => (JToken)new JObject { ["name"] = (string)cols[i], ["expr"] = expr(v, 3) })) };
                            rows = rows == null ? one : new JObject { ["kind"] = "setop", ["op"] = "union", ["all"] = true, ["left"] = rows, ["right"] = one };
                        }
                        wquery = rows;
                        break;
                    }
                    case Microsoft.SqlServer.TransactSql.ScriptDom.SelectInsertSource ss:
                        wquery = query(ss.Select, 2);
                        break;
                    default: throw Fail("R-WRITE-SHAPE", "INSERT … EXEC isn't supported.", isp.InsertSource);
                }
                var tso = tnt.SchemaObject;
                if (tso.ServerIdentifier != null || tso.DatabaseIdentifier != null) throw Fail("R-CROSSDB", "An INSERT into another database isn't supported.", tnt);
                write["kind"] = "insert";
                if (tso.SchemaIdentifier != null) write["schema"] = tso.SchemaIdentifier.Value;
                write["name"] = tso.BaseIdentifier.Value;
                write["columns"] = cols;
            }
            model["query"] = wquery;
            model["write"] = At(write, statement);
            if (parameters.Count > 0) model["parameters"] = new JArray(parameters);
        }
        else if (select.WithCtesAndXmlNamespaces != null) {
            if (select.WithCtesAndXmlNamespaces.XmlNamespaces != null) throw Fail("R-XMLNS", "WITH XMLNAMESPACES isn't supported.", select.WithCtesAndXmlNamespaces);
            foreach (var cte in select.WithCtesAndXmlNamespaces.CommonTableExpressions) {
                recursing = cte.ExpressionName.Value; recursive = false;
                var def = new JObject { ["name"] = cte.ExpressionName.Value };
                if (cte.Columns != null && cte.Columns.Count > 0) def["columns"] = new JArray(cte.Columns.Select(c => (JToken)c.Value));
                def["query"] = query(cte.QueryExpression, 2);
                if (recursive) def["recursive"] = true;
                with.Add(At(def, cte));
                cteNames.Add(cte.ExpressionName.Value);
            }
            recursing = null;
        }
        if (!writing) {
            var body = query(select.QueryExpression, 1);
            if (parameters.Count > 0) model["parameters"] = new JArray(parameters);
            if (with.Count > 0) model["with"] = with;
            model["query"] = body;
        }
        if (!writing && select.OptimizerHints != null && select.OptimizerHints.Count > 0)
            model["annotations"] = new JObject { ["sql"] = new JObject { ["option"] = new JArray(select.OptimizerHints.Select(h => {
                // Optimizer hints carry no source range; their kind (and value) say what they are.
                var textOf = SourceOf(h);
                if (textOf.Length == 0) textOf = h.HintKind.ToString().ToUpperInvariant() + (h is Microsoft.SqlServer.TransactSql.ScriptDom.LiteralOptimizerHint lh && lh.Value != null ? " " + lh.Value.Value : "");
                return (JToken)textOf;
            })) } };
        // Settle Constants.X: a BAQ constant, unless a source in the statement is called Constants.
        {
            var stack = new Stack<JToken>(); stack.Push(model);
            while (stack.Count > 0) {
                var t = stack.Pop();
                if (t is JArray arr) { foreach (var x in arr) stack.Push(x); continue; }
                var o = t as JObject; if (o == null) continue;
                if (o["constantCandidate"] != null) {
                    o.Remove("constantCandidate");
                    if (!sourceNames.Contains("Constants")) {
                        var cname = (string)o["name"];
                        if (!constants.ContainsKey(cname)) throw tpCore.refuse("R-UNKNOWNCOLUMN", "Constants." + cname + " isn't a BAQ constant.", o["span"] as JObject);
                        var c = constants[cname];
                        var node = new JObject { ["kind"] = "context", ["name"] = c.context };
                        if (c.context == "baq") { node["constant"] = constants.Keys.First(k => ci.Equals(k, cname)); node["type"] = c.type; }
                        if (o["span"] != null) node["span"] = o["span"].DeepClone();
                        o.Replace(node);
                    }
                    continue;
                }
                foreach (var p in o.Properties()) stack.Push(p.Value);
            }
        }
        var bound = tpCore.bind(model, lookup, warnings);
        return tpCore.liftScope(bound, lookup, warnings);
    }
    return (Read, maxOperatorRun);
})();
