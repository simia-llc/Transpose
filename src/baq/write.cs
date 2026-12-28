// BAQ writer (src/baq/write.cs): the query model as a BAQ, in the neutral BAQ model
// (subquery rows with their tables, relations, fields, criteria, group-by and sort rows; value sets; parameters;
// execute settings), which an app's adapter turns into BAQDesigner's tableset. It builds the BAQ
// on the model, so a BAQ can come from any reader. Formulas are the model's expressions
// printed as SQL (tpSqlWrite's printer), with BAQ column references, parameters, constants and {Subquery} placeholders.
// Needs: tpCore, tpSqlWrite. Exposes tpBaqWrite(model, options, lookup, warnings) -> the BAQ model (with "repairs").
// Options: strict, topLevelName, nameColumnsLikeSql, distinctFrom ("rewrite"), keywordGuardLiterals, updatable, and
// displayPhrase / sql: the source text, for DisplayPhrase and the catalog's describe (written from the model when absent).
var tpBaqWrite = new Func<Func<JObject, JObject, Func<string, JObject, JToken>, List<JObject>, JObject>>(() => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    bool B(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
    string K(JToken t) { return S(t?["kind"]); }
    var identRx = new System.Text.RegularExpressions.Regex("^[A-Za-z_][A-Za-z0-9_]*$");
    bool IsIdent(string s) { return s != null && identRx.IsMatch(s); }
    var reserved = new HashSet<string>(("ADD ALL ALTER AND ANY AS ASC AUTHORIZATION BACKUP BEGIN BETWEEN BREAK BROWSE BULK BY CASCADE CASE CHECK CHECKPOINT CLOSE CLUSTERED COALESCE COLLATE COLUMN COMMIT COMPUTE "
        + "CONSTRAINT CONTAINS CONTAINSTABLE CONTINUE CONVERT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER CURSOR DATABASE DBCC DEALLOCATE DECLARE DEFAULT DELETE DENY DESC DISK "
        + "DISTINCT DISTRIBUTED DOUBLE DROP DUMP ELSE END ERRLVL ESCAPE EXCEPT EXEC EXECUTE EXISTS EXIT EXTERNAL FETCH FILE FILLFACTOR FOR FOREIGN FREETEXT FREETEXTTABLE FROM FULL FUNCTION GOTO GRANT GROUP HAVING "
        + "HOLDLOCK IDENTITY IDENTITY_INSERT IDENTITYCOL IF IN INDEX INNER INSERT INTERSECT INTO IS JOIN KEY KILL LEFT LIKE LINENO LOAD MERGE NATIONAL NOCHECK NONCLUSTERED NOT NULL NULLIF OF OFF OFFSETS ON OPEN "
        + "OPENDATASOURCE OPENQUERY OPENROWSET OPENXML OPTION OR ORDER OUTER OVER PERCENT PIVOT PLAN PRECISION PRIMARY PRINT PROC PROCEDURE PUBLIC RAISERROR READ READTEXT RECONFIGURE REFERENCES REPLICATION RESTORE "
        + "RESTRICT RETURN REVERT REVOKE RIGHT ROLLBACK ROWCOUNT ROWGUIDCOL RULE SAVE SCHEMA SECURITYAUDIT SELECT SEMANTICKEYPHRASETABLE SEMANTICSIMILARITYDETAILSTABLE SEMANTICSIMILARITYTABLE SESSION_USER SET "
        + "SETUSER SHUTDOWN SOME STATISTICS SYSTEM_USER TABLE TABLESAMPLE TEXTSIZE THEN TO TOP TRAN TRANSACTION TRIGGER TRUNCATE TRY_CONVERT TSEQUAL UNION UNIQUE UNPIVOT UPDATE UPDATETEXT USE USER VALUES VARYING "
        + "VIEW WAITFOR WHEN WHERE WHILE WITH WITHIN WRITETEXT").Split(' '), ci);
    // The engine's formula injection guard.
    var guarded = new HashSet<string>(new[] { "SELECT", "INTO", "JOIN", "BACKUP" }, ci);
    string Br(string s) { return "[" + s.Replace("]", "]]") + "]"; }
    string Sanitize(string s) {
        var t = System.Text.RegularExpressions.Regex.Replace(s ?? "", "[^A-Za-z0-9_]", "_");
        if (t.Length == 0) t = "_"; if (char.IsDigit(t[0])) t = "_" + t; if (t.Length > 64) t = t.Substring(0, 64);
        return t;
    }
    // T.F in a formula (the engine brackets T.F tokens); "raw" text is final SQL, so reserved words get brackets there too.
    string ColText(string tableId, string col, string mode) {
        bool plain = IsIdent(tableId) && IsIdent(col) && !guarded.Contains(tableId) && !guarded.Contains(col) && (mode != "raw" || (!reserved.Contains(tableId) && !reserved.Contains(col)));
        return plain ? tableId + "." + col : Br(tableId) + "." + Br(col);
    }
    // The BAQ constants, by their canonical names, and their SQL types.
    string ConstName(JToken e) {
        switch (S(e["name"])) {
            case "company": return "CurrentCompany"; case "user": return "CurrentUserID"; case "plant": return "CurrentPlant"; case "today": return "Today";
            case "baq": return S(e["constant"]);
            default: return null;
        }
    }
    string ConstSqlType(string n) {
        if (n.StartsWith("FirstDay", StringComparison.Ordinal) || n.StartsWith("LastDay", StringComparison.Ordinal) || n == "Today" || n == "Tomorrow" || n == "Yesterday") return "date";
        if (n == "Week" || n == "DayOfWeek" || n == "Month" || n == "Day" || n == "Year" || n == "CurrentTime" || n.StartsWith("DEC_", StringComparison.Ordinal)) return "int";
        if (n == "DesignMode" || n == "IsMultiTenant" || n == "MobileConnect" || n == "GlobalSecurityManager" || n == "SecurityManager") return "bit";
        if (n == "CompanyID" || n == "CurComp" || n == "CurrentCompany" || n == "PlantID" || n == "CurrentPlant") return "nvarchar(8)";
        return "nvarchar(100)";
    }
    // SQL Server type text -> BAQ DataType + FieldFormat.
    string[] BaqType(string sys) {
        var t = (sys ?? "").ToLowerInvariant().Trim(); var name = t.Split('(')[0].Trim();
        var args = t.Contains("(") ? t.Substring(t.IndexOf('(') + 1).TrimEnd(')').Split(',') : new string[0];
        int a0 = 0, a1 = 0; bool max = args.Length > 0 && args[0].Trim() == "max";
        if (args.Length > 0) int.TryParse(args[0].Trim(), out a0); if (args.Length > 1) int.TryParse(args[1].Trim(), out a1);
        // Formats are BAQ display formats. A text column keeps its declared width (real BAQs use widths up to x(10000)),
        // and a decimal its declared places. x(1000) is the default where SQL gives no width (max, text, xml, untyped): a
        // display default, not a bound on the data, and one real BAQs use too. Text parameters default to x(50), the most
        // common text-parameter format in real BAQs.
        switch (name) {
            case "nvarchar": case "varchar": case "nchar": case "char": return new[] { "nvarchar", "x(" + (max || a0 <= 0 ? 1000 : a0).ToString(inv) + ")" };
            case "sysname": case "ntext": case "text": case "xml": return new[] { "nvarchar", "x(1000)" };
            case "int": case "smallint": case "tinyint": return new[] { "int", "->>,>>>,>>9" };
            case "bigint": return new[] { "bigint", "->,>>>,>>>,>>>,>>>,>>>,>>9" };
            case "decimal": case "numeric": return new[] { "decimal", "->>>,>>>,>>9" + (a1 > 0 ? "." + new string('9', a1) : "") };
            case "money": case "smallmoney": return new[] { "decimal", "->>>,>>>,>>9.9999" };
            case "float": case "real": return new[] { "decimal", "->>>,>>>,>>9.99999" };
            case "date": return new[] { "date", "{date}" };
            case "datetime": case "datetime2": case "smalldatetime": case "datetimeoffset": return new[] { "datetime", "{datetime}" };
            case "time": return new[] { "nvarchar", "x(16)" };
            case "bit": return new[] { "bit", "yes/no" };
            case "uniqueidentifier": return new[] { "uniqueidentifier", "x(36)" };
            default: return null;
        }
    }
    string SqlOfBaq(string dt, string fmt) {
        var d = (dt ?? "").ToLowerInvariant();
        if (d == "nvarchar" || d == "varchar" || d == "nchar" || d == "char") { var m = System.Text.RegularExpressions.Regex.Match(fmt ?? "", @"^x\((\d+)\)$"); return m.Success ? "nvarchar(" + m.Groups[1].Value + ")" : "nvarchar"; }
        if (d == "decimal" || d == "numeric") { var i = (fmt ?? "").IndexOf('.'); return "decimal(38," + (i < 0 ? 0 : (fmt.Length - i - 1)).ToString(inv) + ")"; }
        return d.Length == 0 ? null : d;
    }
    var precedence = new List<string> { "sql_variant", "xml", "datetimeoffset", "datetime2", "datetime", "smalldatetime", "date", "time", "float", "real", "decimal", "numeric", "money", "smallmoney",
        "bigint", "int", "smallint", "tinyint", "bit", "ntext", "text", "image", "timestamp", "uniqueidentifier", "nvarchar", "nchar", "varchar", "char", "varbinary", "binary" };
    string TypeName(string t) { return t == null ? null : t.ToLowerInvariant().Split('(')[0].Trim(); }
    bool IsChar(string t) { var n = TypeName(t); return n == "nvarchar" || n == "varchar" || n == "nchar" || n == "char"; }
    int CharLen(string t) { var m = System.Text.RegularExpressions.Regex.Match(t ?? "", @"\((\d+)\)"); return m.Success ? int.Parse(m.Groups[1].Value, inv) : -1; }
    string MergeType(string a, string b) {
        if (a == null) return b; if (b == null) return a;
        if (IsChar(a) && IsChar(b)) { int la = CharLen(a), lb = CharLen(b); return la < 0 || lb < 0 ? "nvarchar" : "nvarchar(" + Math.Max(la, lb).ToString(inv) + ")"; }
        var na = TypeName(a); var nb = TypeName(b);
        if ((na == "decimal" || na == "numeric") && (nb == "decimal" || nb == "numeric")) {
            int[] Ps(string t) { var m = System.Text.RegularExpressions.Regex.Match(t, @"\((\d+)\s*,\s*(\d+)\)"); return m.Success ? new[] { int.Parse(m.Groups[1].Value, inv), int.Parse(m.Groups[2].Value, inv) } : new[] { 18, 0 }; }
            var x = Ps(a); var y = Ps(b); int sc = Math.Max(x[1], y[1]); return "decimal(" + Math.Min(38, Math.Max(x[0] - x[1], y[0] - y[1]) + sc).ToString(inv) + "," + sc.ToString(inv) + ")";
        }
        int ia = precedence.IndexOf(na), ib = precedence.IndexOf(nb); if (ia < 0) return b; if (ib < 0) return a;
        return ia <= ib ? a : b;
    }
    string SumType(string t) {
        var n = TypeName(t);
        if (n == "int" || n == "smallint" || n == "tinyint") return "int"; if (n == "bigint") return "bigint";
        if (n == "decimal" || n == "numeric") { var m = System.Text.RegularExpressions.Regex.Match(t, @",\s*(\d+)\)"); return "decimal(38," + (m.Success ? m.Groups[1].Value : "0") + ")"; }
        if (n == "money" || n == "smallmoney") return "money"; if (n == "float" || n == "real") return "float"; return t;
    }
    // Normalized comparison text: case-insensitive outside string literals, whitespace-insensitive.
    string NormExpr(string s) {
        var sb = new System.Text.StringBuilder(); bool q = false;
        foreach (var ch in s ?? "") { if (ch == '\'') q = !q; if (!q && char.IsWhiteSpace(ch)) continue; sb.Append(q ? ch : char.ToUpperInvariant(ch)); }
        return sb.ToString();
    }
    var wordRx = new System.Text.RegularExpressions.Regex(@"'(?:[^']|'')*'|\[(?:[^\]]|\]\])*\]|\{[^}]*\}|@@?[A-Za-z0-9_#$@]+|[A-Za-z_][A-Za-z0-9_$#@]*|.", System.Text.RegularExpressions.RegexOptions.Singleline);
    // The bare words of a formula: identifiers not after "." and not before "(" or "." (what the engine inlines).
    HashSet<string> BareWords(string text) {
        var res = new HashSet<string>(ci); var toks = wordRx.Matches(text ?? "").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).ToList();
        for (int i = 0; i < toks.Count; i++) {
            var t = toks[i]; if (!IsIdent(t)) continue;
            int p = i - 1; while (p >= 0 && string.IsNullOrWhiteSpace(toks[p])) p--; int nx = i + 1; while (nx < toks.Count && string.IsNullOrWhiteSpace(toks[nx])) nx++;
            if (p >= 0 && toks[p] == ".") continue; if (nx < toks.Count && (toks[nx] == "(" || toks[nx] == ".")) continue;
            res.Add(t);
        }
        return res;
    }
    var setOpTypes = new HashSet<string> { "Union", "UnionAll", "Except", "Intersect" };
    var predicateKinds = new HashSet<string>(StringComparer.Ordinal) { "compare", "and", "or", "not", "isNull", "like", "in", "exists", "between", "quantified" };

    JObject Write(JObject input, JObject options, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var opts = options ?? new JObject();
        if (B(opts["updatable"])) throw tpCore.refuse("R-UPDATABLE", "Updatable BAQs can't be created from a query.", null);
        if (input?["write"] != null) throw tpCore.refuse("R-NOTSELECT", "An UPDATE, DELETE or INSERT can't be a BAQ; a BAQ only reads.", null);
        if (lookup == null) throw tpCore.refuse("R-CATALOG", "Writing a BAQ needs a catalog: the data dictionary's tables and columns.", null);
        bool strict = B(opts["strict"]);
        string topName = S(opts["topLevelName"]); if (string.IsNullOrWhiteSpace(topName)) topName = "Main";
        bool likeSql = !(opts["nameColumnsLikeSql"] != null && opts["nameColumnsLikeSql"].Type == JTokenType.Boolean && !(bool)opts["nameColumnsLikeSql"]);
        var repairs = new List<string>();
        Exception Fail(string code, string message) { return tpCore.refuse(code, message, null); }
        void Warn(string code, string message) { tpCore.warn(warnings, code, message, null); }
        void Repair(string message) { if (!repairs.Contains(message)) repairs.Add(message); }

        // ---------------------------------------------------------------- the model, bound, with TableIDs for aliases
        var bound = tpCore.bind(input, lookup, warnings);
        // TableIDs are unique across the whole BAQ, and not Calculated, Constants or another table's DataTableID
        // (G-ALIASREUSE, G-ALIASSHADOW). The core renames every source (references follow); a CTE keeps its name.
        var allNames = new HashSet<string>(ci); var tablesByAlias = new Dictionary<string, List<(string schema, string table)>>(ci);
        {
            var st = new Stack<JToken>(); st.Push(bound);
            while (st.Count > 0) {
                var x = st.Pop(); if (x is JArray a) { foreach (var y in a) st.Push(y); continue; }
                var o = x as JObject; if (o == null) continue;
                var k = K(o);
                if ((k == "table" || k == "derived" || k == "cte") && S(o["alias"]) != null) {
                    allNames.Add(S(o["alias"]));
                    if (!tablesByAlias.ContainsKey(S(o["alias"]))) tablesByAlias[S(o["alias"])] = new List<(string, string)>();
                    if (k == "table") tablesByAlias[S(o["alias"])].Add((S(o["schema"]), S(o["name"])));
                }
                foreach (var p in o.Properties()) if (p.Value is JContainer) st.Push(p.Value);
            }
        }
        var dataTableCache = new Dictionary<string, List<JObject>>(ci);
        List<JObject> ByDataTableId(string id) { List<JObject> r; if (!dataTableCache.TryGetValue(id, out r)) dataTableCache[id] = r = ((lookup("dataTable", new JObject { ["id"] = id }) as JArray) ?? new JArray()).OfType<JObject>().ToList(); return r; }
        var usedIds = new HashSet<string>(ci); var originalOf = new Dictionary<string, string>(ci);
        string NewId(string wanted) {
            var own = tablesByAlias.ContainsKey(wanted) ? tablesByAlias[wanted] : new List<(string schema, string table)>();
            bool Shadows(string x) { return ByDataTableId(x).Any(r => ci.Equals(S(r["dataTableId"]), x) && !own.Any(t => ci.Equals(S(r["schema"]), t.schema) && ci.Equals(S(r["table"]), t.table))); }
            var bse = IsIdent(wanted) ? wanted : Sanitize(wanted);
            bool Bad(string x) { return usedIds.Contains(x) || ci.Equals(x, "Calculated") || ci.Equals(x, "Constants") || Shadows(x); }
            var id = bse;
            if (Bad(id)) { int k = 2; do { id = bse + k++.ToString(inv); } while (Bad(id) || allNames.Contains(id)); }
            usedIds.Add(id); originalOf[id] = wanted;
            if (id != wanted) Repair("Table alias " + wanted + " → " + id + " (a BAQ needs every table alias to be unique across the query, and not Calculated, Constants or another table's name).");
            return id;
        }
        var model = tpCore.renameAliases(bound, NewId);
        var printer = tpSqlWrite.expr;

        // ---------------------------------------------------------------- state: subquery rows and what hangs off them
        int keyCounter = 0;
        var allRows = new List<JObject>();
        var tablesOf = new Dictionary<JObject, List<JObject>>(); var fieldsOf = new Dictionary<JObject, List<JObject>>(); var critOf = new Dictionary<JObject, List<JObject>>();
        var relsOf = new Dictionary<JObject, List<JObject>>(); var groupOf = new Dictionary<JObject, List<JObject>>(); var sortOf = new Dictionary<JObject, List<JObject>>();
        var childrenOf = new Dictionary<JObject, List<JObject>>(); var branchesOf = new Dictionary<JObject, List<JObject>>(); var headOf = new Dictionary<JObject, JObject>();
        var relFields = new Dictionary<JObject, List<JObject>>(); var pendingMoves = new Dictionary<JObject, List<(JToken leaf, bool neg)>>();
        var fExpr = new Dictionary<JObject, JToken>(); var fCol = new Dictionary<JObject, JObject>(); var fSource = new Dictionary<JObject, JObject>(); var fDupOf = new Dictionary<JObject, JObject>(); var fRow = new Dictionary<JObject, JObject>();
        var srcCols = new Dictionary<JObject, List<JObject>>(); var srcHead = new Dictionary<JObject, JObject>(); var srcById = new Dictionary<string, JObject>(ci);
        var keyRow = new Dictionary<int, JObject>(); var queryHead = new Dictionary<JObject, JObject>();
        var critCalc = new Dictionary<JObject, JObject>(); var critParam = new Dictionary<JObject, string>(); var critLit = new Dictionary<JObject, JToken>(); var critLeftT = new Dictionary<JObject, Func<string[]>>();
        var critList = new Dictionary<JObject, List<JToken>>(); var critListRaw = new Dictionary<JObject, List<string>>(); var sortCalc = new Dictionary<JObject, JObject>();
        var valueSets = new JArray(); var executeSettings = new JArray();
        JObject NewRow(string type, string name) {
            var r = new JObject { ["key"] = ++keyCounter, ["name"] = name ?? "", ["type"] = type, ["leftP"] = "", ["rightP"] = "", ["clause"] = "All",
                ["top"] = 0m, ["topPercent"] = false, ["topTies"] = false, ["offset"] = "", ["fetch"] = "", ["auto"] = false, ["result"] = false };
            // Deterministic subquery IDs: unique within the BAQ, which is all a SubQueryID needs.
            r["id"] = "00000000-0000-4000-8000-" + keyCounter.ToString("D12", inv);
            allRows.Add(r); keyRow[keyCounter] = r;
            tablesOf[r] = new List<JObject>(); fieldsOf[r] = new List<JObject>(); critOf[r] = new List<JObject>(); relsOf[r] = new List<JObject>(); groupOf[r] = new List<JObject>(); sortOf[r] = new List<JObject>();
            childrenOf[r] = new List<JObject>(); branchesOf[r] = new List<JObject>(); headOf[r] = r; pendingMoves[r] = new List<(JToken, bool)>();
            return r;
        }
        JObject NewCrit(int ctype) {
            return new JObject { ["criteriaType"] = ctype, ["seq"] = 0, ["tableId"] = "", ["fieldName"] = "", ["compOp"] = "", ["andOr"] = "", ["neg"] = false, ["leftP"] = "", ["rightP"] = "",
                ["isConst"] = false, ["dataType"] = "", ["rValue"] = "", ["toTableId"] = "", ["toFieldName"] = "" };
        }

        // ---------------------------------------------------------------- columns: a source's column by name
        JObject FindCol(JObject src, string name) {
            if (S(src["kind"]) == "SQ") return fieldsOf[srcHead[src]].FirstOrDefault(f => ci.Equals(S(f["alias"]), name)) ?? fieldsOf[srcHead[src]].FirstOrDefault(f => ci.Equals(S(f["_outName"]), name));
            return srcCols[src].FirstOrDefault(c => ci.Equals(S(c["name"]), name));
        }
        string ColNameOf(JObject src, JObject col) { return S(src["kind"]) == "SQ" ? S(col["alias"]) : S(col["name"]); }
        // A model column's source and column (the TableIDs are unique, so a reference needs no scope).
        (JObject src, JObject col) Resolve(JToken c) {
            JObject src;
            if (S(c["source"]) == null || !srcById.TryGetValue(S(c["source"]), out src)) return (null, null);
            var col = FindCol(src, S(c["name"]));
            if (col == null) throw Fail("R-UNKNOWNCOLUMN", "Column " + S(c["name"]) + " isn't in " + S(src["tableId"]) + ".");
            return (src, col);
        }

        // ---------------------------------------------------------------- parameters
        var prm = new Dictionary<string, JObject>(ci); var prmCtx = new Dictionary<string, List<Func<string[]>>>(ci); int prmOrder = 0;
        var declaredType = new Dictionary<string, string>(ci);
        // A lifted literal's type is the literal's own, not a declaration (liftLiterals).
        var liftedParam = new HashSet<string>(ci);
        if (model["parameters"] is JArray mps) foreach (var p in mps.OfType<JObject>()) {
            if (S(p["type"]) != null) declaredType[S(p["name"])] = S(p["type"]);
            if (B(p["lifted"])) liftedParam.Add(S(p["name"]));
        }
        string UseParam(string name) {
            if (!prm.ContainsKey(name)) { prm[name] = new JObject { ["id"] = name, ["order"] = ++prmOrder }; prmCtx[name] = new List<Func<string[]>>(); }
            return "@" + name;
        }
        void ParamContext(string name, Func<string[]> getter) { if (getter != null && prmCtx.ContainsKey(name)) prmCtx[name].Add(getter); }

        // ---------------------------------------------------------------- the formula printer (tpSqlWrite's, with BAQ hooks)
        Func<JObject, string, JObject, string> subqueryRef = null;      // (query, kind, owner) -> "{\u0001key}"
        // mode: "formula" (engine formula text), "raw" (final SQL, for TableID "" criteria), "dry" (compare only: no side effects)
        string Print(JToken e, string mode, JObject owner) {
            return printer(e, node => {
                switch (K(node)) {
                    case "column": {
                        var r = Resolve(node);
                        if (r.src == null) return S(node["source"]) == null ? (IsIdent(S(node["name"])) ? S(node["name"]) : Br(S(node["name"]))) : null;
                        return ColText(S(r.src["tableId"]), ColNameOf(r.src, r.col), mode);
                    }
                    case "param": return mode == "dry" ? "@" + S(node["name"]) : UseParam(S(node["name"]));
                    case "context": { var n = ConstName(node); return n == null ? null : "@" + n; }
                    case "literal": return S(node["type"]) == "bool" ? (B(node["value"]) ? "1" : "0") : null;
                    case "sqlText": {
                        var refs = (node["refs"] as JArray) ?? new JArray();
                        return System.Text.RegularExpressions.Regex.Replace(S(node["text"]), @"\{\{|\}\}|\{(\d+)\}", m => {
                            if (m.Value == "{{") return "{"; if (m.Value == "}}") return "}";
                            var rf = (JObject)refs[int.Parse(m.Groups[1].Value, inv)];
                            if (rf["param"] != null) return mode == "dry" ? "@" + S(rf["param"]) : UseParam(S(rf["param"]));
                            var r = Resolve(new JObject { ["source"] = S(rf["source"]), ["name"] = S(rf["name"]) });
                            return r.src == null ? S(rf["name"]) : ColText(S(r.src["tableId"]), ColNameOf(r.src, r.col), mode);
                        });
                    }
                }
                return null;
            }, (query, kind) => {
                if (mode == "raw") throw Fail("R-LEFTSUBQ", "A subquery can't sit in a comparison whose other side isn't a column; move it into a derived table.");
                if (mode == "dry") return "{?}";
                return subqueryRef(query, kind, owner);
            });
        }
        bool HasSubq(JToken e) { return Descendants(e).Any(o => K(o) == "subquery" || K(o) == "exists" || K(o) == "quantified" || K(o) == "in" && o["query"] != null); }
        bool HasConst(JToken e) { return Descendants(e).Any(o => K(o) == "context"); }
        bool IsLiteral(JToken e) { if (K(e) == "unary" && S(e["op"]) != "bitnot") e = e["operand"]; return K(e) == "literal"; }
        decimal? Fold(JToken e) {
            decimal d;
            if (K(e) == "literal" && (S(e["type"]) == "int" || S(e["type"]) == "long" || S(e["type"]) == "decimal")) return decimal.TryParse(S(e["value"]), System.Globalization.NumberStyles.Number, inv, out d) ? d : (decimal?)null;
            if (K(e) == "unary") { var v = Fold(e["operand"]); if (v == null) return null; return S(e["op"]) == "neg" ? -v : S(e["op"]) == "plus" ? v : null; }
            if (K(e) == "binary") {
                var a = Fold(e["left"]); var b = Fold(e["right"]); if (a == null || b == null) return null;
                switch (S(e["op"])) {
                    case "add": return a + b; case "sub": return a - b; case "mul": return a * b;
                    case "div": if (b == 0) return null; return a == Math.Floor(a.Value) && b == Math.Floor(b.Value) ? Math.Truncate(a.Value / b.Value) : a / b;
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- fields
        JObject AddField(JObject row, JObject f) { fieldsOf[row].Add(f); fRow[f] = row; return f; }
        JObject RegularField(JObject row, JObject src, JObject col) {
            var f = new JObject { ["tableId"] = S(src["tableId"]), ["fieldName"] = ColNameOf(src, col), ["alias"] = "", ["calculated"] = false, ["formula"] = "", ["groupBy"] = false };
            fSource[f] = src; fCol[f] = col; return AddField(row, f);
        }
        JObject CalcField(JObject row, string formula) { return AddField(row, new JObject { ["tableId"] = "Calculated", ["fieldName"] = "", ["alias"] = "", ["calculated"] = true, ["formula"] = formula, ["groupBy"] = false }); }

        // ---------------------------------------------------------------- boolean flattening (AND/OR/parentheses as Epicor, NOT by De Morgan)
        var itemLeaf = new Dictionary<JObject, JToken>();
        bool IsCompound(JToken e) { while (K(e) == "not") e = e["operand"]; return K(e) == "and" || K(e) == "or"; }
        void WrapParens(List<JObject> l) { l[0]["leftP"] = "(" + S(l[0]["leftP"]); l[l.Count - 1]["rightP"] = S(l[l.Count - 1]["rightP"]) + ")"; }
        List<JObject> Flatten(JToken e, bool neg, JObject flags, int d) {
            tpCore.deeper(d);
            if (K(e) == "not") { if (IsCompound(e["operand"])) flags["negGroup"] = true; return Flatten(e["operand"], !neg, flags, d + 1); }
            if (K(e) == "and" || K(e) == "or") {
                var op = K(e) == "and" ? "AND" : "OR"; if (neg) op = op == "AND" ? "OR" : "AND";
                var all = new List<JObject>();
                foreach (var arg in (JArray)e["args"]) {
                    var l = Flatten(arg, neg, flags, d + 1);
                    // The model keeps no brackets from the source, so every nested group gets them: needed for an OR under AND,
                    // and easier to read in BAQ Designer for the rest (the way people write them).
                    if (IsCompound(arg)) WrapParens(l);
                    if (all.Count > 0) l[0]["andOr"] = op;
                    all.AddRange(l);
                }
                if (neg) flags["deMorgan"] = true;
                return all;
            }
            var it = new JObject { ["andOr"] = "", ["leftP"] = "", ["rightP"] = "", ["neg"] = neg }; itemLeaf[it] = e; return new List<JObject> { it };
        }

        // ---------------------------------------------------------------- operands and predicates -> QueryWhereItem
        var opNode = new Dictionary<JObject, JToken>(); var opSrc = new Dictionary<JObject, JObject>(); var opCol = new Dictionary<JObject, JObject>(); var opCalc = new Dictionary<JObject, JObject>();
        Func<JObject, string[]> fieldBaqType = null; Func<JObject, string> finalSqlType = null;
        string[] SrcColBaq(JObject src, JObject col) {
            if (S(src["kind"]) == "SQ") return fieldBaqType(col);
            var bt = BaqType(S(col["sqlType"])); var dt = S(col["dataType"]) ?? (bt == null ? "nvarchar" : bt[0]); var fm = S(col["format"]) ?? (bt == null ? "x(1000)" : bt[1]);
            return new[] { dt, fm };
        }
        JObject Classify(JToken e, JObject row) {
            var o = new JObject(); opNode[o] = e;
            if (K(e) == "column") {
                var r = Resolve(e);
                if (r.src == null) { o["kind"] = "expr"; return o; }
                o["kind"] = "col"; opSrc[o] = r.src; opCol[o] = r.col; o["tableId"] = S(r.src["tableId"]); o["field"] = ColNameOf(r.src, r.col); o["local"] = row != null && tablesOf[row].Contains(r.src); return o;
            }
            if (K(e) == "param") { o["kind"] = "param"; o["name"] = S(e["name"]); return o; }
            if (K(e) == "context" && ConstName(e) != null) { o["kind"] = "const"; o["name"] = ConstName(e); return o; }
            if (IsLiteral(e)) { o["kind"] = "lit"; return o; }
            if (K(e) == "subquery") { o["kind"] = "subq"; return o; }
            o["kind"] = "expr"; o["hasSubq"] = HasSubq(e); o["hasConst"] = HasConst(e);
            if (!B(o["hasSubq"]) && row != null) {
                var t = NormExpr(Print(e, "dry", row));
                var cf = fieldsOf[row].FirstOrDefault(f => B(f["calculated"]) && NormExpr(S(f["formula"])) == t);
                if (cf != null) { o["kind"] = "calc"; opCalc[o] = cf; }
            }
            return o;
        }
        string KindOf(JObject o) { return S(o["kind"]); }
        bool SubqLike(JObject o) { return KindOf(o) == "subq" || (KindOf(o) == "expr" && B(o["hasSubq"])); }
        bool ConstLike(JObject o) { return KindOf(o) == "const" || (KindOf(o) == "expr" && B(o["hasConst"])); }
        Func<string[]> LeftTypeOf(JObject o) {
            if (KindOf(o) == "col") { var src = opSrc[o]; var col = opCol[o]; return () => SrcColBaq(src, col); }
            if (KindOf(o) == "calc") { var f = opCalc[o]; return () => fieldBaqType(f); }
            return null;
        }
        void EncodeLeft(JObject crit, JObject o, JObject row) {
            var k = KindOf(o);
            if (k == "col") { crit["tableId"] = S(o["tableId"]); crit["fieldName"] = S(o["field"]); return; }
            if (k == "calc") { crit["tableId"] = "Calculated"; critCalc[crit] = opCalc[o]; return; }
            if (ConstLike(o)) throw Fail("R-LEFTCONST", "A BAQ constant can't stand alone on the left of a condition; compare it with a column (e.g. t.Company = @CurrentCompany).");
            crit["tableId"] = ""; crit["fieldName"] = Print(opNode[o], "raw", row);
        }
        void EncodeRight(JObject crit, JObject o, JObject row, Func<string[]> leftT) {
            var k = KindOf(o);
            if (k == "col") { crit["toTableId"] = S(o["tableId"]); crit["toFieldName"] = S(o["field"]); return; }
            if (k == "param") { crit["isConst"] = true; crit["rValue"] = Print(opNode[o], "formula", row); critParam[crit] = S(o["name"]); ParamContext(S(o["name"]), leftT); return; }
            if (k == "const") { crit["toTableId"] = "Constants"; crit["toFieldName"] = S(o["name"]); return; }
            crit["rValue"] = Print(opNode[o], "formula", row);
            if (k == "lit") { critLit[crit] = opNode[o]; if (leftT != null) critLeftT[crit] = leftT; }
        }
        string Mirror(string op) { return op == "<" ? ">" : op == ">" ? "<" : op == "<=" ? ">=" : op == ">=" ? "<=" : op; }
        var compOps = new Dictionary<string, string> { ["eq"] = "=", ["ne"] = "<>", ["lt"] = "<", ["le"] = "<=", ["gt"] = ">", ["ge"] = ">=" };
        Func<JObject, string, JObject, string, JObject> subqueryHead = null;   // (query, kind, owner, baseName) -> head row
        bool IsNullLit(JToken e) { return K(e) == "literal" && S(e["type"]) == "null"; }
        void CompanyLiteral(JObject left, JToken right) {
            if (KindOf(left) == "col" && ci.Equals(S(left["field"]), "Company") && K(right) == "literal" && S(right["type"]) == "string")
                Warn("W-COMPANYLITERAL", "The query filters Company = '" + S(right["value"]) + "'. A BAQ is filtered to the current company anyway; consider @CurrentCompany.");
        }
        List<JObject> ConvertLeaf(JToken leaf, bool neg, JObject row, int ctype) {
            var crit = NewCrit(ctype); var res = new List<JObject> { crit };
            switch (K(leaf)) {
                case "compare": {
                    var cop = S(leaf["op"]);
                    if (cop == "isDistinctFrom" || cop == "isNotDistinctFrom") {
                        bool isNot = cop == "isNotDistinctFrom";
                        if (S(opts["distinctFrom"]) == "rewrite") {
                            // Fallback: the NULL-safe expression (for databases below compatibility level 160)
                            foreach (var side in new[] { leaf["left"], leaf["right"] }) if (ConstLike(Classify(side, null))) throw Fail("R-LEFTCONST", "IS DISTINCT FROM with a BAQ constant can't be rewritten; compare the constant with a column instead.");
                            var a = Print(leaf["left"], "raw", row); var b = Print(leaf["right"], "raw", row);
                            crit["fieldName"] = "CASE WHEN " + a + " = " + b + " OR (" + a + " IS NULL AND " + b + " IS NULL) THEN 0 ELSE 1 END"; crit["compOp"] = "="; crit["rValue"] = "1"; crit["neg"] = neg ^ isNot;
                            Repair("IS DISTINCT FROM written as its NULL-safe CASE form."); return res;
                        }
                        var DL = Classify(leaf["left"], row); var DR = Classify(leaf["right"], row);
                        if ((KindOf(DL) == "lit" || KindOf(DL) == "param" || KindOf(DL) == "const") && (KindOf(DR) == "col" || KindOf(DR) == "calc")) { var t = DL; DL = DR; DR = t; }
                        EncodeLeft(crit, DL, row); crit["compOp"] = "IS DISTINCT FROM"; crit["neg"] = neg ^ isNot; EncodeRight(crit, DR, row, LeftTypeOf(DL)); return res;
                    }
                    var L = Classify(leaf["left"], row); var R = Classify(leaf["right"], row); var op = compOps[cop];
                    bool swap = false;
                    if ((KindOf(L) == "lit" || KindOf(L) == "param" || KindOf(L) == "const") && (KindOf(R) == "col" || KindOf(R) == "calc")) swap = true;
                    else if (SubqLike(L) && SubqLike(R)) throw Fail("R-LEFTSUBQ", "Both sides of a comparison are subqueries; move one of them into a derived table.");
                    else if (SubqLike(L)) swap = true;
                    else if (ConstLike(L) && !ConstLike(R)) swap = true;
                    if (swap) { var t = L; L = R; R = t; op = Mirror(op); }
                    EncodeLeft(crit, L, row); crit["compOp"] = op; crit["neg"] = neg;
                    EncodeRight(crit, R, row, LeftTypeOf(L));
                    if (KindOf(L) == "param") ParamContext(S(L["name"]), LeftTypeOf(R));
                    if ((IsNullLit(opNode[R]) || IsNullLit(opNode[L])) && (op == "=" || op == "<>")) Warn("W-EQNULL", "= NULL / <> NULL is never true (ANSI_NULLS); use IS NULL / IS NOT NULL.");
                    CompanyLiteral(L, opNode[R]);
                    return res;
                }
                case "isNull": EncodeLeft(crit, Classify(leaf["operand"], row), row); crit["compOp"] = "ISNULL"; crit["isConst"] = true; crit["neg"] = neg ^ B(leaf["not"]); return res;
                case "like": {
                    var L = Classify(leaf["operand"], row); EncodeLeft(crit, L, row); crit["compOp"] = "LIKE"; crit["neg"] = neg ^ B(leaf["not"]);
                    if (leaf["escape"] != null) crit["rValue"] = Print(leaf["pattern"], "formula", row) + " ESCAPE " + Print(leaf["escape"], "formula", row);
                    else EncodeRight(crit, Classify(leaf["pattern"], row), row, LeftTypeOf(L));
                    return res;
                }
                case "between": {
                    var L = Classify(leaf["operand"], row); EncodeLeft(crit, L, row); crit["compOp"] = "BETWEEN"; crit["neg"] = neg ^ B(leaf["not"]);
                    crit["rValue"] = Print(leaf["low"], "formula", row) + " AND " + Print(leaf["high"], "formula", row);
                    foreach (var b in new[] { leaf["low"], leaf["high"] }) if (K(b) == "param") ParamContext(S(b["name"]), LeftTypeOf(L));
                    return res;
                }
                case "in": {
                    bool n2 = neg ^ B(leaf["not"]); var L = Classify(leaf["operand"], row);
                    if (leaf["query"] != null) {
                        EncodeLeft(crit, L, row); var head = subqueryHead((JObject)leaf["query"], "in", row, null);
                        crit["compOp"] = "IN"; crit["neg"] = n2; crit["rValue"] = S(head["id"]); crit["toFieldName"] = S(fieldsOf[head][0]["alias"]); return res;
                    }
                    var values = ((JArray)leaf["list"]).ToList();
                    if (values.Any(v => { var k = Classify(v, null); return ConstLike(k) || SubqLike(k); })) {
                        // Value sets are emitted raw (no formula processing), so constants/subqueries in the list become an OR chain.
                        res.Clear();
                        foreach (var v in values) {
                            var c2 = NewCrit(ctype); var L2 = Classify(leaf["operand"], row); EncodeLeft(c2, L2, row); c2["compOp"] = "="; c2["neg"] = n2;
                            EncodeRight(c2, Classify(v, row), row, LeftTypeOf(L2)); if (res.Count > 0) c2["andOr"] = n2 ? "AND" : "OR"; res.Add(c2);
                            CompanyLiteral(L2, v);
                        }
                        if (res.Count > 1) WrapParens(res);
                        Repair("An IN list holding BAQ constants or subqueries became an OR chain (value sets are emitted raw).");
                        return res;
                    }
                    EncodeLeft(crit, L, row); crit["compOp"] = "IN"; crit["neg"] = n2;
                    critList[crit] = values; critListRaw[crit] = values.Select(v => Print(v, "formula", row)).ToList();
                    var lt = LeftTypeOf(L); if (lt != null) critLeftT[crit] = lt;
                    foreach (var v in values) if (K(v) == "param") ParamContext(S(v["name"]), lt);
                    return res;
                }
                case "exists": {
                    var head = subqueryHead((JObject)leaf["query"], "exists", row, null);
                    crit["compOp"] = "EXISTS"; crit["neg"] = neg ^ B(leaf["not"]); crit["rValue"] = S(head["id"]); crit["toFieldName"] = S(fieldsOf[head][0]["alias"]); return res;
                }
                case "quantified": {
                    var L = Classify(leaf["left"], row); EncodeLeft(crit, L, row);
                    var head = subqueryHead((JObject)leaf["query"], "in", row, null);
                    crit["compOp"] = compOps[S(leaf["op"])]; crit["neg"] = neg; crit["rValue"] = S(head["id"]);
                    crit["toTableId"] = S(leaf["quantifier"]) == "all" ? "ALL" : "ANY"; crit["toFieldName"] = S(fieldsOf[head][0]["alias"]);
                    return res;
                }
                case "sqlText": {
                    var m = System.Text.RegularExpressions.Regex.Match(S(leaf["text"]) ?? "", @"^CONTAINS\(\{0\}, '((?:[^']|'')*)'\)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    var refs = leaf["refs"] as JArray;
                    if (m.Success && refs != null && refs.Count == 1 && S(refs[0]["name"]) != null) {
                        var L = Classify(new JObject { ["kind"] = "column", ["source"] = S(refs[0]["source"]), ["name"] = S(refs[0]["name"]) }, row);
                        if (KindOf(L) != "col") throw Fail("R-FULLTEXT", "CONTAINS in a BAQ needs a plain column.");
                        EncodeLeft(crit, L, row); crit["compOp"] = "contains"; crit["isConst"] = true; crit["dataType"] = "nvarchar"; crit["rValue"] = m.Groups[1].Value.Replace("''", "'"); crit["neg"] = neg; return res;
                    }
                    if (S(leaf["text"]).StartsWith("CONTAINS(", StringComparison.OrdinalIgnoreCase)) throw Fail("R-FULLTEXT", "CONTAINS in a BAQ needs one column and a constant search text.");
                    // Any other condition kept as SQL text: its own text as the left side, compared with 1 = 1 semantics.
                    crit["tableId"] = ""; crit["fieldName"] = "CASE WHEN " + Print(leaf, "raw", row) + " THEN 1 ELSE 0 END"; crit["compOp"] = "="; crit["rValue"] = "1"; crit["neg"] = neg;
                    return res;
                }
                case "literal":
                    if (S(leaf["type"]) == "bool") { crit["tableId"] = ""; crit["fieldName"] = "1"; crit["compOp"] = "="; crit["rValue"] = B(leaf["value"]) ? "1" : "0"; crit["neg"] = neg; return res; }
                    break;
            }
            throw Fail("R-UNSUPPORTED", "This kind of condition (" + K(leaf) + ") isn't supported in a BAQ.");
        }
        List<JObject> CriteriaFrom(JToken expr, JObject row, int ctype) {
            var flags = new JObject { ["negGroup"] = false, ["deMorgan"] = false };
            var items = Flatten(expr, false, flags, 1); var res = new List<JObject>();
            if (K(expr) == "not" && IsCompound(expr) && items.Count > 1) WrapParens(items);   // NOT (…) keeps its group
            if (B(flags["deMorgan"])) Repair("NOT over a group of conditions was pushed down (De Morgan) so every condition keeps its meaning.");
            foreach (var it in items) {
                var crits = ConvertLeaf(itemLeaf[it], B(it["neg"]), row, ctype);
                crits[0]["andOr"] = S(it["andOr"]); crits[0]["leftP"] = S(it["leftP"]) + S(crits[0]["leftP"]); crits[crits.Count - 1]["rightP"] = S(crits[crits.Count - 1]["rightP"]) + S(it["rightP"]);
                res.AddRange(crits);
            }
            if (res.Count > 0) res[0]["andOr"] = "";
            return res;
        }

        // ---------------------------------------------------------------- subquery groups, SELECT bodies, FROM, ON
        Func<JObject, JObject, JObject, JArray, Action<JObject>, JObject> processGroup = null;   // (query, cfg, owner, columnList, onHead) -> head
        var cteHeadByName = new Dictionary<string, JObject>(ci); var companyKeyed = new SortedSet<string>(ci);
        subqueryHead = (query, kind, owner, baseName) => {
            var cfg = new JObject { ["type"] = "InnerSubQuery", ["name"] = baseName, ["auto"] = baseName == null, ["mode"] = kind };
            var head = processGroup(query, cfg, owner, null, null);
            queryHead[query] = head; return head;
        };
        subqueryRef = (query, kind, owner) => "{\u0001" + ((int)subqueryHead(query, kind == "quantified" ? "in" : kind, owner, null)["key"]).ToString(inv) + "}";
        List<JObject> ReferencedSources(JToken e) {
            var res = new List<JObject>();
            foreach (var c in Descendants(e).Where(o => K(o) == "column")) { var r = Resolve(c); if (r.src != null && !res.Contains(r.src)) res.Add(r.src); }
            return res;
        }
        JObject PlainCol(JToken e) { return K(e) == "column" ? Resolve(e).src : null; }
        string HintOptions(JToken hints) {
            var keep = new List<string>();
            foreach (var h in ((hints as JArray) ?? new JArray()).Select(x => S(x) ?? "")) {
                var up = h.ToUpperInvariant().Trim();
                if (up.StartsWith("INDEX", StringComparison.Ordinal) || up.StartsWith("FORCESEEK", StringComparison.Ordinal) || up.StartsWith("FORCESCAN", StringComparison.Ordinal)) {
                    if (strict) throw Fail("R-HINT", "Index hints aren't supported in a BAQ (" + h + ").");
                    Warn("W-HINT", "Index hint " + h + " was dropped (index names differ between environments)."); continue;
                }
                keep.Add(up);
            }
            if (keep.Count > 0) Repair("Table hint " + string.Join(", ", keep) + " kept as the table's Options.");
            return string.Join(", ", keep);
        }
        // A FROM item -> source (DB table, CTE reference, derived table)
        JObject CreateSource(JObject tr, JObject row) {
            switch (K(tr)) {
                case "table": {
                    var rows = ((lookup("tables", new JObject { ["schema"] = S(tr["schema"]), ["name"] = S(tr["name"]) }) as JArray) ?? new JArray()).OfType<JObject>().ToList();
                    var hit = rows.FirstOrDefault(r => ci.Equals(S(r["schema"]), S(tr["schema"])));
                    if (hit == null) throw Fail("R-UNKNOWNTABLE", "Table " + S(tr["schema"]) + "." + S(tr["name"]) + " doesn't exist.");
                    if (hit["registered"] != null && hit["registered"].Type == JTokenType.Boolean && !(bool)hit["registered"]) throw Fail("R-UNREGISTERED", "Table " + S(hit["schema"]) + "." + S(hit["table"]) + " isn't registered in the data dictionary, so a BAQ can't read it (custom views and synonyms aren't available to BAQs).");
                    if (B(hit["special"])) throw Fail("R-SPECIAL", "Table " + S(hit["schema"]) + "." + S(hit["table"]) + " is a special system table that BAQs can't read.");
                    var cols = ((lookup("columns", new JObject { ["schema"] = S(hit["schema"]), ["table"] = S(hit["table"]) }) as JArray) ?? new JArray()).OfType<JObject>()
                        .Select((c, i) => Tuple.Create(c, i)).OrderBy(t => (int?)t.Item1["seq"] ?? t.Item2).Select(t => t.Item1).ToList();
                    if (cols.Count == 0) throw Fail("R-UNKNOWNTABLE", "Table " + S(hit["schema"]) + "." + S(hit["table"]) + " has no readable columns.");
                    var src = new JObject { ["kind"] = "DB", ["tableId"] = S(tr["alias"]), ["schema"] = S(hit["schema"]), ["table"] = S(hit["table"]), ["dataTableId"] = S(hit["dataTableId"]) ?? S(hit["table"]),
                        ["hasCompany"] = cols.Any(c => ci.Equals(S(c["name"]), "Company")), ["options"] = HintOptions(tr["annotations"]?["sql"]?["hints"]) };
                    srcCols[src] = cols; srcById[S(src["tableId"])] = src;
                    if (B(hit["companyKeyed"])) companyKeyed.Add(S(hit["schema"]) + "." + S(hit["table"]));
                    return src;
                }
                case "cte": {
                    JObject cteHead;
                    if (!cteHeadByName.TryGetValue(S(tr["name"]), out cteHead)) throw Fail("R-UNKNOWNTABLE", "CTE " + S(tr["name"]) + " isn't defined before it's used.");
                    if (tr["annotations"]?["sql"]?["hints"] is JArray ch && ch.Count > 0) Warn("W-HINT", "Hints on a CTE reference (" + S(tr["alias"]) + ") were dropped.");
                    var cs = new JObject { ["kind"] = "SQ", ["tableId"] = S(tr["alias"]), ["schema"] = "", ["table"] = S(cteHead["id"]), ["sqKey"] = (int)cteHead["key"], ["hasCompany"] = false, ["options"] = "" };
                    srcHead[cs] = cteHead; srcById[S(cs["tableId"])] = cs; return cs;
                }
                case "derived": {
                    var name = originalOf.ContainsKey(S(tr["alias"])) ? originalOf[S(tr["alias"])] : S(tr["alias"]);
                    var head = processGroup((JObject)tr["query"], new JObject { ["type"] = "InnerSubQuery", ["name"] = name, ["auto"] = false, ["mode"] = "normal" }, row, tr["columns"] as JArray, null);
                    var ds = new JObject { ["kind"] = "SQ", ["tableId"] = S(tr["alias"]), ["schema"] = "", ["table"] = S(head["id"]), ["sqKey"] = (int)head["key"], ["hasCompany"] = false, ["options"] = "" };
                    srcHead[ds] = head; srcById[S(ds["tableId"])] = ds; return ds;
                }
            }
            throw Fail("R-TVF", "This kind of FROM item (" + K(tr) + ") can't be in a BAQ.");
        }
        // A relation-field side as formula text; "plain" when it is a plain column of the given table.
        (string text, bool isExpr) RelSide(JToken e, JObject want, JObject row) {
            var src = PlainCol(e);
            if (src != null && src == want) { var r = Resolve(e); return (ColNameOf(r.src, r.col), false); }
            return (Print(e, "formula", row), true);
        }
        var simpleOps = new HashSet<string> { "=", "<>", "<", "<=", ">", ">=" };
        // Relation + relation fields (+ table criteria of the child) for one qualified join
        // outerAfter: a RIGHT or FULL join follows this one in the same FROM. It keeps rows this join's ON never saw, so a
        // condition moved from this ON to WHERE would remove them.
        void ProcessOn(JToken on, JObject child, List<JObject> earlier, string jt, JObject row, bool outerAfter) {
            var flags = new JObject { ["negGroup"] = false, ["deMorgan"] = false };
            var items = Flatten(on, false, flags, 1);
            bool pureAnd = !B(flags["negGroup"]) && items.All(i => S(i["andOr"]) != "OR");
            var moved = items.Where(i => HasSubq(itemLeaf[i])).ToList();
            if (moved.Count > 0) {
                if (jt != "Inner" || !pureAnd) throw Fail("R-ONSUBQUERY", "A subquery or EXISTS in the ON of an outer join (or inside OR) can't be represented in a BAQ; move it to WHERE or into a derived table.");
                if (outerAfter) throw Fail("R-ONSUBQUERY", "A subquery or EXISTS in an INNER JOIN's ON can't move to WHERE when a RIGHT or FULL join follows (WHERE would drop the rows that join keeps); put the inner join in a derived table.");
                foreach (var mv in moved) pendingMoves[row].Add((itemLeaf[mv], B(mv["neg"])));
                items = items.Except(moved).ToList();
                Repair("Moved a subquery condition from an INNER JOIN's ON to WHERE (same result).");
            }
            var refs = items.ToDictionary(i => i, i => ReferencedSources(itemLeaf[i]));
            bool IsPair(JToken leaf, JObject a, JObject b) { return K(leaf) == "compare" && compOps.ContainsKey(S(leaf["op"]) ?? "") && ((PlainCol(leaf["left"]) == a && PlainCol(leaf["right"]) == b) || (PlainCol(leaf["left"]) == b && PlainCol(leaf["right"]) == a)); }
            int EqCount(JObject cand) { return items.Count(i => K(itemLeaf[i]) == "compare" && S(itemLeaf[i]["op"]) == "eq" && !B(i["neg"]) && IsPair(itemLeaf[i], cand, child)); }
            var cands = earlier.Where(src => items.Any(i => refs[i].Contains(src))).ToList();
            var parent = cands.Count == 0 ? earlier[earlier.Count - 1] : cands.OrderByDescending(EqCount).ThenByDescending(src => earlier.IndexOf(src)).First();
            var rel = new JObject { ["parent"] = S(parent["tableId"]), ["child"] = S(child["tableId"]), ["joinType"] = jt }; var rfs = new List<JObject>(); relFields[rel] = rfs; relsOf[row].Add(rel);
            JObject RelField(JObject it, bool orient) {
                var leaf = itemLeaf[it]; var rf = new JObject { ["seq"] = 0, ["parentField"] = "", ["parentIsExpr"] = false, ["childField"] = "", ["childIsExpr"] = false, ["compOp"] = "", ["andOr"] = "", ["neg"] = B(it["neg"]), ["leftP"] = "", ["rightP"] = "" };
                JToken left = null; string childText = null; string op;
                switch (K(leaf)) {
                    case "compare": {
                        if (S(leaf["op"]) == "isDistinctFrom" || S(leaf["op"]) == "isNotDistinctFrom") {
                            op = "IS DISTINCT FROM"; left = leaf["left"]; var right = leaf["right"]; rf["neg"] = B(rf["neg"]) ^ (S(leaf["op"]) == "isNotDistinctFrom");
                            if (orient && PlainCol(left) == child && PlainCol(right) != child) { var t = left; left = right; right = t; }
                            var cs = RelSide(right, child, row); rf["childField"] = cs.text; rf["childIsExpr"] = cs.isExpr;
                            break;
                        }
                        op = compOps[S(leaf["op"])]; left = leaf["left"]; var r2 = leaf["right"];
                        var lsrc = PlainCol(left); var rsrc = PlainCol(r2);
                        bool pair = (lsrc == parent && rsrc == child) || (lsrc == child && rsrc == parent);
                        if ((pair || orient) && lsrc == child && rsrc != child) { var t = left; left = r2; r2 = t; op = Mirror(op); }
                        var cs2 = RelSide(r2, child, row); rf["childField"] = cs2.text; rf["childIsExpr"] = cs2.isExpr;
                        break;
                    }
                    case "isNull": op = "IS"; left = leaf["operand"]; childText = "NULL"; rf["neg"] = B(rf["neg"]) ^ B(leaf["not"]); break;
                    case "in":
                        if (leaf["query"] != null) throw Fail("R-ONSUBQUERY", "A subquery in a join condition can't be represented in a BAQ.");
                        op = "IN"; left = leaf["operand"]; childText = "(" + string.Join(", ", ((JArray)leaf["list"]).Select(v => Print(v, "formula", row))) + ")"; rf["neg"] = B(rf["neg"]) ^ B(leaf["not"]); break;
                    case "like": op = "LIKE"; left = leaf["operand"]; childText = Print(leaf["pattern"], "formula", row) + (leaf["escape"] != null ? " ESCAPE " + Print(leaf["escape"], "formula", row) : ""); rf["neg"] = B(rf["neg"]) ^ B(leaf["not"]); break;
                    case "between": op = "BETWEEN"; left = leaf["operand"]; childText = Print(leaf["low"], "formula", row) + " AND " + Print(leaf["high"], "formula", row); rf["neg"] = B(rf["neg"]) ^ B(leaf["not"]); break;
                    default: throw Fail("R-UNSUPPORTED", "This kind of join condition (" + K(leaf) + ") isn't supported in a BAQ.");
                }
                var ps = RelSide(left, parent, row); rf["parentField"] = ps.text; rf["parentIsExpr"] = ps.isExpr;
                if (childText != null) { rf["childField"] = childText; rf["childIsExpr"] = true; }
                rf["compOp"] = op; return rf;
            }
            // Is the item a condition on the child alone (child column vs constants/parameters)? Then it is a table criterion.
            bool ChildOnly(JObject it) {
                var leaf = itemLeaf[it]; var rs = refs[it];
                if (rs.Count != 1 || rs[0] != child || ReferencedSources(leaf).Any(x => !tablesOf[row].Contains(x))) return false;
                switch (K(leaf)) {
                    case "compare": { var a = PlainCol(leaf["left"]); var b = PlainCol(leaf["right"]); return (a == child) != (b == child); }
                    case "isNull": return PlainCol(leaf["operand"]) == child;
                    case "like": return PlainCol(leaf["operand"]) == child;
                    case "in": return leaf["query"] == null && PlainCol(leaf["operand"]) == child;
                    case "between": return PlainCol(leaf["operand"]) == child;
                }
                return false;
            }
            if (pureAnd) {
                bool firstJ = !critOf[row].Any(c => (int)c["criteriaType"] == 2 && S(c["tableId"]) == S(child["tableId"]));
                foreach (var it in items) {
                    var leaf = itemLeaf[it];
                    bool pairItem = K(leaf) == "compare" && compOps.ContainsKey(S(leaf["op"]) ?? "") && simpleOps.Contains(compOps[S(leaf["op"])]) && IsPair(leaf, parent, child);
                    if (!pairItem && ChildOnly(it)) {
                        var crits = ConvertLeaf(leaf, B(it["neg"]), row, 2);
                        crits[0]["andOr"] = firstJ ? "" : "AND"; firstJ = false;
                        foreach (var c in crits) c["_jTable"] = S(child["tableId"]);
                        critOf[row].AddRange(crits); continue;
                    }
                    var rf = RelField(it, true); rf["andOr"] = rfs.Count == 0 ? "" : "AND"; rfs.Add(rf);
                }
            } else {
                foreach (var it in items) { var rf = RelField(it, false); rf["andOr"] = rfs.Count == 0 ? "" : S(it["andOr"]); rf["leftP"] = S(it["leftP"]); rf["rightP"] = S(it["rightP"]); rfs.Add(rf); }
            }
            for (int i = 0; i < rfs.Count; i++) rfs[i]["seq"] = i + 1;
            // W-XCOMPANY only for a key join (a column pair) without Company; ON 1 = 1 is a deliberate cross join
            if (S(parent["kind"]) == "DB" && S(child["kind"]) == "DB" && B(parent["hasCompany"]) && B(child["hasCompany"]) && rfs.Any(rf => !B(rf["parentIsExpr"]) && !B(rf["childIsExpr"]))
                && !rfs.Any(rf => !B(rf["parentIsExpr"]) && !B(rf["childIsExpr"]) && ci.Equals(S(rf["parentField"]), "Company") && ci.Equals(S(rf["childField"]), "Company") && S(rf["compOp"]) == "=" && !B(rf["neg"])))
                Warn("W-XCOMPANY", "The join " + S(parent["tableId"]) + " → " + S(child["tableId"]) + " has no Company = Company key. SQL pairs rows across companies; the BAQ filters both tables to the current company.");
        }
        void ProcessFrom(JObject from, JObject row) {
            var items = new List<(JObject src, string jt, JToken on)>();
            var groups = new List<(int start, int end, List<JToken> conds)>();   // right-nested all-INNER join groups to flatten
            string JoinType(string t) { return t == "inner" ? "Inner" : t == "left" ? "LeftOuter" : t == "right" ? "RightOuter" : t == "full" ? "FullOuter" : "cross"; }
            bool AllInner(JObject t) { return K(t) != "join" || (S(t["type"]) == "inner" || S(t["type"]) == "cross") && AllInner((JObject)t["left"]) && AllInner((JObject)t["right"]); }
            void Add(JObject t, string jt, JToken on, int d) {
                tpCore.deeper(d);
                if (K(t) == "join" && jt != "" && jt != "cross" && on != null) {
                    // right-nested / parenthesized join as the right side of a qualified join
                    if (jt != "Inner" || !AllInner(t)) throw Fail("R-JOINPAREN", "Parenthesized (or right-nested) joins that involve an outer join can't be represented in a BAQ; turn the inner join into a derived table.");
                    int start = items.Count; var conds = new List<JToken> { on };
                    void Inner(JObject x, int dd) {
                        tpCore.deeper(dd);
                        if (K(x) == "join") { Inner((JObject)x["left"], dd + 1); Inner((JObject)x["right"], dd + 1); if (x["on"] != null) conds.Add(x["on"]); JoinHint(x); return; }
                        items.Add((x, "Inner", null));
                    }
                    Inner(t, d + 1);
                    groups.Add((start, items.Count, conds));
                    Repair("Flattened parenthesized INNER joins (same result).");
                    return;
                }
                if (K(t) == "join") {
                    Add((JObject)t["left"], jt, on, d + 1);
                    JoinHint(t);
                    Add((JObject)t["right"], JoinType(S(t["type"])), t["on"], d + 1); return;
                }
                items.Add((t, jt, on));
            }
            void JoinHint(JObject j) {
                var h = S(j["annotations"]?["sql"]?["joinHint"]);
                if (h == null) return;
                if (strict) throw Fail("R-HINT", "Join hints (" + h.ToUpperInvariant() + ") aren't supported in a BAQ.");
                Warn("W-HINT", h.ToUpperInvariant() + " join hint dropped (BAQs don't carry join hints).");
            }
            Add(from, "", null, 1);
            var sources = new List<JObject>();
            foreach (var it in items) { var src = CreateSource(it.src, row); sources.Add(src); tablesOf[row].Add(src); }
            var ons = items.Select(x => x.on).ToList(); var types = items.Select(x => x.jt).ToList();
            foreach (var g in groups) {
                var assigned = new Dictionary<int, List<JToken>>();
                foreach (var cond in g.conds) {
                    var rs = ReferencedSources(cond); int at = g.start;
                    for (int i = g.start; i < g.end; i++) if (rs.Contains(sources[i])) at = i;
                    if (!assigned.ContainsKey(at)) assigned[at] = new List<JToken>(); assigned[at].Add(cond);
                }
                for (int i = g.start; i < g.end; i++) {
                    if (!assigned.ContainsKey(i)) { types[i] = "cross"; ons[i] = null; continue; }
                    types[i] = "Inner"; ons[i] = tpCore.junction(assigned[i].Select(x => x.DeepClone()), "and");
                }
            }
            for (int i = 1; i < sources.Count; i++)
                if (types[i] != "cross" && types[i] != "" && ons[i] != null) ProcessOn(ons[i], sources[i], sources.Take(i).ToList(), types[i], row, types.Skip(i + 1).Any(t => t == "RightOuter" || t == "FullOuter"));
        }
        void AssignAliases(JObject row, JArray colList, List<string> headAliases, bool resultNames, string mode) {
            var fs = fieldsOf[row];
            if (headAliases != null) {
                if (headAliases.Count != fs.Count) throw Fail("R-UNIONCOLS", "All SELECTs joined by UNION/EXCEPT/INTERSECT need the same number of columns (" + headAliases.Count.ToString(inv) + " and " + fs.Count.ToString(inv) + ").");
                int renamed = 0;
                for (int i = 0; i < fs.Count; i++) { var own = S(fs[i]["_explicit"]) ?? S(fs[i]["_bare"]); if (own == null || !ci.Equals(own, headAliases[i])) renamed++; fs[i]["alias"] = headAliases[i]; }
                if (renamed > 0) Repair("Gave UNION branch columns the first SELECT's names (the BAQ engine lines branches up by name, SQL by position).");
                return;
            }
            bool listed = colList != null && colList.Count > 0;
            if (listed && colList.Count != fs.Count) throw Fail("R-COLLIST", "The column list names " + colList.Count.ToString(inv) + " columns but the SELECT returns " + fs.Count.ToString(inv) + ".");
            var used = new HashSet<string>(ci); bool changed = false; var unnamed = new List<int>();
            for (int i = 0; i < fs.Count; i++) {
                var f = fs[i]; string a, kind;
                if (listed) { a = (string)colList[i]; kind = "list"; }
                else if (S(f["_explicit"]) != null) { a = S(f["_explicit"]); kind = "explicit"; }
                else if (S(f["_bare"]) != null) { a = !likeSql && resultNames ? S(f["_bareTable"]) + "_" + S(f["_bare"]) : S(f["_bare"]); kind = "bare"; }
                else { a = "Field" + ((int)f["_pos"]).ToString(inv); kind = "expr"; unnamed.Add((int)f["_pos"]); }
                var orig = a;
                if (!IsIdent(a) || a.Length > 64) a = Sanitize(a);
                if (used.Contains(a)) {
                    var bse = kind == "bare" ? Sanitize(S(f["_bareTable"]) + "_" + S(f["_bare"])) : a; a = bse; int k = 2;
                    while (used.Contains(a)) a = bse + "_" + k++.ToString(inv);
                }
                if (a != orig && kind != "expr") { if (resultNames) changed = true; else Repair("Column name " + orig + " → " + a + " (BAQ column names must be unique identifiers)."); }
                used.Add(a); f["alias"] = a; if (kind != "expr") f["_outName"] = orig;
            }
            if (changed) Warn("W-ALIASCHANGED", "Some result columns got different names than in SQL (duplicates or characters a BAQ column name can't hold): " + string.Join(", ", fs.Where(f => S(f["_explicit"]) != null || S(f["_bare"]) != null).Where(f => S(f["alias"]) != (S(f["_explicit"]) ?? S(f["_bare"]))).Select(f => (S(f["_explicit"]) ?? S(f["_bare"])) + " → " + S(f["alias"]))) + ".");
            if (unnamed.Count > 0 && resultNames && mode == "normal") Warn("W-UNNAMED", "Column " + string.Join(", ", unnamed) + " has no name; the BAQ calls it " + string.Join(", ", unnamed.Select(u => "Field" + u.ToString(inv))) + (branchesOf[headOf[row]].Count > 0 ? ". Name it in the first SELECT (… AS Name)." : "."));
        }
        string OffsetText(JToken e, JObject row) {
            var v = Fold(e);
            if (v != null && v >= 0 && v == Math.Floor(v.Value)) return v.Value.ToString("0", inv);
            if (K(e) == "param") { var t = Print(e, "formula", row); ParamContext(S(e["name"]), () => new[] { "int", "->>,>>>,>>9" }); return t; }
            throw Fail("R-OFFSETEXPR", "OFFSET / FETCH in a BAQ takes a number or a single @parameter.");
        }
        string ExprKey(JToken e) {
            JToken Strip(JToken t) {
                if (t is JObject o) return new JObject(o.Properties().Where(p => p.Name != "span" && p.Name != "type" && p.Name != "sqlType" && p.Name != "nullable" && p.Name != "annotations").Select(p => new JProperty(p.Name, Strip(p.Value))));
                if (t is JArray a) return new JArray(a.Select(Strip));
                return t.DeepClone();
            }
            return Strip(e).ToString(Newtonsoft.Json.Formatting.None);
        }
        void ProcessOrderBy(JArray ob, JObject row, bool setOp, List<JToken> itemExprs) {
            var fs = fieldsOf[row];
            foreach (var el in ob.OfType<JObject>()) {
                var ex = el["expr"]; bool asc = !B(el["desc"]);
                JObject target = null; string tid = null, fname = null;
                // ORDER BY an output column: by the item it names (the reader resolves names and ordinals to the item's expression).
                if (K(ex) == "column" && S(ex["source"]) == null) target = fs.FirstOrDefault(f => ci.Equals(S(f["alias"]), S(ex["name"])) || ci.Equals(S(f["_outName"]), S(ex["name"])));
                if (target == null && itemExprs != null) { var k = ExprKey(ex); var idx = itemExprs.FindIndex(x => x != null && ExprKey(x) == k); if (idx >= 0 && idx < fs.Count && K(ex) != "column") target = fs[idx]; }
                if (target == null && K(ex) == "column" && S(ex["source"]) != null) {
                    var r = Resolve(ex);
                    if (r.src != null && tablesOf[row].Contains(r.src)) {
                        tid = S(r.src["tableId"]); fname = ColNameOf(r.src, r.col);
                        var sel = fs.FirstOrDefault(f => !B(f["calculated"]) && ci.Equals(S(f["tableId"]), tid) && ci.Equals(S(f["fieldName"]), fname));
                        if (sel == null && setOp) throw Fail("R-SORTEXPR", "ORDER BY on a UNION/EXCEPT/INTERSECT can only use output columns.");
                    }
                }
                if (target == null && tid == null) {
                    var t = HasSubq(ex) ? null : NormExpr(Print(ex, "dry", row));
                    target = t == null ? null : fs.FirstOrDefault(f => B(f["calculated"]) && NormExpr(S(f["formula"])) == t);
                    if (target == null) {
                        if (setOp) throw Fail("R-SORTEXPR", "ORDER BY on a UNION/EXCEPT/INTERSECT can only use output columns (name or position).");
                        var shown = Print(ex, "dry", row);
                        if (strict) throw Fail("R-SORTEXPR", "ORDER BY " + shown + " isn't in the SELECT list; add it there.");
                        int n = 1; while (fs.Any(f => ci.Equals(S(f["alias"]), "SortKey" + n.ToString(inv)))) n++;
                        target = CalcField(row, Print(ex, "formula", row)); target["alias"] = "SortKey" + n.ToString(inv); target["_sqlName"] = ""; fExpr[target] = ex;
                        Warn("W-SORTCOL", "ORDER BY " + shown + " isn't a selected column, so the BAQ adds SortKey" + n.ToString(inv) + " to sort on.");
                    }
                }
                if (target != null) { if (B(target["calculated"])) { tid = "Calculated"; fname = null; } else { tid = S(target["tableId"]); fname = S(target["fieldName"]); } }
                var dupSort = sortOf[row].FirstOrDefault(s => target != null && B(target["calculated"]) ? sortCalc.ContainsKey(s) && sortCalc[s] == target : !sortCalc.ContainsKey(s) && ci.Equals(S(s["tableId"]), tid) && ci.Equals(S(s["fieldName"]), fname));
                if (dupSort != null) { Repair("Removed a duplicate ORDER BY key."); continue; }
                var so = new JObject { ["seq"] = sortOf[row].Count + 1, ["tableId"] = tid, ["fieldName"] = fname ?? "", ["asc"] = asc };
                if (target != null && B(target["calculated"])) sortCalc[so] = target;
                sortOf[row].Add(so);
            }
        }
        void ProcessSpec(JObject spec, JObject row, string mode, JArray colList, List<string> headAliases, JArray extraOrder, JObject extraOffset) {
            var head = headOf[row]; bool resultNames = B(head["result"]);
            if (spec["from"] != null) ProcessFrom((JObject)spec["from"], row);
            var itemExprs = new List<JToken>();
            if (mode == "exists") {
                var f1 = CalcField(row, "1"); f1["_explicit"] = "Field1"; f1["_pos"] = 1; f1["_fixedType"] = "int"; f1["_sqlName"] = "";
                var its = (JArray)spec["items"];
                if (!(its.Count == 1 && K(its[0]["expr"]) == "literal" && S(its[0]["expr"]["type"]) == "int")) Repair("EXISTS (…) select list normalized to 1 (it doesn't change the result).");
            }
            else {
                int pos = 0;
                // SysRevID is a rowversion, which a BAQ can't return: the result leaves it out, as SELECT * in BAQ Designer does.
                bool sysRevOk = !resultNames || headAliases != null || branchesOf[head].Count > 0 || colList != null;
                foreach (var it in ((JArray)spec["items"]).OfType<JObject>()) {
                    if (!sysRevOk && K(it["expr"]) == "column" && ci.Equals(S(it["expr"]["name"]), "SysRevID") && (S(it["name"]) == null || ci.Equals(S(it["name"]), "SysRevID"))) {
                        var sr = Resolve(it["expr"]);
                        if (sr.src != null && S(sr.src["kind"]) == "DB") { Warn("W-SYSREVID", "SysRevID was left out (a rowversion a BAQ can't return)."); continue; }
                    }
                    pos++;
                    var e = it["expr"]; string explicitName = S(it["name"]); JObject fld; string bare = null, bareTable = null;
                    itemExprs.Add(e);
                    if (K(e) == "column" && Resolve(e).src != null) {
                        var r = Resolve(e); var src = r.src; var cname = ColNameOf(src, r.col);
                        // A bare column keeps its column name; an alias that's the same name is the same.
                        if (explicitName == null || ci.Equals(explicitName, S(e["name"]))) { bare = explicitName ?? S(e["name"]); bareTable = S(src["tableId"]); explicitName = null; }
                        var dup = fieldsOf[row].FirstOrDefault(x => !B(x["calculated"]) && ci.Equals(S(x["tableId"]), S(src["tableId"])) && ci.Equals(S(x["fieldName"]), cname));
                        if (!tablesOf[row].Contains(src)) { fld = CalcField(row, ColText(S(src["tableId"]), cname, "formula")); fExpr[fld] = e; }
                        else if (dup != null) { fld = CalcField(row, ColText(S(src["tableId"]), cname, "formula")); fDupOf[fld] = dup; }
                        else fld = RegularField(row, src, r.col);
                    }
                    else if (K(e) == "subquery") {
                        var sqHead = subqueryHead((JObject)e["query"], "scalar", row, explicitName != null ? Sanitize(explicitName) + "Subquery" : null);
                        fld = CalcField(row, "{\u0001" + ((int)sqHead["key"]).ToString(inv) + "}"); fExpr[fld] = e;
                    }
                    else { fld = CalcField(row, Print(e, "formula", row)); fExpr[fld] = e; }
                    fld["_explicit"] = explicitName; fld["_bare"] = bare; fld["_bareTable"] = bareTable; fld["_pos"] = pos; fld["_sqlName"] = explicitName ?? bare ?? "";
                }
            }
            AssignAliases(row, colList, headAliases, resultNames && headAliases == null, mode);
            // GROUP BY
            if (spec["groupBy"] is JArray gb)
                foreach (var e in gb) {
                    if (K(e) == "column") {
                        var r = Resolve(e);
                        if (r.src != null && tablesOf[row].Contains(r.src)) {
                            var f = fieldsOf[row].FirstOrDefault(x => !B(x["calculated"]) && ci.Equals(S(x["tableId"]), S(r.src["tableId"])) && ci.Equals(S(x["fieldName"]), ColNameOf(r.src, r.col)));
                            if (f != null) { f["groupBy"] = true; continue; }
                        }
                    } else if (!HasSubq(e)) {
                        var t = NormExpr(Print(e, "dry", row));
                        var f = fieldsOf[row].FirstOrDefault(x => B(x["calculated"]) && NormExpr(S(x["formula"])) == t);
                        if (f != null) { f["groupBy"] = true; continue; }
                    }
                    groupOf[row].Add(new JObject { ["seq"] = groupOf[row].Count + 1, ["expression"] = Print(e, "formula", row) });
                }
            // WHERE (+ subquery conditions moved out of INNER JOIN ON), HAVING
            var whereItems = spec["where"] != null ? CriteriaFrom(spec["where"], row, 0) : new List<JObject>();
            if (pendingMoves[row].Count > 0) {
                if (whereItems.Any(c => S(c["andOr"]) == "OR")) WrapParens(whereItems);
                foreach (var mv in pendingMoves[row]) {
                    var crits = ConvertLeaf(mv.leaf, mv.neg, row, 0);
                    crits[0]["andOr"] = whereItems.Count == 0 ? "" : "AND"; whereItems.AddRange(crits);
                }
            }
            critOf[row].AddRange(whereItems);
            if (spec["having"] != null) critOf[row].AddRange(CriteriaFrom(spec["having"], row, 1));
            // DISTINCT / TOP / OFFSET
            bool distinct = B(spec["distinct"]), hasTop = false;
            if (spec["top"] is JObject top) {
                var tv = Fold(top["count"]);
                if (tv != null && tv >= 0 && (B(top["percent"]) || tv == Math.Floor(tv.Value))) {
                    row["top"] = tv.Value; row["topPercent"] = B(top["percent"]); row["topTies"] = B(top["withTies"]); hasTop = true;
                    if (K(top["count"]) != "literal") Repair("TOP (" + Print(top["count"], "dry", row) + ") written as TOP " + tv.Value.ToString(inv) + ".");
                } else {
                    // Refused, strict or not: dropping the TOP would return every row, which isn't the query.
                    throw Fail("R-TOPEXPR", "TOP needs a number in a BAQ; TOP " + Print(top["count"], "dry", row) + " can't be said there, and without it the BAQ would return every row.");
                }
            }
            if (hasTop && distinct) Repair("DISTINCT and TOP kept together (DistinctTop).");
            row["clause"] = hasTop && distinct ? "DistinctTop" : hasTop ? "Top" : distinct ? "Distinct" : "All";
            var offsetOf = spec["offset"] != null ? spec : extraOffset;
            if (offsetOf != null && offsetOf["offset"] != null) { row["offset"] = OffsetText(offsetOf["offset"], row); row["fetch"] = offsetOf["fetch"] == null ? "" : OffsetText(offsetOf["fetch"], row); }
            var ob = (spec["orderBy"] as JArray) ?? extraOrder;
            if (ob != null && ob.Count > 0) ProcessOrderBy(ob, row, false, itemExprs);
        }
        processGroup = (qe, cfg, owner, colList, onHead) => {
            string headType = S(cfg["type"]), name = S(cfg["name"]), mode = S(cfg["mode"]) ?? "normal";
            var branches = new List<(JObject spec, string type, string lp, string rp)>();
            var opTypes = new List<string>();
            int Prec(JObject q) { return K(q) == "setop" && S(q["op"]) == "intersect" ? 2 : 1; }
            string OpType(JObject q) { return S(q["op"]) == "union" ? (B(q["all"]) ? "UnionAll" : "Union") : S(q["op"]) == "except" ? "Except" : "Intersect"; }
            void Dec(JObject q, string type, string lp, string rp, int d) {
                tpCore.deeper(d);
                if (K(q) == "setop") {
                    var op = OpType(q); opTypes.Add(op);
                    var left = (JObject)q["left"]; var right = (JObject)q["right"];
                    if (K(left) == "setop" && (Prec(left) < Prec(q) || left["orderBy"] != null)) Dec(left, type, lp + "(", ")", d + 1);
                    else Dec(left, type, lp, "", d + 1);
                    // A right branch that's a set operation is bracketed, unless it's the same associative operation.
                    bool same = K(right) == "setop" && OpType(right) == op && (op == "Union" || op == "UnionAll" || op == "Intersect") && right["orderBy"] == null && right["offset"] == null;
                    if (K(right) == "setop" && !same) Dec(right, op, "(", ")" + rp, d + 1);
                    else Dec(right, op, "", rp, d + 1);
                    return;
                }
                branches.Add((q, type, lp, rp));
            }
            Dec(qe, headType, "", "", 1);
            JArray rootOrder = K(qe) == "setop" ? qe["orderBy"] as JArray : null; JObject rootOffset = K(qe) == "setop" && qe["offset"] != null ? qe : null;
            bool noRootOrder = B(cfg["noRootOrder"]);
            // A top-level set operation whose first branch has its own TOP/OFFSET + ORDER BY is wrapped as Main_Set.
            if (headType == "TopLevel" && branches.Count > 1 && (branches[0].spec["top"] != null || branches[0].spec["offset"] != null) && branches[0].spec["orderBy"] is JArray fo && fo.Count > 0) {
                var main = NewRow("TopLevel", name); main["result"] = true;
                var setName = name + "_Set";
                var setHead = processGroup(qe, new JObject { ["type"] = "InnerSubQuery", ["name"] = setName, ["auto"] = false, ["mode"] = "normal", ["noRootOrder"] = true, ["result"] = true }, main, colList, null);
                var tid = NewId(setName);
                var src = new JObject { ["kind"] = "SQ", ["tableId"] = tid, ["schema"] = "", ["table"] = S(setHead["id"]), ["sqKey"] = (int)setHead["key"], ["hasCompany"] = false, ["options"] = "" };
                srcHead[src] = setHead; srcById[tid] = src; tablesOf[main].Add(src);
                foreach (var hf in fieldsOf[setHead]) { var f = RegularField(main, src, hf); f["alias"] = S(hf["alias"]); f["_sqlName"] = S(hf["_sqlName"]); }
                if (rootOrder != null) ProcessOrderBy(rootOrder, main, false, null);
                if (rootOffset != null) { main["offset"] = OffsetText(rootOffset["offset"], main); main["fetch"] = rootOffset["fetch"] == null ? "" : OffsetText(rootOffset["fetch"], main); }
                Repair("Wrapped the top-level set operation as " + setName + " so each branch keeps its own TOP and ORDER BY.");
                return main;
            }
            var head = NewRow(headType, name); head["auto"] = B(cfg["auto"]); head["result"] = headType == "TopLevel" || B(cfg["result"]);
            if (owner != null) childrenOf[owner].Add(head);
            if (onHead != null) onHead(head);
            string specMode = mode == "exists" ? (branches.All(b => !(b.spec["orderBy"] is JArray bo && bo.Count > 0)) && opTypes.All(o => o == "Union" || o == "UnionAll") ? "exists" : "predicate") : mode == "normal" ? "normal" : "predicate";
            List<string> headAliases = null; JObject last = head;
            for (int i = 0; i < branches.Count; i++) {
                var b = branches[i]; JObject r = head;
                if (i > 0) { r = NewRow(b.type, name); headOf[r] = head; branchesOf[head].Add(r); r["auto"] = head["auto"]; }
                r["leftP"] = b.lp; r["rightP"] = b.rp; last = r;
                ProcessSpec(b.spec, r, specMode, i == 0 ? colList : null, headAliases, null, null);
                if (i == 0) headAliases = fieldsOf[head].Select(f => S(f["alias"])).ToList();
            }
            if (branches.Count > 1 && headType == "InnerSubQuery") { head["leftP"] = "(" + S(head["leftP"]); last["rightP"] = S(last["rightP"]) + ")"; }
            if (branches.Count > 1 && !noRootOrder && (rootOrder != null && rootOrder.Count > 0 || rootOffset != null)) {
                if (headType != "TopLevel") throw Fail("R-UNSUPPORTED", "ORDER BY / OFFSET on a UNION inside a CTE or subquery isn't supported; wrap the UNION in a derived table and sort that.");
                if (rootOrder != null && rootOrder.Count > 0) { ProcessOrderBy(rootOrder, head, true, null); Repair("ORDER BY after the UNION kept on the top-level query."); }
                if (rootOffset != null) { head["offset"] = OffsetText(rootOffset["offset"], head); head["fetch"] = rootOffset["fetch"] == null ? "" : OffsetText(rootOffset["fetch"], head); }
            }
            return head;
        };

        // ---------------------------------------------------------------- drive: CTEs in WITH order, then the top-level query
        var cteHeads = new List<JObject>();
        if (model["with"] is JArray withs)
            foreach (var cte in withs.OfType<JObject>()) {
                var cname = S(cte["name"]);
                var ch = processGroup((JObject)cte["query"], new JObject { ["type"] = "CTE", ["name"] = cname, ["auto"] = false, ["mode"] = "normal" }, null, cte["columns"] as JArray, h => cteHeadByName[cname] = h);
                cteHeads.Add(ch);
            }
        var mainHead = processGroup((JObject)model["query"], new JObject { ["type"] = "TopLevel", ["name"] = topName, ["auto"] = false, ["mode"] = "normal" }, null, null, null);
        // A BAQ reads only the current company's rows of a company-keyed table; a query without company scope reads them all.
        if (S(model["scope"]?["company"]) != "current" && companyKeyed.Count > 0)
            Warn("W-BAQCOMPANY", "The query reads every company's rows of " + string.Join(", ", companyKeyed) + "; the BAQ only sees the current company's.");
        // OPTION (...) query hints -> execution setting
        if (model["annotations"]?["sql"]?["option"] is JArray option && option.Count > 0) {
            var hintText = string.Join(", ", option.Select(o => (string)o));
            var settingId = S(lookup("optionHintSetting", new JObject()));
            if (settingId != null) { executeSettings.Add(new JObject { ["id"] = settingId, ["value"] = hintText }); Repair("OPTION (" + hintText + ") kept as the BAQ's query-hint execution setting."); }
            else { if (strict) throw Fail("R-HINT", "OPTION (" + hintText + ") can't be carried by this BAQ."); Warn("W-HINT", "OPTION (" + hintText + ") was dropped."); }
        }

        // ---------------------------------------------------------------- emission order, Seq, subquery names
        var order = new List<JObject>();
        void Emit(JObject h, int d) { tpCore.deeper(d); foreach (var r in new[] { h }.Concat(branchesOf[h])) { order.Add(r); foreach (var c in childrenOf[r]) Emit(c, d + 1); } }
        foreach (var h in cteHeads) Emit(h, 1); Emit(mainHead, 1);
        for (int i = 0; i < order.Count; i++) order[i]["seq"] = i + 1;
        var usedNames = new HashSet<string>(ci);
        foreach (var r in order.Where(x => headOf[x] == x)) {
            var nm = B(r["auto"]) && string.IsNullOrEmpty(S(r["name"])) ? "Subquery" + ((int)r["seq"]).ToString(inv) : S(r["name"]);
            var bse = IsIdent(nm) ? nm : Sanitize(nm); var fin = bse; int k = 2;
            while (usedNames.Contains(fin)) fin = bse + "_" + k++.ToString(inv);
            if (fin != nm) Repair("Subquery name " + nm + " → " + fin + " (subquery names must be unique).");
            usedNames.Add(fin); r["name"] = fin; foreach (var b in branchesOf[r]) b["name"] = fin;
        }
        var ph = new System.Text.RegularExpressions.Regex("\\{\u0001(\\d+)\\}");
        string Unholder(string s) { return s == null ? null : ph.Replace(s, m => "{" + S(keyRow[int.Parse(m.Groups[1].Value, inv)]["name"]) + "}"); }
        foreach (var r in allRows) {
            foreach (var f in fieldsOf[r]) f["formula"] = Unholder(S(f["formula"]));
            foreach (var c in critOf[r]) { c["rValue"] = Unholder(S(c["rValue"])); c["fieldName"] = Unholder(S(c["fieldName"])); }
            foreach (var g in groupOf[r]) g["expression"] = Unholder(S(g["expression"]));
            foreach (var rel in relsOf[r]) foreach (var rf in relFields[rel]) { rf["parentField"] = Unholder(S(rf["parentField"])); rf["childField"] = Unholder(S(rf["childField"])); }
        }
        foreach (var r in allRows) foreach (var src in tablesOf[r]) if (S(src["kind"]) == "SQ") src["sq"] = S(keyRow[(int)src["sqKey"]]["name"]);

        // ---------------------------------------------------------------- types: the catalog's describe first, static inference second
        var describeType = new Dictionary<JObject, string>();
        void DescribeInto(JObject row, string text) {
            var declared = new List<string>();
            foreach (var p in prm.Keys) {
                string ch = declaredType.ContainsKey(p) ? declaredType[p] : null;
                declared.Add("@" + p + " " + (ch == "int" || ch == "long" ? "bigint" : ch == "decimal" ? "decimal(38,10)" : ch == "date" || ch == "datetime" ? "datetime" : ch == "bool" ? "bit" : "nvarchar(4000)"));
            }
            foreach (var cn in Descendants(model).Where(o => K(o) == "context").Select(ConstName).Where(n => n != null).Distinct(ci)) declared.Add("@" + cn + " " + ConstSqlType(cn));
            var res = lookup("describe", new JObject { ["sql"] = text, ["params"] = string.Join(", ", declared) }) as JArray;
            if (res == null || res.Count == 0) return;
            var cols = res.OfType<JObject>().ToList(); var fs = fieldsOf[row];
            foreach (var f in fs) {
                if (!B(f["calculated"])) continue;
                var nm = S(f["_sqlName"]); JObject hit = null;
                if (!string.IsNullOrEmpty(nm)) { var byName = cols.Where(c => ci.Equals(S(c["name"]), nm)).ToList(); if (byName.Count == 1) hit = byName[0]; }
                if (hit == null && cols.Count == fs.Count(x => x["_pos"] != null && S(x["alias"]) != null && !S(x["alias"]).StartsWith("SortKey", StringComparison.Ordinal))) { var pos = fs.IndexOf(f) + 1; hit = cols.FirstOrDefault(c => (int?)c["ordinal"] == pos); }
                if (hit != null && S(hit["sqlType"]) != null) describeType[f] = S(hit["sqlType"]);
            }
        }
        try {
            var sqlText = S(opts["sql"]) ?? S(opts["displayPhrase"]);
            if (sqlText == null) { var probe = (JObject)bound.DeepClone(); sqlText = tpSqlWrite.write(probe, null, lookup, new List<JObject>()); }
            if (branchesOf[mainHead].Count == 0 && tablesOf[mainHead].All(t => S(t["kind"]) != "SQ" || !S(t["tableId"]).EndsWith("_Set", StringComparison.Ordinal))) DescribeInto(mainHead, sqlText);
        } catch (Exception dex) when (!dex.Data.Contains("transpose.code")) { }

        var ownMemo = new Dictionary<JObject, string>(); var inProgress = new HashSet<JObject>(); var groupMemo = new Dictionary<string, string>();
        var prmTypeMemo = new Dictionary<string, string[]>(ci);
        string[] ParamType(string name) {
            string[] t; if (prmTypeMemo.TryGetValue(name, out t)) return t;
            prmTypeMemo[name] = new[] { "nvarchar", "x(50)" }; // cycle guard
            t = null;
            var ch = declaredType.ContainsKey(name) ? declaredType[name] : null;
            var dt = ch == "int" || ch == "long" || ch == "short" ? "int" : ch == "decimal" || ch == "double" ? "decimal" : ch == "date" || ch == "datetime" ? "date" : ch == "bool" ? "bit" : ch == "string" ? "nvarchar" : null;
            // A declared type comes first: SQL Server keeps a declared parameter's type and converts in each comparison
            // (text beside a decimal rounds to the decimal's type), so a BAQ parameter typed from the column instead
            // would compare a different value (seen through Fetch on a lab: @p declared text, '0.000004' BETWEEN @p AND
            // 1 against a decimal(17,5) price of 0 is true in SQL, false with a decimal parameter). Without a declaration
            // (or for a lifted literal, whose type is only the literal's), the parameter takes the compared column's type.
            // (A declared type that is the column's own keeps the column's typing, its format included.)
            foreach (var c in prmCtx[name]) { var g = c(); if (g != null && g[0] != null) { t = g; break; } }
            if (dt != null && !liftedParam.Contains(name) && (t == null || t[0] != dt)) t = new[] { dt, BaqType(dt)[1] };
            if (t == null) {
                if (dt != null) t = new[] { dt, BaqType(dt)[1] };
                else { t = new[] { "nvarchar", "x(50)" }; Warn("W-PARAMTYPE", "@" + name + "'s type can't be told from a column it's compared with, so it's text; pick its type when saving if it should be a number or date."); }
            }
            if (t[0] == "nvarchar") t = new[] { "nvarchar", "x(50)" };
            prmTypeMemo[name] = t; return t;
        }
        string SrcColSql(JObject src, JObject col) { return S(src["kind"]) == "SQ" ? finalSqlType(col) : S(col["sqlType"]) ?? SqlOfBaq(S(col["dataType"]), S(col["format"])); }
        var fnTypes = new Dictionary<string, string>(StringComparer.Ordinal) { ["len"] = "int", ["charindex"] = "int", ["year"] = "int", ["month"] = "int", ["day"] = "int", ["datepart"] = "int", ["datediff"] = "int",
            ["eomonth"] = "date", ["datefromparts"] = "date", ["getdate"] = "datetime", ["getutcdate"] = "datetime", ["sysdatetime"] = "datetime2", ["sqrt"] = "float",
            ["concat"] = "nvarchar", ["replace"] = "nvarchar", ["stuff"] = "nvarchar", ["space"] = "nvarchar", ["replicate"] = "nvarchar" };
        var textFnTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["FORMAT"] = "nvarchar", ["STRING_AGG"] = "nvarchar", ["QUOTENAME"] = "nvarchar", ["STR"] = "nvarchar", ["CHAR"] = "nvarchar",
            ["NCHAR"] = "nvarchar", ["TRANSLATE"] = "nvarchar", ["CONCAT_WS"] = "nvarchar", ["JSON_VALUE"] = "nvarchar", ["JSON_QUERY"] = "nvarchar", ["SOUNDEX"] = "nvarchar", ["DATENAME"] = "nvarchar(30)",
            ["DATEDIFF_BIG"] = "bigint", ["PATINDEX"] = "int", ["DATALENGTH"] = "int", ["ASCII"] = "int", ["UNICODE"] = "int", ["ISNUMERIC"] = "int", ["ISDATE"] = "int", ["NEWID"] = "uniqueidentifier",
            ["SYSDATETIMEOFFSET"] = "datetimeoffset", ["CURRENT_TIMESTAMP"] = "datetime", ["EXP"] = "float", ["LOG"] = "float", ["LOG10"] = "float", ["PI"] = "float", ["RAND"] = "float", ["SQUARE"] = "float" };
        string Infer(JToken e, int d) {
            tpCore.deeper(d);
            if (e == null) return null;
            string Arg(int i) { var a = e["args"] as JArray; return a != null && a.Count > i ? Infer(a[i], d + 1) : null; }
            switch (K(e)) {
                case "column": { var r = Resolve(e); return r.src == null ? null : SrcColSql(r.src, r.col); }
                case "param": { var nm = S(e["name"]); if (!prm.ContainsKey(nm)) return null; var pt = ParamType(nm); return SqlOfBaq(pt[0], pt[1]); }
                case "context": { var n = ConstName(e); return n == null ? "datetime" : ConstSqlType(n); }
                case "literal":
                    switch (S(e["type"])) {
                        case "string": return (B(e["unicode"]) ? "nvarchar(" : "varchar(") + Math.Max(1, (S(e["value"]) ?? "").Length).ToString(inv) + ")";
                        case "int": return "int"; case "long": return "bigint";
                        case "decimal": { var v = (S(e["value"]) ?? "0").TrimStart('-', '+'); var dot = v.IndexOf('.'); int s = dot < 0 ? 0 : v.Length - dot - 1; int p = Math.Max(1, v.Replace(".", "").TrimStart('0').Length); return "decimal(" + Math.Max(p, s).ToString(inv) + "," + s.ToString(inv) + ")"; }
                        case "double": return "float"; case "float": return "real"; case "bool": return "bit";
                        case "date": return "date"; case "datetime": return "datetime"; case "guid": return "uniqueidentifier";
                        default: return null;
                    }
                case "subquery": { JObject h; return queryHead.TryGetValue((JObject)e["query"], out h) && fieldsOf[h].Count > 0 ? finalSqlType(fieldsOf[h][0]) : null; }
                case "cast": return S(e["to"]["sqlType"]) ?? tpCore.sqlTypeOf((JObject)e["to"]);
                case "binary": {
                    var a = Infer(e["left"], d + 1); var b = Infer(e["right"], d + 1);
                    // SQL Server's rule: a + of non-max text is at most 8,000 bytes (nvarchar(4000)); longer is cut.
                    if (S(e["op"]) == "add" && IsChar(a) && IsChar(b)) { int la = CharLen(a), lb = CharLen(b); return la < 0 || lb < 0 ? "nvarchar" : "nvarchar(" + Math.Min(4000, la + lb).ToString(inv) + ")"; }
                    return MergeType(a, b);
                }
                case "unary": return Infer(e["operand"], d + 1);
                case "case": { string t = null; foreach (var w in ((JArray)e["whens"])) t = MergeType(t, Infer(w["then"], d + 1)); return MergeType(t, Infer(e["else"], d + 1)); }
                case "call": {
                    var fn = S(e["fn"]);
                    switch (fn) {
                        case "coalesce": { string t = null; foreach (var x in (JArray)e["args"]) t = MergeType(t, Infer(x, d + 1)); return t; }
                        case "nullif": case "isnull": case "abs": case "round": case "ceiling": case "floor": case "sign": case "power": return Arg(0);
                        case "dateadd": return Arg(2);
                        case "left": case "right": case "upper": case "lower": case "ltrim": case "rtrim": case "trim": case "reverse": case "substring": { var t = Arg(0); return IsChar(t) ? t : "nvarchar"; }
                    }
                    return fnTypes.ContainsKey(fn ?? "") ? fnTypes[fn] : null;
                }
                case "aggregate": {
                    switch (S(e["fn"])) {
                        case "count": return "int"; case "countBig": return "bigint";
                        case "sum": case "avg": return SumType(Infer(e["arg"], d + 1));
                        case "min": case "max": return Infer(e["arg"], d + 1);
                        case "stringAgg": return "nvarchar";
                        default: return "float";
                    }
                }
                case "window": {
                    var fn = S(e["fn"]); var a0 = Arg(0);
                    switch (fn) {
                        case "rowNumber": case "rank": case "denseRank": case "ntile": return "bigint";
                        case "count": return "int"; case "countBig": return "bigint";
                        case "sum": case "avg": return SumType(a0);
                        case "stdev": case "stdevp": case "var": case "varp": return "float";
                        default: return a0;
                    }
                }
                case "sqlText": {
                    var text = S(e["text"]) ?? ""; var refs = (e["refs"] as JArray) ?? new JArray();
                    // x COLLATE …: the column's type; NAME(…): the function's.
                    if (text.StartsWith("{0}", StringComparison.Ordinal) && refs.Count > 0 && S(refs[0]["name"]) != null) { var r = Resolve(new JObject { ["source"] = S(refs[0]["source"]), ["name"] = S(refs[0]["name"]) }); return r.src == null ? null : SrcColSql(r.src, r.col); }
                    var m = System.Text.RegularExpressions.Regex.Match(text, @"^([A-Za-z_][A-Za-z0-9_]*)\s*(\(|$)");
                    return m.Success && textFnTypes.ContainsKey(m.Groups[1].Value) ? textFnTypes[m.Groups[1].Value] : null;
                }
                default:
                    if (predicateKinds.Contains(K(e) ?? "")) return "bit";
                    return null;
            }
        }
        string OwnSqlType(JObject f) {
            string t; if (ownMemo.TryGetValue(f, out t)) return t;
            if (!inProgress.Add(f)) return null;
            try {
                if (!B(f["calculated"])) t = SrcColSql(fSource[f], fCol[f]);
                else if (describeType.ContainsKey(f)) t = describeType[f];
                else if (S(f["_fixedType"]) != null) t = S(f["_fixedType"]);
                else if (fDupOf.ContainsKey(f)) t = OwnSqlType(fDupOf[f]);
                else if (fExpr.ContainsKey(f)) t = Infer(fExpr[f], 1);
                else t = null;
            } finally { inProgress.Remove(f); }
            if (t != null || !inProgress.Any()) ownMemo[f] = t;
            return t;
        }
        string GroupSqlType(JObject h, int pos) {
            var k = ((int)h["key"]).ToString(inv) + ":" + pos.ToString(inv); string t; if (groupMemo.TryGetValue(k, out t)) return t;
            t = null; foreach (var r in new[] { h }.Concat(branchesOf[h])) if (fieldsOf[r].Count > pos) t = MergeType(t, OwnSqlType(fieldsOf[r][pos]));
            if (!inProgress.Any()) groupMemo[k] = t;
            return t;
        }
        finalSqlType = f => {
            if (!B(f["calculated"])) return OwnSqlType(f);
            var row = fRow[f]; var h = headOf[row];
            if (branchesOf[h].Count > 0 && !describeType.ContainsKey(f)) return GroupSqlType(h, fieldsOf[row].IndexOf(f));
            return OwnSqlType(f);
        };
        var baqMemo = new Dictionary<JObject, string[]>();
        fieldBaqType = f => {
            string[] t; if (baqMemo.TryGetValue(f, out t)) return t;
            if (!B(f["calculated"])) {
                var src = fSource[f];
                if (S(src["kind"]) == "SQ") t = fieldBaqType(fCol[f]);
                else { var col = fCol[f]; var bt = BaqType(S(col["sqlType"])); t = new[] { S(col["dataType"]) ?? (bt == null ? "nvarchar" : bt[0]), S(col["format"]) ?? (bt == null ? "x(1000)" : bt[1]) }; }
            } else if (fDupOf.ContainsKey(f)) t = fieldBaqType(fDupOf[f]);
            else { var st = finalSqlType(f); t = st == null ? null : BaqType(st); if (t == null) t = new[] { "nvarchar", "x(1000)", "untyped" }; }
            baqMemo[f] = t; return t;
        };

        // ---------------------------------------------------------------- criteria: typed constants, value sets, parameter types
        string Family(string dt) {
            var d = (dt ?? "").ToLowerInvariant(); if (d == "nvarchar" || d == "varchar" || d == "nchar" || d == "char") return "text"; if (d == "int" || d == "smallint" || d == "tinyint" || d == "bigint") return "int";
            if (d == "decimal" || d == "numeric" || d == "money" || d == "float" || d == "real") return "dec"; if (d == "bit") return "bit"; if (d == "date" || d == "datetime" || d == "datetime2" || d == "smalldatetime") return "date"; return "";
        }
        var dateFormats = new[] { "yyyy-MM-dd", "yyyyMMdd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss.fff", "yyyyMMdd HH:mm:ss",
            "M/d/yyyy", "M/d/yyyy H:mm:ss", "M/d/yyyy H:mm", "MM/dd/yyyy", "MM/dd/yyyy HH:mm:ss" };
        // canonical typed-constant text, or null when the literal must stay an expression
        string TypedConst(JToken lit, string dataType, string cop) {
            var fam = Family(dataType); var e = lit; string sign = "";
            if (K(e) == "unary" && (S(e["op"]) == "neg" || S(e["op"]) == "plus")) { sign = S(e["op"]) == "neg" ? "-" : ""; e = e["operand"]; }
            if (K(e) != "literal") return null;
            var type = S(e["type"]); var value = S(e["value"]);
            if (value != null && value.StartsWith("-", StringComparison.Ordinal) && type != "string") { sign = sign == "-" ? "" : "-"; value = value.Substring(1); }
            if (type == "bool") return fam == "bit" && cop != "LIKE" && sign == "" ? (B(e["value"]) ? "1" : "0") : null;
            if (type == "string") {
                if (sign != "") return null;
                if (fam == "text") return value.StartsWith("\"", StringComparison.Ordinal) || value.EndsWith("\"", StringComparison.Ordinal) ? null : value;
                if (fam == "date" && cop != "LIKE") {
                    DateTime dt; if (!DateTime.TryParseExact(value.Trim(), dateFormats, inv, System.Globalization.DateTimeStyles.None, out dt) || dt.Millisecond != 0) return null;
                    return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("M/d/yyyy", inv) : dt.ToString("M/d/yyyy H:mm:ss", inv);
                }
                return null;
            }
            if (cop == "LIKE") return null;
            if (type == "int" || type == "long") { if (fam == "int" || fam == "dec") return sign + value; if (fam == "bit" && sign == "" && (value == "0" || value == "1")) return value; return null; }
            if (type == "decimal") return fam == "dec" ? sign + value : null;
            if (type == "double" || type == "float") return fam == "dec" ? sign + value : null;
            return null;
        }
        int setNo = 0;
        foreach (var r in order) {
            // Seq: WHERE 1..n, HAVING continues; table criteria 1..n per table
            int seq = 0; foreach (var c in critOf[r].Where(c => (int)c["criteriaType"] != 2)) c["seq"] = ++seq;
            foreach (var g in critOf[r].Where(c => (int)c["criteriaType"] == 2).GroupBy(c => S(c["_jTable"]), ci)) { int js = 0; foreach (var c in g) c["seq"] = ++js; g.First()["andOr"] = ""; }
            foreach (var c in critOf[r]) {
                if (critLit.ContainsKey(c) && critLeftT.ContainsKey(c)) {
                    var lt = critLeftT[c](); var canon = lt == null ? null : TypedConst(critLit[c], lt[0], S(c["compOp"]));
                    if (canon != null && S(c["compOp"]) != "BETWEEN") { c["isConst"] = true; c["dataType"] = lt[0]; c["rValue"] = canon; }
                }
                if (critList.ContainsKey(c)) {
                    var lt = critLeftT.ContainsKey(c) ? critLeftT[c]() : null; var fam = lt == null ? "" : Family(lt[0]);
                    List<string> items = null;
                    if (fam == "text" || fam == "int" || fam == "dec" || fam == "bit") { var typed = critList[c].Select(v => IsLiteral(v) ? TypedConst(v, lt[0], "IN") : null).ToList(); if (typed.All(x => x != null)) items = typed; }
                    string dt = items != null ? lt[0] : "";
                    bool raw = items == null;
                    if (raw) items = critListRaw[c];
                    var distinct = new List<string>(); foreach (var it in items) if (!distinct.Contains(it, fam == "text" || raw ? (IEqualityComparer<string>)ci : StringComparer.Ordinal)) distinct.Add(it);
                    if (distinct.Count < items.Count) Repair("Removed duplicate IN values (a BAQ value set can't hold the same value twice).");
                    if (dt != "") Repair("IN (…) list stored as plain typed values, the way BAQ Designer does.");
                    var id = "where-" + (++setNo).ToString(inv);
                    valueSets.Add(new JObject { ["id"] = id, ["dataType"] = dt, ["items"] = new JArray(distinct) });
                    c["rValue"] = id; c["dataType"] = dt;
                }
            }
        }
        var paramsOut = new JArray(); int pseq = 0;
        foreach (var p in prm.Values.OrderBy(p => (int)p["order"])) {
            var t = ParamType(S(p["id"]));
            paramsOut.Add(new JObject { ["id"] = S(p["id"]), ["type"] = t[0], ["format"] = t[0] == "nvarchar" ? "x(50)" : t[1], ["label"] = S(p["id"]), ["seq"] = ++pseq });
        }
        if (paramsOut.Count > 0) Repair("Created " + paramsOut.Count.ToString(inv) + " BAQ parameter" + (paramsOut.Count == 1 ? "" : "s") + " (" + string.Join(", ", paramsOut.Select(p => "@" + S(p["id"]))) + ").");
        foreach (var r in allRows) foreach (var c in critOf[r]) if (critParam.ContainsKey(c)) c["dataType"] = ParamType(critParam[c])[0];

        // ---------------------------------------------------------------- field attributes and calculated FieldNames
        int untyped = 0;
        var attrMemo = new Dictionary<JObject, string[]>();
        string[] AttrsOf(JObject f) {
            string[] a; if (attrMemo.TryGetValue(f, out a)) return a;
            if (B(f["calculated"])) a = new[] { S(f["alias"]), "", "", "" };
            else if (S(fSource[f]["kind"]) == "SQ") { attrMemo[f] = new[] { S(f["fieldName"]), "", "", "" }; a = AttrsOf(fCol[f]); }
            else { var col = fCol[f]; a = new[] { S(col["label"]) ?? S(col["name"]), S(col["description"]) ?? "", S(col["likeTable"]) ?? "", S(col["likeField"]) ?? "" }; }
            attrMemo[f] = a; return a;
        }
        foreach (var r in order) foreach (var f in fieldsOf[r]) {
            var t = fieldBaqType(f); f["dataType"] = t[0]; f["format"] = t[1];
            var at = AttrsOf(f); f["label"] = at[0]; f["description"] = at[1]; f["likeTable"] = at[2]; f["likeField"] = at[3];
            if (B(f["calculated"])) { f["schema"] = ""; f["table"] = ""; f["dbField"] = ""; if (t.Length > 2) untyped++; }
            else if (S(fSource[f]["kind"]) == "SQ") { f["schema"] = ""; f["table"] = S(fSource[f]["table"]); f["dbField"] = S(f["fieldName"]); }
            else { f["schema"] = S(fSource[f]["schema"]); f["table"] = S(fSource[f]["table"]); f["dbField"] = S(fCol[f]["name"]); }
        }
        if (untyped > 0) Warn("W-UNTYPED", untyped.ToString(inv) + " calculated field" + (untyped == 1 ? "" : "s") + " couldn't be typed and default to nvarchar.");
        var allTableIds = new HashSet<string>(allRows.SelectMany(r => tablesOf[r]).Select(t => S(t["tableId"])), ci);
        foreach (var r in order) {
            var calcs = fieldsOf[r].Where(f => B(f["calculated"])).ToList(); if (calcs.Count == 0) continue;
            var formulas = new List<(object owner, string text)>();
            foreach (var f in fieldsOf[r]) if (B(f["calculated"])) formulas.Add((f, S(f["formula"])));
            Guid gg;
            foreach (var c in critOf[r]) if (!B(c["isConst"]) && S(c["toTableId"]) == "" && !S(c["rValue"]).StartsWith("where-", StringComparison.Ordinal) && !Guid.TryParse(S(c["rValue"]), out gg)) formulas.Add((c, S(c["rValue"])));
            foreach (var g in groupOf[r]) formulas.Add((g, S(g["expression"])));
            foreach (var rel in relsOf[r]) foreach (var rf in relFields[rel]) { if (B(rf["parentIsExpr"])) formulas.Add((rf, S(rf["parentField"]))); if (B(rf["childIsExpr"])) formulas.Add((rf, S(rf["childField"]))); }
            var words = formulas.Select(x => (x.owner, words: BareWords(x.text))).ToList();
            var used = new HashSet<string>(ci);
            foreach (var f in calcs) {
                var alias = S(f["alias"]);
                bool Collides(string nm) { return used.Contains(nm) || !IsIdent(nm) || allTableIds.Contains(nm) || ci.Equals(nm, "Calculated") || ci.Equals(nm, "Constants") || words.Any(w => w.owner != (object)f && w.words.Contains(nm)); }
                var nmf = alias;
                if (Collides(nmf)) { var bse = "Calc_" + Sanitize(alias); nmf = bse; int k = 2; while (Collides(nmf)) nmf = bse + "_" + k++.ToString(inv); Repair("Calculated field " + alias + " is keyed " + nmf + " (its name appears as a word in another formula, which the engine would inline)."); }
                used.Add(nmf); f["fieldName"] = nmf;
            }
        }
        foreach (var r in allRows) {
            foreach (var c in critOf[r]) if (critCalc.ContainsKey(c)) c["fieldName"] = S(critCalc[c]["fieldName"]);
            foreach (var s in sortOf[r]) if (sortCalc.ContainsKey(s)) s["fieldName"] = S(sortCalc[s]["fieldName"]);
        }
        if (fieldsOf[mainHead].Count == 0) throw Fail("R-UNSUPPORTED", "The query returns no columns.");

        // ---------------------------------------------------------------- output
        var subsOut = new JArray();
        foreach (var r in order) {
            var o = new JObject { ["id"] = S(r["id"]), ["seq"] = (int)r["seq"], ["name"] = S(r["name"]), ["type"] = S(r["type"]), ["leftP"] = S(r["leftP"]), ["rightP"] = S(r["rightP"]), ["clause"] = S(r["clause"]),
                ["top"] = (decimal)r["top"] == Math.Floor((decimal)r["top"]) ? (JToken)(long)(decimal)r["top"] : r["top"], ["topPercent"] = B(r["topPercent"]) && S(r["clause"]).Contains("Top"), ["topTies"] = B(r["topTies"]) && S(r["clause"]).Contains("Top"), ["offset"] = S(r["offset"]), ["fetch"] = S(r["fetch"]) };
            o["tables"] = new JArray(tablesOf[r].Select((t, i) => new JObject { ["tableId"] = S(t["tableId"]), ["seq"] = i + 1, ["schema"] = S(t["schema"]), ["table"] = S(t["table"]), ["type"] = S(t["kind"]), ["sq"] = S(t["sq"]) ?? "", ["options"] = S(t["options"]) ?? "" }));
            o["relations"] = new JArray(relsOf[r].Select(rel => new JObject { ["parent"] = S(rel["parent"]), ["child"] = S(rel["child"]), ["joinType"] = S(rel["joinType"]),
                ["fields"] = new JArray(relFields[rel].Select(rf => new JObject { ["seq"] = (int)rf["seq"], ["parentField"] = S(rf["parentField"]), ["parentIsExpr"] = B(rf["parentIsExpr"]), ["childField"] = S(rf["childField"]), ["childIsExpr"] = B(rf["childIsExpr"]),
                    ["compOp"] = S(rf["compOp"]), ["andOr"] = S(rf["andOr"]), ["neg"] = B(rf["neg"]), ["leftP"] = S(rf["leftP"]), ["rightP"] = S(rf["rightP"]) })) }));
            o["fields"] = new JArray(fieldsOf[r].Select((f, i) => new JObject { ["seq"] = i + 1, ["tableId"] = S(f["tableId"]), ["fieldName"] = S(f["fieldName"]), ["alias"] = S(f["alias"]), ["calculated"] = B(f["calculated"]), ["formula"] = S(f["formula"]),
                ["dataType"] = S(f["dataType"]), ["format"] = S(f["format"]), ["label"] = S(f["label"]), ["description"] = S(f["description"]), ["schema"] = S(f["schema"]), ["table"] = S(f["table"]), ["dbField"] = S(f["dbField"]),
                ["groupBy"] = B(f["groupBy"]), ["likeTable"] = S(f["likeTable"]), ["likeField"] = S(f["likeField"]) }));
            var crits = critOf[r].OrderBy(c => (int)c["criteriaType"] == 2 ? 1 : 0).ThenBy(c => S(c["_jTable"]) ?? "", StringComparer.Ordinal).ThenBy(c => (int)c["seq"]).ToList();
            o["criteria"] = new JArray(crits.Select(c => new JObject { ["criteriaType"] = (int)c["criteriaType"], ["seq"] = (int)c["seq"], ["tableId"] = S(c["tableId"]), ["fieldName"] = S(c["fieldName"]), ["compOp"] = S(c["compOp"]),
                ["andOr"] = S(c["andOr"]), ["neg"] = B(c["neg"]), ["leftP"] = S(c["leftP"]), ["rightP"] = S(c["rightP"]), ["isConst"] = B(c["isConst"]), ["dataType"] = S(c["dataType"]), ["rValue"] = S(c["rValue"]),
                ["toTableId"] = S(c["toTableId"]), ["toFieldName"] = S(c["toFieldName"]) }));
            o["groupBy"] = new JArray(groupOf[r].Select(g => new JObject { ["seq"] = (int)g["seq"], ["expression"] = S(g["expression"]) }));
            o["sortBy"] = new JArray(sortOf[r].Select(s => new JObject { ["seq"] = (int)s["seq"], ["tableId"] = S(s["tableId"]), ["fieldName"] = S(s["fieldName"]), ["asc"] = B(s["asc"]) }));
            subsOut.Add(o);
        }
        var display = S(opts["displayPhrase"]) ?? S(opts["sql"]);
        if (display == null) { try { display = tpSqlWrite.write((JObject)bound.DeepClone(), null, lookup, new List<JObject>()); } catch (Exception dx) when (dx.Data.Contains("transpose.code")) { display = ""; } }
        display = display.Trim(); while (display.EndsWith(";", StringComparison.Ordinal)) display = display.Substring(0, display.Length - 1).TrimEnd();
        var result = new JObject { ["displayPhrase"] = display, ["subqueries"] = subsOut, ["valueSets"] = valueSets, ["parameters"] = paramsOut, ["executeSettings"] = executeSettings, ["repairs"] = new JArray(repairs) };

        // keywordGuardLiterals: refuse SELECT/INTO/JOIN/BACKUP anywhere in formulas, literals too.
        if (B(opts["keywordGuardLiterals"])) {
            var guardRx = new System.Text.RegularExpressions.Regex(@"\b(SELECT|INTO|JOIN|BACKUP)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            foreach (var r in allRows) {
                var texts = fieldsOf[r].Where(f => B(f["calculated"])).Select(f => S(f["formula"])).Concat(critOf[r].Where(c => !B(c["isConst"])).Select(c => S(c["rValue"]))).Concat(critOf[r].Where(c => S(c["tableId"]) == "").Select(c => S(c["fieldName"])))
                    .Concat(groupOf[r].Select(g => S(g["expression"]))).Concat(relsOf[r].SelectMany(rel => relFields[rel]).SelectMany(rf => new[] { B(rf["parentIsExpr"]) ? S(rf["parentField"]) : "", B(rf["childIsExpr"]) ? S(rf["childField"]) : "" }));
                var hit = texts.FirstOrDefault(t => guardRx.IsMatch(t ?? ""));
                if (hit != null) throw Fail("R-KEYWORD", "A BAQ formula can't contain the words SELECT, INTO, JOIN or BACKUP, not even inside text (" + hit + "); rephrase it.");
            }
        }

        // ---------------------------------------------------------------- self-check: a failure here is a Transpose bug
        var problems = new List<string>();
        void Need(bool ok, string what) { if (!ok) problems.Add(what); }
        var subs = subsOut.OfType<JObject>().ToList();
        var headsOut = subs.Where(x => !setOpTypes.Contains(S(x["type"]))).ToList();
        Need(subs.Count(x => S(x["type"]) == "TopLevel") == 1, "exactly one TopLevel");
        Need(headsOut.Select(x => S(x["name"])).Distinct(ci).Count() == headsOut.Count, "unique subquery names");
        var idToSub = subs.ToDictionary(x => S(x["id"]), x => x);
        var allTids = subs.SelectMany(x => x["tables"].Select(t => S(t["tableId"]))).ToList();
        Need(allTids.Distinct(ci).Count() == allTids.Count, "unique TableIDs");
        Need(!allTids.Any(t => ci.Equals(t, "Calculated") || ci.Equals(t, "Constants")), "no reserved TableIDs");
        int depthP = 0;
        foreach (var x in subs) { depthP += S(x["leftP"]).Count(ch => ch == '('); depthP -= S(x["rightP"]).Count(ch => ch == ')'); Need(depthP >= 0, "subquery parentheses never negative"); }
        Need(depthP == 0, "subquery parentheses balanced");
        for (int i = 0; i < subs.Count; i++) {
            var x = subs[i]; var nm = S(x["name"]);
            if (setOpTypes.Contains(S(x["type"]))) {
                var hd = subs.Take(i).LastOrDefault(y => !setOpTypes.Contains(S(y["type"])) && ci.Equals(S(y["name"]), nm));
                Need(hd != null, nm + ": set-operation branch without a head");
                if (hd != null) { var ha = hd["fields"].Select(f => S(f["alias"])).ToList(); var ba = x["fields"].Select(f => S(f["alias"])).ToList(); Need(ha.Count == ba.Count && ha.SequenceEqual(ba, ci), nm + ": branch columns match the head"); }
            } else if (S(x["type"]) == "InnerSubQuery" && i + 1 < subs.Count && setOpTypes.Contains(S(subs[i + 1]["type"])) && ci.Equals(S(subs[i + 1]["name"]), nm)) {
                Need(S(x["leftP"]).Contains("("), nm + ": group marker LeftP");
                var lastB = subs.Skip(i + 1).Where(y => setOpTypes.Contains(S(y["type"])) && ci.Equals(S(y["name"]), nm)).LastOrDefault();
                Need(lastB != null && S(lastB["rightP"]).Contains(")"), nm + ": group marker RightP");
            }
            var tids = new HashSet<string>(x["tables"].Select(t => S(t["tableId"])), ci);
            foreach (var t in x["tables"]) if (S(t["type"]) == "SQ") { JObject tgt; Need(idToSub.TryGetValue(S(t["table"]), out tgt) && !setOpTypes.Contains(S(tgt["type"])), nm + ": SQ table " + S(t["tableId"]) + " targets a group head"); }
            var fkeys = new HashSet<string>(ci);
            foreach (var f in x["fields"]) {
                Need(fkeys.Add(S(f["tableId"]) + "|" + S(f["fieldName"])), nm + ": duplicate field key " + S(f["tableId"]) + "." + S(f["fieldName"]));
                if (B(f["calculated"])) { Need(S(f["formula"]) != "" && S(f["dataType"]) != "", nm + ": calculated field " + S(f["alias"]) + " has formula and type"); Need(!S(f["formula"]).Contains("\u0001"), nm + ": placeholder left in formula"); }
                else {
                    Need(tids.Contains(S(f["tableId"])), nm + ": field table " + S(f["tableId"]) + " exists");
                    var tb = x["tables"].FirstOrDefault(t => ci.Equals(S(t["tableId"]), S(f["tableId"])));
                    if (tb != null && S(tb["type"]) == "SQ" && idToSub.ContainsKey(S(tb["table"]))) Need(idToSub[S(tb["table"])]["fields"].Any(g => S(g["alias"]) == S(f["fieldName"])), nm + ": SQ field " + S(f["fieldName"]) + " is an inner alias");
                }
            }
            var aliases = x["fields"].Select(f => S(f["alias"])).ToList(); Need(aliases.Distinct(ci).Count() == aliases.Count, nm + ": unique aliases");
            foreach (var cr in x["criteria"]) {
                var tid = S(cr["tableId"]);
                Need(tid == "" || tid == "Calculated" || allTids.Contains(tid, ci), nm + ": criterion table " + tid);
                if (tid == "Calculated") Need(x["fields"].Any(f => B(f["calculated"]) && S(f["fieldName"]) == S(cr["fieldName"])), nm + ": criterion calc field " + S(cr["fieldName"]));
                Guid gid; if (Guid.TryParse(S(cr["rValue"]), out gid)) Need(idToSub.ContainsKey(S(cr["rValue"])), nm + ": criterion subquery exists");
                if (S(cr["rValue"]).StartsWith("where-", StringComparison.Ordinal)) Need(valueSets.Any(v => S(v["id"]) == S(cr["rValue"])), nm + ": value set exists");
            }
            foreach (var grpList in x["criteria"].GroupBy(cr => (int)cr["criteriaType"] == 2 ? "J" + S(cr["tableId"]) : (int)cr["criteriaType"] == 1 ? "H" : "W")) {
                int d2 = 0; bool firstC = true;
                foreach (var cr in grpList) { if (firstC) Need(S(cr["andOr"]) == "", nm + ": first criterion has no AND/OR"); firstC = false; d2 += S(cr["leftP"]).Count(ch => ch == '('); d2 -= S(cr["rightP"]).Count(ch => ch == ')'); Need(d2 >= 0, nm + ": criteria parentheses never negative"); }
                Need(d2 == 0, nm + ": criteria parentheses balanced");
            }
            foreach (var rel in x["relations"]) {
                Need(tids.Contains(S(rel["parent"])) && tids.Contains(S(rel["child"])), nm + ": relation tables exist");
                var rseq = rel["fields"].Select(rf => (int)rf["seq"]).ToList(); Need(rseq.SequenceEqual(Enumerable.Range(1, rseq.Count)), nm + ": relation field Seq 1..n");
                int d3 = 0; foreach (var rf in rel["fields"]) { d3 += S(rf["leftP"]).Count(ch => ch == '('); d3 -= S(rf["rightP"]).Count(ch => ch == ')'); Need(d3 >= 0, nm + ": relation parentheses"); } Need(d3 == 0, nm + ": relation parentheses balanced");
            }
            var skeys = x["sortBy"].Select(s => S(s["tableId"]) + "|" + S(s["fieldName"])).ToList(); Need(skeys.Distinct(ci).Count() == skeys.Count, nm + ": unique sort keys");
            foreach (var s in x["sortBy"]) {
                var tid = S(s["tableId"]);
                if (tid == "Calculated") Need(x["fields"].Any(f => B(f["calculated"]) && S(f["fieldName"]) == S(s["fieldName"])), nm + ": sort calc field");
                else Need(tids.Contains(tid), nm + ": sort table " + tid);
            }
            var calcNames = x["fields"].Where(f => B(f["calculated"])).Select(f => S(f["fieldName"])).ToList();
            Need(calcNames.Distinct(ci).Count() == calcNames.Count, nm + ": unique calculated FieldNames");
            var formulaTexts = x["fields"].Where(f => B(f["calculated"])).Select(f => Tuple.Create(S(f["fieldName"]), S(f["formula"]))).ToList();
            foreach (var cn in calcNames) Need(!formulaTexts.Any(ft => ft.Item1 != cn && BareWords(ft.Item2).Contains(cn)), nm + ": calculated FieldName " + cn + " isn't a bare word elsewhere");
            foreach (var ft in formulaTexts) Need(!BareWords(ft.Item2).Any(w => guarded.Contains(w)), nm + ": formula free of SELECT/INTO/JOIN/BACKUP");
        }
        var vsKeys = valueSets.SelectMany(v => v["items"].Select(it => S(v["id"]) + "|" + S(it))).ToList(); Need(vsKeys.Distinct(ci).Count() == vsKeys.Count, "value set items unique");
        var paramIds = new HashSet<string>(paramsOut.Select(p => S(p["id"])), ci);
        var varRx = new System.Text.RegularExpressions.Regex(@"'(?:[^']|'')*'|(?<!@)@([A-Za-z_][A-Za-z0-9_]*)");
        void CheckVars(string text, string where) { foreach (System.Text.RegularExpressions.Match m in varRx.Matches(text ?? "")) if (m.Groups[1].Success) Need(paramIds.Contains(m.Groups[1].Value) || tpCore.baqConstants.ContainsKey(m.Groups[1].Value), where + ": @" + m.Groups[1].Value + " is a parameter or constant"); }
        foreach (var x in subs) {
            foreach (var f in x["fields"]) CheckVars(S(f["formula"]), "formula");
            foreach (var cr in x["criteria"]) { CheckVars(S(cr["rValue"]), "criterion"); if (S(cr["tableId"]) == "") CheckVars(S(cr["fieldName"]), "criterion"); }
            foreach (var g in x["groupBy"]) CheckVars(S(g["expression"]), "group by");
            CheckVars(S(x["offset"]), "offset"); CheckVars(S(x["fetch"]), "fetch");
        }
        foreach (var v in valueSets) foreach (var it in v["items"]) if (S(v["dataType"]) == "") CheckVars(S(it), "value set");
        if (problems.Count > 0) throw tpCore.refuse("INTERNAL", "BAQ writer self-check failed (a Transpose bug, not your query): " + string.Join("; ", problems.Distinct().Take(8)), null);
        return result;

        List<JObject> Descendants(JToken t) {
            var list = new List<JObject>(); var st = new Stack<JToken>(); st.Push(t);
            while (st.Count > 0) { var x = st.Pop(); if (x is JArray arr) { for (int i = arr.Count - 1; i >= 0; i--) st.Push(arr[i]); continue; } if (x is JObject o) { list.Add(o); foreach (var p in o.Properties().Reverse()) if (p.Value is JContainer) st.Push(p.Value); } }
            return list;
        }
    }
    return Write;
})();
