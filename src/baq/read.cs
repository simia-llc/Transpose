// BAQ reader (src/baq/read.cs): a BAQ into the query model. A BAQ means what the BAQ engine runs, so the reader
// renders the BAQ as that SQL and reads it with the SQL
// reader. Parameters keep the BAQ's types; company scope is the BAQ's (current company, unless it's cross-company).
// Needs: tpCore, tpSqlRead. Exposes tpBaqRead:
//   fromDesigner(tables) -> the neutral BAQ model, from BAQ Designer's tables as JSON
//     ({ "QuerySubQuery": [rows], … } or the "…Designer" names; values Epicor leaves at their defaults may be missing);
//   render(baq) -> the SQL the BAQ engine runs for it;
//   read(baq, options, lookup, warnings) -> the model.
var tpBaqRead = new Func<(Func<JObject, JObject> fromDesigner, Func<JObject, List<JObject>, string> render, Func<JObject, JObject, Func<string, JObject, JToken>, List<JObject>, JObject> read)>(() => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    // A missing value, a JSON null and a null string (a typed row's empty field, through tpBaqTableset) all read as "".
    string S(JToken t) { return t == null || t.Type == JTokenType.Null ? "" : t.Type == JTokenType.String ? ((string)t ?? "") : t.ToString(Newtonsoft.Json.Formatting.None); }
    bool B(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
    int I(JToken t) { return t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) ? (int)(decimal)t : 0; }
    decimal D(JToken t) { return t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) ? (decimal)t : 0m; }
    Exception Fail(string code, string message) { return tpCore.refuse(code, message, null); }
    var setOps = new HashSet<string> { "Union", "UnionAll", "Except", "Intersect" };

    // ---------- BAQ Designer's tables -> the neutral model ----------
    JObject FromDesigner(JObject t) {
        JArray Rows(string name) { return (t[name] as JArray) ?? (t[name + "Designer"] as JArray) ?? new JArray(); }
        var hdr = Rows("DynamicQuery").OfType<JObject>().FirstOrDefault() ?? new JObject();
        var subsIn = Rows("QuerySubQuery").OfType<JObject>().OrderBy(r => I(r["Seq"])).ToList();
        var subs = new JArray();
        foreach (var q in subsIn) {
            var id = S(q["SubQueryID"]);
            JArray Of(string table) { return new JArray(Rows(table).OfType<JObject>().Where(r => ci.Equals(S(r["SubQueryID"]), id))); }
            var tables = new JArray(Of("QueryTable").OfType<JObject>().Where(r => !ci.Equals(S(r["TableType"]), "TT")).OrderBy(r => I(r["Seq"])).Select(r => new JObject {
                ["tableId"] = S(r["TableID"]), ["seq"] = I(r["Seq"]), ["schema"] = S(r["DBSchemaName"]), ["table"] = S(r["DBTableName"]), ["type"] = S(r["TableType"]) == "" ? "DB" : S(r["TableType"]), ["options"] = S(r["Options"]) }));
            var relRows = Of("QueryRelationField").OfType<JObject>().ToList();
            var relations = new JArray(Of("QueryRelation").OfType<JObject>().Select(r => new JObject {
                ["parent"] = S(r["ParentTableID"]), ["child"] = S(r["ChildTableID"]), ["joinType"] = S(r["JoinType"]) == "" ? "Inner" : S(r["JoinType"]),
                ["fields"] = new JArray(relRows.Where(f => ci.Equals(S(f["RelationID"]), S(r["RelationID"]))).OrderBy(f => I(f["Seq"])).Select(f => new JObject {
                    ["seq"] = I(f["Seq"]), ["parentField"] = S(f["ParentFieldName"]), ["parentIsExpr"] = B(f["ParentFieldIsExpr"]), ["childField"] = S(f["ChildFieldName"]), ["childIsExpr"] = B(f["ChildFieldIsExpr"]),
                    ["compOp"] = S(f["CompOp"]) == "" ? "=" : S(f["CompOp"]), ["andOr"] = S(f["AndOr"]), ["neg"] = B(f["Neg"]), ["leftP"] = S(f["LeftP"]), ["rightP"] = S(f["RightP"]) })) }));
            var fields = new JArray(Of("QueryField").OfType<JObject>().OrderBy(r => I(r["Seq"])).Select(r => new JObject {
                ["seq"] = I(r["Seq"]), ["tableId"] = S(r["TableID"]), ["fieldName"] = S(r["FieldName"]), ["alias"] = S(r["Alias"]) == "" ? S(r["TableID"]) + "_" + S(r["FieldName"]) : S(r["Alias"]),
                ["calculated"] = B(r["IsCalculated"]) || ci.Equals(S(r["TableID"]), "Calculated"), ["formula"] = S(r["Formula"]), ["dataType"] = S(r["DataType"]), ["format"] = S(r["FieldFormat"]),
                ["label"] = S(r["FieldLabel"]), ["description"] = S(r["Description"]), ["schema"] = S(r["DBSchemaName"]), ["table"] = S(r["DBTableName"]), ["dbField"] = S(r["DBFieldName"]),
                ["groupBy"] = B(r["IsGroupBy"]), ["likeTable"] = S(r["LikeDataFieldTableID"]), ["likeField"] = S(r["LikeDataFieldName"]) }));
            var criteria = new JArray(Of("QueryWhereItem").OfType<JObject>().OrderBy(r => I(r["CriteriaType"]) == 2 ? 1 : 0).ThenBy(r => S(r["TableID"]), StringComparer.Ordinal).ThenBy(r => I(r["Seq"])).Select(r => new JObject {
                ["criteriaType"] = I(r["CriteriaType"]), ["seq"] = I(r["Seq"]), ["tableId"] = S(r["TableID"]), ["fieldName"] = S(r["FieldName"]), ["compOp"] = S(r["CompOp"]), ["andOr"] = S(r["AndOr"]),
                ["neg"] = B(r["Neg"]), ["leftP"] = S(r["LeftP"]), ["rightP"] = S(r["RightP"]), ["isConst"] = B(r["IsConst"]), ["dataType"] = S(r["DataType"]), ["rValue"] = S(r["RValue"]),
                ["toTableId"] = S(r["ToTableID"]), ["toFieldName"] = S(r["ToFieldName"]) }));
            var groupBy = new JArray(Of("QueryGroupBy").OfType<JObject>().OrderBy(r => I(r["Seq"])).Select(r => new JObject { ["seq"] = I(r["Seq"]), ["expression"] = S(r["Expression"]) }));
            var sortBy = new JArray(Of("QuerySortBy").OfType<JObject>().OrderBy(r => I(r["Seq"])).Select(r => new JObject { ["seq"] = I(r["Seq"]), ["tableId"] = S(r["TableID"]), ["fieldName"] = S(r["FieldName"]), ["asc"] = r["IsAsc"] == null || B(r["IsAsc"]) }));
            subs.Add(new JObject { ["id"] = id, ["seq"] = I(q["Seq"]), ["name"] = S(q["Name"]), ["type"] = S(q["Type"]), ["leftP"] = S(q["LeftP"]), ["rightP"] = S(q["RightP"]),
                ["clause"] = S(q["SelectListClause"]) == "" ? "All" : S(q["SelectListClause"]), ["top"] = D(q["TopRowExpr"]), ["topPercent"] = B(q["TopInPercent"]), ["topTies"] = B(q["TopWithTies"]),
                ["offset"] = S(q["OrderByOffSet"]), ["fetch"] = S(q["OrderByFetch"]),
                ["tables"] = tables, ["relations"] = relations, ["fields"] = fields, ["criteria"] = criteria, ["groupBy"] = groupBy, ["sortBy"] = sortBy });
        }
        // SQ tables name their subquery by ID; the neutral model also carries its name.
        var byId = subs.OfType<JObject>().ToDictionary(q => S(q["id"]), q => S(q["name"]), ci);
        foreach (var q in subs.OfType<JObject>()) foreach (var tb in q["tables"].OfType<JObject>()) if (S(tb["type"]) == "SQ") tb["sq"] = byId.ContainsKey(S(tb["table"])) ? byId[S(tb["table"])] : "";
        var sets = new Dictionary<string, JArray>(ci);
        foreach (var r in Rows("QueryValueSetItems").OfType<JObject>()) { var id = S(r["ValueSetID"]); if (!sets.ContainsKey(id)) sets[id] = new JArray(); sets[id].Add(S(r["ItemValue"])); }
        var ctrls = Rows("QueryCtrl").OfType<JObject>().ToList();
        var parameters = new JArray(Rows("QueryParameter").OfType<JObject>().Select((p, i) => {
            var ctrl = ctrls.FirstOrDefault(c => ci.Equals(S(c["DataSource"]), S(p["ParameterID"])));
            return new JObject { ["id"] = S(p["ParameterID"]), ["type"] = S(p["ParameterType"]) == "" ? (ctrl != null ? S(ctrl["DataType"]) : "nvarchar") : S(p["ParameterType"]),
                ["format"] = ctrl != null ? S(ctrl["FieldFormat"]) : "", ["label"] = S(p["ParameterLabel"]), ["seq"] = ctrl != null && I(ctrl["Seq"]) > 0 ? I(ctrl["Seq"]) : i + 1, ["skipIfEmpty"] = B(p["SkipIfEmpty"]) };
        }).OrderBy(p => I(p["seq"])));
        return new JObject {
            ["queryId"] = S(hdr["QueryID"]), ["description"] = S(hdr["Description"]), ["displayPhrase"] = S(hdr["DisplayPhrase"]),
            ["xCompany"] = B(hdr["XCompany"]), ["updatable"] = B(hdr["Updatable"]), ["extQuery"] = B(hdr["ExtQuery"]),
            ["subqueries"] = subs, ["valueSets"] = new JArray(sets.Select(kv => new JObject { ["id"] = kv.Key, ["items"] = kv.Value })),
            ["parameters"] = parameters,
            ["executeSettings"] = new JArray(Rows("QueryExecuteSetting").OfType<JObject>().Select(e => new JObject { ["id"] = S(e["SettingID"]), ["value"] = S(e["SettingValue"]) })) };
    }

    // ---------- the neutral model -> the SQL the BAQ engine runs ----------
    var tok = new System.Text.RegularExpressions.Regex(@"N?'(?:[^']|'')*'|\[(?:[^\]]|\]\])*\]|\{[^}]*\}|@@?[A-Za-z0-9_#$@]+|[A-Za-z_][A-Za-z0-9_$#]*|--[^\n]*|/\*[\s\S]*?\*/|\s+|.", System.Text.RegularExpressions.RegexOptions.Singleline);
    var identRx = new System.Text.RegularExpressions.Regex("^[A-Za-z_]");
    var dateParts = new HashSet<string>(new[] { "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATENAME", "DATEPART", "DATETRUNC", "DATE_BUCKET" }, StringComparer.OrdinalIgnoreCase);
    // The engine casts a bit calculated field to BIT, unless its formula already is a cast to bit.
    var bitCast = new System.Text.RegularExpressions.Regex(@"^\s*(?:TRY_)?(?:CAST\s*\([\s\S]*\bAS\s+BIT\s*\)|CONVERT\s*\(\s*BIT\s*,[\s\S]*\))\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    var guidRx = new System.Text.RegularExpressions.Regex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
    string Br(string s) { return "[" + s.Replace("]", "]]") + "]"; }
    // A string literal: N'…' only when the text needs Unicode (the column types are nvarchar either way).
    string Str(string v) { return (v.Any(ch => ch > 127) ? "N'" : "'") + v.Replace("'", "''") + "'"; }
    string Render(JObject baq, List<JObject> warnings) {
        var subs = ((baq["subqueries"] as JArray) ?? new JArray()).OfType<JObject>().OrderBy(q => I(q["seq"])).ToList();
        if (subs.Count == 0) throw Fail("R-BAQ-EMPTY", "The BAQ has no subqueries.");
        var byId = new Dictionary<string, JObject>(ci); foreach (var q in subs) byId[S(q["id"])] = q;
        var byName = new Dictionary<string, JObject>(ci); foreach (var q in subs.Where(x => !setOps.Contains(S(x["type"])))) if (!byName.ContainsKey(S(q["name"]))) byName[S(q["name"])] = q;
        var tableIds = new HashSet<string>(subs.SelectMany(q => q["tables"].Select(t => S(t["tableId"]))), ci);
        var paramIds = new HashSet<string>(((baq["parameters"] as JArray) ?? new JArray()).Select(p => S(p["id"])), ci);
        var valueSets = ((baq["valueSets"] as JArray) ?? new JArray()).OfType<JObject>().ToList();
        // Set-operation groups, as Epicor forms them: an inner
        // subquery with an opening bracket heads the set-operation subqueries after it, until one closes the bracket; any
        // other set-operation subquery belongs to the top-level subquery or CTE before it. An inner subquery without a bracket
        // is one some other subquery uses, never a head, even when it comes right before a set operation.
        var group = new Dictionary<JObject, List<JObject>>(); var headOf = new Dictionary<JObject, JObject>();
        var openHeads = new List<JObject>(); JObject baseHead = null, lastPlain = null;
        foreach (var q in subs) {
            var type = S(q["type"]);
            if (!setOps.Contains(type)) {
                group[q] = new List<JObject> { q }; headOf[q] = q; lastPlain = q;
                if (type == "TopLevel" || type == "CTE") { baseHead = q; openHeads.Clear(); }
                else if (S(q["leftP"]).Contains("(")) openHeads.Add(q);
                continue;
            }
            var head = openHeads.Count > 0 ? openHeads[openHeads.Count - 1] : baseHead ?? lastPlain;
            if (head == null) throw Fail("R-BAQ-DOCUMENT", "A " + type + " subquery comes before any subquery it could join.");
            group[head].Add(q); headOf[q] = head;
            var closes = S(q["rightP"]).Count(ch => ch == ')');
            if (closes > 0 && openHeads.Count > 0 && openHeads[openHeads.Count - 1] == head) openHeads.RemoveRange(Math.Max(0, openHeads.Count - closes), Math.Min(closes, openHeads.Count));
        }
        var top = subs.FirstOrDefault(q => S(q["type"]) == "TopLevel");
        if (top == null) throw Fail("R-BAQ-DOCUMENT", "The BAQ has no top-level subquery.");
        var rendering = new HashSet<JObject>();
        var inlining = new HashSet<JToken>();
        var bracketsWarned = new HashSet<string>();

        string Formula(string f, JObject q, int depth) {
            tpCore.deeper(depth);
            var toks = tok.Matches(f ?? "").Cast<System.Text.RegularExpressions.Match>().Select(x => x.Value).ToList(); var sb = new System.Text.StringBuilder();
            var calcs = q["fields"].Where(x => B(x["calculated"])).ToList();
            for (int i = 0; i < toks.Count; i++) {
                var t = toks[i];
                if (t.StartsWith("--", StringComparison.Ordinal) || t.StartsWith("/*", StringComparison.Ordinal)) { sb.Append(' '); continue; }
                if (t.StartsWith("{", StringComparison.Ordinal) && t.Length > 2) {
                    var nm = t.Substring(1, t.Length - 2); JObject h;
                    if (!byName.TryGetValue(nm, out h)) { sb.Append(t); continue; }
                    sb.Append(S(h["type"]) == "CTE" ? Br(nm) : "(" + GroupSql(h, depth + 1) + ")"); continue;
                }
                if (identRx.IsMatch(t)) {
                    int nx = i + 1; while (nx < toks.Count && string.IsNullOrWhiteSpace(toks[nx])) nx++;
                    int pv = i - 1; while (pv >= 0 && string.IsNullOrWhiteSpace(toks[pv])) pv--;
                    bool dotBefore = pv >= 0 && toks[pv] == ".";
                    if (!dotBefore && nx + 1 < toks.Count && toks[nx] == "." && (tableIds.Contains(t) || ci.Equals(t, "Constants"))) {
                        int f2 = nx + 1; while (f2 < toks.Count && string.IsNullOrWhiteSpace(toks[f2])) f2++;
                        if (f2 < toks.Count && identRx.IsMatch(toks[f2])) { sb.Append(ci.Equals(t, "Constants") && !tableIds.Contains(t) ? "@" + toks[f2] : Br(t) + "." + Br(toks[f2])); i = f2; continue; }
                    }
                    bool callNext = nx < toks.Count && toks[nx] == "(";
                    // DATEADD(MONTH, …): a date part is a keyword, never a calculated field named Month.
                    int fn = pv - 1; while (fn >= 0 && string.IsNullOrWhiteSpace(toks[fn])) fn--;
                    bool datePart = pv >= 0 && toks[pv] == "(" && fn >= 0 && dateParts.Contains(toks[fn]);
                    // A calculated field's own name, in its own formula, is a column: SQL can't see a SELECT item's alias there.
                    var calc = !dotBefore && !callNext && !datePart ? calcs.FirstOrDefault(x => ci.Equals(S(x["fieldName"]), t) && !inlining.Contains(x)) : null;
                    if (calc != null) { sb.Append("(" + Calc(calc, q, depth + 1) + ")"); continue; }
                }
                sb.Append(t);
            }
            return sb.ToString();
        }
        string Calc(JToken cf, JObject q, int depth) {
            inlining.Add(cf);
            try { return Formula(S(cf["formula"]), q, depth); } finally { inlining.Remove(cf); }
        }
        string Quote(string v, string dt) {
            var d = (dt ?? "").ToLowerInvariant();
            if (d == "nvarchar" || d == "varchar" || d == "char" || d == "nchar" || d == "") { if (v.Length >= 2 && (v[0] == '\'' || v[0] == '"') && v[v.Length - 1] == v[0]) v = v.Substring(1, v.Length - 2); return Str(v); }
            if (d == "date" || d == "datetime") {
                // A relative date ("today - 2 years") is worked out from the session's date when the BAQ runs.
                var rel = System.Text.RegularExpressions.Regex.Match(v.Trim(), @"^today(?:\s*([+-])\s*(\d+)\s*(day|week|month|year)s?)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (rel.Success) {
                    if (!rel.Groups[1].Success || long.Parse(rel.Groups[2].Value, inv) == 0) return "@Today";
                    return "DATEADD(" + rel.Groups[3].Value.ToLowerInvariant() + ", " + (rel.Groups[1].Value == "-" ? "-" : "") + long.Parse(rel.Groups[2].Value, inv).ToString(inv) + ", @Today)";
                }
                // Epicor keeps a date constant as month/day/year, which the invariant culture reads.
                DateTime when;
                if (DateTime.TryParse(v, inv, System.Globalization.DateTimeStyles.None, out when))
                    return "'" + when.ToString(when.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", inv) + "'";
                return "'" + v.Replace("'", "''") + "'";
            }
            if (d == "bit") { var l = v.Trim().ToLowerInvariant(); return l == "yes" || l == "true" || l == "1" ? "1" : l == "no" || l == "false" || l == "0" ? "0" : v; }
            decimal num; if (decimal.TryParse(v.Trim(), System.Globalization.NumberStyles.Number, inv, out num)) return v.Trim();
            return Str(v);
        }
        string SubRef(string id, string field, int depth) {
            JObject h; if (!byId.TryGetValue(id, out h)) throw Fail("R-BAQ-DOCUMENT", "A condition names a subquery the BAQ doesn't have.");
            h = headOf[h]; var nm = S(h["name"]);
            if (field == "") { var f0 = h["fields"].FirstOrDefault(); field = f0 == null ? "" : S(f0["alias"]); }
            // A one-column subquery is used as it is: (SELECT x FROM …), not wrapped in another SELECT.
            if (S(h["type"]) != "CTE" && h["fields"].Count() == 1 && ci.Equals(S(h["fields"].First()["alias"]), field)) return "(" + GroupSql(h, depth + 1) + ")";
            var from = S(h["type"]) == "CTE" ? Br(nm) : "(" + GroupSql(h, depth + 1) + ") " + Br(nm);
            return "(SELECT " + Br(field) + " FROM " + from + ")";
        }
        string Constant(string name) { return "@" + name; }
        string Value(JToken c, JObject q, int depth) {
            var rv = S(c["rValue"]); var to = S(c["toTableId"]); var tf = S(c["toFieldName"]);
            if (B(c["isConst"])) {
                var bare = rv.TrimStart('@');
                if (rv.StartsWith("@", StringComparison.Ordinal) || paramIds.Contains(bare)) return "@" + bare;
                return Quote(rv, S(c["dataType"]));
            }
            if (ci.Equals(to, "Constants")) return Constant(tf);
            if (ci.Equals(to, "Calculated")) { var cf = q["fields"].FirstOrDefault(x => B(x["calculated"]) && ci.Equals(S(x["fieldName"]), tf)); if (cf == null) throw Fail("R-BAQ-DOCUMENT", "A condition names a calculated field (" + tf + ") the subquery doesn't have."); return "(" + Calc(cf, q, depth + 1) + ")"; }
            if (guidRx.IsMatch(rv)) return SubRef(rv, tf, depth);
            if (to != "" && tf != "") return Br(to) + "." + Br(tf);
            return Formula(rv, q, depth + 1);
        }
        string Left(JToken c, JObject q, int depth) {
            var tid = S(c["tableId"]); var fname = S(c["fieldName"]);
            if (tid == "") return fname;
            if (ci.Equals(tid, "Calculated")) { var cf = q["fields"].FirstOrDefault(x => B(x["calculated"]) && ci.Equals(S(x["fieldName"]), fname)); if (cf == null) throw Fail("R-BAQ-DOCUMENT", "A condition names a calculated field (" + fname + ") the subquery doesn't have."); return "(" + Calc(cf, q, depth + 1) + ")"; }
            return Br(tid) + "." + Br(fname);
        }
        string Crit(JToken c, JObject q, int depth) {
            var left = Left(c, q, depth);
            var op = S(c["compOp"]).Trim(); var opl = op.ToLowerInvariant(); var rv = S(c["rValue"]); var neg = B(c["neg"]); string text;
            Func<string, string> negated = s => neg ? "NOT (" + s + ")" : s;
            switch (opl) {
                case "isnull": return left + (neg ? " IS NOT NULL" : " IS NULL");
                case "exists": {
                    JObject h; if (!byId.TryGetValue(rv, out h)) throw Fail("R-BAQ-DOCUMENT", "EXISTS names a subquery the BAQ doesn't have.");
                    h = headOf[h]; return negated("EXISTS " + (S(h["type"]) == "CTE" ? "(SELECT 1 FROM " + Br(S(h["name"])) + ")" : "(" + GroupSql(h, depth + 1) + ")"));
                }
                case "in": {
                    string rhs;
                    if (guidRx.IsMatch(rv)) rhs = SubRef(rv, S(c["toFieldName"]), depth);
                    else {
                        var vs = valueSets.FirstOrDefault(v => ci.Equals(S(v["id"]), rv));
                        if (vs == null) rhs = "(" + Value(c, q, depth) + ")";
                        else rhs = "(" + string.Join(", ", vs["items"].Select(x => S(c["dataType"]) == "" ? S(x) : Quote(S(x), S(c["dataType"])))) + ")";
                    }
                    return negated(left + " IN " + rhs);
                }
                case "contains": return negated("CONTAINS(" + left + ", " + Str(rv) + ")");
                case "begins": case "begins with": {
                    // BEGINS: the text starts with the value (LIKE value%, the value's own wildcards escaped).
                    var v = Value(c, q, depth);
                    var lit = v.StartsWith("N'", StringComparison.Ordinal) ? 2 : v.StartsWith("'", StringComparison.Ordinal) ? 1 : 0;
                    var pattern = lit > 0 ? v.Substring(0, lit) + v.Substring(lit, v.Length - lit - 1).Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%'" : v + " + '%'";
                    return negated(left + " LIKE " + pattern);
                }
                case "matches": throw Fail("R-BAQ-OP", "MATCHES criteria (BAQ pattern matching) aren't supported yet.");
                case "between": text = left + " BETWEEN " + (B(c["isConst"]) || S(c["toTableId"]) == "" ? Formula(rv, q, depth + 1) : Value(c, q, depth)); return negated(text);
            }
            if (ci.Equals(S(c["toTableId"]), "ALL") || ci.Equals(S(c["toTableId"]), "ANY")) {
                var sr = SubRef(rv, S(c["toFieldName"]), depth);
                return negated(left + " " + op + " " + S(c["toTableId"]).ToUpperInvariant() + " " + sr);
            }
            var known = new HashSet<string>(new[] { "=", "<>", "!=", "<", "<=", ">", ">=", "like", "is distinct from" }, ci);
            if (!known.Contains(op)) throw Fail("R-BAQ-OP", "Criteria with the operator \"" + op + "\" aren't supported.");
            return negated(left + " " + (ci.Equals(op, "like") ? "LIKE" : op.ToUpperInvariant()) + " " + Value(c, q, depth));
        }
        string CritList(IEnumerable<JToken> items, JObject q, int depth) {
            var list = items.ToList();
            return Balanced(list.Select((c, i) => new[] { i == 0 ? "" : " " + (S(c["andOr"]) == "" ? "AND" : S(c["andOr"]).ToUpperInvariant()) + " ", Opens(c), Crit(c, q, depth), Closes(c) }), "the conditions of subquery " + S(q["name"]));
        }
        string Opens(JToken row) { return new string(S(row["leftP"]).Where(ch => ch == '(').ToArray()); }
        string Closes(JToken row) { return new string(S(row["rightP"]).Where(ch => ch == ')').ToArray()); }
        // Items as [connector, "(…", text, "…)"]. BAQ Designer can leave brackets unbalanced (Epicor runs such BAQs), so they're
        // read the natural way: a closing bracket with nothing to close closes a group opened at the start, and an unclosed
        // one closes at the end.
        string Balanced(IEnumerable<string[]> items, string where) {
            var sb = new System.Text.StringBuilder(); int open = 0, before = 0;
            foreach (var it in items) {
                open += it[1].Length;
                if (it[3].Length > open) { before += it[3].Length - open; open = 0; } else open -= it[3].Length;
                sb.Append(it[0] + it[1] + it[2] + it[3]);
            }
            if ((before > 0 || open > 0) && bracketsWarned.Add(where)) tpCore.warn(warnings, "W-BAQ-BRACKETS", "The brackets in " + where + " didn't balance; read as an unmatched closing bracket closing a group opened at the start, and an unclosed one closing at the end.", null);
            return new string('(', before) + sb + new string(')', open);
        }
        string TableRef(JToken t, int depth) {
            var type = S(t["type"]);
            if (type == "SQ") {
                JObject h; if (!byId.TryGetValue(S(t["table"]), out h)) throw Fail("R-BAQ-DOCUMENT", "Subquery table " + S(t["tableId"]) + " points at nothing.");
                h = headOf[h];
                return (S(h["type"]) == "CTE" ? Br(S(h["name"])) : "(" + GroupSql(h, depth + 1) + ")") + " " + Br(S(t["tableId"]));
            }
            if (type == "FN") throw Fail("R-BAQ-TABLETYPE", "Table " + S(t["tableId"]) + " is a table-valued function; the model can't read those.");
            if (S(t["table"]) == "") throw Fail("R-BAQ-DOCUMENT", "Table " + S(t["tableId"]) + " has no database table.");
            return (S(t["schema"]) == "" ? "" : Br(S(t["schema"])) + ".") + Br(S(t["table"])) + " " + Br(S(t["tableId"])) + (S(t["options"]) != "" ? " WITH (" + S(t["options"]) + ")" : "");
        }
        string Side(string table, string field, bool expr, JObject q, int depth) { return expr ? Formula(field, q, depth + 1) : Br(table) + "." + Br(field); }
        string OrderBy(JObject q) {
            var items = q["sortBy"].OrderBy(s => I(s["seq"])).Select(s => {
                var f = q["fields"].FirstOrDefault(x => ci.Equals(S(x["tableId"]), S(s["tableId"])) && ci.Equals(S(x["fieldName"]), S(s["fieldName"])));
                return (f != null ? Br(S(f["alias"])) : Br(S(s["tableId"])) + "." + Br(S(s["fieldName"]))) + (s["asc"] == null || B(s["asc"]) ? "" : " DESC");
            }).ToList();
            var sb = new System.Text.StringBuilder(items.Count > 0 ? " ORDER BY " + string.Join(", ", items) : "");
            if (S(q["offset"]) != "") { if (items.Count == 0) sb.Append(" ORDER BY (SELECT NULL)"); sb.Append(" OFFSET " + S(q["offset"]) + " ROWS" + (S(q["fetch"]) != "" ? " FETCH NEXT " + S(q["fetch"]) + " ROWS ONLY" : "")); }
            return sb.ToString();
        }
        string SelectSql(JObject q, int depth) {
            tpCore.deeper(depth);
            var sb = new System.Text.StringBuilder("SELECT ");
            var clause = S(q["clause"]);
            if (clause.StartsWith("Distinct", StringComparison.OrdinalIgnoreCase)) sb.Append("DISTINCT ");
            if (clause.IndexOf("Top", StringComparison.OrdinalIgnoreCase) >= 0) sb.Append("TOP (" + D(q["top"]).ToString("0.##########", inv) + ")" + (B(q["topPercent"]) ? " PERCENT" : "") + (B(q["topTies"]) ? " WITH TIES" : "") + " ");
            // A formula that's just NULL gets the field's type, so readers don't see an untyped NULL column.
            bool BareNull(JToken f) { return ci.Equals((S(f["formula"]) ?? "").Trim().Trim('(', ')').Trim(), "NULL"); }
            string NullType(JToken f) { var t = S(f["dataType"]); return string.IsNullOrEmpty(t) || !System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Za-z]+$") ? "nvarchar(max)" : t; }
            var fields = q["fields"].OrderBy(f => I(f["seq"])).Select(f => B(f["calculated"]) && BareNull(f)
                ? "CAST(NULL AS " + NullType(f) + ") AS " + Br(S(f["alias"]))
                : B(f["calculated"])
                ? (ci.Equals(S(f["dataType"]), "bit") && !bitCast.IsMatch(S(f["formula"])) ? "CAST((" + Calc(f, q, depth + 1) + ") AS BIT)" : "(" + Calc(f, q, depth + 1) + ")") + " AS " + Br(S(f["alias"]))
                : Br(S(f["tableId"])) + "." + Br(S(f["fieldName"])) + " AS " + Br(S(f["alias"]))).ToList();
            if (fields.Count == 0) throw Fail("R-BAQ-DOCUMENT", "Subquery " + S(q["name"]) + " has no columns.");
            sb.Append(string.Join(", ", fields));
            var rels = q["relations"].ToList();
            // Seq order, except that a table joins after the tables its relations name, so its ON has all of them:
            // BAQ Designer can list a table before one it joins to (PartBin before the PartWhse it joins, or a JobHead
            // joined to PartLot and to PartLot_UD before PartLot_UD). Next is the first table whose every relation as the child
            // names a placed parent; else the first with any relation to a placed table; a cross join only if none has.
            var tables = new List<JToken>();
            {
                var left = q["tables"].OrderBy(t => I(t["seq"])).ToList();
                var placed = new List<string>();
                bool Linked(JToken t) { return rels.Any(r => ci.Equals(S(r["child"]), S(t["tableId"])) && placed.Contains(S(r["parent"]), ci) || ci.Equals(S(r["parent"]), S(t["tableId"])) && placed.Contains(S(r["child"]), ci)); }
                bool Complete(JToken t) { return rels.Where(r => ci.Equals(S(r["child"]), S(t["tableId"]))).All(r => placed.Contains(S(r["parent"]), ci)); }
                while (left.Count > 0) {
                    var next = tables.Count == 0 ? left[0] : left.FirstOrDefault(t => Linked(t) && Complete(t)) ?? left.FirstOrDefault(Linked) ?? left[0];
                    tables.Add(next); placed.Add(S(next["tableId"])); left.Remove(next);
                }
            }
            var tcrit = q["criteria"].Where(c => I(c["criteriaType"]) == 2).ToList();
            var whereExtra = new List<string>();
            if (tables.Count > 0) {
                sb.Append(" FROM " + TableRef(tables[0], depth));
                var seen = new List<string> { S(tables[0]["tableId"]) };
                var tc0 = tcrit.Where(c => ci.Equals(S(c["tableId"]), S(tables[0]["tableId"]))).ToList(); if (tc0.Count > 0) whereExtra.Add("(" + CritList(tc0, q, depth) + ")");
                for (int i = 1; i < tables.Count; i++) {
                    var t = tables[i]; var tid = S(t["tableId"]);
                    // Every relation between this table and the ones placed is part of the join (BAQ Designer ANDs them);
                    // the first one decides the join type.
                    var matched = rels.Where(r => ci.Equals(S(r["child"]), tid) && seen.Contains(S(r["parent"]), ci)).Select(r => new { r, reversed = false })
                        .Concat(rels.Where(r => ci.Equals(S(r["parent"]), tid) && seen.Contains(S(r["child"]), ci)).Select(r => new { r, reversed = true })).ToList();
                    var rel = matched.Count > 0 ? matched[0].r : null;
                    bool reversed = matched.Count > 0 && matched[0].reversed;
                    var tc = tcrit.Where(c => ci.Equals(S(c["tableId"]), tid)).ToList();
                    if (rel == null) { sb.Append(" CROSS JOIN " + TableRef(t, depth)); if (tc.Count > 0) whereExtra.Add("(" + CritList(tc, q, depth) + ")"); }
                    else {
                        var jt = S(rel["joinType"]); if (reversed) jt = jt == "LeftOuter" ? "RightOuter" : jt == "RightOuter" ? "LeftOuter" : jt;
                        sb.Append(" " + (jt == "Inner" ? "INNER JOIN" : jt == "LeftOuter" ? "LEFT OUTER JOIN" : jt == "RightOuter" ? "RIGHT OUTER JOIN" : jt == "FullOuter" ? "FULL OUTER JOIN" : "INNER JOIN") + " " + TableRef(t, depth) + " ON ");
                        var groups = new List<string>();
                        foreach (var mr in matched) {
                        rel = mr.r;
                        var pieces = new List<string[]>();
                        foreach (var rf in rel["fields"].OrderBy(x => I(x["seq"]))) {
                            var opr = S(rf["compOp"]).Trim(); var opl = opr.ToLowerInvariant();
                            string pair;
                            var parent = Side(S(rel["parent"]), S(rf["parentField"]), B(rf["parentIsExpr"]), q, depth);
                            if (opl == "is") pair = parent + (ci.Equals(S(rf["childField"]).Trim(), "NULL") ? " IS NULL" : " IS " + S(rf["childField"]));
                            else if (opl == "in") pair = parent + " IN " + (B(rf["childIsExpr"]) ? Formula(S(rf["childField"]), q, depth + 1) : "(" + Br(S(rel["child"])) + "." + Br(S(rf["childField"])) + ")");
                            else pair = parent + " " + (opl == "like" ? "LIKE" : opl == "between" ? "BETWEEN" : opr) + " " + Side(S(rel["child"]), S(rf["childField"]), B(rf["childIsExpr"]), q, depth);
                            pieces.Add(new[] { pieces.Count == 0 ? "" : " " + (S(rf["andOr"]) == "" ? "AND" : S(rf["andOr"]).ToUpperInvariant()) + " ", Opens(rf), B(rf["neg"]) ? "NOT (" + pair + ")" : pair, Closes(rf) });
                        }
                        groups.Add(rel["fields"].Any() ? Balanced(pieces, "the join to " + tid + " in subquery " + S(q["name"])) : "1 = 1");
                        }
                        // One relation reads as before; several are each bracketed and ANDed.
                        var on = new System.Text.StringBuilder(groups.Count == 1 ? groups[0] : string.Join(" AND ", groups.Select(x => "(" + x + ")")));
                        if (tc.Count > 0) on.Append(" AND (" + CritList(tc, q, depth) + ")");
                        sb.Append(on.ToString());
                    }
                    seen.Add(tid);
                }
            }
            var where = q["criteria"].Where(c => I(c["criteriaType"]) == 0).OrderBy(c => I(c["seq"])).ToList();
            var parts = new List<string>(whereExtra); if (where.Count > 0) parts.Add("(" + CritList(where, q, depth) + ")");
            if (parts.Count > 0) sb.Append(" WHERE " + string.Join(" AND ", parts));
            var gb = q["fields"].Where(f => B(f["groupBy"])).Select(f => B(f["calculated"]) ? "(" + Calc(f, q, depth + 1) + ")" : Br(S(f["tableId"])) + "." + Br(S(f["fieldName"])))
                .Concat(q["groupBy"].OrderBy(g => I(g["seq"])).Select(g => Formula(S(g["expression"]), q, depth + 1))).ToList();
            if (gb.Count > 0) sb.Append(" GROUP BY " + string.Join(", ", gb));
            var having = q["criteria"].Where(c => I(c["criteriaType"]) == 1).OrderBy(c => I(c["seq"])).ToList();
            if (having.Count > 0) sb.Append(" HAVING " + CritList(having, q, depth));
            if (S(q["type"]) != "TopLevel" && (clause.IndexOf("Top", StringComparison.OrdinalIgnoreCase) >= 0 || S(q["offset"]) != "") && q["sortBy"].Any()) sb.Append(OrderBy(q));
            return sb.ToString();
        }
        string GroupSql(JObject h, int depth) {
            tpCore.deeper(depth);
            if (!rendering.Add(h)) throw Fail("R-BAQ-DOCUMENT", "Subquery " + S(h["name"]) + " refers to itself (only a CTE can).");
            try {
                var rows = group[h]; var pieces = new List<string[]>();
                // Brackets only mean something inside one set operation: an opening one left on a subquery that's no longer
                // in a union, or closing ones on the next subquery, are balanced within the set operation (Balanced).
                for (int i = 0; i < rows.Count; i++) {
                    var q = rows[i]; var lp = Opens(q); var rp = Closes(q);
                    if (rows.Count > 1 && S(h["type"]) == "InnerSubQuery") { if (i == 0 && lp.Length > 0) lp = lp.Substring(1); if (i == rows.Count - 1 && rp.Length > 0) rp = rp.Substring(1); }
                    var t = S(q["type"]);
                    var sel = SelectSql(q, depth + 1);
                    if (rows.Count > 1 && t != "TopLevel" && (S(q["clause"]).IndexOf("Top", StringComparison.OrdinalIgnoreCase) >= 0 || S(q["offset"]) != "") && q["sortBy"].Any()) sel = "(" + sel + ")";
                    pieces.Add(new[] { i == 0 ? "" : t == "Union" ? " UNION " : t == "UnionAll" ? " UNION ALL " : t == "Except" ? " EXCEPT " : " INTERSECT ", lp, sel, rp });
                }
                return Balanced(pieces, "subquery " + S(h["name"]) + "'s set operation");
            } finally { rendering.Remove(h); }
        }
        // CTEs in order; a CTE may refer to itself (recursive) or to earlier CTEs by name.
        var ctes = subs.Where(x => S(x["type"]) == "CTE").ToList();
        var stmt = new System.Text.StringBuilder();
        if (ctes.Count > 0) {
            stmt.Append("WITH " + string.Join(", ", ctes.Select(h => {
                rendering.Clear();
                // No column list: every column is aliased in the SELECT already.
                return Br(S(h["name"])) + " AS (" + GroupSqlCte(h) + ")";
            })) + " ");
        }
        string GroupSqlCte(JObject h) { return GroupSql(h, 1); }
        rendering.Clear();
        stmt.Append(GroupSql(top, 1));
        if (top["sortBy"].Any() || S(top["offset"]) != "") stmt.Append(OrderBy(top));
        var option = ((baq["executeSettings"] as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault(e => ci.Equals(S(e["id"]), "QueryOption") || ci.Equals(S(e["id"]), "QueryHint"));
        if (option != null && S(option["value"]).Trim() != "") stmt.Append(" OPTION (" + S(option["value"]).Trim().TrimStart('(').TrimEnd(')') + ")");
        return stmt.ToString();
    }

    // ---------- the model ----------
    string Logical(string baqType) {
        var t = (baqType ?? "").ToLowerInvariant();
        if (t == "int") return "int"; if (t == "bigint") return "long"; if (t == "decimal") return "decimal"; if (t == "bit") return "bool";
        if (t == "date") return "date"; if (t == "datetime") return "datetime"; if (t == "uniqueidentifier") return "guid";
        return "string";
    }
    JObject Read(JObject baq, JObject options, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        if (baq == null) throw Fail("R-BAQ-EMPTY", "There's no BAQ to read.");
        if (baq["subqueries"] == null && (baq["QuerySubQuery"] != null || baq["QuerySubQueryDesigner"] != null)) baq = FromDesigner(baq);
        if (B(baq["extQuery"])) throw Fail("R-BAQ-EXTERNAL", "External BAQs read another data source; the model can't say that.");
        if (B(baq["updatable"])) tpCore.warn(warnings, "W-BAQ-UPDATABLE", "This is an updatable BAQ: its query is read, its update settings aren't.", null);
        var sql = Render(baq, warnings);
        // W-CONSTANT says a SQL author's @Today is a BAQ constant; in a BAQ it already is one.
        var read = new List<JObject>();
        var model = tpSqlRead.read(sql, options ?? new JObject(), lookup, read);
        warnings.AddRange(read.Where(w => S(w["code"]) != "W-CONSTANT"));
        // A BAQ always reads the current company's rows, unless it's cross-company.
        model["scope"] = new JObject { ["company"] = B(baq["xCompany"]) ? "any" : "current" };
        var given = ((baq["parameters"] as JArray) ?? new JArray()).OfType<JObject>().ToList();
        if (model["parameters"] is JArray mp)
            foreach (var p in mp.OfType<JObject>()) {
                var b = given.FirstOrDefault(g => ci.Equals(S(g["id"]), S(p["name"])));
                if (b == null) continue;
                p["type"] = Logical(S(b["type"]));
                if (B(b["skipIfEmpty"])) tpCore.warn(warnings, "W-BAQ-SKIPIFEMPTY", "In Epicor, conditions on @" + S(b["id"]) + " are skipped when it's empty; here they always apply.", null);
            }
        var ann = new JObject { ["queryId"] = S(baq["queryId"]), ["description"] = S(baq["description"]) };
        var top = ((JArray)baq["subqueries"]).OfType<JObject>().FirstOrDefault(q => S(q["type"]) == "TopLevel");
        if (top != null) ann["columns"] = new JArray(top["fields"].OrderBy(f => I(f["seq"])).Select(f => new JObject { ["alias"] = S(f["alias"]), ["label"] = S(f["label"]), ["format"] = S(f["format"]), ["dataType"] = S(f["dataType"]) }));
        var annotations = (model["annotations"] as JObject) ?? new JObject();
        annotations["baq"] = ann; model["annotations"] = annotations;
        return model;
    }
    return (FromDesigner, Render, Read);
})();
