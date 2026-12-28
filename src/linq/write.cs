// LINQ writer (src/linq/write.cs): the query model as C# LINQ that EF Core 10 in Epicor translates into SQL with the
// same meaning (docs/SEMANTICS.md, docs/languages/LINQ.md). Refuses what it can't say faithfully (R-LINQ-*).
// Needs: tpCore. Exposes tpLinqWrite: write(model, options, lookup, warnings) -> { code, parameters, columns, notes }.
// Two dialects (option ef, else the catalog's answer to "ef", else "core"): "core", EF Core LINQ; "ef6", Entity
// Framework 6 LINQ for the Epicor versions on EF6, whose output adds ef: "ef6" and prelude: C# statements the caller
// runs before the query (the values EF Core works out in C# itself, which EF6 can't). An EF6 write is written as its
// parts (rows, values, an INSERT's entity), without EF Core's set-based statement; the caller carries it out.
// Options (the dialect hooks): db (the context, default "Db"), company / user / plant (C# for the session values, default
// Session.CompanyID / UserID / PlantID), scope ("explicit": write company predicates, the default; "guard": the caller
// applies company scope, so none are written), companies (C# for a list of companies: company scope means any of them),
// noTracking (add .AsNoTracking() to every table), session (the object whose
// properties are the other session values, default Session: Session.WorkstationID, …).
// Also exposes session: the BAQ constants that are Epicor session values, by every BAQ spelling, to Session's property name
// (the LINQ reader reads those properties back).
var tpLinqWrite = new Func<(Func<JObject, JObject, Func<string, JObject, JToken>, List<JObject>, JObject> write, Dictionary<string, string> session)>(() => {
    var tpLinqSession = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
        ["CompanyName"] = "CompanyName", ["CurCompName"] = "CompanyName", ["CurrentCompanyName"] = "CompanyName", ["CountryCode"] = "CountryCode",
        ["DefaultUOM"] = "DefaultUOM", ["DefUM"] = "DefaultUOM", ["DefaultUM"] = "DefaultUOM", ["EmployeeID"] = "EmployeeID", ["CurrentEmployeeID"] = "EmployeeID",
        ["LanguageID"] = "LanguageID", ["CurLangID"] = "LanguageID", ["CurrentLanguageID"] = "LanguageID", ["ProductCode"] = "ProductCode",
        ["VersionString"] = "VersionString", ["WorkstationDescription"] = "WorkstationDescription", ["WorkstationID"] = "WorkstationID", ["IsMultiTenant"] = "IsMultiTenant"
    };
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    var ci = StringComparer.OrdinalIgnoreCase;
    var keywords = new HashSet<string>(("abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally "
        + "fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte "
        + "sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while from where select group into "
        + "orderby join let on equals by ascending descending var").Split(' '), StringComparer.Ordinal);
    string Ident(string name) {
        var s = System.Text.RegularExpressions.Regex.Replace(name ?? "", "[^A-Za-z0-9_]", "_");
        if (s.Length == 0 || char.IsDigit(s[0])) s = "_" + s;
        return keywords.Contains(s) ? "@" + s : s;
    }
    string CsType(string logical) {
        switch (logical) {
            case "string": return "string"; case "int": return "int"; case "long": return "long"; case "short": return "short"; case "byte": return "byte";
            case "decimal": return "decimal"; case "double": return "double"; case "float": return "float"; case "bool": return "bool";
            case "date": case "datetime": return "DateTime"; case "datetimeoffset": return "DateTimeOffset"; case "time": return "TimeSpan"; case "guid": return "Guid";
            case "binary": return "byte[]"; default: return null;
        }
    }
    bool IsValueType(string logical) { return logical != null && logical != "string" && logical != "binary" && logical != "null"; }
    string Str(string s) {
        var sb = new System.Text.StringBuilder("\"");
        foreach (var ch in s) {
            switch (ch) {
                case '"': sb.Append("\\\""); break; case '\\': sb.Append("\\\\"); break; case '\n': sb.Append("\\n"); break; case '\r': sb.Append("\\r"); break; case '\t': sb.Append("\\t"); break;
                default: if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4", inv)); else sb.Append(ch); break;
            }
        }
        return sb.Append('"').ToString();
    }

    JObject Write(JObject input, JObject options, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var opts = options ?? new JObject();
        // Expressions a CASE has just tested: after WHEN x IS NULL THEN …, and in the THEN of WHEN x IS NOT NULL, x isn't NULL.
        var notNull = new Dictionary<string, int>(StringComparer.Ordinal);
        var liftedValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // String functions written as instance methods (s.TrimStart()), which throw on a NULL s that C# works out itself
        // (a value known before the query); plainCalls: the calls being written without their NULL test, inside it.
        var localNullKeeping = new HashSet<string>(StringComparer.Ordinal) { "len", "left", "right", "substring", "upper", "lower", "ltrim", "rtrim", "trim", "replace", "charindex" };
        var plainCalls = new HashSet<JObject>();
        string Opt(string name, string otherwise) { var v = opts[name]; return v != null && v.Type == JTokenType.String ? (string)v : otherwise; }
        var db = Opt("db", "Db");
        var companyExpr = Opt("company", "Session.CompanyID");
        // companies: C# for a list of companies; company scope (and Company = the current company) then means any of them.
        var companiesExpr = Opt("companies", null);
        var guardScope = Opt("scope", "explicit") == "guard";
        var noTracking = opts["noTracking"] != null && opts["noTracking"].Type == JTokenType.Boolean && (bool)opts["noTracking"];
        if (lookup == null) throw tpCore.refuse("R-CATALOG", "Writing LINQ needs a catalog: EF's names and the tables' company keys.", null);
        var notes = new List<string>();
        Exception No(string code, string message, JToken at) { return tpCore.refuse(code, message, at is JObject o ? o["span"] as JObject : null); }
        string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
        bool B(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
        // The dialect: the ef option, else what the catalog says (the live EF6 catalog answers "ef6"), else EF Core.
        var efName = Opt("ef", null);
        if (efName == null) {
            JToken efAnswer = null;
            try { efAnswer = lookup("ef", new JObject()); } catch (InvalidOperationException) { efAnswer = null; }
            efName = S(efAnswer) ?? "core";
        }
        if (efName != "core" && efName != "ef6") throw No("R-UNKNOWNOPTION", "The ef option is \"core\" (EF Core) or \"ef6\" (Entity Framework 6), not \"" + efName + "\".", null);
        bool ef6 = efName == "ef6";

        // Bind (names, stars, types), make aliases unique (C# range variables can't be reused in nested queries), and
        // say company scope explicitly unless the caller's guard applies it.
        var model = tpCore.bind(input, lookup, warnings);
        // EF6 has no set-based UPDATE or DELETE (ExecuteUpdate, ExecuteDelete) and no AddRange on the Epicor ObjectContext:
        // an EF6 write is written as its parts (the rows, each SET column's value, an INSERT's rows and entity), which the
        // caller carries out row by row (MODEL.md section 10; docs/languages/LINQ.md, "EF6").
        // A top-1-per-group mark is this writer's own (MarkTopOne, below): one in the input isn't validated as a model is,
        // so it is dropped, never written.
        foreach (var noted in Nodes(model)) if (noted["annotations"]?["linq"] is JObject inputNotes) inputNotes.Remove("top1");
        if (model["with"] is JArray withs) foreach (var c in withs.OfType<JObject>()) if (B(c["recursive"])) throw No("R-LINQ-RECURSIVE", "LINQ can't say a recursive CTE (" + S(c["name"]) + ").", c);
        var taken = new HashSet<string>(ci);
        // The lambda variable of NoSurrogates' test, named once (from taken) when first needed.
        string surrogateVar = null;
        // An INSERT column whose rows are all literals, each already checked at conversion (Assign skips its length check).
        bool literalsChecked = false;
        // The conversion layer's helper prefix and the helpers used (Helper, below).
        string helperPrefix = null;
        var helpersUsed = new SortedDictionary<int, string>();
        // The caller's own names (every identifier in its options' C#, other than a member after a dot: db, company,
        // companies, user, plant, session, "(tpV1)" as well as "tpV1") are taken too, so no alias, lambda or prelude local
        // (tpV1, …) is named the same and hides them.
        foreach (var callerText in new[] { db, companyExpr, companiesExpr, Opt("user", null), Opt("plant", null), Opt("session", null) }) {
            if (callerText == null) continue;
            foreach (System.Text.RegularExpressions.Match id in System.Text.RegularExpressions.Regex.Matches(callerText, @"(?<![.A-Za-z0-9_@])@?([A-Za-z_][A-Za-z0-9_]*)", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                taken.Add(id.Groups[1].Value);
        }
        model = tpCore.renameAliases(model, Fresh);
        // EF6's prelude: a value EF Core works out in C# before the query (a parameter parsed, a rounded CAST, a date
        // literal) is a local here (tpV1, …), computed by the caller before the query; EF6 sends a local as a parameter.
        // hoisting: writing such a value, as plain C# (EF Core's own forms, since C# runs it).
        var prelude = new List<string>();
        var hoisted = new Dictionary<string, string>(StringComparer.Ordinal);
        bool hoisting = false;
        // The BAQ constants that read the database's clock: EF Core translates DateTime.Today and DateTime.Now in SQL, so
        // a value made from them is never worked out in the prelude.
        var clockConstants = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Today", "Now", "Tomorrow", "Yesterday", "FirstDayOfMonth", "LastDayOfMonth", "FirstDayOfNextMonth", "LastDayOfNextMonth", "FirstDayOfPrevMonth", "LastDayOfPrevMonth", "Year", "Month", "Day", "CurrentTime" };
        if (S(model["scope"]["company"]) == "current" && !guardScope) model = tpCore.lowerScope(model, lookup);
        if (S(model["scope"]["company"]) == "current" && guardScope) notes.Add("Company scope is left to the caller's guard.");
        // What LINQ can't say directly, said as model it can (docs/SEMANTICS.md): FULL joins, top 1 per group,
        // FORMAT's date patterns and window functions over the same rows. Each rewrite keeps SQL's rows.
        var paramTypes = new Dictionary<string, string>(ci);
        LowerFullJoins(model); MarkTopOne(model); LowerFormats(model); LowerWindows(model);
        // An INSERT … VALUES number into a decimal column: its row member is the number's text as written, converted by
        // the conversion layer like quoted text (DecText at the column's type), never a C# decimal literal (which
        // rounds past 28 digits before anything else sees it). A float literal (1e2) keeps its type: C# reads it to the
        // same double, and the layer's DecFloat converts that. Whether the numbers of one VALUES column, typed across
        // its rows as SQL Server types them, keep every value exactly: an integer literal is int (decimal(10,0) beside
        // a decimal) when it fits int, and numeric(digits,0) when it doesn't; a decimal literal is decimal(p,s) with s
        // its digits after the point. The column's type is decimal(max(p - s) + max(s), max(s)), so every value
        // converts to it unchanged unless that passes 38 digits, where SQL Server lowers the scale and rounds. Only
        // then are the rows refused.
        bool RowsTypeExactly(IEnumerable<string> literals) {
            int whole = 0, frac = 0; bool allInt = true;
            foreach (var raw in literals) {
                var t = (raw ?? "").Trim().TrimStart('+', '-');
                var pt = t.IndexOf('.');
                var w = (pt < 0 ? t : t.Substring(0, pt)).TrimStart('0');
                var f = pt < 0 ? "" : t.Substring(pt + 1);
                if (pt < 0) { long n; whole = Math.Max(whole, long.TryParse(w.Length == 0 ? "0" : w, System.Globalization.NumberStyles.None, inv, out n) && n <= int.MaxValue ? 10 : w.Length); }
                else { allInt = false; whole = Math.Max(whole, w.Length); frac = Math.Max(frac, f.Length); }
            }
            return allInt || whole + frac <= 38;
        }
        // An INSERT row's number into a decimal or money column must fit the column's precision and scale exactly: a
        // number with more places (trailing zeros don't count) or more whole digits than the column holds is refused,
        // never rounded. Plain and lifted rows both come here, with the number as written, so a lifted row is refused
        // at conversion as a plain one is.
        void ExactAtScale(string digits, (string kind, int p, int s, int len)? shape, string col, JToken at) {
            if (shape == null || shape.Value.kind == "text" || digits == null) return;
            if (shape.Value.kind != "decimal" && shape.Value.kind != "money" && shape.Value.kind != "smallmoney") return;
            var t = digits.Trim().TrimStart('+', '-');
            var pt = t.IndexOf('.');
            var whole = (pt < 0 ? t : t.Substring(0, pt)).TrimStart('0').Length;
            if (whole > shape.Value.p - shape.Value.s)
                throw No("R-LINQ-TYPE", "This INSERT gives column " + col + " the value " + digits.Trim() + ", which has " + whole.ToString(inv) + " digits before the point; the column holds " + (shape.Value.p - shape.Value.s).ToString(inv) + " (SQL Server refuses it as an overflow).", at);
            if (pt < 0) return;
            var places = t.Substring(pt + 1).TrimEnd('0').Length;
            if (places > shape.Value.s)
                throw No("R-LINQ-TYPE", "This INSERT gives column " + col + " the value " + digits.Trim() + ", which has " + places.ToString(inv) + " places after the point; the column holds " + shape.Value.s.ToString(inv) + ", so it would be rounded. Write it with at most " + shape.Value.s.ToString(inv) + " places.", at);
        }
        const string RowsRoundText ="numbers that SQL Server types together as more than 38 digits, so it would round them before storing. Insert those rows one at a time.";
        if (model["write"] is JObject insertWrite && S(insertWrite["kind"]) == "insert" && model["query"] is JObject insertQuery) {
            var targetColumns = ((lookup("columns", new JObject { ["schema"] = S(insertWrite["schema"]), ["table"] = S(insertWrite["name"]) }) as JArray) ?? new JArray()).OfType<JObject>().ToList();
            var insertNames = ((insertWrite["columns"] as JArray) ?? new JArray()).Select(x => (string)x).ToList();
            // Only a column whose every row is a number literal or NULL: SQL types a VALUES column across its rows first
            // (VALUES (1.5), ('2.34') is decimal(2,1), storing 2.3), so a column that mixes numbers with anything else
            // keeps its form, and the writer's own rules refuse it.
            var rowSources = Branches(insertQuery);
            (JToken node, bool negative, string value)? NumberAt(JObject branch, int i) {
                if (branch["from"] != null || !(branch["items"] is JArray rowItems) || i >= rowItems.Count) return null;
                JToken n = rowItems[i]?["expr"]; bool negative = false;
                while (S(n?["kind"]) == "unary" && (S(n["op"]) == "neg" || S(n["op"]) == "plus")) { if (S(n["op"]) == "neg") negative = !negative; n = n["operand"]; }
                var lt = S(n?["type"]); var value = S(n?["value"]) ?? "";
                if (S(n?["kind"]) != "literal" || !(lt == "decimal" || lt == "int" || lt == "long" || lt == "short" || lt == "byte" || lt == "null")) return null;
                if (value.StartsWith("-", StringComparison.Ordinal)) { negative = !negative; value = value.Substring(1); }
                return (n, negative, value);
            }
            for (int i = 0; i < insertNames.Count; i++) {
                var target = targetColumns.FirstOrDefault(c => ci.Equals(S(c["name"]), insertNames[i]));
                if (target == null || tpCore.logicalType(S(target["sqlType"])) != "decimal") continue;
                var numbers = rowSources.Select(b => NumberAt(b, i)).ToList();
                if (numbers.Any(x => x == null)) continue;
                // Rows whose numbers SQL Server types together as more than 38 digits: it lowers the scale and rounds
                // (RowsTypeExactly). Refused, as the writer refuses the same rows lifted. Other shapes mix freely.
                if (!RowsTypeExactly(numbers.Where(x => S(x.Value.node["type"]) != "null").Select(x => x.Value.value)))
                    throw No("R-LINQ-TYPE", "The rows of this INSERT give column " + insertNames[i] + " " + RowsRoundText, insertWrite);
                foreach (var x in numbers.Where(x => S(x.Value.node["type"]) != "null"))
                    ExactAtScale((x.Value.negative ? "-" : "") + x.Value.value, StoreShape(S(target["sqlType"])), insertNames[i], insertWrite);
                for (int r = 0; r < rowSources.Count; r++) {
                    if (S(numbers[r].Value.node["type"]) == "null") continue;
                    ((JObject)((JArray)rowSources[r]["items"])[i])["expr"] = new JObject { ["kind"] = "literal", ["type"] = "string", ["value"] = (numbers[r].Value.negative ? "-" : "") + numbers[r].Value.value };
                }
            }
        }
        model = tpCore.bind(model, lookup, new List<JObject>());   // types for anything lowering added
        var ctes = new Dictionary<string, JObject>(ci);
        if (model["with"] is JArray cteList) foreach (var c in cteList.OfType<JObject>()) ctes[S(c["name"])] = (JObject)c["query"];

        // Parameters: C# variables, typed from the model, or from what they're compared with.
        var parameters = new JArray();
        var paramVars = new Dictionary<string, string>(ci);
        var writerLambdas = new HashSet<string>(StringComparer.Ordinal) { "x", "r", "g", "s" };
        if (model["parameters"] is JArray ps) foreach (var p in ps.OfType<JObject>()) {
            var name = S(p["name"]); var v = Ident(char.ToLowerInvariant(name[0]) + name.Substring(1)); int n = 2;
            // Not an alias, and not a lambda parameter this writer writes itself (x, r, g, s; Fresh's names are kept apart by
            // adding the variable to taken): C# refuses a local and a lambda parameter of the same name
            // (CS0136).
            while (paramVars.Values.Contains(v) || taken.Contains(v.TrimStart('@')) || writerLambdas.Contains(v.TrimStart('@'))) v = v + (n++).ToString(inv);
            taken.Add(v.TrimStart('@'));
            paramVars[name] = v; if (S(p["type"]) != null) paramTypes[name] = S(p["type"]);
            // A lifted literal (liftLiterals) is a value the query had, never NULL: '-' + x stays as safe as it was.
            if (B(p["lifted"]) && p["value"] != null && p["value"].Type != JTokenType.Null) liftedValues.Add(name);
        }
        {
            var stack = new Stack<JToken>(); stack.Push(model["query"]); if (model["with"] != null) stack.Push(model["with"]);
            while (stack.Count > 0) {
                var t = stack.Pop();
                if (t is JArray a) { foreach (var x in a) stack.Push(x); continue; }
                var o = t as JObject; if (o == null) continue;
                if ((S(o["kind"]) == "compare" || S(o["kind"]) == "like") && o["left"] != null) {
                    foreach (var (side, other) in new[] { (o["left"], o["right"]), (o["right"], o["left"]) })
                        if (S(side?["kind"]) == "param" && !paramTypes.ContainsKey(S(side["name"])) && S(other?["type"]) != null && S(other["type"]) != "null") {
                            paramTypes[S(side["name"])] = S(other["type"]);
                            tpCore.warn(warnings, "W-PARAMTYPE", "Parameter " + S(side["name"]) + " was typed " + S(other["type"]) + " from what it's compared with.", null);
                        }
                }
                if (S(o["kind"]) == "in" && S(o["operand"]?["kind"]) == "column" && o["list"] is JArray lst)
                    foreach (var x in lst) if (S(x["kind"]) == "param" && !paramTypes.ContainsKey(S(x["name"]))) paramTypes[S(x["name"])] = S(o["operand"]["type"]) ?? "string";
                // BETWEEN takes the operand's type; DATEADD's date and TOP / OFFSET / FETCH counts are what they must be.
                if (S(o["kind"]) == "between" && S(o["operand"]?["type"]) != null)
                    foreach (var x in new[] { o["low"], o["high"] }) if (S(x?["kind"]) == "param" && !paramTypes.ContainsKey(S(x["name"]))) paramTypes[S(x["name"])] = S(o["operand"]["type"]);
                if (S(o["kind"]) == "call" && S(o["fn"]) == "dateadd" && o["args"] is JArray da && da.Count == 3) {
                    if (S(da[2]["kind"]) == "param" && !paramTypes.ContainsKey(S(da[2]["name"]))) paramTypes[S(da[2]["name"])] = "datetime";
                    if (S(da[1]["kind"]) == "param" && !paramTypes.ContainsKey(S(da[1]["name"]))) paramTypes[S(da[1]["name"])] = "int";
                }
                foreach (var f in new[] { "offset", "fetch" }) if (S(o[f]?["kind"]) == "param" && !paramTypes.ContainsKey(S(o[f]["name"]))) paramTypes[S(o[f]["name"])] = "int";
                if (o["top"] is JObject topNode && S(topNode["count"]?["kind"]) == "param" && !paramTypes.ContainsKey(S(topNode["count"]["name"]))) paramTypes[S(topNode["count"]["name"])] = "int";
                // A parameter CAST straight to a type (CAST(@big AS int)) takes that type: an untyped one would be
                // declared a string, which C# can't cast to a number (the comparison's group 17).
                if (S(o["kind"]) == "cast" && S(o["operand"]?["kind"]) == "param" && S(o["operand"]["type"]) == null && S(o["to"]?["type"]) != null
                    && !paramTypes.ContainsKey(S(o["operand"]["name"]) ?? "")) {
                    paramTypes[S(o["operand"]["name"])] = S(o["to"]["type"]);
                    tpCore.warn(warnings, "W-PARAMTYPE", "Parameter " + S(o["operand"]["name"]) + " was typed " + S(o["to"]["type"]) + " from the CAST it is in.", null);
                }
                foreach (var p in o.Properties()) stack.Push(p.Value);
            }
        }
        // A parameter assigned straight to a column (SET X = @p, or a row of an INSERT) takes the column's type, as one compared
        // with a column does.
        if (model["write"] is JObject typingWrite && model["query"] is JObject typingQuery) {
            string ColumnLogical(string schema, string table, string col) {
                var c = ((lookup("columns", new JObject { ["schema"] = schema, ["table"] = table }) as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault(x => ci.Equals(S(x["name"]), col));
                return c == null ? null : tpCore.logicalType(S(c["sqlType"]));
            }
            void TypeFrom(JToken item, string logical) {
                if (S(item?["kind"]) == "param" && S(item["type"]) == null && logical != null && !paramTypes.ContainsKey(S(item["name"]) ?? "")) {
                    paramTypes[S(item["name"])] = logical;
                    tpCore.warn(warnings, "W-PARAMTYPE", "Parameter " + S(item["name"]) + " was typed " + logical + " from the column it is assigned to.", null);
                }
            }
            var wk = S(typingWrite["kind"]);
            if (wk == "update" && typingQuery["from"] is JObject ufrom && typingWrite["set"] is JArray uset && typingQuery["items"] is JArray uitems)
                for (int i = 0; i < uset.Count && i < uitems.Count; i++) TypeFrom(uitems[i]?["expr"], ColumnLogical(S(ufrom["schema"]), S(ufrom["name"]), (string)uset[i]));
            if (wk == "insert" && typingWrite["columns"] is JArray icols) {
                var stackB = new Stack<JObject>(); stackB.Push(typingQuery);
                while (stackB.Count > 0) {
                    var b = stackB.Pop();
                    if (S(b["kind"]) == "setop") { stackB.Push((JObject)b["right"]); stackB.Push((JObject)b["left"]); continue; }
                    if (b["items"] is JArray bitems) for (int i = 0; i < icols.Count && i < bitems.Count; i++) TypeFrom(bitems[i]?["expr"], ColumnLogical(S(typingWrite["schema"]), S(typingWrite["name"]), (string)icols[i]));
                }
            }
        }
        foreach (var kv in paramVars) {
            string type;
            if (!paramTypes.TryGetValue(kv.Key, out type)) { type = "string"; tpCore.warn(warnings, "W-PARAMTYPE", "Parameter " + kv.Key + " has no type; it's taken to be a string.", null); }
            parameters.Add(new JObject { ["name"] = kv.Key, ["variable"] = kv.Value, ["type"] = type, ["csType"] = CsType(type) ?? "string" });
        }
        PushNots(model); InNulls(model);

        // How a source's columns are reached in the current C# scope: alias -> access text ("p", or "x.p" in a lambda).
        // Grouped: the group variable, its keys (by the expression they stand for) and the element access for aggregates.
        (string entity, Dictionary<string, string> props) Entity(JObject table) {
            var e = lookup("entity", new JObject { ["schema"] = S(table["schema"]), ["table"] = S(table["name"]) }) as JObject;
            var props = new Dictionary<string, string>(ci);
            if (e?["properties"] is JObject pm) foreach (var p in pm.Properties()) props[p.Name] = S(p.Value);
            return (S(e?["dbSet"]) ?? S(table["name"]), props);
        }
        var sourceProps = new Dictionary<string, Dictionary<string, string>>(ci);   // alias -> column -> property (tables only)
        var dbNullable = new Dictionary<string, Dictionary<string, bool>>(ci);        // alias -> column -> the database allows NULL
        var nullSide = new HashSet<string>(ci);                                         // aliases on the null side of a LEFT JOIN
        void Remember(JObject table) {
            var cols = new Dictionary<string, bool>(ci);
            foreach (var c in ((lookup("columns", new JObject { ["schema"] = S(table["schema"]), ["table"] = S(table["name"]) }) as JArray) ?? new JArray()).OfType<JObject>())
                cols[S(c["name"])] = c["nullable"] == null || B(c["nullable"]);
            dbNullable[S(table["alias"])] = cols;
        }
        bool DbNullable(JToken col) { Dictionary<string, bool> cols; bool n; return S(col["source"]) == null || !dbNullable.TryGetValue(S(col["source"]), out cols) || !cols.TryGetValue(S(col["name"]), out n) || n; }

        string Key(JToken e) {
            // An expression's identity for matching GROUP BY keys and ORDER BY items: its structure without types or spans.
            JToken Strip(JToken t) {
                if (t is JObject o) return new JObject(o.Properties().Where(p => p.Name != "span" && p.Name != "type" && p.Name != "sqlType" && p.Name != "nullable" && p.Name != "annotations").Select(p => new JProperty(p.Name, Strip(p.Value))));
                if (t is JArray a) return new JArray(a.Select(Strip));
                return t.DeepClone();
            }
            return Strip(e).ToString(Newtonsoft.Json.Formatting.None);
        }
        // C# type of an expression, nullable when the database value can be NULL.
        string TypeOf(JToken e, bool forceNullable) {
            var t = CsType(S(e?["type"]));
            if (t == null) return null;
            bool nullable = forceNullable || e["nullable"] == null || B(e["nullable"]);
            if (S(e["kind"]) == "literal" && S(e["type"]) != "null") nullable = false;
            return IsValueType(S(e["type"])) && nullable ? t + "?" : t;
        }
        // A value's logical type: the model's, or for a parameter the type the writer gave it (from what it is compared
        // with, assigned to or CAST to: W-PARAMTYPE), else a string, as the parameter is declared; null when nothing says.
        string NodeType(JToken e) {
            var t = S(e?["type"]);
            if (t != null) return t;
            if (S(e?["kind"]) == "param" && paramTypes.TryGetValue(S(e["name"]) ?? "", out t)) return t;
            return S(e?["kind"]) == "param" ? "string" : null;
        }
        // A set operation's column type, as SQL types a UNION: the highest precedence among its branches' values ("null"
        // when every one is NULL). One rule for the rows' query and an INSERT's assignment, so they agree.
        var unionPrecedence = new List<string> { "null", "binary", "string", "guid", "bool", "byte", "short", "int", "long", "decimal", "float", "double", "time", "date", "datetime", "datetimeoffset" };
        string UnionType(IEnumerable<JToken> exprs) { return exprs.Select(x => NodeType(x) ?? "null").OrderByDescending(x => unionPrecedence.IndexOf(x)).First(); }
        void Guard(string key, int by) { int n; notNull.TryGetValue(key, out n); n += by; if (n <= 0) notNull.Remove(key); else notNull[key] = n; }
        bool DateMinusDate(JToken e) {
            if (S(e?["kind"]) != "binary" || S(e["op"]) != "sub") return false;
            string lt = S(e["left"]?["type"]), rt = S(e["right"]?["type"]);
            return (lt == "date" || lt == "datetime") && (rt == "date" || rt == "datetime");
        }
        // Whether a value can be NULL. With flow, what the enclosing CASE has tested counts too (WHEN x IS NULL THEN …):
        // that's SQL's meaning, for refusals; C#'s types (x.Value, int?) never use it, since x keeps its C# type there.
        // EF6 materializes a projected value of a non-nullable type from a NULL as an error, not a NULL: a computed value
        // (a function, arithmetic, a CAST or a CASE) of a value type that can be NULL (a NULL argument, the null side of an
        // outer join) is projected as its nullable type. Columns have their own rule; literals, subqueries and aggregates
        // already have the right type.
        bool NullableComputed6(JToken e) {
            if (!Six()) return false;
            var k = S(e?["kind"]);
            if (k != "call" && k != "binary" && k != "unary" && k != "cast" && k != "case") return false;
            // EF6 forms that are nullable already (DbFunctions' DiffX and AddX, SqlFunctions' DateDiff, DatePart, SquareRoot
            // and Sign) need no second cast.
            if (k == "call") {
                var fn = S(e["fn"]);
                if (fn == "dateadd" || fn == "datediff" || fn == "sqrt" || fn == "sign") return false;
                if (fn == "datepart" && e["args"] is JArray dpa && dpa.Count > 0 && (S(dpa[0]["value"]) == "weekday" || S(dpa[0]["value"]) == "dayofyear")) return false;
            }
            // CONVERT(int, date) is DbFunctions.DiffDays, nullable already.
            if (k == "cast" && (S(e["to"]?["type"]) == "int" || S(e["to"]?["type"]) == "long") && (S(e["operand"]?["type"]) == "date" || S(e["operand"]?["type"]) == "datetime")) return false;
            var t = S(e["type"]);
            return t != null && IsValueType(t) && CsType(t) != null && Nullable(e);
        }
        bool Nullable(JToken e, bool flow = false) {
            var k = S(e?["kind"]);
            if (flow && notNull.Count > 0 && e is JObject && notNull.ContainsKey(Key(e))) return false;
            if (k == "literal") return S(e["type"]) == "null";
            if (k == "column" || k == "subquery" || k == "aggregate") return e["nullable"] == null || B(e["nullable"]);
            if (k == "param" && liftedValues.Contains(S(e["name"]) ?? "")) return false;
            if (k == "param") return !IsValueType(S(e["type"]) ?? (paramTypes.ContainsKey(S(e["name"]) ?? "") ? paramTypes[S(e["name"])] : "string"));
            if (k == "context") return false;
            // NULLIF(a, b) is NULL whenever a = b, whatever its arguments are.
            if (k == "call" && S(e["fn"]) == "nullif") return true;
            if (e?["nullable"] != null) return B(e["nullable"]);
            // Not marked by binding: SQL's rule, NULL in, NULL out (CONVERT(varchar, x) of a NULL x is NULL).
            switch (k) {
                case "binary": return Nullable(e["left"], flow) || Nullable(e["right"], flow);
                case "unary": case "cast": return Nullable(e["operand"], flow);
                case "call": {
                    var fn = S(e["fn"]); var args = ((e["args"] as JArray) ?? new JArray()).Where(a => S(a["kind"]) != "keyword").ToList();
                    if (fn == "concat" || fn == "getdate" || fn == "getutcdate" || fn == "sysdatetime" || fn == "newid") return false;
                    if (fn == "coalesce" || fn == "isnull") return args.All(a => Nullable(a, flow));
                    return args.Any(a => Nullable(a, flow));
                }
                case "case": return e["else"] == null || ((e["whens"] as JArray) ?? new JArray()).Any(w => Nullable(w["then"], flow)) || Nullable(e["else"], flow);
                default: return false;
            }
        }

        // ---------- Rewrites (model to model; each keeps SQL's rows) ----------
        // Every object under t, parents before children (an explicit stack: the model's depth is already bounded).
        List<JObject> Nodes(JToken t) {
            var list = new List<JObject>(); var stack = new Stack<JToken>(); stack.Push(t);
            while (stack.Count > 0) {
                var x = stack.Pop();
                if (x is JArray a) { for (int i = a.Count - 1; i >= 0; i--) stack.Push(a[i]); continue; }
                var o = x as JObject; if (o == null) continue;
                list.Add(o);
                foreach (var p in o.Properties().Reverse()) if (p.Value is JContainer) stack.Push(p.Value);
            }
            return list;
        }
        bool IsSource(JObject o) { var k = S(o["kind"]); return (k == "table" || k == "derived" || k == "cte") && S(o["alias"]) != null; }
        // A column reference: a column node, or a sqlText placeholder's column.
        bool IsRef(JObject o) { return S(o["kind"]) == "column" || o["kind"] == null && S(o["name"]) != null && o.Parent is JArray pa && pa.Parent is JProperty pr && pr.Name == "refs"; }
        // A name no alias, lambda or local has yet (from taken, not a C# keyword), made from name; taken keeps it.
        string Fresh(string name) { var baseName = Ident(name).TrimStart('@'); var n = baseName; int i = 2; while (!taken.Add(n) || keywords.Contains(n)) n = baseName + (i++).ToString(inv); return n; }
        void Rename(JToken t, Dictionary<string, string> map) {
            string nw;
            foreach (var o in Nodes(t)) {
                if (IsSource(o) && map.TryGetValue(S(o["alias"]), out nw)) o["alias"] = nw;
                else if (IsRef(o) && S(o["source"]) != null && map.TryGetValue(S(o["source"]), out nw)) o["source"] = nw;
            }
        }
        // A copy of t whose sources all have fresh aliases (map: old to new), references following them. C# range variables
        // must be unique where they nest, and the writer keys what it knows about a source by its alias.
        JToken CloneFresh(JToken t, Dictionary<string, string> map) {
            var copy = t.DeepClone();
            foreach (var o in Nodes(copy)) if (IsSource(o) && !map.ContainsKey(S(o["alias"]))) map[S(o["alias"])] = Fresh(S(o["alias"]));
            Rename(copy, map);
            return copy;
        }
        JObject Column(string source, string name) { return new JObject { ["kind"] = "column", ["source"] = source, ["name"] = name }; }
        JObject Lit(string type, string value) { var o = new JObject { ["kind"] = "literal", ["type"] = type }; if (value != null) o["value"] = value; return o; }
        JObject Cmp(string op, JToken l, JToken r) { return new JObject { ["kind"] = "compare", ["op"] = op, ["left"] = l, ["right"] = r }; }
        JToken AndOf(IEnumerable<JToken> parts) { return tpCore.junction(parts, "and"); }
        JToken OrOf(IEnumerable<JToken> parts) { return tpCore.junction(parts, "or"); }
        JObject IsNullOf(JToken e, bool not) { return new JObject { ["kind"] = "isNull", ["operand"] = e, ["not"] = not }; }
        JObject Item(string name, JToken e) { return new JObject { ["name"] = name, ["expr"] = e }; }
        JObject SelectOf(JArray items, JToken from, JToken where) { var q = new JObject { ["kind"] = "select", ["items"] = items, ["from"] = from }; if (where != null) q["where"] = where; return q; }
        List<JToken> Conjuncts(JToken e) { if (e == null) return new List<JToken>(); if (S(e["kind"]) == "and") return ((JArray)e["args"]).ToList(); return new List<JToken> { e }; }

        // NOT as SQL means it. SQL keeps a row when its condition is true; NOT of an unknown condition (a NULL compared) is
        // still unknown, so the row goes. C#'s ! is true there, and EF follows C# (docs/SEMANTICS.md), so !(c.Name == "A")
        // keeps the rows of a LEFT JOIN's missing side that SQL drops. So NOT is pushed down to the conditions it covers,
        // each of which says its own negation: comparisons flip (and keep their not-NULL guards), De Morgan over AND and
        // OR, and IS NULL, LIKE, IN, BETWEEN and EXISTS take their own NOT. Each step is exact in SQL's three-valued
        // logic: NOT (a < b) is true exactly when a >= b is. A NOT over anything else stays.
        JToken Taken(JObject o, string name) { var v = o[name]; o[name] = JValue.CreateNull(); return v; }   // detached: it moves, it isn't copied
        void PushNots(JObject m) {
            var flip = new Dictionary<string, string> { ["eq"] = "ne", ["ne"] = "eq", ["lt"] = "ge", ["le"] = "gt", ["gt"] = "le", ["ge"] = "lt", ["isDistinctFrom"] = "isNotDistinctFrom", ["isNotDistinctFrom"] = "isDistinctFrom" };
            bool Pushable(JToken e) {
                switch (S(e?["kind"])) {
                    case "not": case "and": case "or": case "isNull": case "like": case "in": case "exists": case "between": return true;
                    case "compare": return flip.ContainsKey(S(e["op"]) ?? "");
                    default: return false;
                }
            }
            JToken Neg(JToken e, int depth) {
                tpCore.deeper(depth);
                var o = (JObject)e;
                switch (S(o["kind"])) {
                    case "not": return Taken(o, "operand");
                    case "and": case "or": {
                        var args = (JArray)o["args"]; var items = args.ToList(); args.Clear();
                        var negated = new JArray(); foreach (var a in items) negated.Add(Pushable(a) ? Neg(a, depth + 1) : new JObject { ["kind"] = "not", ["operand"] = a, ["type"] = "bool" });
                        return new JObject { ["kind"] = S(o["kind"]) == "and" ? "or" : "and", ["args"] = negated, ["type"] = "bool" };
                    }
                    case "compare": o["op"] = flip[S(o["op"])]; return o;
                    default: o["not"] = !B(o["not"]); return o;
                }
            }
            foreach (var n in Nodes(m).Where(o => S(o["kind"]) == "not").ToList()) {
                if (n.Parent == null || !Pushable(n["operand"])) continue;
                n.Replace(Neg(Taken(n, "operand"), 0));
            }
        }
        // IN and NULL, as SQL means them; EF follows C#, where null == null. x IN (…, NULL) is never true by the NULL;
        // x NOT IN (…, NULL) is never true at all; a list value, or a subquery's value, that can be NULL makes NOT IN
        // unknown for that row, and makes IN unknown (not true) for a NULL x. Each is said explicitly, children first
        // (a subquery copied for its NULL test carries its own rewrites).
        void InNulls(JObject m) {
            JObject False() { return new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = false }; }
            void With(JObject n, List<JToken> more) {
                if (more.Count == 0) return;
                var holder = new JObject { ["kind"] = "and", ["type"] = "bool" };
                n.Replace(holder);
                var args = new JArray { n }; foreach (var x in more) args.Add(x);
                holder["args"] = args;
            }
            var ins = Nodes(m).Where(o => S(o["kind"]) == "in").ToList(); ins.Reverse();
            foreach (var n in ins) {
                if (n.Parent == null) continue;
                var operand = n["operand"]; bool not = B(n["not"]);
                var more = new List<JToken>();
                if (n["list"] is JArray list) {
                    var nulls = list.Where(x => S(x["kind"]) == "literal" && S(x["type"]) == "null").ToList();
                    if (nulls.Count > 0 && not) { n.Replace(False()); continue; }
                    foreach (var x in nulls) x.Remove();
                    if (list.Count == 0) { n.Replace(False()); continue; }
                    var maybe = list.Where(x => S(x["kind"]) != "literal" && Nullable(x)).ToList();
                    if (maybe.Count > 0 && not) foreach (var x in maybe) more.Add(IsNullOf(x.DeepClone(), true));
                    else if (maybe.Count > 0 && Nullable(operand)) more.Add(IsNullOf(operand.DeepClone(), true));
                }
                else if (n["query"] is JObject q) {
                    var items = q["items"] as JArray;
                    var item = S(q["kind"]) == "select" && items != null && items.Count == 1 ? items[0]["expr"] : null;
                    if (item != null && !Nullable(item)) continue;
                    if (!not) { if (Nullable(operand)) more.Add(IsNullOf(operand.DeepClone(), true)); }
                    else {
                        // NOT IN (subquery): no row when any of its values is NULL, said as NOT EXISTS (its rows WHERE the
                        // value IS NULL). That needs a plain SELECT of one value, filtered before it's made.
                        bool Has(string name) { var v = q[name]; return v != null && v.Type != JTokenType.Null && !(v is JArray a && a.Count == 0); }
                        bool plain = item != null && !Has("groupBy") && !Has("having") && !Has("top") && !Has("offset") && !Has("fetch")
                            && !Nodes(item).Any(o => S(o["kind"]) == "aggregate" || S(o["kind"]) == "window");
                        if (!plain) throw No("R-LINQ-NOTIN-NULL", "NOT IN over a subquery whose value can be NULL has no LINQ form here (it returns no rows in SQL when a value is NULL); filter the NULLs out in the subquery, or use NOT EXISTS.", n);
                        var probe = (JObject)CloneFresh(q, new Dictionary<string, string>(ci));
                        var probeItem = ((JArray)probe["items"])[0]["expr"];
                        var whereParts = new List<JToken>(); if (probe["where"] != null && probe["where"].Type != JTokenType.Null) whereParts.Add(probe["where"]);
                        whereParts.Add(IsNullOf(probeItem.DeepClone(), false));
                        probe["where"] = AndOf(whereParts);
                        probe.Remove("distinct"); probe.Remove("orderBy");
                        more.Add(new JObject { ["kind"] = "exists", ["query"] = probe, ["not"] = true, ["type"] = "bool" });
                    }
                }
                With(n, more);
            }
        }

        // FULL JOIN: the left join, then the right rows no left row matches (an anti-join), as one derived table whose columns
        // are the ones the query uses. Neither side may itself be a join (inner FULL joins are lowered first).
        void LowerFullJoins(JObject m) {
            while (true) {
                var fulls = Nodes(m).Where(o => S(o["kind"]) == "join" && S(o["type"]) == "full").ToList();
                if (fulls.Count == 0) return;
                var j = fulls.FirstOrDefault(o => S(o["left"]["kind"]) != "join" && S(o["right"]["kind"]) != "join");
                if (j == null) throw No("R-LINQ-FULLJOIN", "A FULL JOIN with a bracketed join on one side isn't supported in LINQ yet.", fulls[0]);
                var left = (JObject)j["left"]; var right = (JObject)j["right"];
                var la = S(left["alias"]); var ra = S(right["alias"]);
                var fj = Fresh(la + "_" + ra);
                var inside = new HashSet<JObject>(Nodes(j));
                var cols = new List<(string source, string name, string member)>(); var members = new HashSet<string>(ci);
                foreach (var o in Nodes(m)) {
                    if (inside.Contains(o) || !IsRef(o) || !(ci.Equals(S(o["source"]), la) || ci.Equals(S(o["source"]), ra))) continue;
                    var hit = cols.FindIndex(c => ci.Equals(c.source, S(o["source"])) && ci.Equals(c.name, S(o["name"])));
                    if (hit < 0) {
                        var baseName = Ident(S(o["source"]) + "_" + S(o["name"])).TrimStart('@'); var n = baseName; int i = 2;
                        while (!members.Add(n)) n = baseName + (i++).ToString(inv);
                        cols.Add((S(o["source"]), S(o["name"]), n)); hit = cols.Count - 1;
                    }
                    o["source"] = fj; o["name"] = cols[hit].member;
                }
                var matched = new JArray(cols.Select(c => Item(c.member, Column(c.source, c.name))));
                var unmatched = new JArray(cols.Select(c => Item(c.member, ci.Equals(c.source, la) ? (JToken)Lit("null", null) : Column(c.source, c.name))));
                if (cols.Count == 0) { matched.Add(Item("one", Lit("int", "1"))); unmatched.Add(Item("one", Lit("int", "1"))); }
                var first = SelectOf(matched, new JObject { ["kind"] = "join", ["type"] = "left", ["left"] = left.DeepClone(), ["right"] = right.DeepClone(), ["on"] = j["on"].DeepClone() }, null);
                var noMatch = new JObject { ["kind"] = "exists", ["not"] = true, ["query"] = SelectOf(new JArray(Item("one", Lit("int", "1"))), left.DeepClone(), j["on"].DeepClone()) };
                var second = (JObject)CloneFresh(SelectOf(unmatched, right.DeepClone(), noMatch), new Dictionary<string, string>(ci));
                ((JProperty)j.Parent).Value = new JObject { ["kind"] = "derived", ["alias"] = fj, ["query"] = new JObject { ["kind"] = "setop", ["op"] = "union", ["all"] = true, ["left"] = first, ["right"] = second } };
            }
        }

        // Top 1 per group: a derived table numbering its rows (ROW_NUMBER() OVER (PARTITION BY k ORDER BY o) AS rn) that the
        // query filters to rn = 1 becomes that table's first row per group (GroupBy + First, marked here for the query
        // writer). Only where the derived table is reached through inner joins, since the filter would drop an outer join's
        // missing rows; every other use of rn is 1.
        void MarkTopOne(JObject m) {
            bool Numbered(JToken q) { return S(q?["kind"]) == "select" && ((JArray)q["items"]).Any(i => S(i["expr"]?["kind"]) == "window" && S(i["expr"]["fn"]) == "rowNumber"); }
            // CTE references to a numbered CTE become derived tables (the writer inlines CTEs anyway), so each can be marked.
            if (m["with"] is JArray with)
                foreach (var src in Nodes(m).Where(o => S(o["kind"]) == "cte").ToList()) {
                    var def = with.OfType<JObject>().FirstOrDefault(c => ci.Equals(S(c["name"]), S(src["name"])));
                    if (def == null || !Numbered(def["query"])) continue;
                    var d = new JObject { ["kind"] = "derived", ["query"] = CloneFresh(def["query"], new Dictionary<string, string>(ci)), ["alias"] = S(src["alias"]) };
                    if (def["columns"] is JArray names) d["columns"] = names.DeepClone();
                    ((JProperty)src.Parent).Value = d;
                }
            // CTEs nothing refers to any more (a CTE may refer to one declared before it, so remove from the last).
            if (m["with"] is JArray defs) {
                for (int i = defs.Count - 1; i >= 0; i--) {
                    var name = S(defs[i]["name"]);
                    if (!Nodes(m).Any(o => S(o["kind"]) == "cte" && ci.Equals(S(o["name"]), name))) defs.RemoveAt(i);
                }
                if (defs.Count == 0) m.Remove("with");
            }
            foreach (var q in Nodes(m).Where(o => S(o["kind"]) == "select" && o["where"] != null).ToList()) {
                var inner = new List<JObject>();
                void Reach(JObject s) {
                    if (S(s["kind"]) == "derived") { inner.Add(s); return; }
                    if (S(s["kind"]) != "join") return;
                    var type = S(s["type"]);
                    if (type != "right") Reach((JObject)s["left"]);
                    if (type != "left") Reach((JObject)s["right"]);
                }
                if (q["from"] is JObject from) Reach(from);
                foreach (var d in inner) {
                    var dq = d["query"] as JObject;
                    if (!Numbered(dq) || dq["groupBy"] != null || dq["having"] != null || B(dq["distinct"]) || dq["top"] != null || dq["offset"] != null) continue;
                    var items = (JArray)dq["items"];
                    if (items.Count(i => Nodes(i).Any(n => S(n["kind"]) == "window")) != 1 || items.Any(i => ContainsAggregate(i["expr"]))) continue;
                    int k = items.ToList().FindIndex(i => S(i["expr"]?["kind"]) == "window");
                    var w = (JObject)items[k]["expr"];
                    if (w["frame"] != null || !(w["orderBy"] is JArray wo) || wo.Count == 0) continue;
                    var rn = d["columns"] is JArray dc ? S(dc[k]) : S(items[k]["name"]);
                    if (rn == null) continue;
                    bool IsRn(JToken e) { return S(e?["kind"]) == "column" && ci.Equals(S(e["source"]), S(d["alias"])) && ci.Equals(S(e["name"]), rn); }
                    bool IsInt(JToken e, string v) { return S(e?["kind"]) == "literal" && S(e["type"]) == "int" && S(e["value"]) == v; }
                    var conj = Conjuncts(q["where"]);
                    var filter = conj.FirstOrDefault(c => S(c["kind"]) == "compare" && (
                        IsRn(c["left"]) && (S(c["op"]) == "eq" && IsInt(c["right"], "1") || S(c["op"]) == "le" && IsInt(c["right"], "1") || S(c["op"]) == "lt" && IsInt(c["right"], "2")) ||
                        IsRn(c["right"]) && (S(c["op"]) == "eq" && IsInt(c["left"], "1") || S(c["op"]) == "ge" && IsInt(c["left"], "1") || S(c["op"]) == "gt" && IsInt(c["left"], "2"))));
                    if (filter == null) continue;
                    var rest = AndOf(conj.Where(c => c != filter).Select(c => c.DeepClone()));
                    if (rest == null) q.Remove("where"); else q["where"] = rest;
                    foreach (var o in Nodes(m).Where(o => IsRn(o)).ToList()) o.Replace(Lit("long", "1"));
                    items.RemoveAt(k);
                    if (d["columns"] is JArray dcols) dcols.RemoveAt(k);
                    if (items.Count == 0) { items.Add(Item("one", Lit("int", "1"))); if (d["columns"] is JArray dc2) dc2.Add("one"); }
                    var linqNotes = new JObject { ["top1"] = new JObject { ["partitionBy"] = w["partitionBy"]?.DeepClone() ?? new JArray(), ["orderBy"] = w["orderBy"].DeepClone() } };
                    if (dq["annotations"] is JObject notesSoFar) notesSoFar["linq"] = linqNotes; else dq["annotations"] = new JObject { ["linq"] = linqNotes };
                }
            }
        }

        // A column's logical type and whether it can be NULL, from its source: a table's catalog columns, or a derived
        // table's first SELECT. Null when it can't be told.
        (string type, bool nullable)? ColumnOf(JObject m, string alias, string name) {
            var src = Nodes(m).FirstOrDefault(o => IsSource(o) && ci.Equals(S(o["alias"]), alias));
            if (S(src?["kind"]) == "table") {
                var c = ((lookup("columns", new JObject { ["schema"] = S(src["schema"]), ["table"] = S(src["name"]) }) as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault(x => ci.Equals(S(x["name"]), name));
                return c == null ? ((string, bool)?)null : (tpCore.logicalType(S(c["sqlType"])), c["nullable"] == null || B(c["nullable"]));
            }
            if (S(src?["kind"]) == "derived") {
                var first = (JObject)src["query"]; while (S(first["kind"]) == "setop") first = (JObject)first["left"];
                var items = ((JArray)first["items"]).OfType<JObject>().ToList();
                var idx = src["columns"] is JArray names ? names.Select(x => (string)x).ToList().FindIndex(x => ci.Equals(x, name)) : items.FindIndex(i => ci.Equals(S(i["name"]), name));
                if (idx < 0 || idx >= items.Count) return null;
                var e = items[idx]["expr"];
                return (S(e?["type"]), e?["nullable"] == null || B(e["nullable"]));
            }
            return null;
        }
        // FORMAT(d, 'yyyy-MM') and other custom date patterns made only of numeric parts: rebuilt from the parts, zero-padded,
        // NULL for NULL. Patterns whose output depends on the server's culture (names, '/', ':', standard formats) stay
        // sqlText and are refused.
        void LowerFormats(JObject m) {
            foreach (var o in Nodes(m).Where(o => S(o["kind"]) == "sqlText").ToList()) {
                var match = System.Text.RegularExpressions.Regex.Match(S(o["text"]) ?? "", "^FORMAT\\(\\{0\\}, '([^'{}]*)'\\)$");
                if (!match.Success || !(o["refs"] is JArray refs) || refs.Count != 1 || S(refs[0]["name"]) == null) continue;
                var pattern = match.Groups[1].Value;
                var col = ColumnOf(m, S(refs[0]["source"]), S(refs[0]["name"]));
                if (pattern.Length < 2 || col == null || (col.Value.type != "date" && col.Value.type != "datetime")) continue;
                JToken Value() { return Column(S(refs[0]["source"]), S(refs[0]["name"])); }
                JObject Call(string fn, params JToken[] args) { return new JObject { ["kind"] = "call", ["fn"] = fn, ["args"] = new JArray(args) }; }
                // (A date part is an int: nvarchar(11) holds any int's text, so the CAST never cuts it.)
                JObject Text(JToken n) { return new JObject { ["kind"] = "cast", ["operand"] = n, ["to"] = new JObject { ["type"] = "string", ["length"] = 11, ["unicode"] = true } }; }
                JToken Padded(Func<JToken> n, int width) {
                    // CASE WHEN n < 10 THEN '0' + n … ELSE n END, for as many digits as the width needs.
                    if (width == 1) return Text(n());
                    var whens = new JArray(); int limit = 10;
                    for (int zeros = width - 1; zeros >= 1; zeros--, limit *= 10)
                        whens.Add(new JObject { ["when"] = Cmp("lt", n(), Lit("int", limit.ToString(inv))), ["then"] = Call("concat", Lit("string", new string('0', zeros)), Text(n())) });
                    return new JObject { ["kind"] = "case", ["whens"] = whens, ["else"] = Text(n()) };
                }
                JToken Part(string unit) { return Call("datepart", new JObject { ["kind"] = "keyword", ["value"] = unit }, Value()); }
                // A date has no time: FORMAT writes its hours, minutes and seconds as zeros (SQL Server refuses DATEPART(hour) on a date).
                bool noTime = col.Value.type == "date";
                var pieces = new List<JToken>(); bool ok = true;
                for (int i = 0; i < pattern.Length && ok;) {
                    var ch = pattern[i]; int run = 1; while (i + run < pattern.Length && pattern[i + run] == ch) run++;
                    switch (ch) {
                        case 'y':
                            if (run == 4) pieces.Add(Padded(() => Part("year"), 4));
                            else if (run == 2 || run == 1) pieces.Add(Padded(() => new JObject { ["kind"] = "binary", ["op"] = "mod", ["left"] = Part("year"), ["right"] = Lit("int", "100") }, run));
                            else ok = false;
                            break;
                        case 'M': if (run <= 2) pieces.Add(Padded(() => Part("month"), run)); else ok = false; break;
                        case 'd': if (run <= 2) pieces.Add(Padded(() => Part("day"), run)); else ok = false; break;
                        case 'H': if (run <= 2) pieces.Add(noTime ? (JToken)Lit("string", new string('0', run)) : Padded(() => Part("hour"), run)); else ok = false; break;
                        case 'm': if (run <= 2) pieces.Add(noTime ? (JToken)Lit("string", new string('0', run)) : Padded(() => Part("minute"), run)); else ok = false; break;
                        case 's': if (run <= 2) pieces.Add(noTime ? (JToken)Lit("string", new string('0', run)) : Padded(() => Part("second"), run)); else ok = false; break;
                        case '-': case ' ': case '.': case ',': case '_': pieces.Add(Lit("string", new string(ch, run))); break;
                        default: ok = false; break;
                    }
                    i += run;
                }
                if (!ok) continue;
                var text = pieces.Count == 1 ? pieces[0] : Call("concat", pieces.ToArray());
                o.Replace(new JObject { ["kind"] = "case", ["whens"] = new JArray(new JObject { ["when"] = IsNullOf(Value(), false), ["then"] = Lit("null", null) }), ["else"] = text });
            }
        }

        // Window functions, as a correlated subquery over the same rows: the query's FROM and WHERE again (fresh aliases),
        // the rows of the current row's partition, and for an ORDER BY the rows up to it. Aggregates over the partition or up
        // to the current row (RANGE, peers included) always match SQL; RANK is 1 + the rows strictly before; ROW_NUMBER and
        // a ROWS frame only when the ORDER BY is unique (a catalog key it covers), since SQL numbers tied rows arbitrarily.
        // Evaluated after WHERE, so a grouped query's windows (over groups) aren't supported. Innermost queries first.
        void LowerWindows(JObject m) {
            var selects = Nodes(m).Where(o => S(o["kind"]) == "select").ToList(); selects.Reverse();
            foreach (var q in selects) {
                var windows = new List<JObject>();
                var stack = new Stack<JToken>();
                foreach (var i in ((JArray)q["items"]).OfType<JObject>()) if (i["expr"] != null) stack.Push(i["expr"]);
                if (q["orderBy"] is JArray qo) foreach (var o in qo.OfType<JObject>()) stack.Push(o["expr"]);
                while (stack.Count > 0) {
                    var x = stack.Pop();
                    if (x is JArray a) { foreach (var y in a) stack.Push(y); continue; }
                    var o = x as JObject; if (o == null) continue;
                    if (S(o["kind"]) == "window") { windows.Add(o); continue; }
                    foreach (var p in o.Properties()) if (p.Name != "query" && p.Value is JContainer) stack.Push(p.Value);
                }
                if (windows.Count == 0) continue;
                if (q["groupBy"] != null || q["having"] != null || ((JArray)q["items"]).Any(i => ContainsAggregate(i["expr"])))
                    throw No("R-LINQ-WINDOW", "A window function in a grouped query isn't supported in LINQ.", windows[0]);
                if (q["from"] == null) throw No("R-LINQ-WINDOW", "A window function needs a FROM in LINQ.", windows[0]);
                foreach (var w in windows) w.Replace(LowerWindow(q, w));
            }
        }
        JToken LowerWindow(JObject q, JObject w) {
            var fn = S(w["fn"]);
            var part = ((w["partitionBy"] as JArray) ?? new JArray()).ToList();
            var order = ((w["orderBy"] as JArray) ?? new JArray()).OfType<JObject>().ToList();
            var frame = w["frame"] as JObject;
            var map = new Dictionary<string, string>(ci);
            var wrap = new JObject { ["from"] = q["from"].DeepClone() }; if (q["where"] != null) wrap["where"] = q["where"].DeepClone();
            var copy = (JObject)CloneFresh(wrap, map);
            JToken Other(JToken e) { var c = e.DeepClone(); Rename(c, map); return c; }
            // Equal as PARTITION BY and ORDER BY peers see it: NULLs are equal.
            JToken Same(JToken e) { return Nullable(e) ? Cmp("isNotDistinctFrom", Other(e), e.DeepClone()) : Cmp("eq", Other(e), e.DeepClone()); }
            // The other row sorts before this one (NULLs first ascending, last descending, as SQL Server sorts them).
            JToken Before(JObject o) {
                var e = o["expr"]; bool desc = B(o["desc"]);
                var cmp = Cmp(desc ? "gt" : "lt", Other(e), e.DeepClone());
                if (!Nullable(e)) return cmp;
                return OrOf(new JToken[] { AndOf(new JToken[] { IsNullOf(desc ? e.DeepClone() : Other(e), false), IsNullOf(desc ? Other(e) : e.DeepClone(), true) }), cmp });
            }
            JToken StrictlyBefore() { return OrOf(order.Select((o, i) => AndOf(order.Take(i).Select(p => Same(p["expr"])).Concat(new[] { Before(o) })))); }
            JToken UpToThis() { return OrOf(new[] { StrictlyBefore(), AndOf(order.Select(o => Same(o["expr"]))) }); }
            JToken Over(JObject agg, JToken rows) {
                var where = AndOf(new[] { copy["where"] }.Concat(part.Select(Same)).Concat(new[] { rows }));
                return new JObject { ["kind"] = "subquery", ["query"] = SelectOf(new JArray(Item("v", agg)), copy["from"], where) };
            }
            JObject Agg(string f, JToken arg) { var a = new JObject { ["kind"] = "aggregate", ["fn"] = f }; if (arg != null) a["arg"] = arg; return a; }
            JToken PlusOne(JToken count) { return new JObject { ["kind"] = "binary", ["op"] = "add", ["left"] = Lit("long", "1"), ["right"] = count, ["nullable"] = false }; }   // 1 + a count: never NULL
            bool Unique() {
                // The partition and order columns, with those WHERE fixes to one value, cover a unique key of the one table.
                var from = q["from"] as JObject;
                if (S(from?["kind"]) != "table") return false;
                var alias = S(from["alias"]);
                var have = new HashSet<string>(ci);
                // Under company scope the caller's guard fixes Company (explicit scope says it in WHERE, below).
                var row = ((lookup("tables", new JObject { ["schema"] = S(from["schema"]), ["name"] = S(from["name"]) }) as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault();
                if (S(model["scope"]["company"]) == "current" && B(row?["companyKeyed"])) have.Add("Company");
                foreach (var e in part.Concat(order.Select(o => o["expr"]))) if (S(e["kind"]) == "column" && ci.Equals(S(e["source"]), alias)) have.Add(S(e["name"]));
                foreach (var c in Conjuncts(q["where"]))
                    if (S(c["kind"]) == "compare" && S(c["op"]) == "eq")
                        foreach (var (a, b) in new[] { (c["left"], c["right"]), (c["right"], c["left"]) })
                            if (S(a["kind"]) == "column" && ci.Equals(S(a["source"]), alias) && (S(b["kind"]) == "literal" || S(b["kind"]) == "param" || S(b["kind"]) == "context")) have.Add(S(a["name"]));
                var keys = lookup("keys", new JObject { ["schema"] = S(from["schema"]), ["table"] = S(from["name"]) }) as JArray;
                return keys != null && keys.OfType<JArray>().Any(k => k.Count > 0 && k.All(x => have.Contains((string)x)));
            }
            string Bound(string field) { var v = frame?[field]; return v == null ? null : v.Type == JTokenType.String ? (string)v : "offset"; }
            switch (fn) {
                case "sum": case "avg": case "min": case "max": case "count": case "countBig": {
                    var args = (w["args"] as JArray) ?? new JArray();
                    if (fn == "avg" && args.Count > 0 && (S(args[0]["type"]) == "int" || S(args[0]["type"]) == "long" || S(args[0]["type"]) == "short" || S(args[0]["type"]) == "byte"))
                        throw No("R-LINQ-WINDOW", "AVG of whole numbers OVER (…) has no faithful LINQ form.", w);
                    var agg = Agg(fn, args.Count > 0 ? Other(args[0]) : null);
                    if (order.Count == 0) return Over(agg, null);
                    var start = Bound("start"); var end = Bound("end") ?? "currentRow";
                    if (frame == null || start == "unboundedPreceding" && end == "currentRow" && S(frame["unit"]) == "range") return Over(agg, UpToThis());
                    if (start == "unboundedPreceding" && end == "unboundedFollowing") return Over(agg, null);
                    if (start == "unboundedPreceding" && end == "currentRow" && S(frame["unit"]) == "rows") {
                        if (Unique()) return Over(agg, UpToThis());
                        throw No("R-LINQ-WINDOW", "A ROWS frame over tied rows is arbitrary in SQL; LINQ can say it only when the ORDER BY is unique (it covers no key the catalog knows). RANGE includes ties and has a LINQ form.", w);
                    }
                    throw No("R-LINQ-WINDOW", "This window frame has no LINQ form.", w);
                }
                case "rank":
                    if (order.Count == 0) throw No("R-LINQ-WINDOW", "RANK needs an ORDER BY.", w);
                    return PlusOne(Over(Agg("countBig", null), StrictlyBefore()));
                case "denseRank": {
                    if (order.Count != 1 || Nullable(order[0]["expr"])) throw No("R-LINQ-WINDOW", "DENSE_RANK has a LINQ form only for one ORDER BY value that can't be NULL.", w);
                    var agg = Agg("countBig", Other(order[0]["expr"])); agg["distinct"] = true;
                    return PlusOne(Over(agg, StrictlyBefore()));
                }
                case "rowNumber":
                    if (order.Count == 0 || !Unique()) throw No("R-LINQ-WINDOW", "ROW_NUMBER numbers tied rows arbitrarily in SQL; LINQ can say it only when the ORDER BY is unique (it covers no key the catalog knows), or as a filter to the first row of each group.", w);
                    return PlusOne(Over(Agg("countBig", null), StrictlyBefore()));
                default: throw No("R-LINQ-WINDOW", "LINQ can't say " + fn.ToUpperInvariant() + " OVER (…).", w);
            }
        }

        // The context of one query level.
        (Dictionary<string, string> access, string group, Dictionary<string, string> keys, Func<string, Dictionary<string, string>> element) Plain(Dictionary<string, string> access) {
            return (access, null, null, null);
        }
        int lambdaDepth = 0;
        int oneRows = 0;    // the one-row sources written so far (One, One2, …)
        int warnedRight = 0;    // W-LINQ-RIGHT once per query
        // A SQL type as one text: lower case, with no whitespace of any kind (validation allows \s inside the brackets).
        // Every reading of a sqlType goes through it (else "varchar(\t3)" would read as no limit).
        string SqlTypeText(string sqlType) { return sqlType == null ? null : System.Text.RegularExpressions.Regex.Replace(sqlType, @"\s", "").ToLowerInvariant(); }
        // A text type's length (nvarchar(30) → 30, max → no limit), or -1 when it isn't known.
        int LengthOf(string sqlType) {
            if (sqlType == null) return -1;
            var m = System.Text.RegularExpressions.Regex.Match(SqlTypeText(sqlType), @"\(([0-9]+|max)\)\z");
            if (!m.Success) return -1;
            int n; return string.Equals(m.Groups[1].Value, "max", StringComparison.OrdinalIgnoreCase) ? int.MaxValue : int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer, inv, out n) ? n : -1;
        }
        // A decimal SQL type's precision and scale: decimal(p, s) or numeric(p, s) (a bare one is (18, 0), a missing scale
        // 0), money (19, 4), smallmoney (10, 4); null for any other type.
        (int p, int s)? DecimalShape(string sqlType) {
            if (sqlType == null) return null;
            var t = SqlTypeText(sqlType);
            if (t == "money") return (19, 4);
            if (t == "smallmoney") return (10, 4);
            var m = System.Text.RegularExpressions.Regex.Match(t, @"\A(decimal|numeric)(\(([0-9]+)(,([0-9]+))?\))?\z");
            if (!m.Success) return null;
            int p = 18, s = 0;
            if (m.Groups[3].Success && !int.TryParse(m.Groups[3].Value, System.Globalization.NumberStyles.None, inv, out p)) return null;
            if (m.Groups[5].Success && !int.TryParse(m.Groups[5].Value, System.Globalization.NumberStyles.None, inv, out s)) return null;
            return (p, s);
        }
        // The largest absolute value a whole-number expression can have and whether it can be negative, or null when it
        // isn't known: from its type, a date part's range, and division or remainder by a positive literal.
        (decimal max, bool signed)? WholeRange(JToken n, int depth) {
            if (n == null || depth > 64) return null;
            decimal k;
            bool PositiveLiteral(JToken x, out decimal v) {
                v = 0m;
                var lt = S(x?["type"]);
                return S(x?["kind"]) == "literal" && (lt == "int" || lt == "long" || lt == "short" || lt == "byte")
                    && decimal.TryParse(S(x["value"]), System.Globalization.NumberStyles.AllowLeadingSign, inv, out v) && v > 0m;
            }
            switch (S(n["kind"])) {
                case "literal": {
                    decimal v; var lt = S(n["type"]);
                    if ((lt == "int" || lt == "long" || lt == "short" || lt == "byte") && decimal.TryParse(S(n["value"]), System.Globalization.NumberStyles.AllowLeadingSign, inv, out v)) return (Math.Abs(v), v < 0m);
                    return null;
                }
                case "unary": {
                    // ~x has another range than x (~0 is -1): unknown.
                    if (S(n["op"]) == "bitnot") return null;
                    var r = WholeRange(n["operand"], depth + 1);
                    if (!r.HasValue) return null;
                    return (r.Value.max, r.Value.signed || S(n["op"]) == "neg");
                }
                case "call": {
                    var fn = S(n["fn"]);
                    if (fn == "year") return (9999m, false);
                    if (fn == "month") return (12m, false);
                    if (fn == "day") return (31m, false);
                    if (fn == "datepart" && n["args"] is JArray dp && dp.Count == 2) {
                        switch (S(dp[0]["value"])) {
                            case "year": return (9999m, false);
                            case "quarter": return (4m, false);
                            case "month": return (12m, false);
                            case "dayofyear": return (366m, false);
                            case "day": return (31m, false);
                            case "week": return (54m, false);
                            case "weekday": return (7m, false);
                            case "hour": return (23m, false);
                            case "minute": case "second": return (59m, false);
                            case "millisecond": return (999m, false);
                        }
                    }
                    break;
                }
                case "binary": {
                    var op = S(n["op"]);
                    if ((op == "div" || op == "mod") && PositiveLiteral(n["right"], out k)) {
                        var l = WholeRange(n["left"], depth + 1);
                        if (op == "div" && l.HasValue) return (Math.Floor(l.Value.max / k), l.Value.signed);
                        if (op == "mod") return (l.HasValue ? Math.Min(l.Value.max, k - 1m) : k - 1m, !l.HasValue || l.Value.signed);
                    }
                    break;
                }
            }
            switch (CsLogicalType(n)) {
                case "byte": return (255m, false);
                case "short": return (32768m, true);
                case "int": return (2147483648m, true);
                case "long": return (9223372036854775808m, true);
                default: return null;
            }
        }
        // An expression's SQL type when it proves the value's range: a column's, from the catalog (binding replaces any
        // the input carried), or a CAST's, whose own overflow this writer enforces. A parameter's or any other node's
        // sqlType is only what the input says, and its C# value isn't held to it.
        // The logical type a value has in C#: a parameter's is its C# variable's (the declared or inferred type, text when
        // neither), whatever type the input put on the node; anything else's is the bound type.
        string CsLogicalType(JToken n) {
            if (S(n?["kind"]) != "param") return S(n?["type"]);
            string pt; return paramTypes.TryGetValue(S(n["name"]) ?? "", out pt) ? pt : "string";
        }
        string ProvenSqlType(JToken n) {
            var k = S(n?["kind"]);
            // A table's column only: a derived table's or CTE's column takes its sqlType from whatever expression the
            // input gave, a parameter's included.
            if (k == "column") return S(n["source"]) != null && dbNullable.ContainsKey(S(n["source"])) ? S(n["sqlType"]) : null;
            return k == "cast" ? S(n["sqlType"]) : null;
        }
        bool? oneRowOk = null;   // whether the catalog has Erp.Company for the one row
        string Lambda() { return "x" + (lambdaDepth == 0 ? "" : lambdaDepth.ToString(inv)); }

        Func<JToken, (Dictionary<string, string> access, string group, Dictionary<string, string> keys, Func<string, Dictionary<string, string>> element), int, string> expr = null;
        Func<JObject, int, bool, string> query = null;    // (query, depth, scalar: project one column instead of an anonymous type)

        // A date as C#: to the day, the second, the millisecond, or (finer, as datetime2 keeps it) the tick. Each form
        // is a constant EF evaluates before translating. A date or time as a SQL type holds it (a literal folded from
        // CAST('…' AS <type>)), as measured on SQL Server: date drops the time; datetime holds 1753-01-01 to
        // 9999-12-31, refuses an offset and rounds to 1/300 of a second (.001 to .000, .002 to .003, .999 to the next
        // second); smalldatetime holds 1900-01-01 to 2079-06-06, refuses an offset and rounds to the minute (29.998
        // seconds down, 29.999 up); datetime2(n) rounds to n places. Null when the type isn't one of these. text: the
        // value's source text, when it is text (its offset and fraction digits matter), else null. The same rules as
        // the conversion layer's {P}Date: a datetime takes 'Z' (measured) but not a numeric offset, and at most 3
        // fraction digits from text; a smalldatetime takes neither; rounding past the type's last date is refused.
        DateTime? SqlDateAs(DateTime d, string text, string sqlType, string shown, JToken at) {
            var t = System.Text.RegularExpressions.Regex.Replace(sqlType ?? "", @"\s+", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant).ToLowerInvariant();
            var src = (text ?? "").Trim(' ');
            bool z = src.EndsWith("Z", StringComparison.Ordinal), offset = !z && System.Text.RegularExpressions.Regex.IsMatch(src, @"[+-][0-9]{2}:[0-9]{2}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            var fm = System.Text.RegularExpressions.Regex.Match(src, @"[0-9]{2}:[0-9]{2}:[0-9]{2}\.([0-9]+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            int fractionDigits = text == null ? -1 : fm.Success ? fm.Groups[1].Value.Length : 0;
            long frac = d.Ticks % TimeSpan.TicksPerSecond; var second = new DateTime(d.Ticks - frac);
            if (t == "date") return d.Date;
            if (t == "datetime" || t == "smalldatetime") {
                if (offset || z && t == "smalldatetime") throw No("R-LINQ-TYPE", shown + " has a time-zone mark, which a " + t + " doesn't take (SQL Server refuses it).", at);
                if (fractionDigits > 3) throw No("R-LINQ-TYPE", shown + " has more than 3 fraction digits, which a " + t + " doesn't take from text (SQL Server refuses it).", at);
                if (t == "datetime") {
                    if (d < new DateTime(1753, 1, 1)) throw No("R-LINQ-TYPE", shown + " is before 1753-01-01, the first date a datetime holds (SQL Server refuses it).", at);
                    long units = (long)Math.Round(frac * 300m / TimeSpan.TicksPerSecond, MidpointRounding.AwayFromZero);
                    var ms = (int)Math.Round(units * 10m / 3m, MidpointRounding.AwayFromZero);
                    if (ms >= 1000 && second >= new DateTime(9999, 12, 31, 23, 59, 59)) throw No("R-LINQ-TYPE", shown + " rounds past 9999-12-31, the last date a datetime holds (SQL Server refuses it).", at);
                    return ms >= 1000 ? second.AddSeconds(1) : second.AddMilliseconds(ms);
                }
                var minute = new DateTime(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0);
                var r = d - minute >= TimeSpan.FromTicks(299990000) ? minute.AddMinutes(1) : minute;
                if (r < new DateTime(1900, 1, 1) || r > new DateTime(2079, 6, 6, 23, 59, 0)) throw No("R-LINQ-TYPE", shown + " is outside what a smalldatetime holds (1900-01-01 to 2079-06-06; SQL Server refuses it).", at);
                return r;
            }
            var m = System.Text.RegularExpressions.Regex.Match(t, @"\Adatetime2(?:\((\d)\))?\z");
            if (m.Success) {
                int n = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, inv) : 7;
                long step = 1; for (int i = n; i < 7; i++) step *= 10;
                long kept = (long)Math.Round((decimal)frac / step, MidpointRounding.AwayFromZero) * step;
                if (second.Ticks + kept > DateTime.MaxValue.Ticks) throw No("R-LINQ-TYPE", shown + " rounds past 9999-12-31, the last date a datetime2 holds (SQL Server refuses it).", at);
                return second.AddTicks(kept);
            }
            return null;
        }
        string DateText(DateTime d) {
            var day = d.Year.ToString(inv) + ", " + d.Month.ToString(inv) + ", " + d.Day.ToString(inv);
            if (d.TimeOfDay == TimeSpan.Zero) return "new DateTime(" + day + ")";
            var time = day + ", " + d.Hour.ToString(inv) + ", " + d.Minute.ToString(inv) + ", " + d.Second.ToString(inv);
            var ticks = d.Ticks % TimeSpan.TicksPerMillisecond;
            if (d.Millisecond == 0 && ticks == 0) return "new DateTime(" + time + ")";
            var text = "new DateTime(" + time + ", " + d.Millisecond.ToString(inv) + ")";
            return ticks == 0 ? text : text + ".AddTicks(" + ticks.ToString(inv) + ")";
        }
        // Text read as a date the way SQL Server reads it, in one place: surrounding spaces ignored; ''
        // is 1900-01-01; eight digits are yyyyMMdd (SQL's form under every language); anything else is invariant
        // (en-US) text, SQL Server's default language. A time-zone mark (Z, +05:00) keeps the text's own clock time, as
        // SQL does for date and datetime2: DateTimeOffset's DateTime, never moved to this machine's zone (DateTime.Parse
        // would move it). SqlDate reads a literal now; SqlDateCs is the same rule as C# for a value known only when the
        // query runs (a parameter).
        // The forms a date's text may take when C# reads it (a value known before the query: a literal, a parameter): read
        // the same under every language, unlike SQL's own (whose reading of 2026-11-20 into a datetime depends on
        // DATEFORMAT, and of 11/21/2026 on the language). An offset keeps the written clock time, never moved to another
        // zone, as SQL does into date and datetime2. Used by assignment and by every conversion of text to a date.
        var exactDateForms = new[] { "yyyyMMdd", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF",
            "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
            "yyyy-MM-ddTHH:mmK", "yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mmK", "yyyy-MM-dd HH:mm:ssK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK" };
        var exactDateFormsCs = "new[] { " + string.Join(", ", exactDateForms.Select(f => "\"" + f + "\"")) + " }";
        // Inside a value assigned to a column: literals convert in the exact forms only (ExactDate; no '' default).
        bool exactValues = false;
        bool ExactDate(string text, out DateTime d) {
            DateTimeOffset o;
            if (DateTimeOffset.TryParseExact((text ?? "").Trim(), exactDateForms, inv, System.Globalization.DateTimeStyles.None, out o)) { d = o.DateTime; return true; }
            d = default(DateTime); return false;
        }
        bool SqlDate(string text, out DateTime d) {
            var t = (text ?? "").Trim();
            if (t.Length == 0) { d = new DateTime(1900, 1, 1); return true; }
            if (t.Length == 8 && t.All(char.IsDigit)) return DateTime.TryParseExact(t, "yyyyMMdd", inv, System.Globalization.DateTimeStyles.None, out d);
            DateTimeOffset o;
            if (DateTimeOffset.TryParse(t, inv, System.Globalization.DateTimeStyles.None, out o)) { d = o.DateTime; return true; }
            d = default(DateTime); return false;
        }
        string SqlDateCs(string text) {
            var t = text + ".Trim()"; var invText = "System.Globalization.CultureInfo.InvariantCulture";
            return "(" + t + ".Length == 0 ? new DateTime(1900, 1, 1) : " + t + ".Length == 8 && " + t + ".Trim('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Length == 0"
                + " ? DateTime.ParseExact(" + t + ", \"yyyyMMdd\", " + invText + ")"
                + " : DateTimeOffset.Parse(" + t + ", " + invText + ").DateTime)";
        }
        // A date or GUID literal is a constructor call, which EF6 doesn't translate: on EF6 the prelude makes it a local.
        string Literal(JObject e, string wanted) { var text = LiteralText(e, wanted); return Six() && text.StartsWith("new ", StringComparison.Ordinal) ? Hoist(text) : text; }
        string LiteralText(JObject e, string wanted) {
            var type = S(e["type"]); var value = S(e["value"]);
            // A number's text is written into the C# as it is: validation allows only digits, and this checks again.
            if ((type == "int" || type == "long" || type == "short" || type == "byte" || type == "decimal" || type == "double" || type == "float")
                && !System.Text.RegularExpressions.Regex.IsMatch(value ?? "", @"\A-?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                throw No("R-LINQ-TYPE", "A " + type + " literal's value isn't a number.", e);
            switch (type) {
                case "null": return wanted == null ? "null" : "(" + wanted + (wanted.EndsWith("?", StringComparison.Ordinal) || wanted == "string" || wanted == "byte[]" ? "" : "?") + ")null";
                case "string": {
                    // A string compared with a date or number is SQL's implicit conversion; C# needs the value typed.
                    if (wanted != null && (wanted.StartsWith("DateTime", StringComparison.Ordinal))) {
                        DateTime d;
                        // Inside a value assigned to a column (exactValues: ISNULL(Dt, '…'), a CASE branch), text is a
                        // date only in the exact forms, as when it is the whole value: never a culture's order, never a
                        // default for empty text.
                        if (exactValues ? ExactDate(value, out d) : SqlDate(value, out d)) return DateText(d);
                        throw No("R-LINQ-TYPE", "'" + value + "' isn't a date LINQ can write" + (exactValues ? " (a date is yyyy-MM-dd or yyyyMMdd, with an optional time)" : "") + ".", e);
                    }
                    // SQL converts text to the other side's type: a bit takes 'true', 'false', '1' and '0'; numbers take digits.
                    var wt = wanted?.TrimEnd('?');
                    if (wt == "bool") {
                        var v = value.Trim();
                        if (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase)) return "true";
                        if (v == "0" || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase)) return "false";
                    }
                    // Digits that fit the other side's type (its own range, as SQL's conversion checks it; text that doesn't
                    // fit fails in SQL too, so it's refused below).
                    var digits = value.Trim();
                    var integer = System.Globalization.NumberStyles.AllowLeadingSign;
                    if (System.Text.RegularExpressions.Regex.IsMatch(digits, @"^-?\d+$")) {
                        long lv;
                        bool fits = long.TryParse(digits, integer, inv, out lv)
                            && (wt == "long" || wt == "int" && lv >= int.MinValue && lv <= int.MaxValue || wt == "short" && lv >= short.MinValue && lv <= short.MaxValue || wt == "byte" && lv >= 0 && lv <= 255);
                        if (fits) return lv.ToString(inv) + (lv < int.MinValue || lv > int.MaxValue ? "L" : "");
                    }
                    // SQL: '' as int is 0. Inside an assigned value it is refused, as when it is the whole value.
                    if ((wt == "int" || wt == "long" || wt == "short" || wt == "byte") && digits.Length == 0 && !exactValues) return "0";
                    decimal dv;
                    if (wt == "decimal" && System.Text.RegularExpressions.Regex.IsMatch(digits, @"^-?\d+(\.\d+)?$") && decimal.TryParse(digits, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, inv, out dv)) return digits + "m";
                    Guid gv;
                    if (wt == "Guid" && Guid.TryParse(value.Trim(), out gv)) return "new Guid(\"" + gv.ToString("D") + "\")";
                    if (wanted != null && wanted != "string" && wanted != "string?") throw No("R-LINQ-TYPE", "The text '" + value + "' is compared with a " + wanted.TrimEnd('?') + "; LINQ needs the conversion written out.", e);
                    return Str(value);
                }
                case "int":
                    if (wanted != null && wanted.StartsWith("bool", StringComparison.Ordinal) && (value == "1" || value == "0")) return value == "1" ? "true" : "false";
                    if (wanted != null && wanted.StartsWith("decimal", StringComparison.Ordinal)) return value + "m";
                    if (wanted != null && wanted.StartsWith("double", StringComparison.Ordinal)) return value + "d";
                    return value;
                case "long": return value + "L";
                case "decimal": return value + "m";
                case "double": return value.IndexOfAny(new[] { 'E', 'e', '.' }) >= 0 ? value + "d" : value + ".0d";
                case "float": return value + "f";
                case "bool": return B(e["value"]) ? "true" : "false";
                case "date": case "datetime": {
                    DateTime d;
                    // A literal folded from CAST('…' AS <type>) keeps the CAST's SQL type (sqlType): its text is read
                    // in the exact forms, and the value is that type's (range, precision, offset), as SQL makes it
                    // before anything else sees it (CAST('01/02/26' AS date) is refused, CAST('1500-01-01' AS datetime)
                    // is refused, CAST('…00.001' AS datetime) is …00.000).
                    var castType = S(e["sqlType"]);
                    if (castType != null) {
                        if (!ExactDate(value, out d)) throw No("R-LINQ-TYPE", "CAST('" + value + "' AS " + castType + "): the text isn't a date in a form read the same everywhere; write it as yyyy-MM-dd, yyyyMMdd or yyyy-MM-ddTHH:mm:ss.", e);
                        var shaped = SqlDateAs(d, value, castType, "CAST('" + value + "' AS " + castType + ")", e);
                        if (shaped != null) return DateText(shaped.Value);
                    }
                    else if (!(exactValues ? ExactDate(value, out d) : SqlDate(value, out d))) throw No("R-LINQ-TYPE", "'" + value + "' isn't a date LINQ can write.", e);
                    // A date literal has no time of day, as in SQL.
                    return DateText(type == "date" ? d.Date : d);
                }
                case "guid": return "new Guid(" + Str(value) + ")";
                default: throw No("R-LINQ-TYPE", "LINQ can't write a " + type + " literal.", e);
            }
        }
        string Like(string operand, JToken operandNode, JObject pattern, JObject escape, (Dictionary<string, string> access, string group, Dictionary<string, string> keys, Func<string, Dictionary<string, string>> element) ctx, int depth) {
            var p = S(pattern["kind"]) == "literal" && S(pattern["type"]) == "string" ? S(pattern["value"]) : null;
            // StartsWith, EndsWith and Contains only on a row's value: on a value known before the query EF runs them in C#,
            // case-sensitively, where LIKE follows the collation. EF.Functions.Like stays in SQL.
            if (p != null && escape == null && !LocalOnly(operandNode)) {
                bool NoWildcards(string s) { return s.IndexOfAny(new[] { '%', '_', '[' }) < 0; }
                if (p.Length > 1 && p.EndsWith("%", StringComparison.Ordinal) && !p.StartsWith("%", StringComparison.Ordinal) && NoWildcards(p.Substring(0, p.Length - 1))) return operand + ".StartsWith(" + Str(p.Substring(0, p.Length - 1)) + ")";
                if (p.Length > 1 && p.StartsWith("%", StringComparison.Ordinal) && !p.EndsWith("%", StringComparison.Ordinal) && NoWildcards(p.Substring(1))) return operand + ".EndsWith(" + Str(p.Substring(1)) + ")";
                if (p.Length > 2 && p.StartsWith("%", StringComparison.Ordinal) && p.EndsWith("%", StringComparison.Ordinal) && NoWildcards(p.Substring(1, p.Length - 2))) return operand + ".Contains(" + Str(p.Substring(1, p.Length - 2)) + ")";
                // LIKE without wildcards stays LIKE: = ignores trailing spaces on both sides and LIKE doesn't (for nvarchar a
                // value 'abc ' doesn't match LIKE 'abc'), so writing it as == would match rows SQL doesn't.
            }
            return (ef6 ? "System.Data.Entity.DbFunctions.Like(" : "EF.Functions.Like(") + operand + ", " + expr(pattern, ctx, depth + 1) + (escape != null ? ", " + expr(escape, ctx, depth + 1) : "") + ")";
        }

        // One expression. Each result is safe to use as an operand (bracketed where C# precedence needs it).
        expr = (t, ctx, depth) => {
            tpCore.deeper(depth);
            var e = (JObject)t;
            // In a grouped query, an expression that is a GROUP BY key (YEAR(o.OrderDate)) is that key.
            if (ctx.group != null && ctx.keys != null && S(e["kind"]) != "aggregate" && S(e["kind"]) != "literal") { string groupKey; if (ctx.keys.TryGetValue(Key(e), out groupKey)) return groupKey; }
            // EF6: a value with no row in it, which EF Core works out in C# before the query, is worked out in the prelude.
            if (Six() && Hoistable(e)) {
                hoisting = true; string local;
                try { local = expr(t, ctx, depth); } finally { hoisting = false; }
                return Simple(local) ? local : Hoist(local);
            }
            string X(JToken x) { return expr(x, ctx, depth + 1); }
            // Whole-number arithmetic or a minus of parameters (no row in it): EF Core works it out in C# before the
            // query, where it would wrap on overflow; SQL fails instead. Computed under checked(...), it fails too, in
            // a WHERE as in a SET. EF6 leaves it in the query, where SQL checks it. Literal-only arithmetic is the
            // compiler's, which refuses an overflow itself.
            string KnownWhole(JObject node, string text) {
                var nt = S(node["type"]);
                if (Six() || !(nt == "int" || nt == "long" || nt == "short" || nt == "byte") || !VariablesOnly(node)) return text;
                if (S(node["kind"]) == "binary" && !new[] { "add", "sub", "mul", "div", "mod" }.Contains(S(node["op"]))) return text;
                if (S(node["kind"]) == "unary" && S(node["op"]) != "neg") return text;
                return "checked" + text;
            }
            string Typed(JToken x, string wanted) { return S(x?["kind"]) == "literal" ? Literal((JObject)x, wanted) : X(x); }
            // Text read as a number, as SQL converts it (EF translates Convert.ToX as CONVERT to that exact type). A decimal
            // is different: EF writes Convert.ToDecimal as CONVERT(decimal(18, 2), x), so 1.2345 would
            // compare as 1.23. Text from a parameter or the session is a C# value, parsed before the query runs and sent as
            // an exact literal (EF.Constant); text from the row has no exact form and refuses, as an assignment does.
            // Text known before the query runs (only parameters, session values and literals: VariablesOnly) is parsed in C#
            // with SQL Server's rules: NULL stays NULL (Convert.ToInt32(null) would be 0), '' is 0 for whole numbers and
            // floats (SQL's CAST('' AS int)), and a decimal goes as an exact literal.
            // Against a decimal, SQL Server converts the text to the decimal side's own type, rounding half away from zero,
            // in a comparison, an IN list and arithmetic alike (measured on SQL Server, 2026-12-06: CAST(1.3 AS
            // decimal(5,1)) = '1.25' is true, CAST(1.2 AS decimal(5,1)) + '1.25' is 2.5, CAST(-1.3 AS decimal(5,1)) =
            // '-1.25' is true, 1.3 = '1.25' is true, 1.30 = '1.25' is false, CAST(1.3 AS money) = '1.25' is false). Text
            // with more whole digits than that type holds fails, as SQL's conversion does (1.3 = '12.5' is an error).
            // decSide is that decimal side; when its SQL type isn't known, the text is refused. Without one (a CAST with no
            // SQL type), the text's exact value is used.
            string TextAsNum(JToken side, string text, string numType, JToken decSide = null) {
                const string invText = "System.Globalization.CultureInfo.InvariantCulture";
                // Known before the query: no row in it (LocalOnly). A NULL stays NULL, also inside an expression of
                // parameters (LTRIM(@p): the string functions keep a local NULL, below).
                bool known = side != null && LocalOnly(side);
                // EF6 computes a known value in the prelude, as plain C#: one that reads the database's clock (a BAQ date
                // constant) or needs SQL (DATEDIFF, LIKE) has no form there.
                if (known && ef6 && !PreludeSafe(side)) throw No("R-LINQ-EF6", "Text that reads the database's clock, compares, or needs an SQL-only function, read as a number, has no Entity Framework 6 form.", side);
                if (numType == "decimal") {
                    if (known) {
                        if (decSide == null)
                            // The text's exact value through the conversion layer (kind 0: no rounding; past what a C#
                            // decimal holds exactly it fails, never rounds).
                            return Exact(text + " == null ? (decimal?)null : " + Helper("DecText") + "(" + text + ", 38, 28, 0)");
                        // Rounded once to the decimal side's type through the conversion layer, as SQL converts it.
                        var decShape = OperandDecimalShape(decSide);
                        if (decShape == null) throw No("R-LINQ-TYPE", "Text used with a decimal whose SQL precision and scale aren't known: SQL Server rounds the text to that decimal's type first, which LINQ can't follow here. CAST the text, or the decimal, to an explicit decimal type.", side);
                        return Exact(text + " == null ? (decimal?)null : " + Helper("DecText") + "(" + text + ", " + DecArgs(decShape.Value) + ")");
                    }
                    throw No("R-LINQ-TYPE", "Text from the row used as a decimal has no exact LINQ form (EF converts text to decimal(18, 2), which would round); compare or calculate with a number column, or CAST the number to text.", side);
                }
                // smallint and tinyint parse to their own type, so a value out of their range fails as SQL's conversion does.
                var cs = numType == "double" ? "double" : numType == "long" ? "long" : numType == "short" ? "short" : numType == "byte" ? "byte" : "int";
                if (known) {
                    // NaN and Infinity aren't values SQL holds or converts: text naming them fails.
                    var parse = numType == "double"
                        ? "double.Parse(" + text + ".Trim().ToLowerInvariant().Contains(\"n\") ? \"not a number\" : " + text + ".Trim(), System.Globalization.NumberStyles.Float, " + invText + ")"
                        : cs + ".Parse(" + text + ".Trim(), System.Globalization.NumberStyles.AllowLeadingSign, " + invText + ")";
                    return Local("(" + text + " == null ? (" + cs + "?)null : " + text + ".Trim().Length == 0 ? (" + cs + "?)0 : " + parse + ")");
                }
                if (Six()) throw No("R-LINQ-EF6", "Text from the row read as a number has no Entity Framework 6 form (EF6 has no conversion from text to a number); compare or calculate with a number column, or CAST the number to text.", side);
                return "Convert." + (cs == "double" ? "ToDouble" : cs == "long" ? "ToInt64" : cs == "short" ? "ToInt16" : cs == "byte" ? "ToByte" : "ToInt32") + "(" + text + ")";
            }
            // Text read as a date (SQL's conversion): EF Core's CONVERT. EF6 has none: a value known before the query is
            // converted in the prelude, text from the row refuses.
            // Text that is a string in C# too: a text column or a parameter.
            // (A string function of text, LTRIM(@p) or UPPER(t.Name), is a string in C# as well.)
            bool TextSource(JToken x) {
                var k = S(x?["kind"]);
                if (k == "call") { var fn = S(x["fn"]); return S(x["type"]) == "string" && (fn == "left" || fn == "right" || fn == "substring" || fn == "upper" || fn == "lower" || fn == "ltrim" || fn == "rtrim" || fn == "trim" || fn == "replace"); }
                return (k == "column" || k == "param") && (S(x["type"]) == "string" || S(x["type"]) == null && k == "param");
            }
            string ToDate(JToken side, string text, bool keepNull = true, bool dateOnly = false, bool exactCast = false) {
                // NULL text stays NULL (Convert.ToDateTime(null) is DateTime.MinValue), as the numbers' TextAsNum does.
                // A DATEADD's date (keepNull false) needs a DateTime to add to; SQL keeps NULL there itself. Only a
                // text column or parameter is tested: an expression typed as text in SQL can be another type in C#
                // (DATEADD over text is a DateTime there), where "== null" doesn't compile. Text known before the
                // query, in an explicit CAST (exactCast) or inside a value assigned to a column (exactValues), is read
                // by C# in the exact invariant forms (never the server's culture, never moved to its time zone); other
                // text fails loudly. A read's implicit comparison of known text with a date keeps Convert.ToDateTime,
                // as before. Text from the row is SQL's CONVERT (EF Core's Convert.ToDateTime). Into a date (dateOnly:
                // CAST AS date) the time of day is dropped, as SQL drops it.
                bool knownText = side != null && LocalOnly(side) && (exactCast || exactValues);
                string Read(string x) {
                    var r = knownText ? "DateTimeOffset.ParseExact((" + x + ").Trim(), " + exactDateFormsCs + ", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None).DateTime" : "Convert.ToDateTime(" + x + ")";
                    return dateOnly ? r + ".Date" : r;
                }
                var converted = keepNull && side != null && TextSource(side) && Nullable(side) ? "(" + text + " == null ? (DateTime?)null : " + Read(text) + ")" : Read(text);
                if (!Six()) return converted;
                if (LocalOnly(side) && PreludeSafe(side)) return Hoist(converted);
                if (LocalOnly(side)) throw No("R-LINQ-EF6", "Text that reads the database's clock (a BAQ date constant), compares, or needs an SQL-only function, read as a date, has no Entity Framework 6 form: the prelude would compute it in C#, which has no such functions and compares differently.", side);
                throw No("R-LINQ-EF6", "Text from the row read as a date has no Entity Framework 6 form (EF6 has no conversion from text to a date); compare with a date column.", side);
            }
            // A value as text (SQL's CONVERT to nvarchar): EF Core's Convert.ToString. On EF6, ToString() of the value as its
            // own type, which EF6 writes as a CAST to text: NULL stays NULL in SQL. A bit is '1' or '0' as SQL writes it
            // (EF6's ToString of a bool is 'True' or 'False'), and NULL when it is NULL.
            string ToText(JToken x, string text) {
                if (!Six()) return "Convert.ToString(" + text + ")";
                var xt = S(x?["type"]);
                if (xt == "string") return text;
                if (xt == "null") return "(string)null";
                var cs = CsType(xt);
                if (cs == null || xt == "binary") throw No("R-LINQ-EF6", "A " + (xt ?? "value of unknown type") + " as text has no Entity Framework 6 form here.", x);
                if (xt == "bool") return Nullable(x, true) ? "((bool?)" + text + " == true ? \"1\" : (bool?)" + text + " == false ? \"0\" : (string)null)" : "((bool)" + text + " ? \"1\" : \"0\")";
                return "((" + cs + ")" + text + ").ToString()";
            }
            // "x isn't NULL", said so C# compiles it without warning CS0472 (a test that can't fail on a value C# can't hold
            // NULL in): a database-nullable column tests itself; a column NULL only as the null side of a LEFT JOIN tests
            // its row; a table's non-nullable column needs no test (null); anything else tests its boxed value, which EF
            // translates as IS NOT NULL.
            string NotNullTest(JToken x) {
                if (!IsValueType(S(x["type"]))) return X(x) + " != null";
                if (S(x["kind"]) == "column") {
                    var src = S(x["source"]);
                    bool table = src != null && dbNullable.ContainsKey(src);
                    if (table && DbNullable(x)) return X(x) + " != null";
                    // The row test only for a table's row; a subquery's row (LEFT JOIN to a subquery) tests the value.
                    if (table && nullSide.Contains(src) && ctx.access.ContainsKey(src)) return ctx.access[src] + " != null";
                    if (table) return null;
                }
                // EF6 can't cast to object: HasValue of the value as its nullable type instead (IS NOT NULL; != null there
                // would be warning CS0472 again).
                if (Six()) {
                    var boxed = CsType(S(x["type"]));
                    if (boxed == null) throw No("R-LINQ-EF6", "A NULL test of a value of unknown type has no Entity Framework 6 form.", x);
                    return "((" + boxed + "?)" + X(x) + ").HasValue";
                }
                return "(object)" + X(x) + " != null";
            }
            // EF Core: a form that unwraps a value that can be NULL (x.Value.Year, x.Value.AddDays(n), (double)x) throws
            // "Nullable object must have a value" on a NULL row, because EF Core works out the final projection in C#.
            // These functions are NULL when any of those arguments is: the form runs only when none is NULL, else NULL,
            // which EF Core translates to a CASE that returns NULL. EF6 sends the whole query to SQL and needs only the
            // nullable type (NullableComputed6).
            string NullGuard(string form, string csType, params JToken[] unwrapped) {
                if (ef6) return form;
                // Flow-aware: inside a CASE branch that already tested the value (WHEN x IS NULL … ELSE), no second test.
                var tests = unwrapped.Where(a => a != null && S(a["kind"]) != "literal" && IsValueType(S(a["type"])) && Nullable(a, true)).Select(IsNullTest).Where(nt => nt != null).Distinct().ToList();
                if (tests.Count == 0) return form;
                // The same text the CASE writer gives for CASE WHEN x IS NULL THEN NULL ELSE … END, so reading this back and
                // writing it again gives the same LINQ (the round-trip tests).
                return "((" + string.Join(" || ", tests) + ") ? (" + csType + "?)(" + csType + "?)null : (" + csType + "?)" + form + ")";
            }
            // "x is NULL", the opposite of NotNullTest (null when x can't be NULL in C#).
            string IsNullTest(JToken x) {
                var nn = NotNullTest(x);
                if (nn == null) return null;
                return nn.EndsWith(" != null", StringComparison.Ordinal) ? nn.Substring(0, nn.Length - " != null".Length) + " == null" : "!(" + nn + ")";
            }
            // A CASE branch in the CASE's C# type; a bit in a numeric CASE is 1 or 0, as SQL converts it. Text that
            // isn't a literal (a parameter: Fetch lifts a branch's '2026-11-20' into one) in a CASE of another type is
            // converted as SQL converts it, by a CAST to the CASE's type, which parses exactly (a C# cast of a string
            // doesn't compile). Text into a decimal or float CASE is refused: SQL converts it to the CASE's precision
            // and scale, which the other branches decide.
            string Branch(JToken x, string type, string logical = null) {
                var bt = type.TrimEnd('?');
                if (S(x["type"]) == "bool" && S(x["kind"]) != "literal" && (bt == "int" || bt == "long" || bt == "short" || bt == "byte" || bt == "decimal" || bt == "double"))
                    return "(" + type + ")(" + X(x) + " ? 1 : 0)";
                if (S(x["kind"]) != "literal" && (S(x["kind"]) == "param" ? CsLogicalType(x) : NodeType(x)) == "string" && bt != "string") {
                    var to = logical ?? (bt == "DateTime" ? "datetime" : bt == "Guid" ? "guid" : bt);
                    if (to == "decimal" || to == "double" || to == "float") throw No("R-LINQ-TYPE", "Text and numbers in the branches of one CASE: CAST the text to the CASE's type in SQL.", x);
                    var text = x.DeepClone(); text["type"] = "string";
                    var cast = new JObject { ["kind"] = "cast", ["operand"] = text, ["to"] = new JObject { ["type"] = to }, ["type"] = to };
                    if (x["span"] != null) cast["span"] = x["span"].DeepClone();
                    return "(" + type + ")" + X(cast);
                }
                // Text beside a date: the CASE is a date, so the literal's time is dropped.
                if (logical == "date" && S(x["kind"]) == "literal" && S(x["type"]) == "string") {
                    var asDate = (JObject)x.DeepClone(); asDate["type"] = "date";
                    return "(" + type + ")" + Typed(asDate, type);
                }
                return "(" + type + ")" + Typed(x, type);
            }
            // A date value as DateTime: .Value on a database-nullable column, a cast on any other nullable value.
            string AsDate(JToken x) {
                if (!Nullable(x) || !IsValueType(S(x["type"]))) return X(x);
                if (S(x["kind"]) == "column" && S(x["source"]) != null && dbNullable.ContainsKey(S(x["source"])) && DbNullable(x)) return X(x) + ".Value";
                return "((DateTime)" + X(x) + ")";
            }
            // CONVERT to text with a style. Dates are written from their parts (EF translates each to SQL); a binary's hex
            // (style 2: the Epicor "LobVersion" fields over SysRevID) is Convert.ToHexString, which EF can only evaluate in
            // the final projection. NULL stays NULL: a database-nullable value is tested, and a value that is NULL only
            // on the null side of a LEFT JOIN tests its row.
            string Styled(JObject ce, string from, string to, int style) {
                var operand = ce["operand"];
                // CONVERT(binary(8), x.SysRevID) and other same-type casts change nothing: look through them.
                while (S(operand["kind"]) == "cast" && S(operand["to"]?["type"]) == S(operand["operand"]?["type"]) && operand["style"] == null) operand = operand["operand"];
                if (to != "string") throw No("R-LINQ-STYLE", "LINQ can't read text with CONVERT's style " + style.ToString(inv) + ".", ce);
                string format;
                if (from == "date" || from == "datetime") {
                    string P2(string v) { return "(" + v + " < 10 ? \"0\" : \"\") + " + v + ".ToString()"; }
                    var d = "@D";
                    string Y4 = d + ".Year.ToString()", Y2 = P2("(" + d + ".Year % 100)"), M = P2(d + ".Month"), Dd = P2(d + ".Day");
                    switch (style) {
                        case 101: format = M + " + \"/\" + " + Dd + " + \"/\" + " + Y4; break;
                        case 1: format = M + " + \"/\" + " + Dd + " + \"/\" + " + Y2; break;
                        case 103: format = Dd + " + \"/\" + " + M + " + \"/\" + " + Y4; break;
                        case 3: format = Dd + " + \"/\" + " + M + " + \"/\" + " + Y2; break;
                        case 110: format = M + " + \"-\" + " + Dd + " + \"-\" + " + Y4; break;
                        case 10: format = M + " + \"-\" + " + Dd + " + \"-\" + " + Y2; break;
                        case 102: format = Y4 + " + \".\" + " + M + " + \".\" + " + Dd; break;
                        case 111: format = Y4 + " + \"/\" + " + M + " + \"/\" + " + Dd; break;
                        case 112: format = Y4 + " + " + M + " + " + Dd; break;
                        case 23: format = Y4 + " + \"-\" + " + M + " + \"-\" + " + Dd; break;
                        case 108: case 8: case 24: format = P2(d + ".Hour") + " + \":\" + " + P2(d + ".Minute") + " + \":\" + " + P2(d + ".Second"); break;
                        case 120: case 20: format = Y4 + " + \"-\" + " + M + " + \"-\" + " + Dd + " + \" \" + " + P2(d + ".Hour") + " + \":\" + " + P2(d + ".Minute") + " + \":\" + " + P2(d + ".Second"); break;
                        default: throw No("R-LINQ-STYLE", "LINQ has no form for date style " + style.ToString(inv) + " yet.", ce);
                    }
                }
                else if (from == "binary" && style == 2) {
                    if (Six()) throw No("R-LINQ-EF6", "CONVERT of binary to hex text (style 2) has no Entity Framework 6 form (EF Core runs it in C# over the result; EF6 can't).", ce);
                    format = "Convert.ToHexString(@D)";
                }
                else throw No("R-LINQ-STYLE", "LINQ has no form for CONVERT style " + style.ToString(inv) + " from " + (from ?? "this type") + ".", ce);
                var text = X(operand);
                if (!Nullable(operand)) return "(" + format.Replace("@D", text) + ")";
                // Nullable: test the value itself when C# can hold NULL in it, else the LEFT JOIN row it comes from.
                if (S(operand["kind"]) == "column" && IsValueType(from) && !DbNullable(operand)) {
                    var src = S(operand["source"]);
                    if (src == null || !nullSide.Contains(src)) return "(" + format.Replace("@D", text) + ")";
                    return "(" + ctx.access[src] + " == null ? (string)null : " + format.Replace("@D", text) + ")";
                }
                if (S(operand["kind"]) == "column" && from == "binary") return "(" + text + " == null ? (string)null : " + format.Replace("@D", text) + ")";
                if (S(operand["kind"]) == "column") return "(" + text + " == null ? (string)null : " + format.Replace("@D", "((DateTime)" + text + ")") + ")";
                throw No("R-LINQ-STYLE", "CONVERT with a style of a value that can be NULL works on a column, not an expression, in LINQ.", ce);
            }
            string AsNullable(JToken x) {
                // A value-type column that can be NULL (the null side of an outer join) needs a nullable type in C#.
                var text = X(x);
                return S(x["kind"]) == "column" && IsValueType(S(x["type"])) && Nullable(x) ? "(" + CsType(S(x["type"])) + "?)" + text : text;
            }
            switch (S(e["kind"])) {
                case "column": {
                    var src = S(e["source"]);
                    string access;
                    if (src == null || !ctx.access.TryGetValue(src, out access)) throw No("R-LINQ-TYPE", "Column " + (src == null ? "" : src + ".") + S(e["name"]) + " isn't reachable here in LINQ.", e);
                    if (ctx.group != null && ctx.keys != null) {
                        string key;
                        if (ctx.keys.TryGetValue(Key(e), out key)) return key;
                        throw No("R-LINQ-TYPE", "Column " + src + "." + S(e["name"]) + " is neither grouped nor aggregated.", e);
                    }
                    Dictionary<string, string> props; string prop = null;
                    if (sourceProps.TryGetValue(src, out props) && !props.TryGetValue(S(e["name"]), out prop)) throw No("R-LINQ-NOPROPERTY", "Column " + S(e["name"]) + " has no EF property.", e);
                    return access + "." + Ident(prop ?? S(e["name"]));
                }
                case "literal": return Literal(e, null);
                case "param": return paramVars[S(e["name"])];
                case "context": {
                    // EF6 has no DateTime.Today and no DateTime methods over it: today is TruncateTime(DateTime.Now), the
                    // database's date as EF Core's DateTime.Today is, and the BAQ dates are counted from it with DbFunctions.
                    if (Six()) {
                        const string today6 = "System.Data.Entity.DbFunctions.TruncateTime(DateTime.Now)";
                        const string month6 = "System.Data.Entity.DbFunctions.AddDays(" + today6 + ", 1 - DateTime.Now.Day)";
                        string D6(string v) { return "((DateTime)" + v + ")"; }
                        string Days6(string v, int n) { return "System.Data.Entity.DbFunctions.AddDays(" + v + ", " + n.ToString(inv) + ")"; }
                        string Months6(string v, int n) { return "System.Data.Entity.DbFunctions.AddMonths(" + v + ", " + n.ToString(inv) + ")"; }
                        if (S(e["name"]) == "today") return D6(today6);
                        switch (S(e["name"]) == "baq" ? S(e["constant"]) : null) {
                            case "Tomorrow": return D6(Days6(today6, 1));
                            case "Yesterday": return D6(Days6(today6, -1));
                            case "FirstDayOfMonth": return D6(month6);
                            case "LastDayOfMonth": return D6(Days6(Months6(month6, 1), -1));
                            case "FirstDayOfNextMonth": return D6(Months6(month6, 1));
                            case "LastDayOfNextMonth": return D6(Days6(Months6(month6, 2), -1));
                            case "FirstDayOfPrevMonth": return D6(Months6(month6, -1));
                            case "LastDayOfPrevMonth": return D6(Days6(month6, -1));
                            case "Year": return "DateTime.Now.Year";
                            case "Month": return "DateTime.Now.Month";
                            case "Day": return "DateTime.Now.Day";
                        }
                    }
                    switch (S(e["name"])) {
                        case "company": return companyExpr;
                        case "user": return Opt("user", "Session.UserID");
                        case "plant": return Opt("plant", "Session.PlantID");
                        case "today": return "DateTime.Today";
                        case "now": return "DateTime.Now";
                    }
                    switch (S(e["constant"])) {
                        case "Tomorrow": return "DateTime.Today.AddDays(1)";
                        case "Yesterday": return "DateTime.Today.AddDays(-1)";
                        case "FirstDayOfMonth": return "new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)";
                        case "LastDayOfMonth": return "new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1).AddDays(-1)";
                        case "FirstDayOfNextMonth": return "new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1)";
                        case "LastDayOfNextMonth": return "new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(2).AddDays(-1)";
                        case "FirstDayOfPrevMonth": return "new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1)";
                        case "LastDayOfPrevMonth": return "new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddDays(-1)";
                        case "Year": return "DateTime.Today.Year";
                        case "Month": return "DateTime.Today.Month";
                        case "Day": return "DateTime.Today.Day";
                        // Epicor keeps times of day as seconds since midnight (ChangeTime, …); CurrentTime is now's.
                        case "CurrentTime": return "(DateTime.Now.Hour * 3600 + DateTime.Now.Minute * 60 + DateTime.Now.Second)";
                    }
                    // Values of the Epicor session, as Session's own property (the "session" option names another object).
                    string canon;
                    if (tpLinqSession.TryGetValue(S(e["constant"]) ?? "", out canon)) return Opt("session", "Session") + "." + canon;
                    throw No("R-LINQ-FUNCTION", "LINQ has no form for the BAQ constant " + S(e["constant"]) + ".", e);
                }
                case "unary": {
                    var op = S(e["op"]) == "neg" ? "-" : S(e["op"]) == "plus" ? "+" : "~";
                    return KnownWhole(e, "(" + op + X(e["operand"]) + ")");
                }
                case "binary": {
                    var l = e["left"]; var r = e["right"];
                    // String +, also when binding couldn't type the whole (CONVERT(varchar, x) + '/'): a string on either side.
                    // (Text plus a number is the number's arithmetic: the binder types it so, and it goes below.)
                    if (S(e["type"]) == "string" || S(e["type"]) == null && S(e["op"]) == "add" && (S(l?["type"]) == "string" || S(r?["type"]) == "string")) {
                        // SQL's + gives NULL when either side is NULL; EF's gives '' for the NULL side.
                        // SQL's + is NULL when a side is NULL: say so with a test on each side that can be (NotNullTest).
                        var tests = new List<string>();
                        foreach (var side in new[] { l, r }) {
                            if (!Nullable(side, true)) continue;
                            var isn = IsNullTest(side);
                            if (isn != null) tests.Add(isn);
                        }
                        if (tests.Count == 0) return "(" + X(l) + " + " + X(r) + ")";
                        return "(" + string.Join(" || ", tests) + " ? (string)null : " + X(l) + " + " + X(r) + ")";
                    }
                    if (DateMinusDate(e)) throw No("R-LINQ-TYPE", "Date minus date has a LINQ form only in a comparison with a number of days.", e);
                    // Decimal division worked out before the query: SQL gives the result its own scale (1.0 / 3 is
                    // 0.333333, scale 6) and C# gives 28 places. Refused rather than modeled.
                    if (S(e["op"]) == "div" && (S(e["type"]) == "decimal" || S(l["type"]) == "decimal" || S(r["type"]) == "decimal") && LocalOnly(e))
                        throw No("R-LINQ-TYPE", "Decimal division of values known before the query is refused: SQL Server gives the result its own scale (1.0 / 3 is 0.333333), which C# doesn't. Divide in SQL with a column, or write the quotient.", e);
                    // In a write, decimal division over the row too: its result's scale comes from SQL's rules for the
                    // operands' types, which the LINQ cast (decimal) doesn't carry, and nothing offline checks the
                    // provider's translation of it. Refused.
                    if (S(e["op"]) == "div" && model["write"] != null && (S(e["type"]) == "decimal" || S(l["type"]) == "decimal" || S(r["type"]) == "decimal"))
                        throw No("R-LINQ-TYPE", "A write doesn't divide decimals: SQL Server gives the quotient a scale from the operands' types, which isn't carried through here. Compute the value in a query, or write it.", e);
                    var ops =new Dictionary<string, string> { ["add"] = "+", ["sub"] = "-", ["mul"] = "*", ["div"] = "/", ["mod"] = "%", ["bitand"] = "&", ["bitor"] = "|", ["bitxor"] = "^" };
                    // A text literal beside a decimal is that decimal's type, rounded (TextLiteralBesideDecimal).
                    l = TextLiteralBesideDecimal(l, r); r = TextLiteralBesideDecimal(r, l);
                    // Mixed literal types take the other side's type (5 * price is decimal arithmetic in both).
                    string lt = TypeOf(r, false), rt = TypeOf(l, false);
                    string ax = Typed(l, S(l["kind"]) == "literal" ? lt : null), bx = Typed(r, S(r["kind"]) == "literal" ? rt : null);
                    // SQL converts across types where C# won't: text against a number is read as that number (a parameter
                    // declared as text, say); decimal with float is float arithmetic.
                    var anums = new HashSet<string> { "int", "long", "short", "byte", "decimal", "double" };
                    string al = S(l["type"]), ar = S(r["type"]);
                    string AsDouble(JToken side, string text) { return "(double" + ((TypeOf(side, false) ?? "").EndsWith("?") ? "?" : "") + ")" + text; }
                    if (al == "string" && anums.Contains(ar) && S(l["kind"]) != "literal") ax = TextAsNum(l, ax, ar, r);
                    else if (ar == "string" && anums.Contains(al) && S(r["kind"]) != "literal") bx = TextAsNum(r, bx, al, l);
                    if (al == "decimal" && ar == "double") ax = AsDouble(l, ax);
                    else if (ar == "decimal" && al == "double") bx = AsDouble(r, bx);
                    return KnownWhole(e, "(" + ax + " " + ops[S(e["op"])] + " " + bx + ")");
                }
                case "compare": {
                    var l = (JObject)e["left"]; var r = (JObject)e["right"];
                    var op = S(e["op"]);
                    TextBesideNumberRefused(new JToken[] { l, r }, "a comparison");
                    if (companiesExpr != null && (op == "eq" || op == "ne") && !B(e["oneRow"]))
                        foreach (var (col, other) in new[] { (l, r), (r, l) })
                            if (S(col["kind"]) == "column" && ci.Equals(S(col["name"]), "Company") && S(other["kind"]) == "context" && S(other["name"]) == "company") {
                                if (op == "eq") return "(" + companiesExpr + ".Contains(" + X(col) + "))";
                                var cn = Nullable(col) ? NotNullTest(col) : null;
                                return "(!" + companiesExpr + ".Contains(" + X(col) + ")" + (cn != null ? " && " + cn : "") + ")";
                            }
                    if (op == "isDistinctFrom" || op == "isNotDistinctFrom") {
                        // C#'s == treats two nulls as equal, which is exactly IS NOT DISTINCT FROM.
                        return "(" + AsNullable(l) + (op == "isDistinctFrom" ? " != " : " == ") + AsNullable(r) + ")";
                    }
                    if (S(l["kind"]) == "literal" && S(l["type"]) == "null" || S(r["kind"]) == "literal" && S(r["type"]) == "null") return "false";   // = NULL is never true
                    // Text compared with a date: SQL converts the text to a date, dropping its time (CAST('2026-11-20'
                    // AS date) = '2026-11-20T10:30:00' is true). The text literal is read as a date literal, which has
                    // no time of day.
                    foreach (var (dateSide, textSide, isLeft) in new[] { (l, r, false), (r, l, true) })
                        if (S(dateSide["type"]) == "date" && S(textSide["kind"]) == "literal" && S(textSide["type"]) == "string") {
                            var asDate = (JObject)textSide.DeepClone(); asDate["type"] = "date";
                            var copy = (JObject)e.DeepClone(); copy[isLeft ? "left" : "right"] = asDate;
                            return X(copy);
                        }
                    // bit = 1 / bit = 0: the column itself, or its negation.
                    foreach (var (col, lit) in new[] { (l, r), (r, l) })
                        if (S(col["type"]) == "bool" && S(lit["kind"]) == "literal" && (S(lit["type"]) == "int" || S(lit["type"]) == "bool") && (op == "eq" || op == "ne")) {
                            bool one = S(lit["type"]) == "bool" ? B(lit["value"]) : S(lit["value"]) == "1";
                            bool positive = one == (op == "eq");
                            var colText = Nullable(col) && S(col["kind"]) == "column" ? "(" + X(col) + " == true)" : X(col);
                            return positive ? colText : (Nullable(col) ? "(" + X(col) + " == false)" : "!" + colText);
                        }
                    // Date minus date compared with a number n: SQL compares the difference with n days, so (a - b) op n is
                    // a op b + n days, exactly, with or without a time part (AR/AP aging BAQs).
                    if (DateMinusDate(l) || DateMinusDate(r)) {
                        var dmd = DateMinusDate(l) ? l : r; var n = DateMinusDate(l) ? r : l;
                        if (DateMinusDate(n)) throw No("R-LINQ-TYPE", "Two date differences compared have no LINQ form yet.", e);
                        var nt = S(n["type"]);
                        if (nt != "int" && nt != "long" && nt != "short" && nt != "byte" && nt != "decimal" && nt != "double") throw No("R-LINQ-TYPE", "Date minus date compares with a number of days in LINQ.", e);
                        var a = (JObject)dmd["left"]; var b = (JObject)dmd["right"];
                        var bText = Nullable(b) && IsValueType(S(b["type"])) && S(b["kind"]) == "column" && DbNullable(b) ? "((DateTime)" + X(b) + ")" : X(b);
                        // EF6: DbFunctions.AddDays, whose whole days are EF Core's too (EF Core casts the amount to int).
                        var shifted = Six() ? "((DateTime)System.Data.Entity.DbFunctions.AddDays(" + bText + ", (int)(" + Typed(n, S(n["kind"]) == "literal" ? "int" : null) + ")))"
                            : bText + ".AddDays((double)(" + Typed(n, S(n["kind"]) == "literal" ? "int" : null) + "))";
                        var dsym = new Dictionary<string, string> { ["eq"] = "==", ["ne"] = "!=", ["lt"] = "<", ["le"] = "<=", ["gt"] = ">", ["ge"] = ">=" }[op];
                        // n op (a - b) is b + n op a.
                        return DateMinusDate(l) ? "(" + X(a) + " " + dsym + " " + shifted + ")" : "(" + shifted + " " + dsym + " " + X(a) + ")";
                    }
                    // A text literal beside a decimal is that decimal's type, rounded (TextLiteralBesideDecimal).
                    l = (JObject)TextLiteralBesideDecimal(l, r); r = (JObject)TextLiteralBesideDecimal(r, l);
                    string lw = S(l["kind"]) == "literal" ? TypeOf(r, false) : null, rw = S(r["kind"]) == "literal" ? TypeOf(l, false) : null;
                    string lx = Typed(l, lw), rx = Typed(r, rw);
                    // SQL converts across types where C# won't: a bit against a number is 1 or 0; text against a number is
                    // read as that number (an error in both for text that isn't one); text against a date or a GUID has no
                    // LINQ form here.
                    var nums = new HashSet<string> { "int", "long", "short", "byte", "decimal", "double" };
                    string tl = S(l["type"]), tr = S(r["type"]);
                    bool lConv = false, rConv = false;
                    string BoolAsInt(JToken b, string text) {
                        var nn = Nullable(b) ? NotNullTest(b) : null;
                        return nn != null ? "(!(" + nn + ") ? (int?)null : " + text + " == true ? 1 : 0)" : "(" + text + " ? 1 : 0)";
                    }
                    if (tl == "bool" && nums.Contains(tr) && S(r["kind"]) != "literal") { lx = BoolAsInt(l, lx); lConv = true; }
                    else if (tr == "bool" && nums.Contains(tl) && S(l["kind"]) != "literal") { rx = BoolAsInt(r, rx); rConv = true; }
                    if (tl == "string" && nums.Contains(tr) && S(l["kind"]) != "literal") { lx = TextAsNum(l, lx, tr, r); lConv = true; }
                    else if (tr == "string" && nums.Contains(tl) && S(r["kind"]) != "literal") { rx = TextAsNum(r, rx, tl, l); rConv = true; }
                    var noText = new HashSet<string> { "date", "datetime", "guid" };
                    // A text parameter against a date or a GUID: the parameter is parsed before the query runs (C# does
                    // it, not the database), which is what SQL's conversion does with a valid value. In a write,
                    // against a date or time column of a known SQL type, the text is read by the conversion layer as
                    // that type holds it: a date drops the time (as the plain form's literal does), a datetime rounds
                    // to 1/300 s, and so on. Without the column's type, a write refuses it; a read keeps its lenient
                    // parse.
                    string ParamAs(string text, string type, JToken dateSide) {
                        if (type == "guid") return Local("Guid.Parse(" + text + ")");
                        if (model["write"] == null) return Local(SqlDateCs(text));
                        (int kind, int n)? dk = type == "date" ? ((int, int)?)(0, 0) : DateKindOf(SqlTypeText(S(dateSide["sqlType"])) ?? "");
                        if (dk == null) throw No("R-LINQ-TYPE", "Text compared with a date or time column whose SQL type isn't known has no exact form in a write; CAST the text once to the column's type.", e);
                        return Local("(" + text + " == null ? (DateTime?)null : (DateTime?)" + Helper("DateText") + "(" + text + ", " + dk.Value.kind.ToString(inv) + ", " + dk.Value.n.ToString(inv) + "))");
                    }
                    if (tl == "string" && S(l["kind"]) == "param" && noText.Contains(tr)) { lx = ParamAs(lx, tr, r); lConv = true; tl = tr; }
                    else if (tr == "string" && S(r["kind"]) == "param" && noText.Contains(tl)) { rx = ParamAs(rx, tl, l); rConv = true; tr = tl; }
                    // Other text against a date: SQL converts the text to a date; Convert.ToDateTime is EF's CONVERT (or, for
                    // text made only of parameters and literals, C#'s own conversion before the query runs).
                    var dates = new HashSet<string> { "date", "datetime" };
                    if (tl == "string" && S(l["kind"]) != "literal" && dates.Contains(tr)) { lx = ToDate(l, lx); lConv = true; tl = tr; }
                    else if (tr == "string" && S(r["kind"]) != "literal" && dates.Contains(tl)) { rx = ToDate(r, rx); rConv = true; tr = tl; }
                    if (tl == "string" && S(l["kind"]) != "literal" && noText.Contains(tr) || tr == "string" && S(r["kind"]) != "literal" && noText.Contains(tl))
                        throw No("R-LINQ-TYPE", "Text compared with a " + (noText.Contains(tr) ? tr : tl) + " needs the conversion written out in LINQ.", e);
                    bool strings = S(l["type"]) == "string" && S(r["type"]) == "string";
                    string cmp;
                    var sym = new Dictionary<string, string> { ["eq"] = "==", ["ne"] = "!=", ["lt"] = "<", ["le"] = "<=", ["gt"] = ">", ["ge"] = ">=" }[op];
                    if (strings && op != "eq" && op != "ne") cmp = "string.Compare(" + lx + ", " + rx + ") " + sym + " 0";
                    else {
                        if (!lConv && S(l["kind"]) == "column" && IsValueType(S(l["type"])) && Nullable(l) && S(r["kind"]) != "literal") lx = "(" + CsType(S(l["type"])) + "?)" + lx;
                        if (!rConv && S(r["kind"]) == "column" && IsValueType(S(r["type"])) && Nullable(r) && S(l["kind"]) != "literal") rx = "(" + CsType(S(r["type"])) + "?)" + rx;
                        cmp = lx + " " + sym + " " + rx;
                    }
                    // SQL: a comparison with NULL is never true. EF matches C# instead where it differs: == between
                    // two sides that can both be NULL is true for NULL = NULL, and <> adds OR x IS NULL. Guard exactly those.
                    var guards = new List<string>();
                    bool ln = Nullable(l) && S(l["kind"]) != "literal", rn = Nullable(r) && S(r["kind"]) != "literal";
                    if (op == "eq" && ln && rn) { var gl = NotNullTest(l); if (gl != null) guards.Add(gl); }
                    if (op == "ne") { if (ln) { var gl = NotNullTest(l); if (gl != null) guards.Add(gl); } if (rn) { var gr = NotNullTest(r); if (gr != null) guards.Add(gr); } }
                    return guards.Count == 0 ? "(" + cmp + ")" : "(" + cmp + " && " + string.Join(" && ", guards) + ")";
                }
                case "and": return "(" + string.Join(" && ", ((JArray)e["args"]).Select(X)) + ")";
                case "or": return "(" + string.Join(" || ", ((JArray)e["args"]).Select(X)) + ")";
                // NOT is pushed down to the conditions it covers before writing (NOT as SQL means it, above). What is left
                // covers a value that isn't a condition: one that can be NULL is NULL == false in neither SQL nor EF.
                case "not": return Nullable(e["operand"]) ? "(" + X(e["operand"]) + " == false)" : "!" + X(e["operand"]);
                case "isNull": {
                    var operand = e["operand"];
                    // A value-type column the database keeps NOT NULL is NULL only when its row is missing (the null side of a
                    // LEFT JOIN): that's the row itself being null. Otherwise it's never NULL.
                    if (S(operand["kind"]) == "column" && IsValueType(S(operand["type"])) && !DbNullable(operand)) {
                        if (nullSide.Contains(S(operand["source"]))) return "(" + ctx.access[S(operand["source"])] + (B(e["not"]) ? " != null)" : " == null)");
                        return B(e["not"]) ? "true" : "false";
                    }
                    if (IsValueType(S(operand["type"]))) {
                        // Through NotNullTest: a value C# can't hold NULL in is tested so it compiles (CS0472).
                        var nn = Nullable(operand) ? NotNullTest(operand) : null;
                        if (nn == null) return B(e["not"]) ? "true" : "false";
                        return "(" + (B(e["not"]) ? nn : IsNullTest(operand)) + ")";
                    }
                    return "(" + X(operand) + (B(e["not"]) ? " != null)" : " == null)");
                }
                case "like": {
                    // LIKE and NOT LIKE are both unknown (no row) for a NULL operand or pattern: test those outside the negation.
                    var text = Like(X(e["operand"]), e["operand"], (JObject)e["pattern"], e["escape"] as JObject, ctx, depth);
                    if (B(e["not"])) text = "!(" + text + ")";
                    var likeGuards = new List<string>();
                    if (Nullable(e["operand"])) likeGuards.Add(X(e["operand"]) + " != null");
                    if (B(e["not"]) && S(e["pattern"]?["kind"]) != "literal" && Nullable(e["pattern"])) likeGuards.Add(X(e["pattern"]) + " != null");
                    likeGuards.Add(text);
                    return "(" + string.Join(" && ", likeGuards) + ")";
                }
                case "in": {
                    if (e["query"] == null) TextBesideDateRefused(e["operand"], ((e["list"] as JArray) ?? new JArray()), "IN");
                    var operand = e["operand"];
                    string text;
                    bool nullableItems = false; string nullGate = null;
                    if (e["query"] != null) {
                        // An operand C# holds as T? (a value-type column on a LEFT JOIN's null side) needs the subquery's
                        // values as T? too: IQueryable<int> has no Contains(int?) (CS1929).
                        var asNullable = S(operand["kind"]) == "column" && IsValueType(S(operand["type"])) && Nullable(operand);
                        var values = "(" + query((JObject)e["query"], depth + 1, true) + ")";
                        if (asNullable) { var lv = Lambda() + "n"; values += ".Select(" + lv + " => (" + CsType(S(operand["type"])) + "?)" + lv + ")"; }
                        text = values + ".Contains(" + AsNullable(operand) + ")";
                    }
                    else {
                        var wanted = TypeOf(operand, false);
                        var ot = S(operand["type"]);
                        var nullableTexts = new HashSet<string>(StringComparer.Ordinal);
                        // Text in the list against another type: SQL converts it. A text parameter is parsed before the query
                        // runs; other text against a date or number is EF's CONVERT.
                        string InItem(JToken x) {
                            if (ot == "string" || S(x["kind"]) == "literal" || S(x["type"]) != "string") return Typed(TextLiteralBesideDecimal(x, operand), wanted);
                            bool isParam = S(x["kind"]) == "param";
                            switch (ot) {
                                case "guid": if (isParam) return Local("Guid.Parse(" + X(x) + ")"); break;
                                case "date": case "datetime": return isParam ? Local(SqlDateCs(X(x))) : ToDate(x, X(x));
                                // As text read as a number elsewhere (TextAsNum). A value known before the
                                // query is parsed to a nullable number; the list below then leaves its NULLs out.
                                case "int": case "long": case "decimal": case "double": {
                                    var n = TextAsNum(x, X(x), ot, operand);
                                    if (!n.StartsWith("Convert.", StringComparison.Ordinal)) { nullableItems = true; nullableTexts.Add(n); }
                                    return n;
                                }
                            }
                            throw No("R-LINQ-TYPE", "Text in an IN list against a " + ot + " needs the conversion written out in LINQ.", e);
                        }
                        // EF6: a list known before the query is a local array in the prelude (EF6 writes IN with its
                        // values); a list with a row's value in it is said as ORs of =.
                        bool localList = Six() && ((JArray)e["list"]).All(x => LocalOnly(x) && ClockFree(x) && !ServerOnly(x));
                        List<string> items;
                        if (localList) { hoisting = true; try { items = ((JArray)e["list"]).Select(InItem).ToList(); } finally { hoisting = false; } }
                        else items = ((JArray)e["list"]).Select(InItem).ToList();
                        if (nullableItems && wanted != null) {
                            // A NULL in the list matches nothing (IN), and makes NOT IN match nothing (x <> NULL is unknown):
                            // the list without its NULLs, and for NOT IN a gate that is false when any is NULL
                            // (a cast to the operand's type would throw on a NULL parameter instead).
                            var elem = wanted.TrimEnd('?');
                            var list = "new " + elem + "?[] { " + string.Join(", ", items) + " }";
                            if (Six()) {
                                if (!localList) throw No("R-LINQ-EF6", "An IN list mixing text read as a number with a row's values has no Entity Framework 6 form.", e);
                                var array = Hoist(list);
                                text = Hoist(array + ".Where(tpInV => tpInV != null).ToArray()") + ".Contains((" + elem + "?)" + X(operand) + ")";
                                nullGate = Hoist("!" + array + ".Contains(null)");
                            }
                            else if (elem != "decimal") {
                                text = list + ".Where(tpInV => tpInV != null).Contains((" + elem + "?)" + X(operand) + ")";
                                nullGate = "!" + list + ".Contains(null)";
                            }
                            else {
                                // EF Core: an array of computed decimals (EF.Constant of a conversion) as an inline
                                // collection fails at run time ("Conflicting type mappings were inferred for column
                                // 'Value'", EF Core 10, seen by Fetch on a lab, 2026-12-06). Written as = per item instead,
                                // as a single = already is; an item that can be NULL matches nothing.
                                var xs = "(" + elem + "?)" + X(operand);
                                text = "(" + string.Join(" || ", items.Select(i => nullableTexts.Contains(i) ? "(" + i + " != null && " + xs + " == " + i + ")" : "(" + xs + " == " + i + ")")) + ")";
                                var gates = items.Where(nullableTexts.Contains).Select(i => i + " != null").ToList();
                                nullGate = gates.Count == 0 ? null : "(" + string.Join(" && ", gates) + ")";
                            }
                        }
                        else if (localList) text = Hoist("new " + (wanted ?? "") + "[] { " + string.Join(", ", items) + " }") + ".Contains(" + X(operand) + ")";
                        else if (Six()) { var operandText = X(operand); text = "(" + string.Join(" || ", items.Select(i => "(" + operandText + " == " + i + ")")) + ")"; }
                        else text = "new " + (wanted ?? "") + "[] { " + string.Join(", ", items) + " }.Contains(" + X(operand) + ")";
                    }
                    // NOT IN is false for a NULL operand in SQL; guard it (and IN is already false for NULL in both).
                    // (NULLs in the list or the subquery's values are settled before writing: IN and NULL, above.)
                    if (B(e["not"])) {
                        var nn = Nullable(operand) ? NotNullTest(operand) : null;
                        if (nullGate != null) nn = nn == null ? nullGate : nullGate + " && " + nn;
                        if (nn == null) return "(!(" + text + "))";
                        // Over a subquery with no rows, NOT IN is true even for a NULL operand: the guard is
                        // "not NULL, or nothing to compare with". A list is never empty.
                        if (e["query"] != null) nn = "(" + nn + " || !(" + query((JObject)CloneFresh(e["query"], new Dictionary<string, string>(ci)), depth + 1, true) + ").Any())";
                        return "(!(" + text + ") && " + nn + ")";
                    }
                    return "(" + text + ")";
                }
                case "exists": return (B(e["not"]) ? "!" : "") + "(" + query((JObject)e["query"], depth + 1, true) + ").Any()";
                case "between": {
                    TextBesideDateRefused(e["operand"], new[] { e["low"], e["high"] }, "BETWEEN");
                    var operand = e["operand"]; var w = TypeOf(operand, false);
                    // A text literal bound beside a decimal is that decimal's type, rounded (TextLiteralBesideDecimal).
                    var low = TextLiteralBesideDecimal(e["low"], operand); var high = TextLiteralBesideDecimal(e["high"], operand);
                    // Text beside another type (a text parameter, or text from the row, against a number, a bool or a
                    // date): SQL converts each comparison's text as it does for >= and <=, so BETWEEN is written as those
                    // two comparisons, through the comparison's conversions (TextAsNum and the rest).
                    // (Text literals keep their own forms below: Typed writes them as the operand's type.)
                    bool TextValue(JToken n) => S(n?["type"]) == "string" && S(n?["kind"]) != "literal";
                    bool allText = S(operand["type"]) == "string" && S(low?["type"]) == "string" && S(high?["type"]) == "string";
                    bool mixed = !allText && (TextValue(operand) || TextValue(low) || TextValue(high));
                    if (mixed) {
                        JObject BoundCompare(string cop, JToken a, JToken b) {
                            var c = new JObject { ["kind"] = "compare", ["op"] = cop, ["left"] = a.DeepClone(), ["right"] = b.DeepClone(), ["type"] = "bool" };
                            if (e["span"] != null) c["span"] = e["span"].DeepClone();
                            return c;
                        }
                        if (B(e["not"])) return "(" + X(BoundCompare("lt", operand, low)) + " || " + X(BoundCompare("gt", operand, high)) + ")";
                        return "(" + X(BoundCompare("ge", operand, low)) + " && " + X(BoundCompare("le", operand, high)) + ")";
                    }
                    // NOT BETWEEN is x < low OR x > high, exactly in SQL's logic; written so, a NULL anywhere leaves both
                    // comparisons unknown in SQL and false in C#, with no ! for EF to compensate.
                    // (Bracketed as two comparisons, which is how the LINQ reader reads it back.)
                    if (B(e["not"])) return "((" + X(operand) + " < " + Typed(low, w) + ") || (" + X(operand) + " > " + Typed(high, w) + "))";
                    return "(" + X(operand) + " >= " + Typed(low, w) + " && " + X(operand) + " <= " + Typed(high, w) + ")";
                }
                case "case": {
                    MixedTextRefused(e, ((JArray)e["whens"]).Select(w => w["then"]).Concat(e["else"] != null ? new[] { e["else"] } : new JToken[0]), "CASE");
                    // CASE x WHEN y is x = y in SQL: NULL on either side never matches (WHEN NULL never does). C#'s ==, as
                    // EF writes it, treats two NULLs as equal, so each nullable side is tested first.
                    string SimpleWhen(JToken op, JToken when) {
                        if (S(when?["kind"]) == "literal" && S(when["type"]) == "null") return "false";
                        var guards = new List<string>();
                        foreach (var side in new[] { op, when }) if (Nullable(side)) { var test = NotNullTest(side); if (test != null) guards.Add(test); }
                        // Of different types (CASE t.PartNum WHEN 1): SQL converts one side, as in a comparison, so write it as
                        // one (C#'s == between text and a number doesn't compile).
                        var ot = S(op["type"]); var wt = S(when?["type"]);
                        var eq = ot != null && wt != null && ot != wt && wt != "null"
                            ? "(" + X(new JObject { ["kind"] = "compare", ["op"] = "eq", ["left"] = op.DeepClone(), ["right"] = when.DeepClone(), ["type"] = "bool" }) + ")"
                            : "(" + X(op) + " == " + Typed(when, TypeOf(op, false)) + ")";
                        return guards.Count == 0 ? eq : "(" + string.Join(" && ", guards) + " && " + eq + ")";
                    }
                    var type = TypeOf(e, e["else"] == null || ((JArray)e["whens"]).Any(w => S(w["then"]?["kind"]) == "literal" && S(w["then"]["type"]) == "null"));
                    var sb = new System.Text.StringBuilder("(");
                    JToken operand = e["operand"];
                    var tested = new List<string>();
                    try {
                        foreach (var w in ((JArray)e["whens"]).OfType<JObject>()) {
                            var cond = operand == null ? X(w["when"]) : SimpleWhen(operand, w["when"]);
                            var test = operand == null && S(w["when"]?["kind"]) == "isNull" ? Key(w["when"]["operand"]) : null;
                            bool notNullHere = test != null && B(w["when"]["not"]);
                            if (notNullHere) Guard(test, 1);
                            try { sb.Append(cond).Append(" ? ").Append(type == null ? X(w["then"]) : Branch(w["then"], type, S(e["type"]))).Append(" : "); }
                            finally { if (notNullHere) Guard(test, -1); }
                            if (test != null && !B(w["when"]["not"])) { Guard(test, 1); tested.Add(test); }
                        }
                        sb.Append(e["else"] == null ? "(" + (type ?? "object") + ")null" : type == null ? X(e["else"]) : Branch(e["else"], type, S(e["type"])));
                    }
                    finally { foreach (var t2 in tested) Guard(t2, -1); }
                    return sb.Append(')').ToString();
                }
                case "cast": {
                    if (B(e["try"])) throw No("R-LINQ-TYPE", "LINQ has no TRY_CAST.", e);
                    var to = S(e["to"]["type"]); var from = S(e["operand"]["type"]);
                    // A CAST written in SQL (its type carries sqlType; a C# cast read from LINQ doesn't, and keeps C#'s meaning)
                    // keeps SQL's precision, scale and length:
                    //   decimal(p, s) rounds to s places, half away from zero; a bare decimal or numeric is decimal(18, 0);
                    //   money and smallmoney keep 4. A value with no row in it (LocalOnly) is rounded in C# and sent exact
                    //   (EF.Constant); a column's goes through Math.Round, EF's ROUND. A float as a decimal refuses: EF
                    //   converts it to decimal(18, 2) first. A value too big for the type is SQL's arithmetic overflow error:
                    //   a row value passes only when its own type always fits; a value known before the
                    //   query is checked in C# and fails with an OverflowException; a literal that doesn't fit refuses.
                    //   varchar(n) / nvarchar(n) keeps the first n characters (SUBSTRING, as SQL truncates); without a length
                    //   it is 30, SQL's CAST and CONVERT default; (max) keeps it all. char(n) and nchar(n) pad with spaces,
                    //   which LINQ can't say: refused. A number becomes text only when its longest text fits n: SQL writes *
                    //   or fails otherwise, which LINQ can't say.
                    var toNode = (JObject)e["to"];
                    bool fromSql = toNode["sqlType"] != null;
                    var sqlType = SqlTypeText(S(toNode["sqlType"])) ?? "";
                    // On EF6 a "local" value is computed in the prelude, as plain C#: one that reads the database's clock or
                    // needs SQL is a server value there.
                    bool local = LocalOnly(e["operand"]) && (!ef6 || PreludeSafe(e["operand"]));
                    // A write supports the CASTs whose values are proven against SQL Server's answers, and refuses the
                    // rest, asking for a simpler form:
                    //   a CAST of a CAST (each SQL type's rounding, range and form would have to be carried through);
                    //   a date or time CAST to another date or time type than date (datetime, smalldatetime and datetime2
                    //   round differently and are all DateTime in C#; dropping the time, CAST AS date, is exact);
                    //   a number, bit or date CAST to text (SQL's text for it isn't C#'s, and C#'s depends on the culture).
                    if (fromSql && model["write"] != null) {
                        var writeCastOf = e["operand"] as JObject;
                        if (S(writeCastOf?["kind"]) == "cast" && writeCastOf["to"]?["sqlType"] != null)
                            throw No("R-LINQ-TYPE", "A write takes one CAST at a time: a CAST of a CAST isn't written (each SQL type's rounding would have to be carried through). CAST the value once, to the type it should have.", e);
                        bool Temporal(string tt) { return tt == "date" || tt == "datetime"; }
                        if (Temporal(to) && Temporal(from)) {
                            var fromSqlType = SqlTypeText(S(writeCastOf?["sqlType"])) ?? "";
                            if (sqlType != "date" && !(fromSqlType.Length > 0 && fromSqlType == sqlType))
                                throw No("R-LINQ-TYPE", "A write doesn't CAST a date or time to another date or time type than date (" + (S(toNode["sqlType"]) ?? to) + "): datetime, smalldatetime and datetime2 round differently. Assign the value to the column directly, or CAST it AS date.", e);
                        }
                        if (to == "string" && from != "string" && from != "null")
                            throw No("R-LINQ-TYPE", "A write doesn't CAST a " + (from ?? "value") + " to text: SQL's text for it isn't C#'s. Write the text in quotes.", e);
                    }
                    int strLen = -1;
                    if (to == "string" && fromSql) {
                        if (sqlType.StartsWith("char", StringComparison.Ordinal) || sqlType.StartsWith("nchar", StringComparison.Ordinal))
                            throw No("R-LINQ-TYPE", "CAST to char(n) or nchar(n) pads with spaces, which LINQ can't say: use varchar(n) or nvarchar(n).", e);
                        // The length is the SQL type's, which is what SQL writes (validation refuses a "length" that differs):
                        // varchar(3) is 3, varchar(max) all of it, a bare varchar 30.
                        var declared = LengthOf(sqlType);
                        // Only an explicit (max) is unbounded: a bracket this can't read refuses.
                        if (declared < 0 && sqlType.Contains("(")) throw No("R-LINQ-TYPE", "The text type " + S(toNode["sqlType"]) + " has a length LINQ can't read.", e);
                        strLen = declared == int.MaxValue ? -1 : declared >= 0 ? declared : 30;
                    }
                    // A number literal (-5, 1000.00) and its value, or false.
                    bool NumberLiteral(JToken n, out decimal value) {
                        bool negative = false;
                        while (S(n?["kind"]) == "unary" && (S(n["op"]) == "neg" || S(n["op"]) == "plus")) { if (S(n["op"]) == "neg") negative = !negative; n = n["operand"]; }
                        var lt = S(n?["type"]);
                        if (S(n?["kind"]) != "literal" || (lt != "int" && lt != "long" && lt != "short" && lt != "byte" && lt != "decimal" && lt != "double" && lt != "float")) { value = 0m; return false; }
                        // A float literal (1e10) counts too; one beyond a decimal's range (1e300) is as large as a decimal gets, so
                        // every range check here refuses it.
                        if (!decimal.TryParse(S(n["value"]), System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint | ((lt == "double" || lt == "float") ? System.Globalization.NumberStyles.AllowExponent : 0), inv, out value)) {
                            if (lt != "double" && lt != "float") { value = 0m; return false; }
                            value = decimal.MaxValue;
                        }
                        if (negative) value = -value;
                        return true;
                    }
                    // A number's longest text in SQL (CAST to varchar), or -1 when it isn't known: the sign, the digits, the point.
                    int LongestText(JToken n, string source) {
                        decimal lv;
                        if (NumberLiteral(n, out lv)) return lv.ToString(inv).Length;
                        source = CsLogicalType(n) ?? source;
                        // A whole number whose range is known (a date part, x / 3600, x % 60, as Ice.StringTime's reading has):
                        // its digits, and a sign unless it can't be negative.
                        if (source == "int" || source == "long" || source == "short" || source == "byte") {
                            var range = WholeRange(n, 0);
                            if (range.HasValue) return range.Value.max.ToString(inv).Length + (range.Value.signed ? 1 : 0);
                        }
                        switch (source) {
                            case "byte": return 3;
                            case "short": return 6;
                            case "int": return 11;
                            case "long": return 20;
                            case "bool": return 1;
                            case "decimal": {
                                var sh = DecimalShape(ProvenSqlType(n));
                                if (sh == null) return -1;
                                var whole = Math.Max(sh.Value.p - sh.Value.s, 1);
                                return 1 + whole + (sh.Value.s > 0 ? 1 + sh.Value.s : 0);
                            }
                            default: return -1;
                        }
                    }
                    string Fit(string text, string source) {
                        if (strLen <= 0) return text;
                        if (source == "int" || source == "long" || source == "short" || source == "byte" || source == "decimal" || source == "double" || source == "float" || source == "bool") {
                            var longest = LongestText(e["operand"], source);
                            if (longest < 0 || longest > strLen)
                                throw No("R-LINQ-TYPE", "CAST of a " + source + " to text of length " + strLen.ToString(inv) + " gives * or fails in SQL when the number's text is longer"
                                    + (longest < 0 ? ", and this number's longest text isn't known" : " (it can be " + longest.ToString(inv) + " characters)") + "; LINQ can't say that. Use a longer type, or (max).", e);
                            return text;
                        }
                        var n = strLen.ToString(inv);
                        if (local) return "(" + text + " == null ? null : " + text + ".Length > " + n + " ? " + text + ".Substring(0, " + n + ") : " + text + ")";
                        return text + ".Substring(0, " + n + ")";
                    }
                    if (e["style"] != null) {
                        var styleNode = e["style"];
                        int style;
                        if (S(styleNode["kind"]) != "literal" || !int.TryParse(S(styleNode["value"]), System.Globalization.NumberStyles.Integer, inv, out style))
                            throw No("R-LINQ-STYLE", "CONVERT's style must be a number LINQ can read.", e);
                        // A style only changes conversions to or from text; between other types SQL ignores it. The text keeps
                        // its length: CONVERT(varchar(4), d, 112) is the year.
                        if (to == "string" || from == "string") { var styled = Styled(e, from, to, style); return to == "string" ? Fit(styled, from) : styled; }
                    }
                    var operand = X(e["operand"]);
                    if (fromSql && from != "null" && to == "decimal") {
                        var shape = DecimalShape(sqlType) ?? (toNode["precision"] != null && toNode["precision"].Type == JTokenType.Integer ? (int)toNode["precision"] : 18,
                            toNode["scale"] != null && toNode["scale"].Type == JTokenType.Integer ? (int)toNode["scale"] : 0);
                        bool money = sqlType == "money", smallMoney = sqlType == "smallmoney";
                        int scale = shape.s;
                        var typeText = money || smallMoney ? sqlType : "decimal(" + shape.p.ToString(inv) + ", " + scale.ToString(inv) + ")";
                        // Whole digits every value of that many fits (money's range is ±922,337,203,685,477.5807, smallmoney's
                        // ±214,748.3647).
                        int room = money ? 14 : smallMoney ? 5 : shape.p - shape.s;
                        if (room < 0 || scale > 28) throw No("R-LINQ-TYPE", typeText + " has no LINQ form (its scale is more than its precision, or than C#'s 28 places).", e);
                        var s = scale.ToString(inv);
                        const string away = "MidpointRounding.AwayFromZero";
                        // The value (a non-NULL decimal, written twice) if it fits the type after rounding, else an OverflowException
                        // (MaxValue plus at least 1), as SQL's arithmetic overflow error. An expression EF works out in C#
                        // can't hold a throw.
                        string Checked(string v) {
                            var fail = "decimal.Add(decimal.MaxValue, Math.Abs(" + v + "))";
                            if (money) return "(" + v + " >= -922337203685477.5808m && " + v + " <= 922337203685477.5807m ? " + v + " : " + fail + ")";
                            if (smallMoney) return "(" + v + " >= -214748.3648m && " + v + " <= 214748.3647m ? " + v + " : " + fail + ")";
                            if (room > 28) return v;   // C#'s decimal has no value that big
                            return "(Math.Abs(" + v + ") < 1" + new string('0', room) + "m ? " + v + " : " + fail + ")";
                        }
                        // Whole digits the source can have after rounding to scale (one more when rounding can carry), or -1.
                        int SourceDigits(JToken n) {
                            switch (from) {
                                case "byte": return 3;
                                case "short": return 5;
                                case "int": return 10;
                                case "long": return 19;
                                case "bool": return 1;
                                case "decimal": {
                                    var sh = DecimalShape(ProvenSqlType(n));
                                    if (sh == null) return -1;
                                    return sh.Value.p - sh.Value.s + (scale < sh.Value.s ? 1 : 0);
                                }
                                default: return -1;
                            }
                        }
                        var need = SourceDigits(e["operand"]);
                        bool fits = need >= 0 && need <= room;
                        // A parameter or session value is always checked when the query runs: only a checked literal (below), a
                        // catalog column or a CAST proves a range. A bit is 0 or 1 in C# too.
                        if (local && from != "bool") fits = false;
                        decimal literalValue;
                        if (NumberLiteral(e["operand"], out literalValue)) {
                            var rounded = Math.Round(literalValue, scale, MidpointRounding.AwayFromZero);
                            var bound = 1m; for (int i = 0; i < room && i < 28; i++) bound *= 10m;
                            bool literalFits = money ? rounded >= -922337203685477.5808m && rounded <= 922337203685477.5807m
                                : smallMoney ? rounded >= -214748.3648m && rounded <= 214748.3647m
                                : room > 28 || Math.Abs(rounded) < bound;
                            if (!literalFits) throw No("R-LINQ-TYPE", "CAST(" + literalValue.ToString(inv) + " AS " + typeText + ") is an arithmetic overflow error in SQL.", e);
                            fits = true;
                        }
                        string Overflow() { return "CAST of a " + from + " AS " + typeText + " can overflow (SQL's error) and LINQ can't say it for a value from the row; CAST to a type with at least " + (need < 0 ? "as many whole digits as the value" : need.ToString(inv) + " whole digits") + "."; }
                        if (from == "string") {
                            if (!local) throw No("R-LINQ-TYPE", "Text from the row used as a decimal has no exact LINQ form (EF converts text to decimal(18, 2), which would round); compare or calculate with a number column, or CAST the number to text.", e["operand"]);
                            // Through the conversion layer: the text's digits rounded once to the CAST's type, never
                            // parsed to a CLR decimal first, which rounds past 28 digits.
                            var castShape = StoreShape(typeText);
                            if (castShape == null) throw No("R-LINQ-TYPE", "CAST of text AS " + typeText + ": the type's precision and scale aren't known exactly.", e);
                            return Exact(operand + " == null ? (decimal?)null : " + Helper("DecText") + "(" + operand + ", " + DecArgs(castShape.Value) + ")");
                        }
                        if (from == "double" || from == "float") throw No("R-LINQ-TYPE", "A float CAST as a decimal has no exact LINQ form (EF converts a float to decimal(18, 2) first, which would round).", e);
                        // In a write, a number literal CAST to a decimal type goes through the conversion layer as the
                        // user wrote it: a C# decimal literal would be rounded by the compiler past 28 digits before
                        // the CAST's rounding (…891 where SQL stores …890).
                        if (model["write"] != null && from != "bool") {
                            JToken lit = e["operand"]; bool litNegative = false;
                            while (S(lit?["kind"]) == "unary" && (S(lit["op"]) == "neg" || S(lit["op"]) == "plus")) { if (S(lit["op"]) == "neg") litNegative = !litNegative; lit = lit["operand"]; }
                            if (S(lit?["kind"]) == "literal" && S(lit["type"]) != "null") {
                                var litText = S(lit["value"]) ?? "";
                                if (litText.StartsWith("-", StringComparison.Ordinal)) { litNegative = !litNegative; litText = litText.Substring(1); }
                                var litShape = StoreShape(typeText);
                                if (litShape == null) throw No("R-LINQ-TYPE", "CAST AS " + typeText + ": the type's precision and scale aren't known exactly.", e);
                                return Exact(Helper("DecText") + "(" + Str((litNegative ? "-" : "") + litText) + ", " + DecArgs(litShape.Value) + ")");
                            }
                        }
                        if (from == "decimal") {
                            if (local) {
                                var r = "Math.Round((decimal)" + operand + ", " + s + ", " + away + ")";
                                if (!fits) r = Checked(r);
                                return Nullable(e["operand"]) ? Exact("(decimal?)" + operand + " == null ? (decimal?)null : " + r) : Exact(r);
                            }
                            if (!fits) throw No("R-LINQ-TYPE", Overflow(), e);
                            var nn = Nullable(e["operand"]) ? NotNullTest(e["operand"]) : null;
                            return nn == null ? "Math.Round((decimal)" + operand + ", " + s + ")" : "(!(" + nn + ") ? (decimal?)null : Math.Round((decimal)" + operand + ", " + s + "))";
                        }
                        if (from == "int" || from == "long" || from == "short" || from == "byte") {
                            // A whole number needs no rounding; it converts below (the result's type is decimal).
                            if (!fits) {
                                if (!local) throw No("R-LINQ-TYPE", Overflow(), e);
                                return Nullable(e["operand"])
                                    ? Exact("(decimal?)" + operand + " == null ? (decimal?)null : " + Checked("(decimal)" + operand))
                                    : Exact(Checked("(decimal)" + operand));
                            }
                        }
                        else if (from == "bool") { if (!fits) throw No("R-LINQ-TYPE", "CAST of a bit AS " + typeText + " overflows for 1 (SQL's error).", e); }
                        else throw No("R-LINQ-TYPE", "LINQ can't CAST a " + (from ?? "value of unknown type") + " AS " + typeText + " and keep SQL's overflow error.", e);
                    }
                    if (from == "null") { var nt = CsType(to); if (nt == null) throw No("R-LINQ-TYPE", "LINQ can't convert to " + to + ".", e); return "((" + nt + (IsValueType(to) ? "?" : "") + ")null)"; }
                    if (to == "string") return Fit(from == "string" ? operand : ToText(e["operand"], operand), from);
                    if (to == from) return operand;
                    // CAST(datetime AS date) drops the time of day (both are DateTime in C#): .Date, EF's CONVERT(date, …).
                    // EF6: DbFunctions.TruncateTime.
                    if (to == "date" && from == "datetime") {
                        var dn = Nullable(e["operand"]) ? NotNullTest(e["operand"]) : null;
                        var day = Six() ? "((DateTime)System.Data.Entity.DbFunctions.TruncateTime((DateTime)" + operand + "))" : "((DateTime)" + operand + ").Date";
                        return dn == null ? day : "(!(" + dn + ") ? (DateTime?)null : " + day + ")";
                    }
                    var target = CsType(to);
                    if (target == null) throw No("R-LINQ-TYPE", "LINQ can't convert to " + to + ".", e);
                    if (from == "string") {
                        var convert = new Dictionary<string, string> { ["int"] = "ToInt32", ["long"] = "ToInt64", ["short"] = "ToInt16", ["byte"] = "ToByte", ["decimal"] = "ToDecimal", ["double"] = "ToDouble", ["bool"] = "ToBoolean", ["date"] = "ToDateTime", ["datetime"] = "ToDateTime" };
                        string m;
                        // A text parameter as a GUID: parsed before the query runs (a column's text has no EF form).
                        if (to == "guid" && S(e["operand"]["kind"]) == "param") return Local("Guid.Parse(" + operand + ")");
                        if (!convert.TryGetValue(to, out m)) throw No("R-LINQ-TYPE", "LINQ can't convert text to " + to + ".", e);
                        // Text read as a number: exact and NULL-keeping for a value known before the query, CONVERT for the
                        // row's whole numbers and floats, refused for the row's decimals (TextAsNum).
                        if (to == "decimal" || to == "int" || to == "long" || to == "short" || to == "byte" || to == "double") return TextAsNum(e["operand"], operand, to);
                        // In a write, text CAST to a date or time type is read by the conversion layer as that SQL type
                        // holds it (DateText: its forms, range, rounding and offsets), N'…' text too. Text from the row
                        // has no such form: refused.
                        if ((to == "date" || to == "datetime") && fromSql && model["write"] != null) {
                            var castKind = DateKindOf(sqlType);
                            if (castKind == null) throw No("R-LINQ-TYPE", "CAST AS " + (S(toNode["sqlType"]) ?? to) + ": the date type's places aren't known exactly.", e);
                            if (!local) throw No("R-LINQ-TYPE", "Text from the row CAST to a date has no exact form in a write; assign a date column, or text typed in the statement.", e);
                            var readDate = Helper("DateText") + "(" + operand + ", " + castKind.Value.kind.ToString(inv) + ", " + castKind.Value.n.ToString(inv) + ")";
                            return Exact(Nullable(e["operand"]) ? "(" + operand + " == null ? (DateTime?)null : (DateTime?)" + readDate + ")" : readDate);
                        }
                        if (to == "date" || to == "datetime") return ToDate(e["operand"], operand, true, to == "date", true);
                        // EF6 has no conversion from text to a bit: a value known before the query is converted in the prelude.
                        // NULL text stays NULL (Convert.ToBoolean(null) is false).
                        var toBit = TextSource(e["operand"]) && Nullable(e["operand"]) ?"(" + operand + " == null ? (bool?)null : Convert." + m + "(" + operand + "))" : "Convert." + m + "(" + operand + ")";
                        if (Six()) {
                            if (LocalOnly(e["operand"]) && PreludeSafe(e["operand"])) return Hoist(toBit);
                            throw No("R-LINQ-EF6", "Text from the row read as a " + to + " has no Entity Framework 6 form.", e);
                        }
                        return toBit;
                    }
                    // C# has no cast between a number and a bool; SQL's is x <> 0 one way and 1/0 the other.
                    var numbers = new HashSet<string> { "int", "long", "short", "byte", "decimal", "double" };
                    // A float known before the query (a parameter) can be NaN or Infinity, which SQL doesn't hold: it
                    // fails rather than become true. A row's float can't be either.
                    if (to == "bool" && from == "double" && LocalOnly(e["operand"])) {
                        var x = Nullable(e["operand"]) ? "((double)" + operand + ")" : operand;
                        var bit = "(double.IsNaN(" + x + ") || double.IsInfinity(" + x + ") ? bool.Parse(" + Str("not a number SQL holds") + ") : " + x + " != 0)";
                        return Nullable(e["operand"]) ? "(" + operand + " == null ? (bool?)null : " + bit + ")" : bit;
                    }
                    if (to == "bool" && numbers.Contains(from))
                        return Nullable(e["operand"]) ? "(" + operand + " == null ? (bool?)null : " + operand + " != 0)" : "(" + operand + " != 0)";
                    // CONVERT(int, datetime) is days since 1900-01-01, rounded to the nearest day (noon rounds up): count the
                    // midnights to 12 hours later. The nullable overload keeps a NULL date NULL.
                    if ((from == "date" || from == "datetime") && (to == "int" || to == "long")) {
                        if (Six()) return "(" + (to == "long" ? "(long?)" : "") + "System.Data.Entity.DbFunctions.DiffDays((DateTime?)" + Hoist("new DateTime(1900, 1, 1)") + ", System.Data.Entity.DbFunctions.AddHours((DateTime?)" + AsDate(e["operand"]) + ", 12)))";
                        return "(" + (to == "long" ? "(long?)" : "") + "EF.Functions.DateDiffDay((DateTime?)new DateTime(1900, 1, 1), (DateTime?)" + AsDate(e["operand"]) + ".AddHours(12)))";
                    }
                    if (from == "binary") throw No("R-LINQ-TYPE", "LINQ can't turn binary (a rowversion) into " + to + ".", e);
                    if (from == "bool" && numbers.Contains(to))
                        return Nullable(e["operand"])
                            ? "(" + operand + " == null ? (" + target + "?)null : " + operand + " == true ? (" + target + "?)1 : (" + target + "?)0)"
                            : "(" + operand + " ? (" + target + ")1 : (" + target + ")0)";
                    // A narrowing CAST (to a smaller whole number, a float or a decimal to a whole number): SQL fails on
                    // overflow. A literal that doesn't fit is refused here; a value C# works out (known before the query) is
                    // checked, so it fails as SQL does instead of wrapping; a value from the row is EF's CAST, which fails in SQL.
                    var wholeRank = new[] { "byte", "short", "int", "long" };
                    int toRank = Array.IndexOf(wholeRank, to), fromRank = Array.IndexOf(wholeRank, from);
                    bool narrowing = toRank >= 0 && (fromRank > toRank || from == "decimal" || from == "double" || from == "float");
                    decimal castLiteral;
                    if (narrowing && NumberLiteral(e["operand"], out castLiteral)) {
                        var whole = decimal.Truncate(castLiteral);
                        bool literalFits = to == "byte" ? whole >= 0 && whole <= 255 : to == "short" ? whole >= short.MinValue && whole <= short.MaxValue
                            : to == "int" ? whole >= int.MinValue && whole <= int.MaxValue : whole >= long.MinValue && whole <= long.MaxValue;
                        if (!literalFits) throw No("R-LINQ-TYPE", "CAST(" + castLiteral.ToString(inv) + " AS " + to + ") is an arithmetic overflow error in SQL.", e);
                    }
                    // money and smallmoney to a whole number round half away from zero in SQL (CAST(CAST(1.6 AS money)
                    // AS int) is 2, 2.5 gives 3, measured); a decimal truncates. Worked out in C#, a money value rounds
                    // first. From the row, EF's CAST is SQL's own.
                    var operandSql = (S(e["operand"]["sqlType"]) ?? S(e["operand"]["to"]?["sqlType"]) ?? "").ToLowerInvariant();
                    var moneyToWhole = local && toRank >= 0 && (operandSql == "money" || operandSql == "smallmoney");
                    // An expression with money inside (CAST(@m AS money) * 2) is money or decimal by SQL's type rules,
                    // which this writer doesn't work out: whether it rounds or truncates to a whole number isn't known,
                    // so it is refused.
                    if (local && toRank >= 0 && !moneyToWhole && e["operand"] is JContainer inner
                        && inner.DescendantsAndSelf().OfType<JObject>().Any(o => { var st = (S(o["sqlType"]) ?? "").ToLowerInvariant(); return st == "money" || st == "smallmoney"; }))
                        throw No("R-LINQ-TYPE", "A whole number from an expression with money in it is refused: SQL rounds money to a whole number and truncates a decimal, and the expression's SQL type isn't worked out here. CAST the expression to money first.", e);
                    // A nullable money value: rounded under its NULL test (Math.Round has no nullable form).
                    if (moneyToWhole && Nullable(e["operand"]))
                        return "(" + operand + " == null ? (" + target + "?)null : (" + target + "?)checked((" + target + ")Math.Round((decimal)" + operand + ", 0, MidpointRounding.AwayFromZero)))";
                    var castOperand = moneyToWhole ? "Math.Round(" + operand + ", 0, MidpointRounding.AwayFromZero)" : operand;
                    var plainCast = "((" + target + (Nullable(e["operand"]) && IsValueType(to) ? "?" : "") + ")" + castOperand + ")";
                    return narrowing && local ? "checked(" + plainCast + ")" : plainCast;
                }
                case "call": {
                    var args = ((e["args"] as JArray) ?? new JArray()).ToList();
                    // A string function of a value known before the query (LTRIM(@p)) runs in C# before EF sends the query,
                    // where p.TrimStart() of a NULL p throws. SQL gives NULL: so does this, testing each text argument that
                    // can be NULL first. Over a row, the function is SQL's and keeps NULL itself.
                    // A NULL literal argument makes each of these functions NULL in SQL; C# would not (s.Replace("x", null)
                    // removes the text), so the result is NULL outright.
                    var resultNull = "(" + (S(e["type"]) == "string" ? "string" : "int?") + ")null";
                    if (localNullKeeping.Contains(S(e["fn"])) && args.Any(a => S(a["kind"]) == "literal" && S(a["type"]) == "null")) return "(" + resultNull + ")";
                    if (localNullKeeping.Contains(S(e["fn"])) && !plainCalls.Contains(e) && LocalOnly(e)) {
                        // (A parameter binding couldn't type, LTRIM(@p), is text: its C# variable is a string.) Every argument
                        // that can be NULL is tested: text with ==, any other value boxed, so C# never warns (CS0472).
                        bool IsText(JToken a) { var at = S(a["type"]) ?? (S(a["kind"]) == "param" && paramTypes.ContainsKey(S(a["name"]) ?? "") ? paramTypes[S(a["name"])] : S(a["kind"]) == "param" ? "string" : null); return at == "string"; }
                        var nullTests = args.Where(a => S(a["kind"]) != "literal" && S(a["kind"]) != "keyword" && Nullable(a))
                            .Select(a => IsText(a) ? X(a) + " == null" : Six() ? BoxedIsNull(a) : "(object)" + X(a) + " == null").Distinct().ToList();
                        if (nullTests.Count > 0) {
                            plainCalls.Add(e);
                            try { return "(" + string.Join(" || ", nullTests) + " ? " + resultNull + " : " + X(e) + ")"; }
                            finally { plainCalls.Remove(e); }
                        }
                    }
                    // EF6 can't cast to object: a value's NULL test through its nullable type.
                    string BoxedIsNull(JToken a) {
                        var boxed = CsType(S(a["type"]));
                        if (boxed == null) throw No("R-LINQ-EF6", "A NULL test of a value of unknown type has no Entity Framework 6 form.", a);
                        return "!((" + boxed + "?)" + X(a) + ").HasValue";
                    }
                    string A(int i) { return X(args[i]); }
                    // Math.Abs, Floor and Ceiling have no nullable overloads: over a value that can be NULL (a nullable column,
                    // SQRT of one), the value unwrapped, then NULL kept: EF6's nullable type, EF Core's NULL guard.
                    string MathOf(string fn) {
                        var mt = S(args[0]["type"]); var cs = CsType(mt);
                        if (!(Nullable(args[0]) && IsValueType(mt) && cs != null)) return "Math." + fn + "(" + A(0) + ")";
                        var form = "Math." + fn + "((" + cs + ")" + A(0) + ")";
                        if (Six()) return "((" + cs + "?)" + form + ")";
                        if (!Nullable(args[0], true)) return form;   // a CASE branch already tested it
                        var test = IsNullTest(args[0]);
                        return test == null ? form : "((" + test + ") ? (" + cs + "?)(" + cs + "?)null : (" + cs + "?)" + form + ")";
                    }
                    // A number argument (a length, a count of places or units). A literal goes through Literal, which writes only
                    // the validated digits of a number type; any other literal is refused, never written as it is
                    // (a string literal here would be written into the C# as code). A whole-number argument
                    // that isn't an int literal is cast to int, as SQL truncates it.
                    string Num(int i) {
                        var a = args[i];
                        if (S(a["kind"]) != "literal") return A(i);
                        var lt = S(a["type"]);
                        if (lt == "int" || lt == "short" || lt == "byte") return Literal(new JObject { ["kind"] = "literal", ["type"] = "int", ["value"] = a["value"] }, null);
                        if (lt == "long" || lt == "decimal" || lt == "double" || lt == "float") return "((int)" + Literal((JObject)a, null) + ")";
                        throw No("R-LINQ-TYPE", S(e["fn"]).ToUpperInvariant() + " needs a number here, not a " + (lt ?? "untyped") + " literal.", a);
                    }
                    switch (S(e["fn"])) {
                        case "len": return A(0) + ".Length";
                        // Worked out in C# (a value known before the query), LEFT is written as SQL's: all of s when n
                        // is longer (C#'s Substring would throw). Over the row EF translates Substring(0, n) to SQL's
                        // SUBSTRING. LEFT and RIGHT worked out in C# (EF Core evaluates a known value; EF6 only in the
                        // prelude: a value that stays in an EF6 query has .Length sent as LEN, which ignores trailing
                        // spaces). C# counts UTF-16 units, as SQL does under a non-_SC collation; text with a character
                        // beyond the BMP fails rather than depend on the collation.
                        case "left":
                            if (LocalOnly(e) && (!ef6 || PreludeSafe(e))) return NoSurrogates(A(0), "(" + A(0) + ".Length <= " + Num(1) + " ? " + A(0) + " : " + A(0) + ".Substring(0, " + Num(1) + "))");
                            return A(0) + ".Substring(0, " + A(1) + ")";
                        // RIGHT(s, n): SUBSTRING(s, LEN(s) - n + 1, n) in SQL, which also gives all of s when n is longer.
                        // LEN ignores trailing spaces, so a value ending in spaces differs from RIGHT's (docs/FUNCTIONS.md).
                        case "right":
                            // Worked out in C#: SQL's RIGHT exactly (the last n characters, trailing spaces counted; all of s
                            // when n is longer).
                            if (LocalOnly(e) && (!ef6 || PreludeSafe(e))) return NoSurrogates(A(0), "(" + A(0) + ".Length <= " + Num(1) + " ? " + A(0) + " : " + A(0) + ".Substring(" + A(0) + ".Length - " + Num(1) + "))");
                            // EF6 has SQL's own RIGHT (DbFunctions.Right), trailing spaces counted. EF Core has none:
                            // in a write, where a different value would be stored, it is refused; a read warns.
                            if (ef6) return "System.Data.Entity.DbFunctions.Right(" + A(0) + ", " + Num(1) + ")";
                            if (model["write"] != null) throw No("R-LINQ-FUNCTION", "RIGHT of a value from the row has no exact Entity Framework Core form (its Substring from the Length ignores trailing spaces, as LEN does), so a write would store other characters than SQL's RIGHT; use SUBSTRING with an explicit start, or LEFT.", e);
                            if (warnedRight++ == 0) tpCore.warn(warnings, "W-LINQ-RIGHT", "RIGHT is written as Substring from the Length, which (as SQL's LEN) ignores trailing spaces: a value ending in spaces gives other characters than SQL's RIGHT.", e["span"] as JObject);
                            return A(0) + ".Substring(" + A(0) + ".Length - " + Num(1) + ", " + Num(1) + ")";
                        case "substring": {
                            var start = S(args[1]["kind"]) == "literal" && S(args[1]["type"]) == "int" ? (int.Parse(S(args[1]["value"]), inv) - 1).ToString(inv) : "(" + A(1) + " - 1)";
                            return A(0) + ".Substring(" + start + ", " + A(2) + ")";
                        }
                        case "upper": return A(0) + ".ToUpper()";
                        case "lower": return A(0) + ".ToLower()";
                        case "ltrim": return A(0) + ".TrimStart()";
                        case "rtrim": return A(0) + ".TrimEnd()";
                        case "trim": return A(0) + ".Trim()";
                        case "replace": return A(0) + ".Replace(" + A(1) + ", " + A(2) + ")";
                        case "charindex": return "(" + A(1) + ".IndexOf(" + A(0) + ") + 1)";
                        case "concat": return "(" + string.Join(" + ", args.Select(a => S(a["type"]) == "string" ? X(a) : ToText(a, X(a)))) + ")";
                        case "isnull": case "coalesce": {
                            MixedTextRefused(e, args, S(e["fn"]).ToUpperInvariant());
                            // The first argument that can't be NULL ends the chain (ISNULL of a NOT NULL value is the value).
                            var used = new List<JToken>();
                            foreach (var a in args) { used.Add(a); if (!Nullable(a) && !(S(a["kind"]) == "literal" && S(a["type"]) == "null")) break; }
                            if (used.Count == 1) return X(used[0]);
                            // ISNULL takes the first argument's type and length (it can truncate the second); ?? is
                            // COALESCE, which takes the higher type. Say so where they can differ.
                            if (S(e["fn"]) == "isnull" && used.Count == 2) {
                                string t0 = S(used[0]["type"]), t1 = S(used[1]["type"]);
                                string sq0 = S(used[0]["sqlType"]), sq1 = S(used[1]["sqlType"]);
                                bool fits = t1 == "null" || t0 == t1 && (t0 != "string" || sq0 != null && sq0 == sq1
                                    || S(used[1]["kind"]) == "literal" && LengthOf(sq0) >= (S(used[1]["value"]) ?? "").Length);
                                // A decimal first argument of known precision and scale: SQL converts the second to it
                                // (ISNULL(CAST(NULL AS decimal(10,2)), 1.239) is 1.24). A number literal is rounded so
                                // now (or refused past the whole digits, SQL's overflow); any other value of another
                                // type is refused.
                                var shape0 = t0 == "decimal" ? StoreShape(sq0) : null;
                                // The same for money and smallmoney, and for decimal(p) or decimal, scale 0 (they give
                                // 1.2400 and 1). A first argument of unknown precision with a fallback that has places
                                // is refused: SQL rounds it to a scale this writer can't see.
                                if (t0 == "decimal" && shape0 == null && t1 != "null") {
                                    var l1 = used[1]; while (S(l1["kind"]) == "unary") l1 = l1["operand"];
                                    if (S(l1["kind"]) == "literal" && S(l1["type"]) == "decimal" && (S(l1["value"]) ?? "").Contains("."))
                                        throw No("R-LINQ-TYPE", "ISNULL converts its second argument to the first argument's type, whose precision and scale aren't known here; CAST the first argument (or the second) to a decimal type in SQL.", e);
                                }
                                if (shape0 != null && (shape0.Value.kind == "decimal" || shape0.Value.kind == "money" || shape0.Value.kind == "smallmoney") && t1 != "null") {
                                    var lit1 = used[1]; bool neg1 = false;
                                    while (S(lit1["kind"]) == "unary" && (S(lit1["op"]) == "neg" || S(lit1["op"]) == "plus")) { if (S(lit1["op"]) == "neg") neg1 = !neg1; lit1 = lit1["operand"]; }
                                    if (S(lit1["kind"]) == "literal" && (S(lit1["type"]) == "decimal" || S(lit1["type"]) == "int" || S(lit1["type"]) == "long")) {
                                        var dd = DecimalDigits(S(lit1["value"])).Value;
                                        var rounded = RoundDigits(dd.whole, dd.frac, shape0.Value.s);
                                        var asFirst = DecimalCs(rounded.whole, rounded.frac, neg1 != dd.negative, shape0, "ISNULL's " + (neg1 ? "-" : "") + S(lit1["value"]), used[1]);
                                        return "(" + AsNullable(used[0]) + " ?? " + asFirst + ")";
                                    }
                                    if (sq1 != sq0) throw No("R-LINQ-TYPE", "ISNULL converts its second argument to the first's type (" + sq0 + "), which LINQ's ?? doesn't: CAST the second argument to " + sq0 + " in SQL.", e);
                                }
                                // In a write the difference changes the stored value (ISNULL(nvarchar(4), 'abcdefgh')
                                // stores 'abcd'): refused there, a warning in a read.
                                if (!fits && model["write"] != null) throw No("R-LINQ-TYPE", "ISNULL takes its first argument's type" + (t0 == "string" ? " and length" : "") + ", which LINQ's ?? doesn't; in a write that changes the stored value. CAST the second argument to the first's type in SQL.", e);
                                if (!fits) tpCore.warn(warnings, "W-ISNULL-TYPE", "ISNULL takes its first argument's type" + (t0 == "string" ? " and length" : "") + "; LINQ's ?? takes the higher type, so the second argument isn't " + (t0 == "string" ? "cut to the first's length" : "converted") + ".", e["span"] as JObject);
                            }
                            var type = TypeOf(e, false);
                            // Text that isn't a literal (a parameter: Fetch lifts ISNULL(Dt, '2026-01-02')'s text into
                            // one) where the result is a date, a number, a bit or a GUID is converted as SQL converts
                            // it: as the CAST of it to the result's type, which parses exactly (a string in a ?? of
                            // dates doesn't compile).
                            var resultLogical = S(e["type"]);
                            string Arg(JToken a, int i) {
                                // A parameter by its C# variable's type: an untyped one is text, whatever type binding
                                // gave its node (COALESCE(@u, I) typed u as int, and wrote (int?)u of a string).
                                if (S(a["kind"]) != "literal" && (S(a["kind"]) == "param" ? CsLogicalType(a) : NodeType(a)) == "string" && resultLogical != null && resultLogical != "string" && resultLogical != "null") {
                                    var text = a.DeepClone(); text["type"] = "string";
                                    var cast = new JObject { ["kind"] = "cast", ["operand"] = text, ["to"] = new JObject { ["type"] = resultLogical }, ["type"] = resultLogical };
                                    if (a["span"] != null) cast["span"] = a["span"].DeepClone();
                                    var converted = X(cast);
                                    return i < used.Count - 1 && IsValueType(resultLogical) ? "((" + CsType(resultLogical) + "?)" + converted + ")" : converted;
                                }
                                // Text beside a date: the result is a date, so its time is dropped (COALESCE(CAST(NULL
                                // AS date), '2026-11-20T10:30:00') is 2026-11-20). Read as a date literal, which has no
                                // time of day.
                                if (resultLogical == "date" && S(a["kind"]) == "literal" && S(a["type"]) == "string") {
                                    var asDate = (JObject)a.DeepClone(); asDate["type"] = "date";
                                    return i < used.Count - 1 ? AsNullable(asDate) : Typed(asDate, type);
                                }
                                return i < used.Count - 1 ? AsNullable(a) : Typed(a, type);
                            }
                            return "(" + string.Join(" ?? ", used.Select((a, i) => Arg(a, i))) + ")";
                        }
                        case "nullif": { var type = TypeOf(e, true); return "(" + A(0) + " == " + A(1) + " ? (" + (type ?? "object") + ")null : " + A(0) + ")"; }
                        case "getdate": case "sysdatetime": return "DateTime.Now";
                        case "getutcdate": return "DateTime.UtcNow";
                        case "year": case "month": case "day": {
                            var part = S(e["fn"]) == "year" ? "Year" : S(e["fn"]) == "month" ? "Month" : "Day";
                            // A column that can be NULL is nullable in C# (.Value); any other value's C# type depends on how it
                            // was written (a DATEADD inside a CASE branch that tested its date is a plain DateTime), so it is
                            // unwrapped with a cast, which takes either.
                            if (!(Nullable(args[0]) && IsValueType(S(args[0]["type"])))) return A(0) + "." + part;
                            var unwrappedDate = S(args[0]["kind"]) == "column" ? A(0) + ".Value" : "((" + (CsType(S(args[0]["type"])) ?? "DateTime") + ")" + A(0) + ")";
                            return NullGuard(unwrappedDate + "." + part, "int", args[0]);
                        }
                        case "datepart": {
                            var units = new Dictionary<string, string> { ["year"] = "Year", ["month"] = "Month", ["day"] = "Day", ["hour"] = "Hour", ["minute"] = "Minute", ["second"] = "Second" };
                            string part; var unitName = S(args[0]["value"]) ?? "";
                            var dv = AsDate(args[1]);
                            // weekday with SQL Server's default DATEFIRST 7 (Sunday is 1): days since a Sunday, mod 7, plus 1.
                            if (unitName == "weekday") {
                                if (!Six()) return "(EF.Functions.DateDiffDay(new DateTime(1900, 1, 7), " + A(1) + ") % 7 + 1)";
                                // EF6's DiffDays is int?: back to int where EF Core's is (a date that can't be NULL).
                                var weekday = "(System.Data.Entity.DbFunctions.DiffDays((DateTime?)" + Hoist("new DateTime(1900, 1, 7)") + ", " + A(1) + ") % 7 + 1)";
                                return Nullable(args[1]) ? weekday : "((int)" + weekday + ")";
                            }
                            // EF6's DatePart is int?: it stays int? where the date can be NULL.
                            if (unitName == "dayofyear") return Six() ? "((int" + (Nullable(e) ? "?" : "") + ")System.Data.Entity.SqlServer.SqlFunctions.DatePart(\"dayofyear\", " + dv + "))" : NullGuard(dv + ".DayOfYear", "int", args[1]);
                            if (unitName == "quarter") return NullGuard("((" + dv + ".Month - 1) / 3 + 1)", "int", args[1]);
                            if (unitName == "millisecond") return NullGuard(dv + ".Millisecond", "int", args[1]);
                            if (!units.TryGetValue(unitName, out part)) throw No("R-LINQ-FUNCTION", "LINQ has no DATEPART by " + unitName + ".", e);
                            return NullGuard(dv + "." + part, "int", args[1]);
                        }
                        case "dateadd": {
                            var unit = S(args[0]["value"]);
                            var method = new Dictionary<string, string> { ["year"] = "AddYears", ["month"] = "AddMonths", ["day"] = "AddDays", ["hour"] = "AddHours", ["minute"] = "AddMinutes", ["second"] = "AddSeconds", ["millisecond"] = "AddMilliseconds" };
                            string m;
                            var target = AsDate(args[2]);
                            // The value the form unwraps, for the NULL guard: the date itself, or the date under a formatted
                            // CONVERT (below), which is unwrapped as its .Date.
                            JToken dateSource = args[2];
                            if (S(args[2]["type"]) == "string") {
                                // DATEADD on CONVERT(varchar, date, 101|1|103|110|112|111|102|23): SQL reads the text back as that
                                // date at midnight, which is the date's .Date. Other text has no LINQ form.
                                var c = args[2];
                                var dateStyles = new HashSet<string> { "1", "101", "3", "103", "10", "110", "112", "111", "102", "23" };
                                if (S(c["kind"]) == "cast" && c["style"] != null && dateStyles.Contains(S(c["style"]["value"])) && (S(c["operand"]["type"]) == "date" || S(c["operand"]["type"]) == "datetime")) {
                                    target = Six() ? "((DateTime)System.Data.Entity.DbFunctions.TruncateTime(" + AsDate(c["operand"]) + "))" : "(" + AsDate(c["operand"]) + ").Date";
                                    dateSource = c["operand"];
                                }
                                // Any other text: SQL converts it to a date, as Convert.ToDateTime (EF's CONVERT) does.
                                else target = ToDate(c, X(c), false);
                            }
                            // An amount that can be NULL (int? in C#) gets the method's parameter type; EF keeps SQL's NULL.
                            var amount = Num(1);
                            bool intParam = unit == "month" || unit == "year" || unit == "quarter";
                            // (The catalog's type for the amount can differ from EF's, e.g. UD05.Number19: cast every non-literal.)
                            var am = args[1]; while (S(am["kind"]) == "unary") am = am["operand"];
                            bool constant = S(am["kind"]) == "literal" && (S(am["type"]) == "int" || S(am["type"]) == "short" || S(am["type"]) == "byte" || S(args[1]["kind"]) == "literal");
                            if (Six()) {
                                // EF6: DbFunctions.AddX(date, int?), the amount as a whole number, as SQL's DATEADD (and EF Core)
                                // truncates it. Its result is DateTime?: it stays DateTime? where the value can be NULL (a NULL
                                // date or amount, the null side of an outer join), so a NULL row reads as NULL instead of
                                // failing to materialize; back to DateTime only where it can't be.
                                var amount6 = constant || S(args[1]["kind"]) == "cast" && S(args[1]["to"]?["type"]) == "int" ? amount : "(int)(" + amount + ")";
                                var addType = Nullable(e) ? "DateTime?" : "DateTime";
                                string Add6(string fn, string n) { return "((" + addType + ")System.Data.Entity.DbFunctions." + fn + "(" + target + ", " + n + "))"; }
                                if (unit == "week") return Add6("AddDays", "7 * (" + amount6 + ")");
                                if (unit == "quarter") return Add6("AddMonths", "3 * (" + amount6 + ")");
                                if (!method.TryGetValue(unit, out m)) throw No("R-LINQ-FUNCTION", "LINQ has no DATEADD by " + unit + ".", e);
                                return Add6(m, amount6);
                            }
                            bool castAlready = S(args[1]["kind"]) == "cast" && S(args[1]["to"]?["type"]) == (intParam ? "int" : "double");
                            if (!constant && !castAlready) amount = (intParam ? "(int)(" : "(double)(") + amount + ")";
                            if (unit == "week") return NullGuard(target + ".AddDays(7 * (" + amount + "))", "DateTime", dateSource, args[1]);
                            if (unit == "quarter") return NullGuard(target + ".AddMonths(3 * (" + amount + "))", "DateTime", dateSource, args[1]);
                            if (!method.TryGetValue(unit, out m)) throw No("R-LINQ-FUNCTION", "LINQ has no DATEADD by " + unit + ".", e);
                            return NullGuard(target + "." + m + "(" + amount + ")", "DateTime", dateSource, args[1]);
                        }
                        case "datediff": {
                            // DATEDIFF(unit, start, end) counts unit boundaries crossed, as EF.Functions.DateDiffX(start, end) does.
                            var unit = S(args[0]["value"]);
                            var diff = new Dictionary<string, string> { ["year"] = "Year", ["month"] = "Month", ["week"] = "Week", ["day"] = "Day", ["hour"] = "Hour", ["minute"] = "Minute", ["second"] = "Second", ["millisecond"] = "Millisecond" };
                            string dn;
                            if (!diff.TryGetValue(unit ?? "", out dn)) throw No("R-LINQ-FUNCTION", "LINQ has no DATEDIFF by " + unit + ".", e);
                            foreach (var i in new[] { 1, 2 }) { var at = S(args[i]["type"]); if (at != "date" && at != "datetime") throw No("R-LINQ-TYPE", "DATEDIFF in LINQ needs two dates (SQL also takes numbers and text for them).", e); }
                            if (Six()) {
                                // EF6: DbFunctions.DiffX (DATEDIFF by that unit); a week has none there, so SqlFunctions.DateDiff.
                                // Both are int?: back to int where EF Core's is (two dates that can't be NULL).
                                var six = new Dictionary<string, string> { ["year"] = "DiffYears", ["month"] = "DiffMonths", ["day"] = "DiffDays", ["hour"] = "DiffHours", ["minute"] = "DiffMinutes", ["second"] = "DiffSeconds", ["millisecond"] = "DiffMilliseconds" };
                                var diff6 = unit == "week" ? "System.Data.Entity.SqlServer.SqlFunctions.DateDiff(\"week\", " + A(1) + ", " + A(2) + ")" : "System.Data.Entity.DbFunctions." + six[unit] + "(" + A(1) + ", " + A(2) + ")";
                                return Nullable(args[1]) || Nullable(args[2]) ? diff6 : "((int)" + diff6 + ")";
                            }
                            return "EF.Functions.DateDiff" + dn + "(" + A(1) + ", " + A(2) + ")";
                        }
                        case "abs": return MathOf("Abs");
                        case "round": {
                            // ROUND of a whole number to 0 or more places changes nothing (and C#'s Math.Round has no int form).
                            var rt = S(args[0]["type"]);
                            if (rt == "int" || rt == "long" || rt == "short" || rt == "byte") {
                                int places;
                                if (S(args[1]["kind"]) == "literal" && int.TryParse(S(args[1]["value"]), System.Globalization.NumberStyles.Integer, inv, out places) && places >= 0) return A(0);
                                throw No("R-LINQ-FUNCTION", "LINQ can't ROUND a whole number to negative places.", e);
                            }
                            // SQL rounds a midpoint away from zero (ROUND(2.345, 2) is 2.35); C#'s Math.Round rounds it to even
                            // (2.34). Over a row EF translates Math.Round(x, n) to SQL's ROUND, so the two-argument form is
                            // SQL's. A value worked out in C# before the query (EF Core evaluates it; EF6 takes it into the
                            // prelude) gets SQL's rule written out: MidpointRounding.AwayFromZero, which neither EF translates.
                            bool cSharp = LocalOnly(e) && (!ef6 || PreludeSafe(e));
                            // Worked out before the query, ROUND is SQL's exactly or refused. SQL's result keeps the
                            // argument's type: ROUND(999.99, 0) fails (decimal(5,2) has no room for 1000), ROUND(2.345,
                            // 2) is 2.350. A float is rounded from its exact binary value (ROUND(2.675e0, 2) is 2.67;
                            // C# gives 2.68). A literal's type is known, so its ROUND is computed now (Fetch keeps
                            // ROUND's literals as they are). A parameter's SQL type isn't, so its ROUND is refused, in
                            // a read too (SQL's result keeps the parameter's type, so ROUND(CAST(@d AS decimal(5,2)),
                            // 0) of 999.99 fails in SQL where C# gives 1000, and an untyped parameter's ROUND didn't
                            // compile).
                            var lit = args[0]; bool negative = false;
                            while (S(lit["kind"]) == "unary" && (S(lit["op"]) == "neg" || S(lit["op"]) == "plus")) { if (S(lit["op"]) == "neg") negative = !negative; lit = lit["operand"]; }
                            int n;
                            bool known = cSharp && S(lit["kind"]) == "literal" && (S(lit["type"]) == "decimal" || S(lit["type"]) == "double" || S(lit["type"]) == "float")
                                && S(args[1]["kind"]) == "literal" && int.TryParse(S(args[1]["value"]), System.Globalization.NumberStyles.Integer, inv, out n) && n >= 0;
                            if (cSharp && !known) throw No("R-LINQ-FUNCTION", "ROUND of a value known before the query is refused unless it is a number literal rounded to 0 or more places: SQL's result keeps the value's SQL type (ROUND(999.99, 0) fails in SQL; a float rounds from its exact value), which C# can't see. Round a column's value, or write the rounded number.", e);
                            var mode = "";
                            if (known) {
                                n = int.Parse(S(args[1]["value"]), inv);
                                var text = S(lit["value"]) ?? "";
                                if (S(lit["type"]) == "decimal") {
                                    var dd = DecimalDigits(text).Value;
                                    if (dd.negative) { negative = !negative; text = text.TrimStart('-'); }
                                    if (n >= dd.frac.Length) return (negative ? "-" : "") + (dd.whole.Length == 0 ? "0" : dd.whole) + (dd.frac.Length > 0 ? "." + dd.frac : "") + "m";
                                    var rounded = RoundDigits(dd.whole, dd.frac, n);
                                    if (rounded.whole.TrimStart('0').Length > dd.whole.Length)
                                        throw No("R-LINQ-FUNCTION", "ROUND(" + (negative ? "-" : "") + text + ", " + n.ToString(inv) + ") fails in SQL Server: the result needs a whole digit more than the literal's type has (" + (dd.whole.Length + dd.frac.Length).ToString(inv) + " digits, " + dd.frac.Length.ToString(inv) + " after the point). CAST the number to a wider decimal first.", e);
                                    var whole = rounded.whole.TrimStart('0'); var frac = rounded.frac + new string('0', dd.frac.Length - n);
                                    bool zero = (whole + frac).Trim('0').Length == 0;
                                    var roundedText = (negative && !zero ? "-" : "") + (whole.Length == 0 ? "0" : whole) + "." + frac;
                                    // In a write, the result reaches the column through the conversion layer as its
                                    // text (exact, kind 0), as every literal value there does.
                                    if (model["write"] != null) return Exact(Helper("DecText") + "(" + Str(roundedText) + ", 38, 28, 0)");
                                    return roundedText + "m";
                                }
                                double dv;
                                if (!double.TryParse(text, System.Globalization.NumberStyles.Float, inv, out dv) || double.IsInfinity(dv)) throw No("R-LINQ-TYPE", "'" + text + "' is beyond the range of a float.", e);
                                var xd = ExactDigits(Math.Abs(dv));
                                var r = RoundDigits(xd.whole, xd.frac, n);
                                var value = double.Parse((r.whole.Length == 0 ? "0" : r.whole) + (r.frac.Length > 0 ? "." + r.frac : ""), inv) * ((dv < 0) != negative ? -1 : 1);
                                return S(lit["type"]) == "float" ? "(" + ((float)value).ToString("R", inv) + "f)" : "(" + value.ToString("R", inv) + "d)";
                            }
                            // Math.Round has no nullable form: round the value, and read the result back as nullable.
                            if (Nullable(args[0]) && (rt == "decimal" || rt == "double")) return ef6 ? "((" + CsType(rt) + "?)Math.Round((" + CsType(rt) + ")" + A(0) + ", " + Num(1) + mode + "))" : NullGuard("Math.Round((" + CsType(rt) + ")" + A(0) + ", " + Num(1) + mode + ")", CsType(rt), args[0]);
                            // An expression binding couldn't type (NULLIF inside, …) is SQL's decimal arithmetic.
                            if (rt == null && S(args[0]["kind"]) != "literal") return "((decimal?)Math.Round((decimal)(" + A(0) + "), " + Num(1) + mode + "))";
                            return "Math.Round(" + A(0) + ", " + Num(1) + mode + ")";
                        }
                        case "floor": return MathOf("Floor");
                        case "ceiling": return MathOf("Ceiling");
                        case "power": {
                            // SQL's POWER returns its first argument's type; Math.Pow returns double, so cast back.
                            var pt = S(args[0]["type"]); var pow = "Math.Pow((double)" + A(0) + ", (double)" + A(1) + ")";
                            var powTyped = pt == "decimal" || pt == "int" || pt == "long" ? "((" + CsType(pt) + ")" + pow + ")" : pow;
                            return NullGuard(powTyped, pt == "decimal" || pt == "int" || pt == "long" ? CsType(pt) : "double", args[0], args[1]);
                        }
                        // EF6 doesn't translate Math.Sqrt or Math.Sign: SqlFunctions' SQRT and SIGN, back to EF Core's types,
                        // nullable where the argument can be NULL (their results are nullable).
                        case "sqrt": return Six() ? "((double" + (Nullable(e) ? "?" : "") + ")System.Data.Entity.SqlServer.SqlFunctions.SquareRoot((double?)" + A(0) + "))" : NullGuard("Math.Sqrt((double)" + A(0) + ")", "double", args[0]);
                        case "sign": {
                            if (Six()) return "((int" + (Nullable(e) ? "?" : "") + ")System.Data.Entity.SqlServer.SqlFunctions.Sign((" + (S(args[0]["type"]) == "double" || S(args[0]["type"]) == "float" ? "double" : "decimal") + "?)" + A(0) + "))";
                            // Math.Sign has no nullable overload: the value unwrapped, under the NULL guard.
                            var st = S(args[0]["type"]); bool unwrap = Nullable(args[0]) && IsValueType(st) && CsType(st) != null;
                            return NullGuard("Math.Sign(" + (unwrap ? "(" + CsType(st) + ")" : "") + A(0) + ")", "int", args[0]);
                        }
                        default: throw No("R-LINQ-FUNCTION", "LINQ has no form for " + S(e["fn"]).ToUpperInvariant() + " (docs/FUNCTIONS.md).", e);
                    }
                }
                case "aggregate": {
                    if (ctx.group == null) throw No("R-LINQ-TOTAL", "An aggregate over the whole query (no GROUP BY) isn't supported in LINQ yet: EF would return no row for an empty table, where SQL returns one.", e);
                    var fn = S(e["fn"]);
                    var lambda = Lambda();
                    string Inner(JToken x) {
                        lambdaDepth++;
                        try { var inner = (ctx.element(lambda), (string)null, (Dictionary<string, string>)null, (Func<string, Dictionary<string, string>>)null); return expr(x, inner, depth + 1); }
                        finally { lambdaDepth--; }
                    }
                    // STRING_AGG: EF 10 translates string.Join over a group's values to STRING_AGG (WITHIN GROUP for an
                    // OrderBy first). SQL skips NULL values, where string.Join would join them as '': filter them first.
                    // A group whose values are all NULL is NULL in SQL: the same guard as SUM's (no non-NULL value).
                    if (fn == "stringAgg") {
                        if (ef6) throw No("R-LINQ-EF6", "STRING_AGG has no Entity Framework 6 form (EF6 doesn't translate string.Join over a group).", e);
                        var sarg = e["arg"];
                        if (S(sarg?["type"]) != "string") throw No("R-LINQ-FUNCTION", "STRING_AGG of a value that isn't text has no LINQ form yet.", e);
                        var vtext = Inner(sarg);
                        var rows = ctx.group + ".Where(" + lambda + " => " + vtext + " != null)";
                        bool firstKey = true;
                        foreach (var o in ((e["orderBy"] as JArray) ?? new JArray()).OfType<JObject>()) {
                            rows += "." + (firstKey ? "OrderBy" : "ThenBy") + (B(o["desc"]) ? "Descending" : "") + "(" + lambda + " => " + Inner(o["expr"]) + ")";
                            firstKey = false;
                        }
                        var joined = "string.Join(" + X(e["separator"]) + ", " + rows + ".Select(" + lambda + " => " + vtext + "))";
                        if (!Nullable(sarg)) return joined;
                        return "(" + ctx.group + ".Count(" + lambda + " => " + vtext + " != null) == 0 ? (string)null : " + joined + ")";
                    }
                    if (e["arg"] == null) return ctx.group + (fn == "countBig" ? ".LongCount()" : ".Count()");
                    var arg = e["arg"];
                    var argText = Inner(arg);
                    // SUM, AVG, MIN and MAX over values that can all be NULL are NULL in SQL; EF's non-nullable Sum is 0.
                    var nullableArg = IsValueType(S(arg["type"])) ? "(" + CsType(S(arg["type"])) + "?)" : "";
                    var names = new Dictionary<string, string> { ["count"] = "Count", ["countBig"] = "LongCount", ["sum"] = "Sum", ["avg"] = "Average", ["min"] = "Min", ["max"] = "Max" };
                    string m;
                    if (!names.TryGetValue(fn, out m)) throw No("R-LINQ-FUNCTION", "LINQ has no " + fn.ToUpperInvariant() + ".", e);
                    // Count the non-NULL values. A value C# types as decimal (NULL only through a LEFT JOIN, or a column EF
                    // maps as non-nullable) can't be compared with null, even cast (warning CS0472, which fails an Epicor
                    // Function): project it to its nullable form first, then test the projection's parameter.
                    var lambdaV = lambda + "v";
                    string NonNull(string method) {
                        return nullableArg == "" ? ctx.group + "." + method + "(" + lambda + " => " + argText + " != null)"
                            : ctx.group + ".Select(" + lambda + " => " + nullableArg + argText + ")." + method + "(" + lambdaV + " => " + lambdaV + " != null)";
                    }
                    // DISTINCT over a group is EF's COUNT(DISTINCT x) / SUM(DISTINCT x) / …, which skip NULLs as SQL does.
                    // SUM(DISTINCT x) over only NULLs is NULL in SQL and 0 in EF: the same guard as SUM's.
                    if (B(e["distinct"])) {
                        if (m == "Sum" && Nullable(arg)) return "(" + NonNull("Count") + " == 0 ? (" + CsType(S(arg["type"])) + "?)null : " + ctx.group + ".Select(" + lambda + " => " + nullableArg + argText + ").Distinct().Sum())";
                        // AVG of whole numbers is a whole number in SQL; EF averages as float: cast back, as without DISTINCT.
                        if (m == "Average" && (S(arg["type"]) == "int" || S(arg["type"]) == "long" || S(arg["type"]) == "short")) return "(" + CsType(S(e["type"])) + "?)" + ctx.group + ".Select(" + lambda + " => " + nullableArg + argText + ").Distinct().Average()";
                        // MAX, MIN and AVG over the nullable type, as without DISTINCT: a group with only NULLs (an outer
                        // join's) gives NULL, not a failed read. COUNT's result can't be NULL.
                        return ctx.group + ".Select(" + lambda + " => " + (m == "Count" || m == "LongCount" ? "" : nullableArg) + argText + ").Distinct()." + m + "()";
                    }
                    if (m == "Count" || m == "LongCount") return Nullable(arg) ? NonNull(m) : ctx.group + "." + m + "()";
                    if (m == "Average" && (S(arg["type"]) == "int" || S(arg["type"]) == "long" || S(arg["type"]) == "short")) return "(" + CsType(S(e["type"])) + "?)" + ctx.group + ".Average(" + lambda + " => " + nullableArg + argText + ")";
                    // SUM is NULL when no value is non-NULL; EF's Sum (like LINQ's) is 0 even over nullable values.
                    // COUNT(x) counts exactly the non-NULL values, so it decides.
                    if (m == "Sum" && Nullable(arg)) return "(" + NonNull("Count") + " == 0 ? (" + CsType(S(arg["type"])) + "?)null : " + ctx.group + ".Sum(" + lambda + " => " + nullableArg + argText + "))";
                    return ctx.group + "." + m + "(" + lambda + " => " + nullableArg + argText + ")";
                }
                case "window": throw No("R-LINQ-WINDOW", "LINQ can't say this window function (OVER …).", e);
                case "subquery": {
                    // A scalar subquery's value: its one row's column, or NULL for no row (FirstOrDefault, through the
                    // nullable type for a value type so no row isn't 0). One aggregate over its rows is a value already.
                    var sq = (JObject)e["query"];
                    var text = "(" + query(sq, depth + 1, true) + ")";
                    var its = sq["items"] as JArray;
                    bool aggValue = its != null && its.Count == 1 && S(its[0]["expr"]?["kind"]) == "aggregate" && ((sq["groupBy"] as JArray)?.Count ?? 0) == 0
                        && sq["having"] == null && sq["top"] == null && sq["offset"] == null && !B(sq["distinct"]);
                    if (aggValue) return text;
                    var vt = its != null && its.Count == 1 ? S(its[0]["expr"]?["type"]) : S(e["type"]);
                    if (IsValueType(vt) && CsType(vt) != null) { var sv = Lambda() + "s"; return text + ".Select(" + sv + " => (" + CsType(vt) + "?)" + sv + ").FirstOrDefault()"; }
                    return text + ".FirstOrDefault()";
                }
                case "quantified": {
                    var q = (JObject)e["query"];
                    var inner = q["items"] is JArray its && its.Count == 1 ? its[0]["expr"] : null;
                    if (Nullable(e["left"]) || inner == null || Nullable(inner)) throw No("R-LINQ-TYPE", "ALL/ANY over values that can be NULL doesn't have one meaning in LINQ.", e);
                    var sym = new Dictionary<string, string> { ["eq"] = "==", ["ne"] = "!=", ["lt"] = "<", ["le"] = "<=", ["gt"] = ">", ["ge"] = ">=" }[S(e["op"])];
                    var v = Lambda() + "v";
                    return "(" + query(q, depth + 1, true) + ")." + (S(e["quantifier"]) == "all" ? "All" : "Any") + "(" + v + " => " + X(e["left"]) + " " + sym + " " + v + ")";
                }
                case "sqlText": throw No("R-LINQ-SQLTEXT", "This expression has no LINQ form (it's SQL kept as text): " + S(e["text"]) + ".", e);
                default: throw No("R-UNSUPPORTED", "LINQ has no form for \"" + S(e["kind"]) + "\".", e);
            }
        };

        // A query: its sources (from …), filter, grouping, projection and paging, in query syntax.
        var columns = new JArray();
        var visible = new Dictionary<string, string>(ci);
        var outNamesOf = new Dictionary<JObject, List<string>>();
        // A set operation's branches must project the same member names and types (C# anonymous types): the first
        // branch's names, and each column's type unified across the branches, nullable if any branch's can be NULL.
        List<string> forcedNames = null; List<string> forcedTypes = null;
        // Each set operation's column logical types, by its forcedTypes list.
        var logicalsOf = new Dictionary<List<string>, List<string>>();
        // A branch's value as the set operation's column type (cs, from forcedTypes). A literal is written as that
        // type. Text that isn't a literal (a parameter: Fetch lifts '2' into one) where the column is a whole number, a
        // bit, a date or a GUID is converted as SQL converts it: as the CAST of it to that type, which parses exactly
        // (a C# cast of a string to int doesn't compile). Text where the column is a decimal or a float is refused: SQL
        // types such a union by the other rows' precision and scale, which the CAST would have to state.
        var forcedSql = new Dictionary<string, (string logical, string sql)> {
            ["int"] = ("int", "int"), ["long"] = ("long", "bigint"), ["short"] = ("short", "smallint"), ["byte"] = ("byte", "tinyint"),
            ["bool"] = ("bool", "bit"), ["DateTime"] = ("datetime", "datetime"), ["Guid"] = ("guid", "uniqueidentifier") };
        string Forced(JToken e, string cs, string text, Func<JToken, string> writeCast, string logical = null) {
            var bare = cs.TrimEnd('?');
            // Text beside a date in a union: a date literal, without its time.
            if (logical == "date" && S(e["kind"]) == "literal" && S(e["type"]) == "string") { var asDate = (JObject)e.DeepClone(); asDate["type"] = "date"; return "(" + cs + ")" + Literal(asDate, cs); }
            // Text beside decimals or floats: SQL converts it to the union's type, whose precision and scale the other
            // rows decide (VALUES (1.5), ('2.34') stores 2.3); refused, plain and lifted alike.
            if (S(e["kind"]) == "literal" && S(e["type"]) == "string" && !forcedSql.ContainsKey(bare) && bare != "string")
                throw No("R-LINQ-TYPE", "Text and numbers in one column of a VALUES list or a UNION: CAST the text to the column's type in SQL.", e);
            if (S(e["kind"]) == "literal") return "(" + cs + ")" + Literal((JObject)e, cs);
            if (NodeType(e) == "string" && bare != "string") {
                (string logical, string sql) to;
                if (!forcedSql.TryGetValue(bare, out to)) throw No("R-LINQ-TYPE", "Text and numbers in one column of a VALUES list or a UNION: CAST the text to the column's type in SQL.", e);
                if (logical == "date" && bare == "DateTime") to = ("date", "date");
                var cast = new JObject { ["kind"] = "cast", ["operand"] = e.DeepClone(), ["to"] = new JObject { ["type"] = to.logical, ["sqlType"] = to.sql }, ["type"] = to.logical };
                if (e["span"] != null) cast["span"] = e["span"].DeepClone();
                return "(" + cs + ")" + writeCast(cast);
            }
            return "(" + cs + ")" + text;
        }
        bool eager = false;   // the next query written is outside every lambda (its own value isn't part of another query's tree)
        List<JObject> Branches(JObject q) { var list = new List<JObject>(); var stack = new Stack<JObject>(); stack.Push(q); while (stack.Count > 0) { var x = stack.Pop(); if (S(x["kind"]) == "setop") { stack.Push((JObject)x["right"]); stack.Push((JObject)x["left"]); } else list.Add(x); } return list; }
        // A derived table or CTE reference: its query, projecting the names its column list gives (if any).
        string Derived(JObject src, int depth) {
            var inner = S(src["kind"]) == "cte" ? ctes[S(src["name"])] : (JObject)src["query"];
            var renamed = src["columns"] as JArray;
            if (S(src["kind"]) == "cte") { JArray cteCols = null; if (model["with"] is JArray w) cteCols = w.OfType<JObject>().FirstOrDefault(c => ci.Equals(S(c["name"]), S(src["name"])))?["columns"] as JArray; renamed = cteCols; }
            if (renamed != null && renamed.Count > 0) forcedNames = renamed.Select(x => Ident((string)x).TrimStart('@')).ToList();
            try { return query(inner, depth, false); }
            finally { forcedNames = null; }
        }
        query = (q, depth, scalar) => {
            tpCore.deeper(depth);
            // Whether this query's first source is outside every lambda (EF6's AsNoTracking goes only there).
            var myEager = eager; eager = false;
            if (S(q["kind"]) == "setop") {
                var op = S(q["op"]); var all = B(q["all"]);
                if ((op == "except" || op == "intersect") && all) throw No("R-LINQ-TYPE", op.ToUpperInvariant() + " ALL has no LINQ form.", q);
                var method = op == "union" ? (all ? "Concat" : "Union") : op == "except" ? "Except" : "Intersect";
                var savedNames = forcedNames; var savedTypes = forcedTypes;
                var types = forcedTypes;
                if (types == null) {
                    var branches = Branches(q);
                    var width = ((JArray)branches[0]["items"]).Count;
                    types = new List<string>(); var logicals = new List<string>();
                    for (int i = 0; i < width; i++) {
                        var exprs = branches.Select(b => ((JArray)b["items"])[i]["expr"]).ToList();
                        var logical = UnionType(exprs);
                        var cs = CsType(logical);
                        if (cs == null) throw No("R-LINQ-TYPE", "A set operation's column " + (i + 1).ToString(inv) + " has no type LINQ can use.", q);
                        types.Add(IsValueType(logical) && exprs.Any(x => Nullable(x)) ? cs + "?" : cs);
                        // A union of text and a date is a date: SQL drops the text's time.
                        logicals.Add(logical == "datetime" && exprs.Any(x => S(x["type"]) == "date") && !exprs.Any(x => S(x["type"]) == "datetime") ? "date" : logical);
                    }
                    logicalsOf[types] = logicals;
                }
                forcedTypes = types; forcedNames = savedNames;
                eager = myEager;
                var leftText = query((JObject)q["left"], depth + 1, scalar);
                List<string> leftNames;
                outNamesOf.TryGetValue(Branches(q)[0], out leftNames);
                forcedTypes = types; forcedNames = savedNames ?? leftNames;
                eager = myEager;
                var rightText = query((JObject)q["right"], depth + 1, scalar);
                forcedNames = savedNames; forcedTypes = savedTypes;
                var setText = "(" + leftText + ")." + method + "(" + rightText + ")";
                // ORDER BY on a set operation names result columns: order the combined rows by their members.
                if (q["orderBy"] is JArray setOrder && setOrder.Count > 0) {
                    var names = savedNames ?? leftNames;
                    bool firstKey = true;
                    foreach (var o in setOrder.OfType<JObject>()) {
                        var oe = o["expr"];
                        int idx = -1;
                        if (S(oe["kind"]) == "column" && S(oe["source"]) == null) {
                            var firstItems = (JArray)Branches(q)[0]["items"];
                            for (int i = 0; i < firstItems.Count && idx < 0; i++) if (ci.Equals(S(firstItems[i]["name"]) ?? S(firstItems[i]["expr"]?["name"]), S(oe["name"]))) idx = i;
                        }
                        if (idx < 0 || names == null) throw No("R-LINQ-TYPE", "ORDER BY on a set operation can only name its result columns in LINQ.", o);
                        setText = "(" + setText + ")." + (firstKey ? "OrderBy" : "ThenBy") + (B(o["desc"]) ? "Descending" : "") + "(r => " + (scalar ? "r" : "r." + names[idx]) + ")";
                        firstKey = false;
                    }
                }
                if (q["offset"] != null) {
                    setText += ".Skip(" + expr(q["offset"], Plain(visible), depth + 1) + ")";
                    if (q["fetch"] != null) setText += ".Take(" + expr(q["fetch"], Plain(visible), depth + 1) + ")";
                }
                return setText;
            }
            var origQ = q; q = OneRow(q, scalar);
            // A top-1-per-group query writes its sources twice, the second time inside a lambda.
            bool eagerFrom = myEager && !(q["annotations"]?["linq"]?["top1"] is JObject);
            // This projection's forced names and types (a set operation's branch); nested queries get none.
            var myNames = forcedNames; var myTypes = forcedTypes;
            forcedNames = null; forcedTypes = null;
            // Enclosing queries' sources stay reachable (correlation); aliases are unique, so nothing is shadowed.
            var access = new Dictionary<string, string>(visible, ci);
            var savedVisible = visible; visible = access;
            var sb = new System.Text.StringBuilder();
            var where = new List<string>();
            var ctx = Plain(access);
            // FROM: each source becomes a from clause; joins become a correlated Where (their ON), with DefaultIfEmpty for the
            // null side of a LEFT join. RIGHT joins are swapped; FULL joins are refused until their workaround lands.
            var aliases = new List<string>();
            // UD columns: the Epicor EF model splits an entity across its table and the table's _UD table (CATALOG.md,
            // entity.split). A _UD table inner-joined to its own table on the split key is that same entity, so it gets no
            // range variable: its columns are the row's properties (p.MyJobNum_c). Any other join to it is an ordinary join
            // on the entity's DbSet.
            var twins = new Dictionary<string, string>(ci);     // a _UD table's alias -> the alias of the row it extends
            var tableOf = new Dictionary<string, string>(ci);   // table aliases -> schema.table
            Dictionary<string, string> WithTwins(Dictionary<string, string> m) { foreach (var t in twins) { string v; if (m.TryGetValue(t.Value, out v)) m[t.Key] = v; } return m; }
            // The row a _UD table extends, when ON is the split key (plus, with `rest`, any other conditions, returned there).
            string SplitTwin(JObject ud, JToken on, List<JToken> rest) {
                if (S(ud?["kind"]) != "table" || on == null) return null;
                var sp = (lookup("entity", new JObject { ["schema"] = S(ud["schema"]), ["table"] = S(ud["name"]) }) as JObject)?["split"] as JObject;
                var keys = (sp?["on"] as JArray)?.OfType<JArray>().ToList();
                if (keys == null || keys.Count == 0) return null;
                var conj = new List<JToken>();
                void Flat(JToken t) { if (S(t["kind"]) == "and") foreach (var a in (JArray)t["args"]) Flat(a); else conj.Add(t); }
                Flat(on);
                if (rest == null ? conj.Count != keys.Count : conj.Count < keys.Count) return null;
                var ua = S(ud["alias"]); string baseAlias = null; var used = new HashSet<JToken>();
                foreach (var k in keys) {
                    bool found = false;
                    foreach (var c in conj) {
                        if (used.Contains(c)) continue;
                        if (S(c["kind"]) != "compare" || S(c["op"]) != "eq") continue;
                        foreach (var pair in new[] { (c["left"], c["right"]), (c["right"], c["left"]) }) {
                            var x = pair.Item1; var y = pair.Item2; string tk;
                            if (S(x?["kind"]) != "column" || S(y?["kind"]) != "column" || !ci.Equals(S(y["source"]), ua) || !ci.Equals(S(y["name"]), S(k[1])) || !ci.Equals(S(x["name"]), S(k[0]))) continue;
                            if (S(x["source"]) == null || !tableOf.TryGetValue(S(x["source"]), out tk) || !ci.Equals(tk, S(sp["schema"]) + "." + S(sp["table"])) || (baseAlias != null && !ci.Equals(baseAlias, S(x["source"])))) continue;
                            baseAlias = S(x["source"]); found = true; break;
                        }
                        if (found) { used.Add(c); break; }
                    }
                    if (!found) return null;
                }
                if (rest != null) rest.AddRange(conj.Where(c => !used.Contains(c)));
                return baseAlias;
            }
            void Twin(JObject ud, string baseAlias) {
                var ua = S(ud["alias"]);
                sourceProps[ua] = Entity(ud).props; access[ua] = access[baseAlias]; Remember(ud); twins[ua] = baseAlias;
                if (nullSide.Contains(baseAlias)) nullSide.Add(ua);
            }
            void From(JObject src, int d) {
                tpCore.deeper(d);
                switch (S(src["kind"])) {
                    case "table": {
                        var alias = S(src["alias"]); var ent = Entity(src);
                        tableOf[alias] = S(src["schema"]) + "." + S(src["name"]);
                        sourceProps[alias] = ent.props; access[alias] = alias; aliases.Add(alias); Remember(src);
                        // EF6: QueryableExtensions.AsNoTracking (an ObjectSet has no AsNoTracking of its own), on the first
                        // source of a query outside every lambda only, where it runs before the query is translated. A
                        // nested one would be part of the query EF6 translates; and a projection is never tracked anyway.
                        if (ef6) {
                            var set6 = db + "." + ent.entity;
                            if (noTracking && eagerFrom && sb.Length == 0) set6 = "System.Data.Entity.QueryableExtensions.AsNoTracking(" + set6 + ")";
                            sb.Append(sb.Length == 0 ? "from " : " from ").Append(alias).Append(" in ").Append(set6);
                            return;
                        }
                        sb.Append(sb.Length == 0 ? "from " : " from ").Append(alias).Append(" in ").Append(db).Append('.').Append(ent.entity).Append(noTracking ? ".AsNoTracking()" : "");
                        return;
                    }
                    case "derived": case "cte": {
                        var alias = S(src["alias"]);
                        eager = eagerFrom && sb.Length == 0;
                        var text = Derived(src, d + 1);
                        access[alias] = alias; aliases.Add(alias);
                        sb.Append(sb.Length == 0 ? "from " : " from ").Append(alias).Append(" in (").Append(text).Append(')');
                        return;
                    }
                }
                var type = S(src["type"]);
                var left = (JObject)src["left"]; var right = (JObject)src["right"];
                if (type == "right") { var tmp = left; left = right; right = tmp; type = "left"; }
                if (type == "full") throw No("R-LINQ-FULLJOIN", "FULL JOIN isn't supported in LINQ yet.", src);
                From(left, d + 1);
                // The ON's other conditions mean the same in WHERE for an inner join. Not for a row on the null side of a LEFT
                // JOIN: this inner join drops its NULL rows, so it stays a join.
                if (type == "inner") {
                    var rest = new List<JToken>(); var twinOf = SplitTwin(right, src["on"], rest);
                    if (twinOf != null && !nullSide.Contains(twinOf)) { Twin(right, twinOf); if (rest.Count > 0) where.Add(expr(AndOf(rest), ctx, d + 1)); return; }
                }
                // (T JOIN T_UD) on the right of a join, as the LINQ reader writes a UD column of a joined row: T is the joined
                // table, and T_UD its twin.
                JObject twinAfter = null;
                if (S(right["kind"]) == "join" && S(right["type"]) == "inner" && S(right["left"]?["kind"]) == "table" && S(right["right"]?["kind"]) == "table") {
                    var t = (JObject)right["left"]; tableOf[S(t["alias"])] = S(t["schema"]) + "." + S(t["name"]);
                    if (SplitTwin((JObject)right["right"], right["on"], null) == S(t["alias"])) { twinAfter = (JObject)right["right"]; right = t; }
                    else tableOf.Remove(S(t["alias"]));
                }
                if (S(right["kind"]) == "join") {
                    if (type == "left") throw No("R-LINQ-TYPE", "A LEFT JOIN to a bracketed join isn't supported in LINQ yet.", src);
                    From(right, d + 1);
                    if (src["on"] != null) where.Add(expr(src["on"], ctx, d + 1));
                    return;
                }
                var ralias = S(right["alias"]);
                string set;
                if (S(right["kind"]) == "table") {
                    var rent = Entity(right);
                    tableOf[ralias] = S(right["schema"]) + "." + S(right["name"]);
                    sourceProps[ralias] = rent.props; Remember(right);
                    set = db + "." + rent.entity + (noTracking && !ef6 ? ".AsNoTracking()" : "");
                }
                else set = "(" + Derived(right, d + 1) + ")";
                access[ralias] = ralias; aliases.Add(ralias);
                if (type == "left") nullSide.Add(ralias);
                if (twinAfter != null) Twin(twinAfter, ralias);
                if (type == "cross") { sb.Append(" from ").Append(ralias).Append(" in ").Append(set); return; }
                var on = expr(src["on"], ctx, d + 1);
                sb.Append(" from ").Append(ralias).Append(" in ").Append(set).Append(".Where(").Append(ralias).Append(" => ").Append(on).Append(')').Append(type == "left" ? ".DefaultIfEmpty()" : "");
            }
            if (q["from"] != null) From((JObject)q["from"], depth + 1);
            else throw No("R-LINQ-TYPE", "A SELECT with no FROM has no LINQ form.", q);
            if (q["where"] != null) where.Add(expr(q["where"], ctx, depth + 1));
            foreach (var w in where) sb.Append(" where ").Append(w);

            var items = ((JArray)q["items"]).OfType<JObject>().ToList();
            // Top 1 per group (MarkTopOne): each group's first row in the window's order, then this query's columns from it.
            // The distinct groups, then each group's rows ordered and Take(1): EF writes the ROW_NUMBER SQL back, and unlike
            // GroupBy + FirstOrDefault (translated only as a query's last step) the result can be joined and filtered further
            // (docs/SEMANTICS.md). Group keys compare as EF's ==, which, like PARTITION BY, matches NULL with NULL.
            if (q["annotations"]?["linq"]?["top1"] is JObject top1) {
                var element = aliases.Count == 1 ? aliases[0] : "new { " + string.Join(", ", aliases) + " }";
                Dictionary<string, string> Through(string lambda) {
                    var map = new Dictionary<string, string>(access, ci);
                    foreach (var a in aliases) map[a] = aliases.Count == 1 ? lambda : lambda + "." + a;
                    return WithTwins(map);
                }
                var part = ((JArray)top1["partitionBy"]).ToList();
                var row = Fresh("top"); var group = Fresh("grp");
                var rowLambda = Lambda(); lambdaDepth++;
                string rows;
                try {
                    var rowCtx = Plain(Through(rowLambda));
                    var ordered = "";
                    bool firstKey = true;
                    foreach (var o in ((JArray)top1["orderBy"]).OfType<JObject>()) {
                        ordered += "." + (firstKey ? "OrderBy" : "ThenBy") + (B(o["desc"]) ? "Descending" : "") + "(" + rowLambda + " => " + expr(o["expr"], rowCtx, depth + 1) + ")";
                        firstKey = false;
                    }
                    if (part.Count == 0) rows = "from " + row + " in (" + sb + " select " + element + ")" + ordered + ".Take(1)";
                    else {
                        var keyParts = part.Select((p, i) => (name: "K" + (i + 1).ToString(inv), text: expr(p, ctx, depth + 1))).ToList();
                        rows = "from " + group + " in (" + sb + " select new { " + string.Join(", ", keyParts.Select(k => k.name + " = " + k.text)) + " }).Distinct()"
                            + " from " + row + " in (" + sb + " where " + string.Join(" && ", keyParts.Select(k => "(" + k.text + " == " + group + "." + k.name + ")")) + " select " + element + ")" + ordered + ".Take(1)";
                    }
                }
                finally { lambdaDepth--; }
                var itemCtx = Plain(Through(row));
                var members = new List<string>(); var topNames = new List<string>();
                for (int i = 0; i < items.Count; i++) {
                    var name = myNames != null && i < myNames.Count ? myNames[i] : Ident(S(items[i]["name"]) ?? "Column" + (i + 1).ToString(inv)).TrimStart('@');
                    if (myNames == null) while (topNames.Contains(name, ci)) name = name + "_";
                    topNames.Add(name);
                    var ie = items[i]["expr"];
                    var text = expr(ie, itemCtx, depth + 1);
                    if (myTypes != null) text = Forced(ie, myTypes[i], text, x => expr(x, itemCtx, depth + 1), logicalsOf.TryGetValue(myTypes, out var lg1) ? lg1[i] : null);
                    else if (S(ie["kind"]) == "column" && IsValueType(S(ie["type"])) && Nullable(ie)) text = "(" + CsType(S(ie["type"])) + "?)" + text;
                    else if (NullableComputed6(ie)) text = "(" + CsType(S(ie["type"])) + "?)" + text;
                    members.Add((scalar ? "" : name + " = ") + text);
                }
                outNamesOf[q] = topNames;
                visible = savedVisible;
                return "(" + rows + " select " + (scalar ? (items.Count == 1 ? members[0] : "1") : "new { " + string.Join(", ", members) + " }") + ")";
            }
            var groupBy = (q["groupBy"] as JArray)?.ToList() ?? new List<JToken>();
            bool hasAggregate = items.Any(i => ContainsAggregate(i["expr"])) || q["having"] != null;
            // A scalar subquery that is one aggregate over its rows: EF's own aggregate, over nullable values so an empty
            // set gives NULL as in SQL ((SELECT MAX(x) …) → rows.Max(r => (decimal?)r.x); COUNT is 0 in both).
            if (scalar && hasAggregate && groupBy.Count == 0 && q["having"] == null && items.Count == 1 && S(items[0]["expr"]["kind"]) == "aggregate" && q["top"] == null && q["offset"] == null && !B(q["distinct"])) {
                var agg = (JObject)items[0]["expr"]; var fn = S(agg["fn"]);
                var element = aliases.Count == 1 ? aliases[0] : "new { " + string.Join(", ", aliases) + " }";
                var rows = "(" + sb + " select " + element + ")";
                if (agg["arg"] == null) return rows + (fn == "countBig" ? ".LongCount()" : ".Count()");
                var lambda = Lambda(); lambdaDepth++;
                string argText;
                try {
                    var elementCtx = (WithTwins(aliases.Count == 1 ? new Dictionary<string, string>(ci) { [aliases[0]] = lambda } : aliases.ToDictionary(a => a, a => lambda + "." + a, ci)), (string)null, (Dictionary<string, string>)null, (Func<string, Dictionary<string, string>>)null);
                    argText = expr(agg["arg"], elementCtx, depth + 1);
                }
                finally { lambdaDepth--; }
                var arg = agg["arg"];
                var nullableArg = IsValueType(S(arg["type"])) ? "(" + CsType(S(arg["type"])) + "?)" : "";
                var names = new Dictionary<string, string> { ["count"] = "Count", ["countBig"] = "LongCount", ["sum"] = "Sum", ["avg"] = "Average", ["min"] = "Min", ["max"] = "Max" };
                string m;
                if (!names.TryGetValue(fn, out m)) throw No("R-LINQ-FUNCTION", "LINQ has no " + fn.ToUpperInvariant() + ".", agg);
                // As in a group (expr's aggregate): count non-NULL values through their nullable projection (CS0472).
                var lambdaV = lambda + "v";
                string NonNull(string method) {
                    return nullableArg == "" ? rows + "." + method + "(" + lambda + " => " + argText + " != null)"
                        : rows + ".Select(" + lambda + " => " + nullableArg + argText + ")." + method + "(" + lambdaV + " => " + lambdaV + " != null)";
                }
                // DISTINCT over a subquery's rows is EF's SELECT DISTINCT, then the aggregate: a NULL is one of the distinct
                // values there, so COUNT leaves NULLs out first; SUM is NULL for no non-NULL value, as without DISTINCT.
                if (B(agg["distinct"])) {
                    if ((m == "Count" || m == "LongCount") && Nullable(arg))
                        return rows + ".Select(" + lambda + " => " + nullableArg + argText + ").Where(" + lambdaV + " => " + lambdaV + " != null).Distinct()." + m + "()";
                    if (m == "Sum") return "(" + (Nullable(arg) ? NonNull("Count") : rows + ".Count()") + " == 0 ? (" + CsType(S(arg["type"])) + "?)null : " + rows + ".Select(" + lambda + " => " + nullableArg + argText + ").Distinct().Sum())";
                    if (m == "Average" && (S(arg["type"]) == "int" || S(arg["type"]) == "long" || S(arg["type"]) == "short")) return "(" + CsType(S(agg["type"])) + "?)" + rows + ".Select(" + lambda + " => " + nullableArg + argText + ").Distinct().Average()";
                    // MAX, MIN and AVG over the nullable type, as without DISTINCT: no rows, or only NULLs, give NULL.
                    return rows + ".Select(" + lambda + " => " + (m == "Count" || m == "LongCount" ? "" : nullableArg) + argText + ").Distinct()." + m + "()";
                }
                if (m == "Count" || m == "LongCount") return Nullable(arg) ? NonNull(m) : rows + "." + m + "()";
                // Over a subquery's rows, SUM is NULL for no rows (or only NULLs); EF's Sum is 0.
                if (m == "Sum") return "(" + (Nullable(arg) ? NonNull("Count") : rows + ".Count()") + " == 0 ? (" + CsType(S(arg["type"])) + "?)null : " + rows + ".Sum(" + lambda + " => " + nullableArg + argText + "))";
                // AVG of whole numbers is a whole number in SQL (truncated); EF averages as float, so cast back as SQL does.
                if (m == "Average" && (S(arg["type"]) == "int" || S(arg["type"]) == "long" || S(arg["type"]) == "short")) return "(" + CsType(S(agg["type"])) + "?)" + rows + ".Average(" + lambda + " => " + nullableArg + argText + ")";
                return rows + "." + m + "(" + lambda + " => " + nullableArg + argText + ")";
            }
            if (hasAggregate && groupBy.Count == 0) throw No("R-LINQ-TOTAL", "An aggregate over the whole query (no GROUP BY) isn't supported in LINQ yet: EF would return no row for an empty table, where SQL returns one.", q);
            var projCtx = ctx;
            if (groupBy.Count > 0) {
                var keyNames = new List<string>();
                var keys = new Dictionary<string, string>(StringComparer.Ordinal);
                var keyParts = new List<string>();
                for (int i = 0; i < groupBy.Count; i++) {
                    var g = groupBy[i];
                    var name = S(g["kind"]) == "column" ? Ident(S(g["name"])) : "K" + (i + 1).ToString(inv);
                    while (keyNames.Contains(name)) name = name + "_";
                    keyNames.Add(name);
                    keyParts.Add(name + " = " + expr(g, ctx, depth + 1));
                }
                var single = groupBy.Count == 1;
                for (int i = 0; i < groupBy.Count; i++) keys[Key(groupBy[i])] = single ? "g.Key" : "g.Key." + keyNames[i];
                // The group's elements: the one source itself, or an anonymous type of every source.
                string element = aliases.Count == 1 ? aliases[0] : "new { " + string.Join(", ", aliases) + " }";
                sb.Append(" group ").Append(element).Append(" by ").Append(single ? expr(groupBy[0], ctx, depth + 1) : "new { " + string.Join(", ", keyParts) + " }").Append(" into g");
                Func<string, Dictionary<string, string>> elementAccess = lambda => WithTwins(aliases.Count == 1 ? new Dictionary<string, string>(ci) { [aliases[0]] = lambda } : aliases.ToDictionary(a => a, a => lambda + "." + a, ci));
                projCtx = (access, "g", keys, elementAccess);
                if (q["having"] != null) sb.Append(" where ").Append(expr(q["having"], projCtx, depth + 1));
            }
            // ORDER BY: before the projection, unless DISTINCT (then it can only name result columns, after it).
            // A key repeated in ORDER BY can't change the order (and SQL Server refuses it): keep its first use.
            var orderBy = ((q["orderBy"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>()).GroupBy(o => Key(o["expr"])).Select(g => g.First()).ToList();
            bool distinct = B(q["distinct"]);
            if (orderBy.Count > 0 && !distinct) {
                var parts = orderBy.Select(o => expr(o["expr"], projCtx, depth + 1) + (B(o["desc"]) ? " descending" : ""));
                sb.Append(" orderby ").Append(string.Join(", ", parts));
            }
            // SELECT.
            var outNames = new List<string>();
            string projection;
            // A SELECT with no FROM (written over the one-row source): EF evaluates a projection that reads no column
            // client-side, as one constant, and sends SELECT 1. In a UNION ALL each branch then comes back with the first
            // branch's values. EF.Parameter puts a value made of variables into the SQL as a parameter instead.
            // Literals need nothing: EF writes them into the SQL. A decimal goes as EF.Constant (an exact literal): as a
            // parameter EF types it decimal(18,2), which rounds 1.2345 to 1.23 and overflows at 10^16.
            // The other types' default parameters keep the value.
            bool noFrom = !ReferenceEquals(q, origQ) && origQ["from"] == null;
            // EF6 never works a projection out in C#: a variable (or the prelude's local) is a parameter already.
            string Sent(JToken e, string text) {
                if (ef6 || !noFrom || !VariablesOnly(e)) return text;
                // Already an exact literal (text read as a decimal, a rounded CAST): wrapping it again would leave EF an
                // argument it can't evaluate.
                if (text.Contains("EF.Constant(")) return text;
                return (S(e["type"]) == "decimal" ? "EF.Constant(" : "EF.Parameter(") + text + ")";
            }
            if (scalar) {
                // EXISTS (SELECT a, b …) doesn't care what's selected; IN and scalar subqueries select one column.
                var one = items.Count == 1 ? Sent(items[0]["expr"], expr(items[0]["expr"], projCtx, depth + 1)) : "1";
                projection = myTypes != null && items.Count == 1 ? "(" + myTypes[0] + ")" + one : one;
            }
            else {
                var members = new List<string>();
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i];
                    var name = myNames != null && i < myNames.Count ? myNames[i] : Ident(S(it["name"]) ?? "Column" + (members.Count + 1).ToString(inv)).TrimStart('@');
                    if (myNames == null && S(it["name"]) == null) tpCore.warn(warnings, "W-UNNAMED", "A result column with no name was called " + name + ".", it["span"] as JObject);
                    if (myNames == null) while (outNames.Contains(name, ci)) name = name + "_";
                    outNames.Add(name);
                    var e = it["expr"];
                    var text = Sent(e, expr(e, projCtx, depth + 1));
                    if (myTypes != null) text = Forced(e, myTypes[i], text, x => Sent(x, expr(x, projCtx, depth + 1)), logicalsOf.TryGetValue(myTypes, out var lg2) ? lg2[i] : null);
                    // A bare NULL has no type in an anonymous object (CS0828); with nothing better known, it's text.
                    else if (S(e["kind"]) == "literal" && S(e["type"]) == "null") text = "(string)null";
                    else if (S(e["kind"]) == "column" && IsValueType(S(e["type"])) && Nullable(e) && projCtx.group == null) text = "(" + CsType(S(e["type"])) + "?)" + text;
                    else if (NullableComputed6(e)) text = "(" + CsType(S(e["type"])) + "?)" + text;
                    members.Add(name + " = " + text);
                }
                outNamesOf[q] = outNames; outNamesOf[origQ] = outNames;
                projection = "new { " + string.Join(", ", members) + " }";
            }
            sb.Append(" select ").Append(projection);
            var result = "(" + sb.ToString() + ")";
            if (distinct) result += ".Distinct()";
            if (orderBy.Count > 0 && distinct) {
                bool first = true;
                foreach (var o in orderBy) {
                    var idx = items.FindIndex(i => Key(i["expr"]) == Key(o["expr"]));
                    if (idx < 0) throw No("R-LINQ-TYPE", "With DISTINCT, ORDER BY must name a result column.", o);
                    var member = scalar ? "r" : "r." + outNames[idx];
                    result += "." + (first ? "OrderBy" : "ThenBy") + (B(o["desc"]) ? "Descending" : "") + "(r => " + member + ")";
                    first = false;
                }
            }
            if (q["top"] is JObject top) {
                if (B(top["withTies"])) throw No("R-LINQ-TOPPERCENT", "TOP … WITH TIES has no LINQ form.", q);
                if (orderBy.Count == 0) tpCore.warn(warnings, "W-TOP-NOORDER", "TOP without ORDER BY: which rows come back isn't defined.", q["span"] as JObject);
                // TOP p PERCENT: SQL Server takes CEILING(rows * p / 100) of the rows.
                if (B(top["percent"]) && ef6) throw No("R-LINQ-EF6", "TOP … PERCENT has no Entity Framework 6 form (EF6 takes only a constant or a parameter as the count, not one counted from the rows).", q);
                if (B(top["percent"])) result = result + ".Take((int)Math.Ceiling(" + result + ".Count() * (decimal)" + expr(top["count"], ctx, depth + 1) + " / 100m))";
                else result += ".Take(" + expr(top["count"], ctx, depth + 1) + ")";
            }
            if (q["offset"] != null) {
                result += ".Skip(" + expr(q["offset"], ctx, depth + 1) + ")";
                if (q["fetch"] != null) result += ".Take(" + expr(q["fetch"], ctx, depth + 1) + ")";
            }
            visible = savedVisible;
            return result;
        };
        // One row, for what SQL answers with exactly one row and LINQ can't: a SELECT with no FROM, and an aggregate over the
        // whole query (no GROUP BY), where EF returns no row for no rows. The row is the current company's own Erp.Company
        // row, which always exists; each whole-query aggregate becomes a scalar subquery over the query's FROM and WHERE,
        // which SQL Server answers as SQL would (COUNT 0, SUM NULL over nothing).
        JObject OneRow(JObject q, bool scalar) {
            if (B(q["oneRowValue"])) return q;   // an aggregate this made into a scalar subquery: a value already
            bool noFrom = q["from"] == null;
            bool grouped = (q["groupBy"] as JArray)?.Count > 0;
            var items = (JArray)q["items"];
            // A scalar subquery (one value, or a list for IN / EXISTS) is one value already, rows or not.
            bool total = !scalar && !noFrom && !grouped && (items.Any(i => ContainsAggregate(i["expr"])) || q["having"] != null && ContainsAggregate(q["having"]));
            // A column outside every aggregate, without GROUP BY, is an error in SQL too: leave it to the usual refusal.
            bool BareColumn(JToken t) {
                if (t is JArray a) return a.Any(BareColumn);
                var o = t as JObject; if (o == null) return false;
                var k = S(o["kind"]);
                if (k == "column") return true;
                if (k == "aggregate" || k == "subquery" || k == "exists" || k == "in" && o["query"] != null) return false;
                return o.Properties().Any(p => BareColumn(p.Value));
            }
            // The one row needs the Epicor Company table in the catalog (a JSON catalog may not have it): else the usual refusals.
            if (oneRowOk == null) {
                JObject ent = null;
                try { ent = lookup("entity", new JObject { ["schema"] = "Erp", ["table"] = "Company" }) as JObject; } catch (InvalidOperationException) { ent = null; }
                oneRowOk = ent?["properties"]?["Company"] != null;
            }
            if (oneRowOk != true) return q;
            if (total && (items.Any(i => BareColumn(i["expr"])) || q["having"] != null && BareColumn(q["having"])))
                throw No("R-LINQ-TOTAL", "This query mixes aggregates with columns outside them and has no GROUP BY; SQL Server refuses it too.", q);
            if (!noFrom && !total) return q;
            var nq = (JObject)q.DeepClone();
            var one = "One" + (oneRows++ == 0 ? "" : oneRows.ToString(inv));
            JToken cond = new JObject { ["kind"] = "compare", ["op"] = "eq",
                ["left"] = new JObject { ["kind"] = "column", ["source"] = one, ["name"] = "Company", ["type"] = "string", ["nullable"] = false },
                ["right"] = new JObject { ["kind"] = "context", ["name"] = "company", ["type"] = "string", ["nullable"] = false }, ["type"] = "bool", ["nullable"] = false,
                // The one row is the current company's only, also with the companies option (which would make it one row
                // per company, each repeating the whole-query totals).
                ["oneRow"] = true };
            JToken extra = null;
            if (total) {
                JToken Lift(JToken t) {
                    if (t is JArray a) return new JArray(a.Select(Lift));
                    var o = t as JObject; if (o == null) return t?.DeepClone();
                    if (S(o["kind"]) == "aggregate") {
                        var sq = new JObject { ["from"] = q["from"].DeepClone(), ["items"] = new JArray(new JObject { ["expr"] = o.DeepClone(), ["name"] = "v" }), ["oneRowValue"] = true };
                        if (q["where"] != null) sq["where"] = q["where"].DeepClone();
                        return new JObject { ["kind"] = "subquery", ["query"] = sq, ["type"] = o["type"], ["nullable"] = S(o["fn"]) != "count" && S(o["fn"]) != "countBig" };
                    }
                    if (S(o["kind"]) == "subquery" || S(o["kind"]) == "exists" || S(o["kind"]) == "in" && o["query"] != null) return o.DeepClone();
                    var c = new JObject();
                    foreach (var p in o.Properties()) c[p.Name] = Lift(p.Value);
                    return c;
                }
                foreach (var it in ((JArray)nq["items"]).OfType<JObject>()) it["expr"] = Lift(it["expr"]);
                if (nq["orderBy"] is JArray ob) foreach (var o in ob.OfType<JObject>()) o["expr"] = Lift(o["expr"]);
                if (q["having"] != null) extra = Lift(q["having"]);
                nq.Remove("having"); nq.Remove("where");
            }
            else if (q["where"] != null) extra = q["where"].DeepClone();
            nq["from"] = new JObject { ["kind"] = "table", ["schema"] = "Erp", ["name"] = "Company", ["alias"] = one };
            nq["where"] = extra == null ? cond : new JObject { ["kind"] = "and", ["args"] = new JArray(cond, extra), ["type"] = "bool", ["nullable"] = false };
            return nq;
        }
        // A value C# computes before the query runs: parameters and session values (and literals, operators and functions
        // over them), with no column, subquery, aggregate or database clock. EF turns such an expression into a parameter.
        bool VariablesOnly(JToken t) {
            bool variable = false;
            foreach (var o in Nodes(t)) {
                var k = S(o["kind"]);
                if (k == "column" || k == "subquery" || k == "exists" || k == "quantified" || k == "aggregate" || k == "window" || k == "in" && o["query"] != null) return false;
                if (k == "context" && (S(o["name"]) == "today" || S(o["name"]) == "now")) return false;
                if (k == "call" && (S(o["fn"]) == "getdate" || S(o["fn"]) == "getutcdate" || S(o["fn"]) == "sysdatetime" || S(o["fn"]) == "newid")) return false;
                if (k == "param" || k == "context") variable = true;
            }
            return variable;
        }
        // Whether an expression is worked out in C# before the query runs: it reads no row (no column, subquery, aggregate or
        // window) and no clock. Literals only count too, unlike VariablesOnly: EF evaluates Math.Round(1.25m, 1) in C#, with
        // C#'s rounding, so local values get SQL's rules written out. A subquery of any kind (ANY and ALL included) reads the
        // database, so it is never local.
        bool LocalOnly(JToken t) {
            if (t == null) return false;
            foreach (var o in Nodes(t)) {
                var k = S(o["kind"]);
                if (k == "column" || k == "subquery" || k == "exists" || k == "quantified" || k == "aggregate" || k == "window" || k == "in" && o["query"] != null) return false;
                if (k == "context" && (S(o["name"]) == "today" || S(o["name"]) == "now")) return false;
                if (k == "call" && (S(o["fn"]) == "getdate" || S(o["fn"]) == "getutcdate" || S(o["fn"]) == "sysdatetime" || S(o["fn"]) == "newid")) return false;
            }
            return true;
        }
        // ---------- EF6 ----------
        // Writing EF6's own forms: the ef6 dialect, outside a value the prelude computes (that one is plain C#).
        bool Six() { return ef6 && !hoisting; }
        bool IsPredicate(string kind) {
            switch (kind) { case "compare": case "like": case "in": case "between": case "isNull": case "not": case "and": case "or": case "exists": return true; default: return false; }
        }
        // A prelude local holding text (C# with no row in it), reused for the same text; its name is kept apart from every
        // alias, parameter and lambda the writer uses.
        string Hoist(string text) {
            string v;
            if (hoisted.TryGetValue(text, out v)) return v;
            int n = 1;
            do v = "tpV" + (n++).ToString(inv); while (!taken.Add(v));
            hoisted[text] = v;
            prelude.Add("var " + v + " = " + text + ";");
            return v;
        }
        // Text worked out in C# by UTF-16 unit, failing loudly when it holds a surrogate pair (a character beyond the BMP),
        // whose length SQL counts by its collation.
        string NoSurrogates(string text, string body) {
            if (surrogateVar == null) { int n = 1; do surrogateVar = "tpCh" + (n++ == 1 ? "" : (n - 1).ToString(inv)); while (!taken.Add(surrogateVar)); }
            return "(" + text + ".Any(" + surrogateVar + " => char.IsSurrogate(" + surrogateVar + ")) ? int.Parse(\"LEFT or RIGHT of text with a character beyond the Basic Multilingual Plane, which SQL Server counts by its collation\", System.Globalization.CultureInfo.InvariantCulture).ToString() : " + body + ")";
        }
        // A value EF Core works out in C# (a parsed parameter, a date): on EF6 a prelude local, unless it is one already.
        string Local(string text) { return Six() ? Hoist(text) : text; }
        // ---------- exact numbers, rounded once: store what SQL Server stores, or refuse ----------
        // SQL converts a number's exact value to the column's type with one rounding, half away from zero (measured
        // on SQL Server: '1.23456789049999999999999999999' into decimal(20,9) is 1.234567890; the float
        // 2.7502931836911926e0 into decimal(29,28) is …799001; the float 0.125 into decimal(10,2) is 0.13). A CLR decimal
        // rounds past 28 digits on its own, so a value is carried as its digits and rounded once, to the column's scale.
        // No System.Numerics (Epicor Functions don't reference it): a float's exact value is its mantissa times a power of
        // two, worked out in base-1e9 limbs.
        //   ExactDigits(d)              the float's exact digits, before and after the point (its sign apart)
        //   RoundDigits(whole, frac, s) rounded once to s places, half away from zero
        //   DecimalCs(...)              a C# decimal literal of digits, refused past the column's whole digits (SQL's overflow)
        //                               or past the 28 digits a C# decimal carries exactly
        (string whole, string frac) ExactDigits(double d) {
            long bits = BitConverter.DoubleToInt64Bits(d);
            int exp = (int)((bits >> 52) & 0x7FF); long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0x7FF) throw new OverflowException("not a finite number");
            if (exp == 0) exp = 1; else man |= 1L << 52;
            exp -= 1075;
            var limbs = new List<long> { man % 1000000000L, man / 1000000000L % 1000000000L, man / 1000000000000000000L };
            int k = exp < 0 ? -exp : 0;
            for (int i = 0; i < (exp > 0 ? exp : k); i++) {
                long carry = 0, factor = exp > 0 ? 2 : 5;
                for (int j = 0; j < limbs.Count; j++) { long v = limbs[j] * factor + carry; limbs[j] = v % 1000000000L; carry = v / 1000000000L; }
                while (carry > 0) { limbs.Add(carry % 1000000000L); carry /= 1000000000L; }
            }
            var sb = new System.Text.StringBuilder();
            for (int i = limbs.Count - 1; i >= 0; i--) sb.Append(limbs[i].ToString(i == limbs.Count - 1 ? "D" : "D9", inv));
            var all = sb.ToString().TrimStart('0');
            if (all.Length <= k) all = new string('0', k - all.Length + 1) + all;
            return (all.Substring(0, all.Length - k).TrimStart('0'), all.Substring(all.Length - k).TrimEnd('0'));
        }
        (string whole, string frac) RoundDigits(string whole, string frac, int s) {
            if (frac.Length <= s) return (whole, frac);
            var digits = (whole + frac.Substring(0, s)).ToCharArray();
            if (frac[s] >= '5') {
                int i = digits.Length - 1;
                while (i >= 0 && digits[i] == '9') { digits[i] = '0'; i--; }
                if (i >= 0) digits[i]++; else digits = ("1" + new string(digits)).ToCharArray();
            }
            var t = new string(digits);
            return (t.Substring(0, t.Length - s).TrimStart('0'), t.Substring(t.Length - s));
        }
        // A decimal literal's (or decimal text's) digits: [-]digits[.digits], as written.
        (string whole, string frac, bool negative)? DecimalDigits(string text) {
            var m = System.Text.RegularExpressions.Regex.Match((text ?? "").Trim(), @"\A([+-]?)([0-9]*)(?:\.([0-9]*))?\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (!m.Success || m.Groups[2].Value.Length + m.Groups[3].Value.Length == 0) return null;
            return (m.Groups[2].Value.TrimStart('0'), m.Groups[3].Value, m.Groups[1].Value == "-");
        }
        string DecimalCs(string whole, string frac, bool negative, (string kind, int p, int s, int len)? shape, string shown, JToken at) {
            if (shape != null && shape.Value.kind != "text" && whole.Length > shape.Value.p - shape.Value.s)
                throw No("R-LINQ-TYPE", shown + " doesn't fit the column's " + shape.Value.p.ToString(inv) + " digits with " + shape.Value.s.ToString(inv) + " after the point (SQL Server refuses it as an overflow).", at);
            if (shape != null && (shape.Value.kind == "money" || shape.Value.kind == "smallmoney")) {
                var limit = shape.Value.kind == "money" ? 922337203685477.5807m : 214748.3647m;
                decimal value;
                if (decimal.TryParse((whole.Length == 0 ? "0" : whole) + (frac.Length > 0 ? "." + frac : ""), System.Globalization.NumberStyles.AllowDecimalPoint, inv, out value) && (negative ? value > limit + 0.0001m : value > limit))
                    throw No("R-LINQ-TYPE", shown + " is beyond a " + shape.Value.kind + " column's range (SQL Server refuses it as an overflow).", at);
            }
            frac = frac.TrimEnd('0');
            if (!FitsDecimal(whole, frac))
                throw No("R-LINQ-TYPE", shown + " needs more digits than a C# decimal carries exactly (28 places, 96 bits); write fewer, or CAST it in SQL.", at);
            bool zero = (whole + frac).Trim('0').Length == 0;
            return (negative && !zero ? "-" : "") + (whole.Length == 0 ? "0" : whole) + (frac.Length > 0 ? "." + frac : "") + "m";
        }
        // Whether digits are a C# decimal's exactly: at most 28 places, and a 96-bit whole of all the digits.
        bool FitsDecimal(string whole, string frac) {
            if (frac.Length > 28) return false;
            var all = (whole + frac).TrimStart('0');
            const string max = "79228162514264337593543950335";
            return all.Length < max.Length || all.Length == max.Length && string.CompareOrdinal(all, max) <= 0;
        }
        // A column's storage: its SQL type's kind with precision, scale or length (decimal(20,9), money, nvarchar(50),
        // datetime2(3), date, datetime, smalldatetime). Null when the type isn't one whose values Transpose shapes.
        (string kind, int p, int s, int len)? StoreShape(string sqlType) {
            // Any whitespace (a catalog may spell decimal(38,<tab>30)), and SQL's defaults: decimal is decimal(18,0),
            // decimal(p) is decimal(p,0).
            var t = System.Text.RegularExpressions.Regex.Replace(sqlType ?? "", @"\s+", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant).ToLowerInvariant();
            var m = System.Text.RegularExpressions.Regex.Match(t, @"\A(?:decimal|numeric)(?:\((\d+)(?:,(\d+))?\))?\z");
            if (m.Success) {
                int p = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, inv) : 18, s = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, inv) : 0;
                return p >= 1 && p <= 38 && s <= p ? ("decimal", p, s, 0) : ((string, int, int, int)?)null;
            }
            if (t == "money") return ("money", 19, 4, 0);
            if (t == "smallmoney") return ("smallmoney", 10, 4, 0);
            m = System.Text.RegularExpressions.Regex.Match(t, @"\An?(?:var)?char\((\d+)\)\z");
            if (m.Success) return ("text", 0, 0, int.Parse(m.Groups[1].Value, inv));
            if (t == "date" || t == "datetime" || t == "smalldatetime") return (t, 0, 0, 0);
            m = System.Text.RegularExpressions.Regex.Match(t, @"\Adatetime2(?:\((\d)\))?\z");
            if (m.Success) return ("datetime2", 0, m.Groups[1].Success ? int.Parse(m.Groups[1].Value, inv) : 7, 0);
            return null;
        }
        // A decimal operand's SQL type, which text beside it is converted to: a table column's or a CAST's type, a money
        // literal's money (the SQL reader marks $1.30 in annotations.sql, since the model types it decimal), or a number
        // literal's own type from its digits (1.30 is decimal(3, 2), 0.5 is decimal(1, 1)), through a sign. Null when it
        // isn't known (a parameter, a calculation).
        (string kind, int p, int s, int len)? OperandDecimalShape(JToken n) {
            while (S(n?["kind"]) == "unary" && (S(n["op"]) == "neg" || S(n["op"]) == "plus")) n = n["operand"];
            if (S(n?["kind"]) == "literal") {
                if (B(n["annotations"]?["sql"]?["money"])) return StoreShape("money");
                if (S(n["sqlType"]) != null) return StoreShape(S(n["sqlType"]));
                var m = System.Text.RegularExpressions.Regex.Match(S(n["value"]) ?? "", @"\A[+-]?([0-9]*)(?:\.([0-9]*))?\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                if (!m.Success) return null;
                int whole = m.Groups[1].Value.TrimStart('0').Length, s = m.Groups[2].Value.Length, p = Math.Max(whole + s, 1);
                return p <= 38 ? ("decimal", p, s, 0) : ((string, int, int, int)?)null;
            }
            var shape = StoreShape(ProvenSqlType(n));
            return shape != null && (shape.Value.kind == "decimal" || shape.Value.kind == "money" || shape.Value.kind == "smallmoney") ? shape : null;
        }
        // A text literal beside a decimal (compared, calculated, in an IN list or a BETWEEN): SQL Server converts the text
        // to the decimal side's own type first, rounding half away from zero, as it does a parameter's text (TextAsNum;
        // measured on SQL Server, 2026-12-06: CAST(1.23457 AS decimal(17,5)) = '1.234567' is true, and so is
        // CAST(1.23456 AS decimal(17,5)) = '1.234564'). So the literal is written as that rounded decimal. Text with more
        // whole digits than the type holds fails in SQL, and is refused. When the decimal's type isn't known, text with
        // places is refused (it might round); text without places can't round and stays as it is. Text that isn't a
        // number is left to the caller, unchanged.
        JToken TextLiteralBesideDecimal(JToken lit, JToken decSide) {
            if (S(lit?["kind"]) != "literal" || S(lit["type"]) != "string" || S(decSide?["type"]) != "decimal") return lit;
            var dd = DecimalDigits(S(lit["value"]));
            if (dd == null) return lit;
            string whole = dd.Value.whole, frac = dd.Value.frac;
            var shape = OperandDecimalShape(decSide);
            if (shape == null) {
                if (frac.TrimEnd('0').Length > 0)
                    throw No("R-LINQ-TYPE", "The text '" + S(lit["value"]) + "' is used with a decimal whose SQL precision and scale aren't known: SQL Server rounds the text to that decimal's type first, which LINQ can't follow here. CAST the text, or the decimal, to an explicit decimal type.", lit);
                frac = "";
            } else {
                var rounded = RoundDigits(whole, frac, shape.Value.s);
                whole = rounded.whole.TrimStart('0'); frac = rounded.frac.TrimEnd('0');
                if (whole.Length > shape.Value.p - shape.Value.s)
                    throw No("R-LINQ-TYPE", "The text '" + S(lit["value"]) + "' doesn't fit the " + (shape.Value.kind == "decimal" ? "decimal(" + shape.Value.p.ToString(inv) + ", " + shape.Value.s.ToString(inv) + ")" : shape.Value.kind) + " beside it: SQL Server fails the query converting it.", lit);
            }
            bool zero = (whole + frac).Trim('0').Length == 0;
            var value = (dd.Value.negative && !zero ? "-" : "") + (whole.Length == 0 ? "0" : whole) + (frac.Length > 0 ? "." + frac : "");
            var o = new JObject { ["kind"] = "literal", ["type"] = "decimal", ["value"] = value };
            if (lit["span"] != null) o["span"] = lit["span"].DeepClone();
            return o;
        }
        // The storage of the column a value is being assigned to (set around each SET value and INSERT column).
        (string kind, int p, int s, int len)? store = null;
        // A date as the column being assigned holds it (store), or null when the column's type isn't a date type.
        DateTime? StoreDate(DateTime d, string text, string shown, JToken at) {
            if (store == null) return null;
            var k = store.Value.kind;
            if (k != "date" && k != "datetime" && k != "smalldatetime" && k != "datetime2") return null;
            return SqlDateAs(d, text, k == "datetime2" ? "datetime2(" + store.Value.s.ToString(inv) + ")" : k, shown, at);
        }
        // That storage when it is a decimal or money type, else null.
        (string kind, int p, int s, int len)? DecimalStore(JToken at) {
            return store != null && (store.Value.kind == "decimal" || store.Value.kind == "money" || store.Value.kind == "smallmoney") ? store : null;
        }
        // ---------- the conversion layer ----------
        // Every conversion of a value known only when the query runs (a parameter, lifted text, an INSERT's row member) to a
        // decimal, money or date/time SQL type goes through these prelude helpers, in both dialects: the value's own digits
        // (text as written, a float's exact binary value) are rounded once to the target SQL type, half away from zero, or
        // the conversion fails, as measured on SQL Server. No CLR parsing or formatting rounds first.
        // Values known at conversion time use the same algorithms in this writer (DecimalDigits, RoundDigits, DecimalCs,
        // ExactDigits, SqlDateAs). A guard test fails on decimal.Parse, ToString("F…") or Convert.ToDecimal anywhere else
        // in the output.
        //   {P}Dec(whole, frac, negative, p, s, kind)  digits rounded once to scale s; kind 1 decimal(p,s) (whole digits
        //                                             checked), 2 money, 3 smallmoney (ranges checked); past a C#
        //                                             decimal's 28 places or 96 bits it fails, never rounds further
        //   {P}DecText(text, p, s, kind)              invariant digits ([+-]digits[.digits], spaces around), else it fails
        //   {P}DecFloat(x, p, s, kind)                a float's exact binary value; NaN and infinities fail
        //   {P}Date…, {P}DateText…                    date and time, below (a write refuses a CAST between date and time
        //                                             types other than AS date)
        //   {P}Text(text, n)                          text longer than n characters, trailing spaces aside, fails
        // {P} is a prefix no name of the query has, chosen once.
        string Helper(string name) {
            if (helperPrefix == null) {
                string candidate = "tpc"; int k = 1;
                while (taken.Any(t => t.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))) candidate = "tpc" + (k++).ToString(inv) + "x";
                helperPrefix = candidate; taken.Add(candidate);
            }
            var order = new[] { "Dec", "DecText", "DecFloat", "Date", "DateText", "Text" };
            int at = Array.IndexOf(order, name);
            if (!helpersUsed.ContainsKey(at)) {
                if (name == "DecText" || name == "DecFloat") Helper("Dec");
                if (name == "DateText") Helper("Date");
                helpersUsed[at] = HelperSource(name).Replace("Ω", helperPrefix);
            }
            return helperPrefix + name;
        }
        string HelperSource(string name) {
            const string I = "System.Globalization.CultureInfo.InvariantCulture";
            switch (name) {
                // Text into a text column of length n: longer than n (trailing spaces aside, which SQL drops) fails.
                case "Text": return "Func<string, int, string> ΩText = (Ωv, Ωn) => { if (Ωv != null && Ωv.TrimEnd(' ').Length > Ωn) throw new OverflowException(\"the text is longer than the column's \" + Ωn + \" characters (SQL Server refuses it)\"); return Ωv; };";
                case "Dec": return "Func<string, string, bool, int, int, int, decimal> ΩDec = (Ωw, Ωf, Ωneg, Ωp, Ωs, Ωk) => { "
                    + "if (Ωk == 0) { Ωf = Ωf.TrimEnd('0'); if (Ωf.Length > Ωs) throw new OverflowException(\"the value needs more places than a C# decimal carries exactly\"); } "
                    + "if (Ωf.Length > Ωs) { var Ωd = (Ωw + Ωf.Substring(0, Ωs)).ToCharArray(); if (Ωf[Ωs] >= '5') { int Ωi = Ωd.Length - 1; while (Ωi >= 0 && Ωd[Ωi] == '9') { Ωd[Ωi] = '0'; Ωi--; } if (Ωi >= 0) Ωd[Ωi]++; else Ωd = (\"1\" + new string(Ωd)).ToCharArray(); } "
                    + "var Ωt = new string(Ωd); Ωw = Ωt.Substring(0, Ωt.Length - Ωs); Ωf = Ωt.Substring(Ωt.Length - Ωs); } "
                    + "Ωw = Ωw.TrimStart('0'); Ωf = Ωf.TrimEnd('0'); "
                    + "if (Ωk == 1 && Ωw.Length > Ωp - Ωs) throw new OverflowException(\"the value needs more whole digits than decimal(\" + Ωp + \",\" + Ωs + \") holds (SQL Server refuses it)\"); "
                    + "var Ωa = (Ωw + Ωf).TrimStart('0'); "
                    + "if (Ωf.Length > 28 || Ωa.Length > 29 || Ωa.Length == 29 && string.CompareOrdinal(Ωa, \"79228162514264337593543950335\") > 0) throw new OverflowException(\"the value needs more digits than a C# decimal carries exactly\"); "
                    + "var Ωr = decimal.Parse((Ωw.Length == 0 ? \"0\" : Ωw) + (Ωf.Length > 0 ? \".\" + Ωf : \"\"), " + I + "); if (Ωneg) Ωr = -Ωr; "
                    + "if (Ωk == 2 && (Ωr > 922337203685477.5807m || Ωr < -922337203685477.5808m) || Ωk == 3 && (Ωr > 214748.3647m || Ωr < -214748.3648m)) throw new OverflowException(\"the value is beyond the money type's range (SQL Server refuses it)\"); "
                    + "return Ωr; };";
                case "DecText": return "Func<string, int, int, int, decimal> ΩDecText = (Ωx, Ωp, Ωs, Ωk) => { "
                    + "var Ωm = System.Text.RegularExpressions.Regex.Match(Ωx.Trim(' '), @\"\\A([+-]?)([0-9]*)(?:\\.([0-9]*))?\\z\", System.Text.RegularExpressions.RegexOptions.CultureInvariant); "
                    + "if (!Ωm.Success || Ωm.Groups[2].Value.Length + Ωm.Groups[3].Value.Length == 0) throw new FormatException(\"'\" + Ωx + \"' isn't a number SQL Server reads as a decimal\"); "
                    + "return ΩDec(Ωm.Groups[2].Value, Ωm.Groups[3].Value, Ωm.Groups[1].Value == \"-\", Ωp, Ωs, Ωk); };";
                case "DecFloat": return "Func<double, int, int, int, decimal> ΩDecFloat = (Ωx, Ωp, Ωs, Ωk) => { "
                    + "long Ωb = BitConverter.DoubleToInt64Bits(Ωx); int Ωe = (int)((Ωb >> 52) & 0x7FF); long Ωm = Ωb & 0xFFFFFFFFFFFFFL; "
                    + "if (Ωe == 0x7FF) throw new OverflowException(\"not a finite number\"); if (Ωe == 0) Ωe = 1; else Ωm |= 1L << 52; Ωe -= 1075; "
                    + "var Ωl = new System.Collections.Generic.List<long> { Ωm % 1000000000L, Ωm / 1000000000L % 1000000000L, Ωm / 1000000000000000000L }; int Ωn = Ωe < 0 ? -Ωe : 0; "
                    + "for (int Ωi = 0; Ωi < (Ωe > 0 ? Ωe : Ωn); Ωi++) { long Ωc = 0, Ωg = Ωe > 0 ? 2 : 5; for (int Ωj = 0; Ωj < Ωl.Count; Ωj++) { long Ωv = Ωl[Ωj] * Ωg + Ωc; Ωl[Ωj] = Ωv % 1000000000L; Ωc = Ωv / 1000000000L; } while (Ωc > 0) { Ωl.Add(Ωc % 1000000000L); Ωc /= 1000000000L; } } "
                    + "var Ωsb = new System.Text.StringBuilder(); for (int Ωi = Ωl.Count - 1; Ωi >= 0; Ωi--) Ωsb.Append(Ωl[Ωi].ToString(Ωi == Ωl.Count - 1 ? \"D\" : \"D9\", " + I + ")); "
                    + "var Ωa = Ωsb.ToString().TrimStart('0'); if (Ωa.Length <= Ωn) Ωa = new string('0', Ωn - Ωa.Length + 1) + Ωa; "
                    + "return ΩDec(Ωa.Substring(0, Ωa.Length - Ωn), Ωa.Substring(Ωa.Length - Ωn), Ωb < 0, Ωp, Ωs, Ωk); };";
                default: return DateHelperSource(name);
            }
        }
        //   {P}Date(d, numericOffset, kind, n, fractionDigits)  a date/time as the SQL type holds it: kind 0 date (the date),
        //       1 datetime (1753-01-01 on, 1/300 s with a tie up, at most 3 fraction digits from text, no numeric offset,
        //       refused when rounding passes 9999-12-31), 2 smalldatetime (the minute, 29.999 s up; 1900-01-01 to
        //       2079-06-06; at most 3 fraction digits from text, no offset), 3 datetime2(n) (n places, a tie up; an offset
        //       is dropped, the written clock kept). fractionDigits is -1 for a value that isn't text.
        //   {P}DateText(text, kind, n)  the exact forms (yyyyMMdd, yyyy-MM-dd with an optional time after T or a space,
        //       an optional Z or ±hh:mm), then {P}Date. 'Z' into a datetime is accepted (measured); into smalldatetime refused.
        //   {P}DateAs(d, fromKind, kind, n)  one SQL date/time type's value into another: a datetime widened to datetime2
        //       is its exact 1/300 s value (.003 is .0033333), then {P}Date.
        string DateHelperSource(string name) {
            const string I = "System.Globalization.CultureInfo.InvariantCulture";
            switch (name) {
                case "Date": return "Func<DateTime, bool, int, int, int, DateTime> ΩDate = (Ωd, Ωo, Ωk, Ωn, Ωq) => { "
                    + "if (Ωk == 0) return Ωd.Date; "
                    + "long Ωf = Ωd.Ticks % TimeSpan.TicksPerSecond; var Ωs = new DateTime(Ωd.Ticks - Ωf); "
                    + "if (Ωk == 1 || Ωk == 2) { if (Ωo) throw new FormatException(\"a time-zone offset isn't taken by a \" + (Ωk == 1 ? \"datetime\" : \"smalldatetime\") + \" (SQL Server refuses it)\"); "
                    + "if (Ωq > 3) throw new FormatException(\"more than 3 fraction digits aren't taken by a \" + (Ωk == 1 ? \"datetime\" : \"smalldatetime\") + \" from text (SQL Server refuses it)\"); } "
                    + "if (Ωk == 1) { if (Ωd < new DateTime(1753, 1, 1)) throw new OverflowException(\"before 1753-01-01, the first date a datetime holds (SQL Server refuses it)\"); "
                    + "long Ωu = (long)Math.Round(Ωf * 300m / TimeSpan.TicksPerSecond, MidpointRounding.AwayFromZero); int Ωms = (int)Math.Round(Ωu * 10m / 3m, MidpointRounding.AwayFromZero); "
                    + "if (Ωms >= 1000) { if (Ωs >= new DateTime(9999, 12, 31, 23, 59, 59)) throw new OverflowException(\"rounds past 9999-12-31, the last date a datetime holds (SQL Server refuses it)\"); return Ωs.AddSeconds(1); } return Ωs.AddMilliseconds(Ωms); } "
                    + "if (Ωk == 2) { var Ωm = new DateTime(Ωd.Year, Ωd.Month, Ωd.Day, Ωd.Hour, Ωd.Minute, 0); var Ωr = Ωd - Ωm >= TimeSpan.FromTicks(299990000) ? Ωm.AddMinutes(1) : Ωm; "
                    + "if (Ωr < new DateTime(1900, 1, 1) || Ωr > new DateTime(2079, 6, 6, 23, 59, 0)) throw new OverflowException(\"outside what a smalldatetime holds, 1900-01-01 to 2079-06-06 (SQL Server refuses it)\"); return Ωr; } "
                    + "long Ωstep = 1; for (int Ωi = Ωn; Ωi < 7; Ωi++) Ωstep *= 10; long Ωkept = (long)Math.Round((decimal)Ωf / Ωstep, MidpointRounding.AwayFromZero) * Ωstep; "
                    + "if (Ωs.Ticks + Ωkept > DateTime.MaxValue.Ticks) throw new OverflowException(\"rounds past 9999-12-31, the last date a datetime2 holds (SQL Server refuses it)\"); return Ωs.AddTicks(Ωkept); };";
                case "DateText": return "Func<string, int, int, DateTime> ΩDateText = (Ωx, Ωk, Ωn) => { "
                    + "var Ωt = Ωx.Trim(' '); DateTimeOffset Ωv; "
                    + "if (!DateTimeOffset.TryParseExact(Ωt, " + exactDateFormsCs + ", " + I + ", System.Globalization.DateTimeStyles.None, out Ωv)) throw new FormatException(\"'\" + Ωx + \"' isn't a date in a form read the same everywhere (yyyy-MM-dd or yyyyMMdd, an optional time)\"); "
                    + "bool Ωz = Ωt.EndsWith(\"Z\", StringComparison.Ordinal), Ωo = !Ωz && System.Text.RegularExpressions.Regex.IsMatch(Ωt, @\"[+-][0-9]{2}:[0-9]{2}\\z\"); "
                    + "if (Ωz && Ωk == 2) throw new FormatException(\"a time-zone mark isn't taken by a smalldatetime here\"); "
                    + "var Ωq = System.Text.RegularExpressions.Regex.Match(Ωt, @\"[0-9]{2}:[0-9]{2}:[0-9]{2}\\.([0-9]+)\"); "
                    + "return ΩDate(Ωv.DateTime, Ωo, Ωk, Ωn, Ωq.Success ? Ωq.Groups[1].Value.Length : 0); };";
                default: throw new InvalidOperationException("No conversion helper " + name);
            }
        }
        // A date/time SQL type's helper arguments: kind (0 date, 1 datetime, 2 smalldatetime, 3 datetime2) and places; null
        // when it isn't one.
        (int kind, int n)? DateKindOf(string sqlType) {
            var sh = StoreShape(sqlType);
            if (sh == null) return null;
            switch (sh.Value.kind) {
                case "date": return (0, 0); case "datetime": return (1, 3); case "smalldatetime": return (2, 0); case "datetime2": return (3, sh.Value.s);
                default: return null;
            }
        }
        // A decimal shape's helper arguments: precision, scale, kind (1 decimal, 2 money, 3 smallmoney).
        string DecArgs((string kind, int p, int s, int len) sh) {
            return sh.p.ToString(inv) + ", " + sh.s.ToString(inv) + ", " + (sh.kind == "money" ? "2" : sh.kind == "smallmoney" ? "3" : "1");
        }
        // A float known only when the query runs, as the decimal shape holds it: its exact binary value rounded once, through
        // the conversion layer, in both dialects (formatting with "F"+scale would round a tie to even: 0.125 would become 0.12
        // where SQL Server stores 0.13).
        string DecimalOfFloat(string d, (string kind, int p, int s, int len) sh) { return Helper("DecFloat") + "(" + d + ", " + DecArgs(sh) + ")"; }
        // A value EF Core sends as an exact literal (EF.Constant): on EF6 a prelude local, which EF6 sends as a parameter
        // typed from its value (exact: a decimal keeps every place).
        string Exact(string text) { return !ef6 ? "EF.Constant(" + text + ")" : hoisting ? text : Hoist(text); }
        // Text C# can't simplify further: a name, a number, a string, true, false or a typed null.
        bool Simple(string text) {
            return System.Text.RegularExpressions.Regex.IsMatch(text, @"\A(@?[A-Za-z_][A-Za-z0-9_]*|\(?-?[0-9][0-9.]*([eE][+-]?[0-9]+)?[mMdDfFlL]?\)?|""([^""\\]|\\.)*""|true|false|null|\(\(?[A-Za-z]+\??\)null\)?|\(\((short|byte)\)-?[0-9]+\))\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        // No BAQ constant that reads the database's clock (clockConstants).
        bool ClockFree(JToken t) { return !Nodes(t).Any(o => S(o["kind"]) == "context" && S(o["name"]) == "baq" && clockConstants.Contains(S(o["constant"]) ?? "")); }
        // What EF Core translates in SQL even over values known before the query (EF.Functions: LIKE, DATEDIFF): EF6's
        // forms of these must stay in the query too.
        bool ServerOnly(JToken t) {
            foreach (var o in Nodes(t)) {
                var k = S(o["kind"]);
                if (k == "like") return true;
                if (k == "call" && (S(o["fn"]) == "datediff" || S(o["fn"]) == "datepart" && o["args"] is JArray dp && dp.Count > 0 && S(dp[0]["value"]) == "weekday")) return true;
                if (k == "cast" && (S(o["to"]?["type"]) == "int" || S(o["to"]?["type"]) == "long") && (S(o["operand"]?["type"]) == "date" || S(o["operand"]?["type"]) == "datetime")) return true;
            }
            return false;
        }
        // A value the prelude computes: no row, no clock, nothing that stays in SQL, and a function or a conversion in it
        // (a C# method EF6 may not translate). Comparisons and arithmetic of variables stay in the query: EF6 sends the
        // variables as parameters. (A date or GUID literal is a local through Literal.)
        // A predicate (a comparison, LIKE, IN, BETWEEN, IS NULL, NOT, AND, OR, EXISTS) is never computed in C#, even over
        // known values, nor is anything that holds one (a CASE): C# compares differently from SQL (SQL ignores trailing
        // spaces, so LTRIM(@p) = 'abc' with @p = 'abc ' is true there and false in C#). Its operands are hoisted on
        // their own and the predicate stays in the query.
        bool Hoistable(JObject e) {
            var k = S(e["kind"]);
            if (k == "literal" || k == "param" || k == "context") return false;
            // A simple CASE (CASE x WHEN y: x = y) and NULLIF(a, b) (a = b) compare too, implicitly.
            return LocalOnly(e) && PreludeSafe(e) && Nodes(e).Any(o => S(o["kind"]) == "call" || S(o["kind"]) == "cast");
        }
        // Whether t compares, explicitly or implicitly (a simple CASE: x = y; NULLIF(a, b): a = b).
        bool Compares(JToken t) {
            return Nodes(t).Any(o => IsPredicate(S(o["kind"])) || S(o["kind"]) == "case" && o["operand"] != null && o["operand"].Type != JTokenType.Null
                || S(o["kind"]) == "call" && S(o["fn"]) == "nullif");
        }
        // What the prelude can compute as plain C#: no BAQ constant that reads the database's clock, nothing that stays
        // in SQL. and nothing that compares (C# compares differently from SQL: trailing spaces), so every value the
        // prelude computes (a hoisted expression, a conversion of text) follows the same rule. On EF6, string functions
        // whose result follows the collation or SQL's own rules also stay in the query, where EF6 writes them as SQL's
        // (CollationBound). In a write only: a read keeps the prelude (CAST(LEFT(@Period, 4) AS int) in a WHERE is
        // worked out in C#, as EF Core does), so a read on EF6 is never refused for it.
        bool PreludeSafe(JToken t) { return ClockFree(t) && !ServerOnly(t) && !Compares(t) && !(ef6 && model["write"] != null && CollationBound(t)); }
        // String functions C# works out differently from SQL: REPLACE and CHARINDEX match case-sensitively where the
        // collation doesn't; LEN counts trailing spaces where SQL's doesn't; SUBSTRING throws where SQL gives a shorter
        // string; C#'s trims also remove tabs and line breaks, and its case follows the culture. (EF Core works these
        // out in C# itself over values known before the query: older, documented.) LEFT and RIGHT are written as SQL's
        // when they are worked out in C# (above), so they may be. In a write, a CASE, ISNULL or COALESCE that mixes
        // text (a text literal, or a parameter or value typed as text) with branches of another type is refused: SQL
        // converts the text to the result's type (its scale, its date type's offsets and rounding), which isn't carried
        // through here (CASE … '5.555' … ELSE decimal(10,2) is 5.56 in SQL). A simpler form is asked for. In a write,
        // text in an IN list or a BETWEEN against a date or time value is refused: SQL converts the text to the value's
        // type (a date drops the time), which only the equality carries through. Write the comparisons with =, or CAST
        // the text once.
        void TextBesideDateRefused(JToken operand, IEnumerable<JToken> items, string what) {
            if (model["write"] == null) return;
            TextBesideNumberRefused(new[] { operand }.Concat(items), what);
            var ot = S(operand?["type"]);
            if (ot != "date" && ot != "datetime") return;
            if (items.Any(x => S(x?["type"]) == "string"))
                throw No("R-LINQ-TYPE", "A write doesn't take " + what + " with text against a date or time: SQL converts the text to its type first, which isn't carried through here. Compare with = for each value, or CAST the text once to the type.", operand);
        }
        // In a write, text compared with a number (=, IN, BETWEEN) is refused: SQL converts the text to the number's
        // type (a decimal column's scale: '1.2345678904999…' is 1.234567890 against a decimal(20,9)), which the
        // comparison's C# doesn't carry. Write the number without quotes.
        void TextBesideNumberRefused(IEnumerable<JToken> sides, string what) {
            if (model["write"] == null) return;
            var list = sides.Where(x => x != null).ToList();
            bool text = list.Any(x => S(x["type"]) == "string"), number = list.Any(x => { var t = S(x["type"]); return t == "decimal" || t == "int" || t == "long" || t == "short" || t == "byte" || t == "double" || t == "float"; });
            if (text && number) throw No("R-LINQ-TYPE", "A write doesn't compare text with a number (" + what + "): SQL converts the text to the number's type first, which isn't carried through here. Write the number without quotes.", list[0]);
        }
        void MixedTextRefused(JObject e, IEnumerable<JToken> parts, string what) {
            if (model["write"] == null) return;
            var list = parts.Where(p => p != null && !(S(p["kind"]) == "literal" && S(p["type"]) == "null")).ToList();
            bool text = list.Any(p => S(p["type"]) == "string"), other = list.Any(p => S(p["type"]) != null && S(p["type"]) != "string");
            if (text && other) throw No("R-LINQ-TYPE", "A write doesn't take a " + what + " that mixes text with values of another type: SQL converts the text to the result's type first, which isn't carried through here. Make every branch the result's type (a number without quotes, or each text CAST once to the type).", e);
        }
        bool CollationBound(JToken t) {
            return Nodes(t).Any(o => S(o["kind"]) == "call" && (S(o["fn"]) == "replace" || S(o["fn"]) == "charindex" || S(o["fn"]) == "len"
                || S(o["fn"]) == "substring" || S(o["fn"]) == "patindex"
                || S(o["fn"]) == "ltrim" || S(o["fn"]) == "rtrim" || S(o["fn"]) == "trim" || S(o["fn"]) == "upper" || S(o["fn"]) == "lower"));
        }
        bool ContainsAggregate(JToken t) {
            var stack = new Stack<JToken>(); stack.Push(t);
            while (stack.Count > 0) {
                var x = stack.Pop();
                if (x is JArray a) { foreach (var y in a) stack.Push(y); continue; }
                var o = x as JObject; if (o == null) continue;
                if (S(o["kind"]) == "aggregate") return true;
                if (S(o["kind"]) == "subquery" || S(o["kind"]) == "exists" || S(o["kind"]) == "in" && o["query"] != null) continue;
                foreach (var p in o.Properties()) stack.Push(p.Value);
            }
            return false;
        }

        eager = true;
        // An INSERT's rows are values assigned to columns: text in them (a CASE branch, ISNULL's fallback) is read in
        // the exact forms only, as in a SET value ('01/02/26' in a VALUES CASE would otherwise read as January 2).
        exactValues = S(model["write"]?["kind"]) == "insert";
        string linq;
        try { linq = query((JObject)model["query"], 1, false); } finally { exactValues = false; }
        // The result columns: the first SELECT's member names, with each column's type.
        {
            var root = (JObject)model["query"];
            var first = Branches(root)[0];
            List<string> names;
            if (outNamesOf.TryGetValue(first, out names))
                for (int i = 0; i < names.Count; i++) {
                    var e = ((JArray)first["items"])[i]["expr"];
                    columns.Add(new JObject { ["name"] = names[i], ["type"] = S(e["type"]), ["nullable"] = Nullable(e) });
                }
        }
        var written = new JObject { ["code"] = linq, ["parameters"] = parameters, ["columns"] = columns, ["notes"] = new JArray(notes) };
        // EF6: the dialect. Its prelude (the statements the caller runs before the query) is set at the end, after every
        // write fragment, since typing a SET value can add to it.
        if (ef6) written["ef"] = "ef6";
        // A write (MODEL.md section 10). UPDATE and DELETE: the target's rows (`rows`, the entities), each SET column's
        // value (`set`), and on EF Core EF's set-based statement over them (`execute`: ExecuteUpdate / ExecuteDelete, its
        // value the row count; `code` is that statement). INSERT: the rows' query (`rows`) and the entity each row becomes
        // (`create`, a lambda over a row of it); on EF Core `code` adds them (AddRange). On EF6 there is no set-based
        // statement and no AddRange: `code` is the rows (UPDATE, DELETE) or the entities to add one by one (INSERT), and
        // every SET value is either a value EF6 translates over the row or a prelude local.
        // unfiltered (UPDATE, DELETE): true when the write has no WHERE, so it touches every row of the table (on EF6 the
        // caller loads them all).
        if (model["write"] is JObject wr) {
            var kind = S(wr["kind"]);
            var q0 = (JObject)model["query"];
            // A date or time value in a write is taken only where its SQL type is carried through: as a whole SET or
            // INSERT value, or as a direct operand of a WHERE comparison (=, <, IN, BETWEEN, IS NULL); and only as a
            // column, a literal (read by the conversion layer), text CAST to a date type, GETDATE, GETUTCDATE,
            // SYSDATETIME or SYSUTCDATETIME. Anywhere else (ISNULL, COALESCE, CASE, DATEADD, a CAST of a date,
            // arithmetic) SQL converts between date types on the way, which isn't carried through here: refused
            // (CAST(ISNULL(datetime, datetime2(3) .999) AS date) is the next day in SQL, the same day in C#).
            {
                var wholeValues = new HashSet<JObject>(Branches(q0).SelectMany(b => ((b["items"] as JArray) ?? new JArray()).OfType<JObject>().Select(it => it["expr"] as JObject)).Where(x => x != null));
                var clocks = new HashSet<string> { "getdate", "getutcdate", "sysdatetime" };
                void Walk(JToken t, bool allowed) {
                    if (t is JArray arr) { foreach (var x in arr) Walk(x, false); return; }
                    if (!(t is JObject o)) return;
                    allowed = allowed || wholeValues.Contains(o);
                    var k = S(o["kind"]); var ty = S(o["type"]);
                    if (k == "cast") { Walk(o["operand"], false); if (o["style"] != null) Walk(o["style"], false); }
                    if (k != null && (ty == "date" || ty == "datetime")) {
                        bool form = k == "column" || k == "literal" || k == "call" && clocks.Contains(S(o["fn"]) ?? "") || k == "cast" && S(o["operand"]?["type"]) == "string";
                        if (!allowed || !form)
                            throw No("R-LINQ-TYPE", "A write takes a date or time value only as a whole SET or INSERT value or in a direct comparison, and only as a column, a literal, text CAST to a date type or the clock (GETDATE, SYSDATETIME…): inside " + (allowed ? "this expression" : "an expression") + " SQL converts between date types, which isn't carried through here. Write the value directly.", o);
                    }
                    switch (k) {
                        case "cast": return;   // its operand is walked above; its "to" is a type, not a value
                        case "compare": Walk(o["left"], true); Walk(o["right"], true); return;
                        case "isNull": Walk(o["operand"], true); return;
                        case "between": Walk(o["operand"], true); Walk(o["low"], true); Walk(o["high"], true); return;
                        case "in":
                            Walk(o["operand"], true);
                            foreach (var x in (o["list"] as JArray) ?? new JArray()) Walk(x, true);
                            if (o["query"] != null) Walk(o["query"], false);
                            return;
                    }
                    foreach (var p in o.Properties()) Walk(p.Value, false);
                }
                Walk(q0, false);
            }
            var wout = new JObject { ["kind"] = kind };
            (string cs, bool nullable, string logical) ColumnType(JObject table, string col) {
                var c = ((lookup("columns", new JObject { ["schema"] = S(table["schema"]), ["table"] = S(table["name"]) }) as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault(x => ci.Equals(S(x["name"]), col));
                if (c == null) throw No("R-UNKNOWNCOLUMN", "Table " + S(table["name"]) + " has no column " + col + ".", wr);
                var logical = tpCore.logicalType(S(c["sqlType"]));
                // The column's storage, for the value assigned to it next (each SET value and INSERT column asks here first).
                store = StoreShape(S(c["sqlType"]));
                return (CsType(logical), c["nullable"] == null || B(c["nullable"]), logical);
            }
            // ---------- assignment: one rule in both dialects ----------
            // Where the value comes from decides how it may be converted:
            //   a value from the row or an expression (a column, arithmetic, a function, a union of row sources, an INSERT …
            //   SELECT): strict. Only the column's own type, or a widening that is exact for every value; anything else is
            //   refused, asking for a CAST. Transpose can't see such a value, so it never converts it on SQL's lenient rules.
            //   a value the user typed (a literal, or a bare parameter: Fetch lifts every literal into one): converted to the
            //   column's type only when the result is exact, and otherwise refused at conversion (a literal) or made to fail
            //   loudly when the query runs (a parameter). Never rounded, wrapped or given a default.
            // The forms a date's text may take: read the same under every language, unlike SQL's own (whose reading of
            // 2026-11-20 into a datetime depends on DATEFORMAT, and of 11/21/2026 on the language).
            var integral = new[] { "byte", "short", "int", "long" };
            var dateForms = exactDateForms;
            var dateFormsCs = exactDateFormsCs;
            const string invCs = "System.Globalization.CultureInfo.InvariantCulture";
            // A time-zone mark (Z, +05:00) keeps the text's own clock time, as SQL does for date and datetime2:
            // DateTimeOffset's DateTime, never moved to this machine's zone (ExactDate, above).
            // A loud failure as an expression (an expression tree can't throw): parsing the message as the type fails with
            // a FormatException that, on .NET 8 (Epicor 12.2), quotes the message.
            string Loud(string cs, string messageCs) {
                switch (cs) {
                    case "DateTime": return "DateTime.ParseExact(" + messageCs + ", \"yyyyMMdd\", " + invCs + ")";
                    case "Guid": return "Guid.ParseExact(" + messageCs + ", \"D\")";
                    case "bool": return "bool.Parse(" + messageCs + ")";
                    default: return cs + ".Parse(" + messageCs + ", " + invCs + ")";
                }
            }
            // A value the user typed as text, known only when the query runs (a text parameter, or text rows of an INSERT …
            // VALUES), converted exactly to the column's type: dates in the forms above; whole numbers, decimals and floats
            // in invariant digits (a decimal point only for decimals and floats; no NaN or Infinity); a bit as true, false
            // or digits (not 0 is true); a GUID with hyphens or in braces. Surrounding spaces are ignored. Text that isn't
            // such a value fails, empty text included: no default (not 0, false or 1900-01-01). NULL stays NULL where the
            // column takes it. Null when there is no exact conversion.
            string KnownText(string text, string to, bool fromNullable, bool targetNullable) {
                var t = text + ".Trim()"; string parsed;
                switch (to) {
                    case "date": case "datetime": {
                        // Through the conversion layer, as the column's SQL type holds it: its range, rounding,
                        // fraction digits and offsets. Refused when the column's type isn't known.
                        var dk = store == null ? null : DateKindOf(store.Value.kind == "datetime2" ? "datetime2(" + store.Value.s.ToString(inv) + ")" : store.Value.kind);
                        if (dk == null) throw No("R-LINQ-TYPE", "The storage type of this date column isn't known, so text can't be converted to it exactly; CAST it in SQL.", null);
                        parsed = Helper("DateText") + "(" + text + ", " + dk.Value.kind.ToString(inv) + ", " + dk.Value.n.ToString(inv) + ")";
                        break;
                    }
                    case "int": case "long": case "short": case "byte": parsed = CsType(to) + ".Parse(" + t + ", System.Globalization.NumberStyles.AllowLeadingSign, " + invCs + ")"; break;
                    case "decimal": {
                        // Through the conversion layer: the text's own digits rounded once to the column's type, never
                        // through decimal.Parse, which rounds past 28 digits.
                        var ds = DecimalStore(null);
                        if (ds == null) throw No("R-LINQ-TYPE", "The precision and scale of this decimal column aren't known, so text can't be converted to it exactly; CAST it in SQL.", null);
                        parsed = Helper("DecText") + "(" + text + ", " + DecArgs(ds.Value) + ")";
                        break;
                    }
                    case "double": case "float": {
                        // NaN and Infinity aren't values SQL holds: text that names them fails.
                        var d = "double.Parse(" + t + ".ToLowerInvariant().Contains(\"n\") ? \"not a number\" : " + t + ", System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowExponent, " + invCs + ")";
                        parsed = to == "double" ? d : FiniteReal(d); break;
                    }
                    case "bool": parsed = "(char.IsDigit(" + t + "[" + t + ".Length - 1]) ? long.Parse(" + t + ", System.Globalization.NumberStyles.AllowLeadingSign, " + invCs + ") != 0 : bool.Parse(" + t + "))"; break;
                    case "guid": parsed = "(" + t + ".StartsWith(\"{\") ? Guid.ParseExact(" + t + ", \"B\") : Guid.ParseExact(" + t + ", \"D\"))"; break;
                    default: return null;
                }
                return fromNullable && targetNullable ? "(" + text + " == null ? (" + CsType(to) + "?)null : " + parsed + ")" : parsed;
            }
            // A double as a real, nearest as SQL rounds it; one beyond a real's range fails instead of becoming Infinity.
            string FiniteReal(string d) { return "(float.IsInfinity((float)(" + d + ")) ? " + Loud("float", "\"too large for a real\"") + " : (float)(" + d + "))"; }
            // A typed number known only when the query runs (a number parameter, or number rows of an INSERT … VALUES) into a
            // number column it doesn't widen to: exact, or a loud failure. v is a non-nullable value's C#.
            //   into a whole number: only an integral value, in range (checked)
            //   into a decimal: a float's value exactly (its shortest round-trip digits); one a decimal can't hold fails
            //   into a float: nearest, as SQL rounds; into a real: nearest, failing beyond its range
            string KnownNumberOf(string v, string from, string to) {
                var cs = CsType(to);
                bool fromFloat = from == "double" || from == "float";
                if (Array.IndexOf(integral, to) >= 0) {
                    if (Array.IndexOf(integral, from) >= 0) return "checked((" + cs + ")" + v + ")";
                    var whole = fromFloat ? "Math.Truncate(" + v + ") == " + v : "decimal.Truncate(" + v + ") == " + v;
                    var shown = fromFloat ? v + ".ToString(\"R\", " + invCs + ")" : v + ".ToString(" + invCs + ")";
                    return "(" + whole + " ? checked((" + cs + ")" + v + ") : " + Loud(cs, shown + " + \" is not a whole number\"") + ")";
                }
                if (to == "decimal") {
                    if (!fromFloat) return "((decimal)" + v + ")";
                    // The float's exact value, rounded once to the column's type through the conversion layer; refused
                    // when that type isn't known (no silent scale-28 fallback).
                    var ds = DecimalStore(null);
                    if (ds == null) throw No("R-LINQ-TYPE", "The precision and scale of this decimal column aren't known, so a float can't be converted to it exactly; CAST it in SQL.", null);
                    return DecimalOfFloat("(double)" + v, ds.Value);
                }
                if (to == "double") return "((double)" + v + ")";
                if (to == "float") return FiniteReal("(double)" + v);
                return null;
            }
            string ClrName(JObject table, string entity) { return (string.Equals(S(table["schema"]), "Ice", StringComparison.OrdinalIgnoreCase) ? "Ice.Tables." : "Erp.Tables.") + entity; }
            // ---------- a value assigned to a column (SET, INSERT's rows), as SQL Server assigns it ----------
            // Text a cast can be put in front of as it is: a simple term, a member access, or one parenthesized whole.
            string Term(string t) {
                if (Simple(t) || System.Text.RegularExpressions.Regex.IsMatch(t, @"\A@?[A-Za-z_][A-Za-z0-9_]*(\.@?[A-Za-z_][A-Za-z0-9_]*)+\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return t;
                if (t.StartsWith("(", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal)) {
                    int depth = 0; bool inString = false, whole = true;
                    for (int i = 0; i < t.Length; i++) {
                        var c = t[i];
                        if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; continue; }
                        if (c == '"') { inString = true; continue; }
                        if (c == '(') depth++;
                        else if (c == ')') { depth--; if (depth == 0 && i < t.Length - 1) { whole = false; break; } }
                    }
                    if (whole) return t;
                }
                return "(" + t + ")";
            }
            bool Num(string t) { return t == "byte" || t == "short" || t == "int" || t == "long" || t == "decimal" || t == "double" || t == "float"; }
            string DateKind(string t) { return t == "date" || t == "datetime" ? "date" : t; }
            // Whether every value of `from` is a value of `to`, exactly: a wider whole number, any whole number as a decimal,
            // a whole number of up to 32 bits as a float (53 bits of mantissa) and of up to 16 as a real (24), a real as a
            // float. Not a bigint as a float, nor an int as a real: those round.
            bool Widens(string from, string to) {
                int fi = Array.IndexOf(integral, from), ti = Array.IndexOf(integral, to);
                if (fi >= 0 && ti >= 0) return fi <= ti;
                if (fi >= 0) return to == "decimal" || to == "double" && fi <= 2 || to == "float" && fi <= 1;
                return from == to || from == "float" && to == "double";
            }
            // text: C# for the value; from: its logical type; known: the value is one the user typed (a bare parameter, or
            // an INSERT's literal rows), converted exactly or failing loudly; otherwise it comes from the row or an
            // expression, and only the column's type or an exact widening is assigned (the rule above). Returns C# of the
            // column's type, or refuses.
            // csOf: the C# type the text has, when the writer knows it (TypeOf); null when it doesn't (an INSERT's row member).
            // The value is cast to the column's C# type whenever the two may differ: free for a widening, and it makes a
            // nullable (int?) CASE fit a decimal or a NOT NULL column (a NULL row then fails, as SQL's assignment does).
            Exception Strict(string from, string to, JToken at) {
                return No("R-LINQ-TYPE", "A " + from + " value from the row or an expression isn't assigned to a " + to + " column without an exact conversion; CAST it to the column's type in SQL.", at);
            }
            string Assign(string text, string from, bool fromNullable, (string cs, bool nullable, string logical) ct, bool known, JToken at, string csOf = null) {
                var to = ct.logical;
                if (ct.cs == null) throw No("R-LINQ-TYPE", "LINQ can't write a " + to + " column.", at);
                var wanted = ct.cs + (ct.nullable && IsValueType(to) ? "?" : "");
                if (from == null) throw No("R-LINQ-TYPE", "The type of the value assigned to this " + to + " column isn't known; CAST it to the column's type.", at);
                if (from == "null") {
                    if (!ct.nullable) throw No("R-LINQ-TYPE", "NULL can't go into a column that can't hold NULL.", at);
                    return "(" + wanted + ")null";
                }
                string Cast(string t) { return csOf == wanted ? t : "(" + wanted + ")" + Term(t); }
                // A non-nullable value's C#, and the result typed for the column: NULL stays NULL where the column takes it.
                string OverValue(Func<string, string> convert) {
                    var t = Term(text);
                    if (!fromNullable) return convert(t);
                    var v = convert(t + ".Value");
                    return ct.nullable ? "(" + t + " == null ? (" + ct.cs + "?)null : (" + ct.cs + "?)" + v + ")" : v;
                }
                // The same type; a date into a datetime. A datetime into a date drops its time: exact only for a value typed
                // as a date (a typed literal's text is parsed to its own value).
                // Text the user typed into a text column of a known length: longer than the column (trailing spaces aside,
                // which SQL drops) fails, as SQL's assignment refuses it, instead of reaching the database (a literal is
                // refused at conversion, ConstAssign).
                if (known && !literalsChecked && from == "string" && to == "string" && store != null && store.Value.kind == "text") {
                    var n = store.Value.len.ToString(inv);
                    return Helper("Text") + "(" + text + ", " + n + ")";
                }
                if (DateKind(from) == DateKind(to)) {
                    if (from == "datetime" && to == "date" && !known) throw Strict(from, to, at);
                    // A float the user typed as a parameter can hold NaN or Infinity, which SQL refuses: they fail here too.
                    if (known && (from == "double" || from == "float") && (to == "double" || to == "float")) return to == "float" && from == "double" ? OverValue(v => FiniteReal(v)) : OverValue(v => "(double.IsNaN((double)" + v + ") || double.IsInfinity((double)" + v + ") ? " + Loud(ct.cs, "\"not a number SQL holds\"") + " : " + v + ")");
                    return IsValueType(to) ? Cast(text) : text;
                }
                if (Num(from) && Num(to)) {
                    if (Widens(from, to)) return Cast(text);
                    if (!known) throw Strict(from, to, at);
                    return OverValue(v => KnownNumberOf(v, from, to));
                }
                // A bit takes a whole number or a decimal as SQL does: 0 is false, any other is true. Not a float from the
                // row (NaN is true in C#); a float the user typed is a number.
                if (to == "bool" && (Array.IndexOf(integral, from) >= 0 || from == "decimal" || known && (from == "double" || from == "float"))) {
                    var t = "(" + text + ")";
                    // A float the user typed can be NaN or Infinity, which SQL doesn't hold: it fails (C# would make it true).
                    bool real = from == "double" || from == "float";
                    string Bit(string x) { return real ? "(double.IsNaN((double)" + x + ") || double.IsInfinity((double)" + x + ") ? " + Loud("bool", "\"not a number SQL holds\"") + " : " + x + " != 0)" : "(" + x + " != 0)"; }
                    var v = fromNullable ? "(" + t + " == null ? (bool?)null : " + Bit(t + ".Value") + ")" : Bit(t);
                    return fromNullable && !ct.nullable ? "(bool)" + v : v;
                }
                // A number takes a bit as SQL does: 1 or 0.
                if (from == "bool" && Num(to)) {
                    var t = "(" + text + ")";
                    var v = fromNullable ? "(" + t + " == null ? (" + ct.cs + "?)null : " + t + " == true ? (" + ct.cs + ")1 : (" + ct.cs + ")0)" : "(" + t + " ? (" + ct.cs + ")1 : (" + ct.cs + ")0)";
                    return fromNullable && !ct.nullable ? "(" + ct.cs + ")" + v : v;
                }
                if (known) {
                    // Text the user typed, into a date, a number, a bit or a GUID: exact, or it fails.
                    // Typed as the column (DateTime? for a nullable date): EF Core's SetProperty infers one type from both sides.
                    if (from == "string") { var parsed = KnownText(text, to, fromNullable, ct.nullable); if (parsed != null) return IsValueType(to) ? "(" + wanted + ")" + Term(parsed) : parsed; }
                    // A whole number or a decimal the user typed, into a text column: its invariant digits (a decimal keeps its
                    // places, as SQL writes it). NULL stays NULL. Not a float or a bit: SQL's text for those isn't C#'s.
                    if (to == "string" && (Array.IndexOf(integral, from) >= 0 || from == "decimal"))
                        return fromNullable ? "(" + text + " == null ? (string)null : Convert.ToString(" + text + ", " + invCs + "))" : "Convert.ToString(" + text + ", " + invCs + ")";
                }
                if (known) throw No("R-LINQ-TYPE", "A " + from + " typed into a " + to + " column has no exact conversion; CAST it to the column's type in SQL.", at);
                throw Strict(from, to, at);
            }
            // A number literal, with any sign in front of it (-5, -(5)): its text without the sign, and whether it is negative.
            // Null when the node isn't one.
            (string text, bool negative)? SignedNumber(JToken n) {
                bool negative = false;
                while (S(n?["kind"]) == "unary" && (S(n["op"]) == "neg" || S(n["op"]) == "plus")) { if (S(n["op"]) == "neg") negative = !negative; n = n["operand"]; }
                if (S(n?["kind"]) != "literal" || !Num(S(n["type"]))) return null;
                return (S(n["value"]) ?? "", negative);
            }
            // A literal the user typed (a number with any sign in front, text, a bit, NULL), or a bare parameter: the values
            // converted on the "typed" side of the rule.
            bool Constant(JToken e) { return SignedNumber(e) != null || S(e?["kind"]) == "literal"; }
            bool Typed(JToken e) { return Constant(e) || S(e?["kind"]) == "param"; }
            // A literal the user typed, converted to the column's type at conversion time, exactly, or refused:
            //   a number: into a bit, 0 is false and any other value true; into a whole-number column only an integral value
            //   in range (1.5 is refused, not truncated); into a decimal a decimal or whole literal as written, and a float
            //   literal only when its value is exactly a decimal's (9007199254740993e0 is the float 9007199254740992); into a
            //   float or real the nearest value, as SQL rounds, refused beyond its range; into text a whole number's or a
            //   decimal's invariant digits (not a float's: SQL's text for it isn't C#'s).
            //   text: into a date only in the forms read the same everywhere (dateForms); into a number only digits, with a
            //   point for decimals and floats; into a bit true, false or digits; into a GUID with hyphens or in braces. Empty
            //   text is refused (no 0, false or 1900-01-01).
            // hoist: false to check only (an INSERT's literal rows): no prelude local is made.
            string ConstAssign(JToken e, (string cs, bool nullable, string logical) ct, bool hoist = true) {
                var to = ct.logical;
                if (ct.cs == null) throw No("R-LINQ-TYPE", "LINQ can't write a " + to + " column.", e);
                string Made(string t) { return hoist && Six() && t.StartsWith("new ", StringComparison.Ordinal) ? Hoist(t) : t; }
                string Whole(decimal w, JToken at) {
                    decimal min = to == "byte" ? 0 : to == "short" ? short.MinValue : to == "int" ? int.MinValue : long.MinValue;
                    decimal max = to == "byte" ? 255 : to == "short" ? short.MaxValue : to == "int" ? int.MaxValue : long.MaxValue;
                    if (w < min || w > max) throw No("R-LINQ-TYPE", w.ToString(inv) + " doesn't fit a " + to + " column (SQL Server refuses it as an overflow).", at);
                    var digits = (w == 0 ? 0m : decimal.Truncate(w)).ToString(inv);   // 2.0 is written 2 (scale 0): a C# int
                    return to == "long" ? digits + "L" : to == "int" ? digits : "((" + ct.cs + ")" + digits + ")";
                }
                string Real(double v, JToken at) {
                    if (v == 0) return to == "float" ? "0f" : "0d";
                    if (to == "float") {
                        var f = (float)v;
                        if (float.IsInfinity(f)) throw No("R-LINQ-TYPE", v.ToString("R", inv) + " is too large for a real column (SQL Server refuses it as an overflow).", at);
                        if (f == 0) throw No("R-LINQ-TYPE", v.ToString("R", inv) + " is too small for a real column; write 0 if that is meant.", at);
                        return "(" + f.ToString("R", inv) + "f)";
                    }
                    return "(" + v.ToString("R", inv) + "d)";
                }
                var sn = SignedNumber(e);
                if (sn != null) {
                    var text = sn.Value.text; bool negative = sn.Value.negative;
                    var node = e; while (S(node["kind"]) == "unary") node = node["operand"];
                    var lt = S(node["type"]);
                    bool floating = lt == "double" || lt == "float" || text.IndexOfAny(new[] { 'e', 'E' }) >= 0;
                    decimal dm = 0m; double dv = 0d;
                    if (floating) {
                        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, inv, out dv) || double.IsInfinity(dv)) throw No("R-LINQ-TYPE", "'" + text + "' is beyond the range of a float.", e);
                        if (negative) dv = -dv;
                    }
                    else {
                        if (!decimal.TryParse(text, System.Globalization.NumberStyles.AllowDecimalPoint, inv, out dm)) throw No("R-LINQ-TYPE", "'" + text + "' is beyond the range of a decimal.", e);
                        if (negative) dm = -dm;
                        dv = (double)dm;
                    }
                    // A float's value as a decimal: its exact binary value, as SQL converts it (ExactDigits); null beyond a
                    // decimal's range, or when it isn't a whole number's exactly (only whole numbers ask for it).
                    decimal? FloatAsDecimal() {
                        (string whole, string frac) xd;
                        try { xd = ExactDigits(Math.Abs(dv)); } catch (OverflowException) { return null; }
                        if (xd.whole.Length > 28) return null;
                        decimal m = decimal.Parse((xd.whole.Length == 0 ? "0" : xd.whole) + (xd.frac.Length > 0 ? "." + xd.frac.Substring(0, Math.Min(xd.frac.Length, 28 - Math.Max(xd.whole.Length, 1))) : ""), inv);
                        if (xd.frac.Length > 0 && decimal.Truncate(m) == m) m += 0.1m;   // a fraction past 28 digits is still a fraction
                        return dv < 0 ? -m : m;
                    }
                    if (to == "bool") return (floating ? dv != 0 : dm != 0) ? "true" : "false";
                    if (Array.IndexOf(integral, to) >= 0) {
                        decimal? w = floating ? FloatAsDecimal() : dm;
                        if (w == null) throw No("R-LINQ-TYPE", (negative ? "-" : "") + text + " doesn't fit a " + to + " column (SQL Server refuses it as an overflow).", e);
                        if (decimal.Truncate(w.Value) != w.Value) throw No("R-LINQ-TYPE", (negative ? "-" : "") + text + " isn't a whole number, and a " + to + " column takes only whole numbers; write the whole number, or CAST it if rounding or truncating is meant.", e);
                        return Whole(w.Value, e);
                    }
                    if (to == "decimal") {
                        // The literal's exact value (a decimal's digits as written; a float's exact binary value),
                        // rounded once to the column's scale and checked against its whole digits, as SQL assigns it.
                        // Without the column's shape, a decimal as written and a float to 28 digits.
                        string whole, frac; bool neg;
                        if (!floating) { var dd = DecimalDigits(text); whole = dd.Value.whole; frac = dd.Value.frac; neg = negative != dd.Value.negative; }
                        else {
                            try { var xd = ExactDigits(Math.Abs(dv)); whole = xd.whole; frac = xd.frac; }
                            catch (OverflowException) { throw No("R-LINQ-TYPE", "The float " + (negative ? "-" : "") + text + " isn't a number SQL holds.", e); }
                            neg = dv < 0 || negative && dv == 0;
                        }
                        // The value reaches the column through the conversion layer as the user wrote it (DecText of
                        // the literal's own text; DecFloat of a float literal, which C# reads to the same double),
                        // never as a C# decimal literal. The checks below refuse now what the helper would refuse when
                        // it runs. A column whose precision and scale aren't known: refused.
                        var decStore = DecimalStore(e);
                        if (decStore == null) throw No("R-LINQ-TYPE", "The precision and scale of this decimal column aren't known, so " + (negative ? "-" : "") + text + " can't be converted to it exactly; CAST it in SQL.", e);
                        var rounded = RoundDigits(whole, frac, decStore.Value.s);
                        DecimalCs(rounded.whole, rounded.frac, neg, decStore, (negative ? "-" : "") + text, e);
                        if (floating) return DecimalOfFloat("(" + dv.ToString("R", inv) + "d)", decStore.Value);
                        return Helper("DecText") + "(" + Str((neg ? "-" : "") + (whole.Length == 0 ? "0" : whole) + (frac.Length > 0 ? "." + frac : "")) + ", " + DecArgs(decStore.Value) + ")";
                    }
                    if (to == "double" || to == "float") return Real(dv, e);
                    if (to == "string") {
                        if (floating) throw No("R-LINQ-TYPE", "A float typed into a text column has no exact text (SQL's differs from C#'s); write the text in quotes, or CONVERT it.", e);
                        return Str(dm.ToString(inv));
                    }
                    throw No("R-LINQ-TYPE", "A number typed into a " + to + " column has no exact conversion; CAST it to the column's type in SQL.", e);
                }
                var type = S(e["type"]); var value = S(e["value"]);
                switch (type) {
                    case "null": return Assign("null", "null", true, ct, true, e);
                    case "bool":
                        if (to == "bool") return B(e["value"]) ? "true" : "false";
                        if (to == "decimal") {
                            var bitStore = DecimalStore(e);
                            if (bitStore == null) throw No("R-LINQ-TYPE", "The precision and scale of this decimal column aren't known; CAST the bit in SQL.", e);
                            return Helper("DecText") + "(" + Str(B(e["value"]) ? "1" : "0") + ", " + DecArgs(bitStore.Value) + ")";
                        }
                        if (Num(to)) return Array.IndexOf(integral, to) >= 0 ? Whole(B(e["value"]) ? 1m : 0m, e) : Real(B(e["value"]) ? 1 : 0, e);
                        break;
                    case "date": case "datetime": {
                        if (DateKind(type) != DateKind(to)) break;
                        // The literal as its own type holds it (a folded CAST's), then as the column holds it (SQL's
                        // assignment converts again: datetime's 1/300 s, smalldatetime's minute, datetime2's places).
                        DateTime d;
                        if (store == null || !ExactDate(value, out d)) return Made(Literal((JObject)e, null));
                        var castType = S(e["sqlType"]);
                        var shown = castType != null ? "CAST('" + value + "' AS " + castType + ")" : "'" + value + "'";
                        var own = castType != null ? SqlDateAs(d, value, castType, shown, e) ?? d : type == "date" ? d.Date : d;
                        return Made(DateText(StoreDate(own, castType == null ? value : null, shown, e) ?? own));
                    }
                    case "guid":
                        if (DateKind(type) == DateKind(to)) return Made(Literal((JObject)e, null));
                        break;
                    case "string": {
                        var t = (value ?? "").Trim();
                        string Bad(string what) { return "The text '" + value + "' isn't " + what + "; a " + to + " column takes it only exactly."; }
                        switch (to) {
                            case "string":
                                // Text longer than its column fails in SQL's assignment (trailing spaces aside): refused.
                                if (store != null && store.Value.kind == "text" && (value ?? "").TrimEnd(' ').Length > store.Value.len)
                                    throw No("R-LINQ-TYPE", "The text '" + value + "' is longer than the column's " + store.Value.len.ToString(inv) + " characters (SQL Server refuses it).", e);
                                return Str(value);
                            case "date": case "datetime": {
                                DateTime d;
                                if (!ExactDate(t, out d)) throw No("R-LINQ-TYPE", "The text '" + value + "' isn't a date in a form read the same everywhere; write it as yyyy-MM-dd, yyyyMMdd or yyyy-MM-ddTHH:mm:ss.", e);
                                // As the column holds it (SqlDateAs): a date column drops the time, a datetime rounds to
                                // 1/300 s and refuses an offset or a date before 1753, and so on.
                                return Made(DateText(StoreDate(d, t, "'" + value + "'", e) ?? d));
                            }
                            case "byte": case "short": case "int": case "long": {
                                decimal w;
                                if (!System.Text.RegularExpressions.Regex.IsMatch(t, @"\A[+-]?[0-9]+\z") || !decimal.TryParse(t, System.Globalization.NumberStyles.AllowLeadingSign, inv, out w)) throw No("R-LINQ-TYPE", Bad("a whole number"), e);
                                return Whole(w, e);
                            }
                            case "decimal": {
                                // The text's own digits, rounded once to the column's scale (not through a C# decimal
                                // first, which would round past 28 digits).
                                var dd = DecimalDigits(t);
                                if (!System.Text.RegularExpressions.Regex.IsMatch(t, @"\A[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)\z") || dd == null) throw No("R-LINQ-TYPE", Bad("a decimal number"), e);
                                // Checked now, and converted through the conversion layer from the text as written.
                                var decStore = DecimalStore(e);
                                if (decStore == null) throw No("R-LINQ-TYPE", "The precision and scale of this decimal column aren't known, so '" + value + "' can't be converted to it exactly; CAST it in SQL.", e);
                                var rounded = RoundDigits(dd.Value.whole, dd.Value.frac, decStore.Value.s);
                                DecimalCs(rounded.whole, rounded.frac, dd.Value.negative, decStore, "'" + value + "'", e);
                                return Helper("DecText") + "(" + Str(t) + ", " + DecArgs(decStore.Value) + ")";
                            }
                            case "double": case "float": {
                                double v;
                                if (!System.Text.RegularExpressions.Regex.IsMatch(t, @"\A[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?\z") || !double.TryParse(t, System.Globalization.NumberStyles.Float, inv, out v) || double.IsInfinity(v)) throw No("R-LINQ-TYPE", Bad("a number a float holds"), e);
                                return Real(v, e);
                            }
                            case "bool": {
                                if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase)) return "true";
                                if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase)) return "false";
                                decimal w;
                                if (System.Text.RegularExpressions.Regex.IsMatch(t, @"\A[+-]?[0-9]+\z") && decimal.TryParse(t, System.Globalization.NumberStyles.AllowLeadingSign, inv, out w)) return w != 0 ? "true" : "false";
                                throw No("R-LINQ-TYPE", Bad("true, false or a whole number"), e);
                            }
                            case "guid": {
                                Guid g;
                                if (!Guid.TryParseExact(t, "D", out g) && !Guid.TryParseExact(t, "B", out g)) throw No("R-LINQ-TYPE", Bad("a GUID (with hyphens, or in braces)"), e);
                                return Made("new Guid(\"" + g.ToString("D") + "\")");
                            }
                        }
                        break;
                    }
                }
                throw No("R-LINQ-TYPE", "A " + (type ?? "value") + " typed into a " + to + " column has no exact conversion; CAST it to the column's type in SQL.", e);
            }
            // A value's logical type: the model's, or for a parameter the type the writer gave it (NodeType).
            string TypeOfValue(JToken e) { return NodeType(e); }
            // Arithmetic or a minus of values known before the query (parameters): C# works it out (EF's own evaluation of a
            // parameter-only expression, an INSERT's rows), without SQL's overflow check unless it is computed under
            // checked(...) as a whole. Literal-only arithmetic is the compiler's, which refuses an overflow itself.
            var arithmetic = new HashSet<string> { "add", "sub", "mul", "div", "mod" };
            bool KnownArithmetic(JToken t) {
                return Nodes(t).Any(o => (S(o["kind"]) == "binary" && arithmetic.Contains(S(o["op"]) ?? "") && S(o["type"]) != "string"
                    || S(o["kind"]) == "unary" && S(o["op"]) == "neg" && S(o["operand"]?["kind"]) != "literal") && VariablesOnly(o));
            }
            // A SET value: the literal typed, or the expression assigned. On EF6, a value known before the query (no row, no
            // clock, nothing that stays in SQL, nothing that compares) is worked out in C# in the prelude, where any
            // conversion is plain C#, and the value is that local: EF6 sends it as a parameter.
            // Whether C# for a value can overflow: arithmetic, a minus (of a value, not a negative literal), or a cast to a
            // whole number or a float, outside string literals.
            bool Overflows(string t) {
                var bare = System.Text.RegularExpressions.Regex.Replace(t, @"""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)+'", "\"\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                return System.Text.RegularExpressions.Regex.IsMatch(bare, @"[+*/%]|-(?![0-9])|\(\s*(int|long|short|byte|double|float)\??\s*\)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            }
            // A SET value, by the rule: a literal converted exactly now (ConstAssign); a bare parameter converted exactly when
            // the query runs, or failing (Assign, known); anything else only as the column's type or an exact widening.
            // A value known before the query is computed under checked(...) as a whole, so arithmetic, a minus and
            // conversions inside it fail on overflow as SQL's do instead of wrapping (on EF6 in the prelude; on EF Core, EF
            // works out such a value in C# itself). Arithmetic of parameters inside a value from the row can't be: refused.
            string SetValue(JToken e, (string cs, bool nullable, string logical) ct, Func<JToken, string> rowExpr) {
                TemporalAssignment(e);
                var lt = TypeOfValue(e); bool constant = Constant(e), param = S(e["kind"]) == "param";
                bool local = LocalOnly(e) && PreludeSafe(e);
                if (!constant && !param && !local && KnownArithmetic(e))
                    throw No("R-LINQ-TYPE", "This value computes with parameters inside a value from the row, which C# would work out without SQL's overflow check; compute the parameters' part in a SET of its own, or pass it as one parameter.", e);
                string Compute() {
                    if (constant) return ConstAssign(e, ct);
                    string text; var wasExact = exactValues; exactValues = true;
                    try { text = rowExpr(e); } finally { exactValues = wasExact; }
                    var assigned = Assign(text, lt, Nullable(e), ct, param, e, TypeOf(e, false));
                    // The source value decides (its arithmetic, minus and casts); Assign checks its own conversions.
                    // A value that is one checked(...) already (a narrowing CAST) needs no second.
                    bool checkedWhole = text.StartsWith("checked(", StringComparison.Ordinal) && Term(text.Substring(7)) == text.Substring(7) && text[7] == '(';
                    return local && !param && Overflows(text) && !checkedWhole && !assigned.StartsWith("checked(", StringComparison.Ordinal) ? "checked(" + assigned + ")" : assigned;
                }
                if (!ef6 || !local) return Compute();
                string value; hoisting = true;
                try { value = Compute(); } finally { hoisting = false; }
                return Simple(value) ? value : Hoist(value);
            }
            // A date-and-time value assigned to a datetime, smalldatetime or datetime2 column must already be that SQL
            // type: SQL converts between them on assignment (a datetime's .003 is .0033333 in a datetime2(7)), and C#
            // holds them all as one DateTime, so the conversion would be lost. Refused when the value's SQL type
            // differs from the column's or isn't known, as the explicit CAST is. Text, NULL and a date (midnight) are
            // converted exactly elsewhere and pass; so does a date column, which drops the time. A lifted number's own
            // text (liftLiterals keeps each literal's value with its parameter), or null.
            string LiftedNumber(string name) {
                var p = ((model["parameters"] as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault(x => B(x["lifted"]) && ci.Equals(S(x["name"]), name ?? ""));
                return p != null && Num(S(p["type"])) ? S(p["value"]) : null;
            }
            string SqlTemporal(JToken n) {
                var st = S(n?["sqlType"]) ?? (S(n?["kind"]) == "cast" ? S(n["to"]?["sqlType"]) : null);
                if (st == null && S(n?["kind"]) == "call") {
                    var fn = S(n["fn"]);
                    // (SYSUTCDATETIME reads as getutcdate with sqlType datetime2(7), taken above.)
                    if (fn == "getdate" || fn == "getutcdate" || fn == "current_timestamp") st = "datetime";
                    else if (fn == "sysdatetime" || fn == "sysutcdatetime") st = "datetime2(7)";
                }
                if (st == null) return null;
                st = System.Text.RegularExpressions.Regex.Replace(st, @"\s+", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant).ToLowerInvariant();
                return st == "datetime2" ? "datetime2(7)" : st;
            }
            void TemporalAssignment(JToken n) {
                if (store == null) return;
                var sk = store.Value.kind;
                if (sk != "datetime" && sk != "smalldatetime" && sk != "datetime2") return;
                if (NodeType(n) != "datetime") return;
                var target = sk == "datetime2" ? "datetime2(" + store.Value.s.ToString(inv) + ")" : sk;
                var source = SqlTemporal(n);
                if (source == target) return;
                throw No("R-LINQ-TYPE", "A write doesn't assign a " + (source ?? "date and time of unknown SQL type") + " to a " + target + " column: SQL converts between them (their rounding and precision differ), which isn't carried through here. Assign a value of the column's own type, or text.", n);
            }
            bool Identity(string col, string prop) { return new[] { col, (prop ?? "").TrimStart('@') }.Any(n => ci.Equals(n, "SysRowID") || ci.Equals(n, "SysRevID")); }
            if (kind == "update" || kind == "delete") {
                var src = q0["from"] as JObject;
                if (S(src?["kind"]) != "table") throw No("R-WRITE-SHAPE", "An UPDATE or DELETE writes one table.", wr);
                var alias = S(src["alias"]) ?? S(src["name"]);
                var ent = Entity(src);
                string Prop(string col) { string p; if (!ent.props.TryGetValue(col, out p)) throw No("R-LINQ-NOPROPERTY", "Column " + col + " has no EF property.", wr); return Ident(p); }
                var wctx = Plain(new Dictionary<string, string>(ci) { [alias] = alias });
                var whereText = q0["where"] != null ? expr(q0["where"], wctx, 1) : null;
                var rows = "(from " + alias + " in " + db + "." + ent.entity + (whereText != null ? " where " + whereText : "") + " select " + alias + ")";
                string execute;
                if (kind == "update") {
                    var items = (JArray)q0["items"]; var cols = (JArray)wr["set"];
                    var parts = new List<string>(); var set = new JArray();
                    for (int i = 0; i < cols.Count; i++) {
                        var col = (string)cols[i]; var e = items[i]["expr"];
                        // EF6: the caller assigns each value to the entity's property, and the Epicor EF6 entities have no public
                        // setter for SysRowID or SysRevID (compiled against 12.1's and 11.3's assemblies: CS0272). Both are
                        // the row's identity and version, which a write shouldn't change anyway. By the property too: a UD table's
                        // ForeignSysRowID maps to SysRowID.
                        if (ef6 && Identity(col, Prop(col))) throw No("R-LINQ-EF6", "The Entity Framework 6 entities don't let " + col + " be set: it is the row's identity or version.", wr);
                        var ct = ColumnType(src, col);
                        var value = SetValue(e, ct, x => expr(x, wctx, 1));
                        parts.Add(".SetProperty(" + alias + " => " + alias + "." + Prop(col) + ", " + alias + " => " + value + ")");
                        set.Add(new JObject { ["column"] = col, ["property"] = Prop(col), ["value"] = value });   // value: C# over the alias
                    }
                    execute = rows + ".ExecuteUpdate(s => s" + string.Join("", parts) + ")";
                    wout["set"] = set;
                }
                else execute = rows + ".ExecuteDelete()";
                // EF6: no set-based statement; code is the rows, and the caller changes or removes each one.
                wout["rows"] = rows;
                if (!ef6) wout["execute"] = execute;
                wout["alias"] = alias; wout["entity"] = ent.entity; wout["unfiltered"] = whereText == null;
                written["code"] = ef6 ? rows : execute;
            }
            else {
                var target = new JObject { ["kind"] = "table", ["name"] = S(wr["name"]) };
                if (wr["schema"] != null) target["schema"] = S(wr["schema"]);
                var ent = Entity(target);
                if (ent.entity == null) throw No("R-UNKNOWNTABLE", "Table " + S(wr["name"]) + " has no EF entity.", wr);
                var cols = (JArray)wr["columns"];
                if (columns.Count != cols.Count) throw No("R-COLLIST", "The INSERT names " + cols.Count.ToString(inv) + " columns and its rows give " + columns.Count.ToString(inv) + " values.", wr);
                var members = new List<string>(); var colsOut = new JArray();
                var branches = Branches(q0);
                // EF6 writes INSERT … SELECT as EF Core does: the rows are an EF6 read (checked by Ef6Guard as one),
                // and each entity is made from them in C# by create, through the same conversions.
                for (int i = 0; i < cols.Count; i++) {
                    var col = (string)cols[i]; string p;
                    if (!ent.props.TryGetValue(col, out p)) throw No("R-LINQ-NOPROPERTY", "Column " + col + " has no EF property.", wr);
                    if (ef6 && Identity(col, p)) throw No("R-LINQ-EF6", "The Entity Framework 6 entities don't let " + col + " be set: it is the row's identity or version.", wr);
                    var ct = ColumnType(target, col);
                    var member = "r." + S(((JObject)columns[i])["name"]);
                    // The column's value in every row source (each SELECT of a UNION ALL, each row of VALUES).
                    var items = branches.Select(b => ((b["items"] as JArray) ?? new JArray()).ElementAtOrDefault(i)?["expr"]).Where(x => x != null).ToList();
                    // Arithmetic of parameters in a row is worked out in C# (the rows are a parameter there), unchecked.
                    foreach (var item in items) {
                        if (KnownArithmetic(item)) throw No("R-LINQ-TYPE", "A row of this INSERT computes with parameters, which C# would work out without SQL's overflow check; pass the computed value as one parameter.", item);
                        TemporalAssignment(item);
                    }
                    // Rows of a VALUES into a decimal column whose numbers SQL Server types together as more than 38 digits
                    // (it lowers the scale and rounds; RowsTypeExactly): refused, the same plain and lifted (a lifted
                    // number's own text is its parameter's value). Narrower mixes keep every value exactly.
                    // Every row's number fits the column's scale exactly, or the INSERT is refused (ExactAtScale): the lifted
                    // path's numbers, and plain ones site 1 above left as numbers.
                    if (DecimalStore(null) != null) foreach (var item in items) {
                        JToken n = item; while (S(n?["kind"]) == "unary") n = n["operand"];
                        string digits = null;
                        if (S(n?["kind"]) == "literal" && Num(S(n["type"]))) digits = S(n["value"]);
                        else if (S(n?["kind"]) == "param") digits = LiftedNumber(S(n["name"]));
                        if (digits != null && System.Text.RegularExpressions.Regex.IsMatch(digits, @"\A[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                            ExactAtScale(digits, DecimalStore(null), col, wr);
                    }
                    if (branches.Count > 1 && DecimalStore(null) != null) {
                        var rowNumbers = new List<string>();
                        foreach (var item in items) {
                            JToken n = item; while (S(n?["kind"]) == "unary") n = n["operand"];
                            string digits = null;
                            if (S(n?["kind"]) == "literal" && Num(S(n["type"]))) digits = S(n["value"]);
                            else if (S(n?["kind"]) == "param") digits = LiftedNumber(S(n["name"]));
                            if (digits == null || !System.Text.RegularExpressions.Regex.IsMatch(digits, @"\A[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)) continue;
                            rowNumbers.Add(digits);
                        }
                        if (!RowsTypeExactly(rowNumbers)) throw No("R-LINQ-TYPE", "The rows of this INSERT give column " + col + " " + RowsRoundText, wr);
                    }
                    // Typed rows (every row source gives a literal or a bare parameter: VALUES as the user typed it) are on the
                    // typed side of the rule: each literal is checked exactly now, and the member converts exactly when the
                    // query runs. Otherwise the rows come from tables or expressions: strict.
                    bool typed = items.All(Typed);
                    if (typed) foreach (var item in items) if (Constant(item)) ConstAssign(item, ct, false);
                    // Rows that are all literals were checked above, each one (its length among the rest): no check again.
                    literalsChecked = items.All(Constant);
                    // The member's type is the one the rows were written with (the union's, UnionType: the highest
                    // precedence across the row sources, as SQL types a UNION), nullable when any row can be NULL; it is the
                    // NULL constant only when every row source is NULL.
                    var source = branches.Count == 1 ? TypeOfValue(items[0]) ?? "null" : UnionType(items);
                    bool sourceNullable = source == "null" || items.Any(x => Nullable(x) || NodeType(x) == "null");
                    var memberCs = source == "null" ? null : CsType(source) + (sourceNullable && IsValueType(source) ? "?" : "");
                    members.Add(Ident(p) + " = " + Assign(member, source, sourceNullable, ct, typed, wr, memberCs));
                    literalsChecked = false;
                    colsOut.Add(new JObject { ["column"] = col, ["property"] = Ident(p), ["member"] = S(((JObject)columns[i])["name"]) });   // member: the row's
                }
                var clr = ClrName(target, ent.entity);
                wout["rows"] = linq; wout["entity"] = ent.entity; wout["clrType"] = clr; wout["columns"] = colsOut;
                wout["create"] = "r => new " + clr + " { " + string.Join(", ", members) + " }";
                // EF6: the Epicor ObjectContext has no AddRange; code is the rows, and the caller adds each entity
                // (AddObject) that create makes.
                written["code"] = ef6 ? linq + ".AsEnumerable().Select(" + S(wout["create"]) + ")"
                    : db + "." + ent.entity + ".AddRange(" + linq + ".AsEnumerable().Select(" + S(wout["create"]) + "))";
            }
            written["write"] = wout;
            store = null;
        }
        // The conversion layer's helpers go first, in a fixed order (each one only after those it calls). EF Core gets a
        // prelude too when a helper is used: the caller runs it before the query, as on EF6.
        prelude.InsertRange(0, helpersUsed.Values);
        if (ef6) {
            written["prelude"] = string.Join("\n", prelude);
            Ef6Guard(written);
        }
        else if (prelude.Count > 0) written["prelude"] = string.Join("\n", prelude);
        return written;
    }
    // EF6 output, checked before it is returned: no EF Core form anywhere a caller runs as code (code, prelude, an
    // INSERT's create, a SET value), and nothing EF6 can't translate in what runs inside the query (an UPDATE's or a
    // DELETE's code and rows, an INSERT's rows, a SET value): C#-only conversions belong in the prelude. It matches forms
    // (EF.Functions…, .ExecuteUpdate(…), Convert.ToInt32(…)), not bare words, so a name the query chose (an alias EF, a
    // column called ExecuteUpdate) isn't one. String and char literals are data and comments aren't code: both are left
    // out. The writer emits only regular string and char literals and no comments; an interpolated or raw string would
    // need a real tokenizer. A regression guard over the writer's own output, not a proof that EF6 translates the rest. A
    // hit is a writer fault, refused rather than returned (R-LINQ-EF6).
    void Ef6Guard(JObject written) {
        var strings = new System.Text.RegularExpressions.Regex(@"@""(?:[^""]|"""")*""|""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)+'|/\*[\s\S]*?\*/|//[^\n]*", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var efCore = new System.Text.RegularExpressions.Regex(@"\bEF\s*\.\s*(?:Functions|Constant|Parameter|Property)\b|Microsoft\s*\.\s*EntityFrameworkCore|\.\s*ExecuteUpdate\s*\(|\.\s*ExecuteDelete\s*\(|\.\s*SetProperty\s*\(|\.\s*AddRange\s*\(|\.\s*AsNoTracking\s*\(\s*\)|\bConvert\s*\.\s*ToHexString\s*\(|\(\s*object\s*\)|\bDateTime\s*\.\s*Today\b|\bstring\s*\.\s*Join\s*\(", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var csOnly = new System.Text.RegularExpressions.Regex(@"\.\s*Parse\s*\(|\.\s*ParseExact\s*\(|\bConvert\s*\.\s*To\w+\s*\(|\bchar\s*\.\s*IsDigit\s*\(|\bnew\s+DateTime\s*\(|\bnew\s+Guid\s*\(|\bDateTimeOffset\s*\.\s*Parse\w*\s*\(|\bchecked\s*\(|\.\s*ToString\s*\(\s*[^)\s]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
        var w = written["write"] as JObject;
        var run = new List<(string field, string text)> { ("code", S(written["code"])) };
        var query = new List<(string field, string text)>();
        if (w != null) {
            if (S(w["kind"]) != "insert") query.Add(("code", S(written["code"])));
            query.Add(("rows", S(w["rows"])));
            run.Add(("create", S(w["create"])));
            foreach (var c in ((w["set"] as JArray) ?? new JArray()).OfType<JObject>()) { run.Add(("set " + S(c["column"]), S(c["value"]))); query.Add(("set " + S(c["column"]), S(c["value"]))); }
        }
        run.Add(("prelude", S(written["prelude"])));
        foreach (var (field, text) in run) {
            if (text == null) continue;
            var m = efCore.Match(strings.Replace(text, "\"\""));
            if (m.Success) throw tpCore.refuse("R-LINQ-EF6", "The Entity Framework 6 output holds an EF Core form (" + m.Value + ") in its " + field + "; this is a writer fault, refused.", null);
        }
        foreach (var (field, text) in query) {
            if (text == null) continue;
            var m = csOnly.Match(strings.Replace(text, "\"\""));
            if (m.Success) throw tpCore.refuse("R-LINQ-EF6", "The Entity Framework 6 output holds C# that EF6 can't translate (" + m.Value + ") in its " + field + "; this is a writer fault, refused.", null);
        }
    }
    return (Write, tpLinqSession);
})();
