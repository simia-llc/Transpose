// LINQ reader (src/linq/read.cs): one C# LINQ expression over the Epicor EF model into the query model (docs/MODEL.md,
// docs/languages/LINQ.md, "Reading"). A hand-written lexer and parser (Epicor refuses Roslyn in Functions) read the grammar
// LINQ.md lists and refuse the rest; lowering gives each construct the meaning EF Core gives it (== matches NULL with NULL,
// Sum is 0 over nothing, …), then the core binds the model and lifts company scope. Needs: tpCore, tpLinqWrite (its session names).
// Exposes tpLinqRead(text, options, lookup, warnings) -> the bound model.
// Options: db (the context's name, default "Db"); company / user / plant (the session's C#, default Session.CompanyID /
// UserID / PlantID); session (the object with the other session values, default Session); parameters [ { name, variable, type } ] (C# variables that are query parameters); scope ("guard": the
// caller applies company scope, so the model is scoped to the current company).
var tpLinqRead = new Func<Func<string, JObject, Func<string, JObject, JToken>, List<JObject>, JObject>>(() => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    bool B(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
    // C# type names a cast or a constructor may use, as logical types; keyword types can start a cast before + or -.
    var typeNames = new Dictionary<string, string>(StringComparer.Ordinal) {
        ["int"] = "int", ["long"] = "long", ["short"] = "short", ["byte"] = "byte", ["decimal"] = "decimal", ["double"] = "double", ["float"] = "float",
        ["bool"] = "bool", ["string"] = "string", ["DateTime"] = "datetime", ["System.DateTime"] = "datetime", ["Guid"] = "guid", ["System.Guid"] = "guid",
        ["Int32"] = "int", ["Int64"] = "long", ["Decimal"] = "decimal", ["Double"] = "double", ["Boolean"] = "bool", ["String"] = "string" };
    var keywordTypes = new HashSet<string>(StringComparer.Ordinal) { "int", "long", "short", "byte", "decimal", "double", "float", "bool", "string" };
    var predicateKinds = new HashSet<string>(StringComparer.Ordinal) { "compare", "and", "or", "not", "isNull", "like", "in", "exists", "between", "quantified" };

    JObject Read(string source, JObject options, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var text = source ?? "";
        var opts = options ?? new JObject();
        string Opt(string name, string otherwise) { var v = opts[name]; return v != null && v.Type == JTokenType.String ? (string)v : otherwise; }
        var dbName = Opt("db", "Db");
        var sessionTexts = new Dictionary<string, string>(StringComparer.Ordinal) { [Opt("company", "Session.CompanyID")] = "company", [Opt("user", "Session.UserID")] = "user", [Opt("plant", "Session.PlantID")] = "plant" };
        if (lookup == null) throw tpCore.refuse("R-CATALOG", "Reading LINQ needs a catalog: EF's names and the tables' columns.", null);
        if (text.Trim().TrimEnd(';').Trim().Length == 0) throw tpCore.refuse("R-EMPTY", "Enter a LINQ query.", null);
        JObject SpanAt(int line, int col, int length) { return new JObject { ["line"] = line, ["col"] = col, ["length"] = length }; }
        Exception Fail(string code, string message, JToken at) { return tpCore.refuse(code, message, (at as JObject)?["span"] as JObject); }

        // ---------- lexer ----------
        var toks = new List<(string k, string v, string x, int line, int col, int off, int len)>();
        {
            int i = 0, line = 1, lineStart = 0;
            Exception Bad(string message, int at, int length) { return tpCore.refuse("R-LINQ-PARSE", message, SpanAt(line, at - lineStart + 1, length)); }
            var ops = new[] { "=>", "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "(", ")", "[", "]", "{", "}", ".", ",", "?", ":", "!", "<", ">", "+", "-", "*", "/", "%", "&", "|", "^", "=", ";" };
            while (i < text.Length) {
                char c = text[i];
                if (c == '\n') { i++; line++; lineStart = i; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/') { while (i < text.Length && text[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*') {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0) throw Bad("A /* comment isn't closed.", i, 2);
                    for (int j = i; j < end; j++) if (text[j] == '\n') { line++; lineStart = j + 1; }
                    i = end + 2; continue;
                }
                int start = i, col = i - lineStart + 1;
                if (char.IsLetter(c) || c == '_' || c == '@' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] == '_')) {
                    bool verbatim = c == '@'; if (verbatim) i++;
                    int s = i; while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                    toks.Add((verbatim ? "vid" : "id", text.Substring(s, i - s), null, line, col, start, i - start)); continue;
                }
                if (char.IsDigit(c)) {
                    while (i < text.Length && char.IsDigit(text[i])) i++;
                    bool real = false;
                    if (i + 1 < text.Length && text[i] == '.' && char.IsDigit(text[i + 1])) { real = true; i++; while (i < text.Length && char.IsDigit(text[i])) i++; }
                    if (i < text.Length && (text[i] == 'e' || text[i] == 'E')) {
                        int save = i; i++;
                        if (i < text.Length && (text[i] == '+' || text[i] == '-')) i++;
                        if (i < text.Length && char.IsDigit(text[i])) { real = true; while (i < text.Length && char.IsDigit(text[i])) i++; } else i = save;
                    }
                    var digits = text.Substring(start, i - start); var suffix = "";
                    if (i < text.Length && char.IsLetter(text[i])) { int s = i; while (i < text.Length && char.IsLetter(text[i])) i++; suffix = text.Substring(s, i - s).ToLowerInvariant(); }
                    if (suffix != "" && suffix != "m" && suffix != "d" && suffix != "f" && suffix != "l") throw Bad("The number suffix '" + suffix + "' isn't supported.", start, i - start);
                    toks.Add(("num", digits, suffix == "" && real ? "d" : suffix, line, col, start, i - start)); continue;
                }
                if (c == '$') throw Bad("Interpolated strings ($\"…\") aren't supported; use + or a parameter.", i, 1);
                if (c == '\'') throw Bad("Character literals aren't supported; use a string in double quotes.", i, 1);
                if (c == '"' || c == '@' && i + 1 < text.Length && text[i + 1] == '"') {
                    bool verbatim = c == '@'; i += verbatim ? 2 : 1;
                    var sb = new System.Text.StringBuilder();
                    while (true) {
                        if (i >= text.Length) throw Bad("A string isn't closed.", start, 1);
                        char ch = text[i];
                        if (verbatim) {
                            if (ch == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i += 2; continue; } i++; break; }
                            if (ch == '\n') { line++; lineStart = i + 1; }
                            sb.Append(ch); i++; continue;
                        }
                        if (ch == '"') { i++; break; }
                        if (ch == '\n') throw Bad("A string isn't closed on its line.", start, 1);
                        if (ch == '\\') {
                            if (i + 1 >= text.Length) throw Bad("A string isn't closed.", start, 1);
                            char e = text[i + 1]; i += 2;
                            switch (e) {
                                case '"': sb.Append('"'); break; case '\\': sb.Append('\\'); break; case '\'': sb.Append('\''); break;
                                case 'n': sb.Append('\n'); break; case 'r': sb.Append('\r'); break; case 't': sb.Append('\t'); break; case '0': sb.Append('\0'); break;
                                case 'u': {
                                    int code;
                                    if (i + 4 > text.Length || !int.TryParse(text.Substring(i, 4), System.Globalization.NumberStyles.HexNumber, inv, out code)) throw Bad("A \\u escape needs four hex digits.", i - 2, 2);
                                    sb.Append((char)code); i += 4; break;
                                }
                                default: throw Bad("The escape \\" + e + " isn't supported.", i - 2, 2);
                            }
                            continue;
                        }
                        sb.Append(ch); i++;
                    }
                    toks.Add(("str", sb.ToString(), null, line, col, start, i - start)); continue;
                }
                string op = null;
                foreach (var o in ops) if (string.CompareOrdinal(text, i, o, 0, o.Length) == 0) { op = o; break; }
                if (op == null) throw Bad("Unexpected character '" + c + "'.", i, 1);
                toks.Add(("op", op, null, line, col, start, op.Length)); i += op.Length;
            }
            toks.Add(("eof", "", null, line, i - lineStart + 1, text.Length, 0));
            // Crash safety: the parser recurses per bracket, and each level calls tpCore.deeper, which checks the real
            // stack left. No bracket count of its own: ScriptDom's bound (maxBrackets) doesn't apply
            // to this parser, and isn't needed.
        }

        // ---------- parser: the grammar in LINQ.md, into a syntax tree of JObjects ({ t, span, … }) ----------
        int pos = 0;
        (string k, string v, string x, int line, int col, int off, int len) Tok(int ahead) { return toks[Math.Min(pos + ahead, toks.Count - 1)]; }
        bool Op(string s, int ahead) { var t = Tok(ahead); return t.k == "op" && t.v == s; }
        bool Word(string s, int ahead) { var t = Tok(ahead); return t.k == "id" && t.v == s; }
        bool Name(int ahead) { var t = Tok(ahead); return t.k == "id" || t.k == "vid"; }
        // After new: a (dotted) type name followed by {, an entity's object initializer. Its name, and how many tokens it is.
        bool InitializerAhead(out string typeName, out int tokens) {
            typeName = null; tokens = 0;
            if (Tok(0).k != "id") return false;
            var parts = new List<string> { Tok(0).v }; int n = 1;
            while (Op(".", n) && Tok(n + 1).k == "id") { parts.Add(Tok(n + 1).v); n += 2; }
            if (!Op("{", n)) return false;
            typeName = string.Join(".", parts); tokens = n;
            return true;
        }
        Exception Syntax(string message) {
            var t = Tok(0);
            return tpCore.refuse("R-LINQ-PARSE", message + (t.k == "eof" ? " at the end." : " near '" + t.v + "'."), SpanAt(t.line, t.col, Math.Max(1, t.len)));
        }
        void Expect(string s) { if (!Op(s, 0)) throw Syntax("Expected '" + s + "'"); pos++; }
        JObject Node(string t, int start) {
            var s = toks[start]; var e = toks[Math.Max(start, pos - 1)];
            return new JObject { ["t"] = t, ["span"] = SpanAt(s.line, s.col, Math.Max(1, e.off + e.len - s.off)) };
        }

        Func<int, JObject> expr = null;
        string TryType() {
            if (!Name(0) || Tok(0).k != "id") return null;
            var name = Tok(0).v; int n = 1;
            if (name == "System" && Op(".", 1) && Name(2)) { name = "System." + Tok(2).v; n = 3; }
            if (!typeNames.ContainsKey(name)) return null;
            pos += n;
            if (Op("?", 0)) { pos++; name += "?"; }
            return name;
        }
        JObject Primary(int d) {
            tpCore.deeper(d);
            int s = pos; var t = Tok(0); JObject e;
            if (t.k == "num") {
                pos++; e = Node("lit", s);
                var suffix = t.x ?? "";
                long asLong;
                if (suffix == "m") { e["type"] = "decimal"; e["value"] = t.v; }
                else if (suffix == "d") { e["type"] = "double"; e["value"] = t.v; }
                else if (suffix == "f") { e["type"] = "float"; e["value"] = t.v; }
                else if (suffix == "l" || !long.TryParse(t.v, System.Globalization.NumberStyles.None, inv, out asLong) || asLong > int.MaxValue) { e["type"] = "long"; e["value"] = t.v.TrimStart('0').Length == 0 ? "0" : t.v.TrimStart('0'); }
                else { e["type"] = "int"; e["value"] = asLong.ToString(inv); }
            }
            else if (t.k == "str") { pos++; e = Node("lit", s); e["type"] = "string"; e["value"] = t.v; }
            else if (t.k == "id" && (t.v == "true" || t.v == "false")) { pos++; e = Node("lit", s); e["type"] = "bool"; e["value"] = t.v == "true"; }
            else if (t.k == "id" && t.v == "null") { pos++; e = Node("lit", s); e["type"] = "null"; }
            else if (Op("(", 0)) { pos++; e = expr(d + 1); Expect(")"); if (T(e) == "binary") e["paren"] = true; }
            else if (t.k == "id" && t.v == "new") {
                pos++;
                if (Op("{", 0)) {
                    pos++; var members = new JArray();
                    while (!Op("}", 0)) {
                        int ms = pos; string name; JObject value;
                        if (Name(0) && Op("=", 1)) { name = Tok(0).v; pos += 2; value = expr(d + 1); }
                        else {
                            value = expr(d + 1);
                            name = S(value["t"]) == "member" || S(value["t"]) == "id" ? S(value["name"]) : null;
                            if (name == null) throw tpCore.refuse("R-LINQ-PARSE", "An anonymous type's member needs a name (Name = …).", value["span"] as JObject);
                        }
                        members.Add(new JObject { ["name"] = name, ["expr"] = value });
                        if (!Op(",", 0)) break;
                        pos++;
                    }
                    Expect("}"); e = Node("anon", s); e["members"] = members;
                }
                else if (InitializerAhead(out var typeName, out var typeTokens)) {
                    // new Erp.Tables.Part { PartNum = …, … }: an entity, for Add (a write).
                    pos += typeTokens + 1; var members = new JArray();
                    while (!Op("}", 0)) {
                        if (!(Name(0) && Op("=", 1))) throw Syntax("An entity's members are Name = value");
                        var name = Tok(0).v; pos += 2;
                        members.Add(new JObject { ["name"] = name, ["expr"] = expr(d + 1) });
                        if (!Op(",", 0)) break;
                        pos++;
                    }
                    Expect("}"); e = Node("init", s); e["type"] = typeName; e["members"] = members;
                }
                else {
                    string type = null;
                    if (!Op("[", 0)) { type = TryType(); if (type == null) throw Syntax("Only new { … }, new[] { … }, new DateTime(…), new Guid(…) and new Entity { … } are supported"); }
                    if (Op("[", 0)) {
                        pos++; Expect("]"); Expect("{");
                        var items = new JArray();
                        while (!Op("}", 0)) { items.Add(expr(d + 1)); if (!Op(",", 0)) break; pos++; }
                        Expect("}"); e = Node("array", s); e["items"] = items;
                    }
                    else {
                        Expect("("); var args = new JArray();
                        if (!Op(")", 0)) { do { args.Add(expr(d + 1)); } while (Op(",", 0) && ++pos > 0); }
                        Expect(")"); e = Node("ctor", s); e["type"] = type.TrimEnd('?'); e["args"] = args;
                    }
                }
            }
            else if (t.k == "id" || t.k == "vid") { pos++; e = Node("id", s); e["name"] = t.v; }
            else throw Syntax("Expected a value");
            while (true) {
                if (Op(".", 0)) {
                    pos++;
                    if (!Name(0)) throw Syntax("Expected a name after '.'");
                    var name = Tok(0).v; pos++;
                    var m = Node("member", s); m["target"] = e; m["name"] = name; e = m; continue;
                }
                if (Op("(", 0)) {
                    pos++; var args = new JArray();
                    if (!Op(")", 0)) { do { args.Add(expr(d + 1)); } while (Op(",", 0) && ++pos > 0); }
                    Expect(")");
                    var c = Node("call", s); c["target"] = e; c["args"] = args; e = c; continue;
                }
                if (Op("[", 0)) throw Syntax("Indexers ([…]) aren't supported");
                if (Op("?.", 0)) throw Syntax("?. isn't supported (EF can't translate it)");
                break;
            }
            return e;
        }
        JObject Unary(int d) {
            tpCore.deeper(d);
            int s = pos;
            if (Op("!", 0) || Op("-", 0) || Op("+", 0)) {
                var op = Tok(0).v; pos++;
                var operand = Unary(d + 1);
                var u = Node("unary", s); u["op"] = op; u["operand"] = operand; return u;
            }
            if (Op("(", 0)) {
                pos++;
                // (object)x: the writer's NULL test of a value C# can't hold NULL in ((object)x != null); the value itself.
                if (Tok(0).v == "object" && Tok(0).k != "str" && Op(")", 1)) { pos += 2; return Unary(d + 1); }
                var type = TryType();
                if (type != null && Op(")", 0)) {
                    var next = Tok(1);
                    bool operand = next.k == "id" || next.k == "vid" || next.k == "num" || next.k == "str" || next.k == "op" && next.v == "(";
                    bool keyword = keywordTypes.Contains(type.TrimEnd('?'));
                    if (operand || keyword && next.k == "op" && (next.v == "!" || next.v == "-" || next.v == "+")) {
                        pos++;
                        var inner = Unary(d + 1);
                        var c = Node("cast", s); c["type"] = type; c["operand"] = inner; return c;
                    }
                }
                pos = s;
            }
            return Primary(d + 1);
        }
        var levels = new[] { new[] { "||" }, new[] { "&&" }, new[] { "|" }, new[] { "^" }, new[] { "&" }, new[] { "==", "!=" }, new[] { "<", ">", "<=", ">=" }, new[] { "+", "-" }, new[] { "*", "/", "%" } };
        JObject Binary(int level, int d) {
            tpCore.deeper(d);
            if (level == levels.Length) return Unary(d + 1);
            int s = pos;
            var left = Binary(level + 1, d + 1);
            while (Tok(0).k == "op" && levels[level].Contains(Tok(0).v)) {
                var op = Tok(0).v; pos++;
                var right = Binary(level + 1, d + 1);
                var b = Node("binary", s); b["op"] = op; b["left"] = left; b["right"] = right; left = b;
            }
            return left;
        }
        JObject Coalesce(int d) {
            tpCore.deeper(d);
            int s = pos;
            var left = Binary(0, d + 1);
            if (!Op("??", 0)) return left;
            pos++;
            var right = Coalesce(d + 1);
            var b = Node("binary", s); b["op"] = "??"; b["left"] = left; b["right"] = right; return b;
        }
        Func<int, JObject> Query = null;
        expr = d => {
            tpCore.deeper(d);
            int s = pos;
            if (Name(0) && Op("=>", 1)) {
                var name = Tok(0).v; pos += 2;
                var body = expr(d + 1);
                var l = Node("lambda", s); l["params"] = new JArray(name); l["body"] = body; return l;
            }
            if (Op("(", 0)) {
                int j = pos + 1; var names = new List<string>(); bool ok = true;
                if (!(toks[Math.Min(j, toks.Count - 1)].k == "op" && toks[Math.Min(j, toks.Count - 1)].v == ")"))
                    while (true) {
                        var tj = toks[Math.Min(j, toks.Count - 1)];
                        if (tj.k != "id" && tj.k != "vid") { ok = false; break; }
                        names.Add(tj.v); j++;
                        var sep = toks[Math.Min(j, toks.Count - 1)];
                        if (sep.k == "op" && sep.v == ",") { j++; continue; }
                        break;
                    }
                var close = toks[Math.Min(j, toks.Count - 1)]; var arrow = toks[Math.Min(j + 1, toks.Count - 1)];
                if (ok && close.k == "op" && close.v == ")" && arrow.k == "op" && arrow.v == "=>") {
                    pos = j + 2;
                    var body = expr(d + 1);
                    var l = Node("lambda", s); l["params"] = new JArray(names); l["body"] = body; return l;
                }
            }
            if (Word("from", 0) && Name(1) && Word("in", 2)) return Query(d + 1);
            var test = Coalesce(d + 1);
            if (!Op("?", 0)) return test;
            pos++;
            var then = expr(d + 1);
            Expect(":");
            var otherwise = expr(d + 1);
            var c = Node("cond", s); c["test"] = test; c["then"] = then; c["else"] = otherwise; return c;
        };
        JObject Body(int d) {
            tpCore.deeper(d);
            var clauses = new JArray();
            while (true) {
                int s = pos;
                if (Word("from", 0) && Name(1) && Word("in", 2)) {
                    var name = Tok(1).v; pos += 3; var src = expr(d + 1);
                    var c = Node("from", s); c["name"] = name; c["source"] = src; clauses.Add(c);
                }
                else if (Word("where", 0)) { pos++; var e = expr(d + 1); var c = Node("where", s); c["expr"] = e; clauses.Add(c); }
                else if (Word("let", 0)) {
                    pos++; if (!Name(0)) throw Syntax("Expected a name after let");
                    var name = Tok(0).v; pos++; Expect("=");
                    var e = expr(d + 1); var c = Node("let", s); c["name"] = name; c["expr"] = e; clauses.Add(c);
                }
                else if (Word("join", 0)) {
                    pos++; if (!Name(0) || !Word("in", 1)) throw Syntax("Expected join name in …");
                    var name = Tok(0).v; pos += 2;
                    var src = expr(d + 1);
                    if (!Word("on", 0)) throw Syntax("Expected on"); pos++;
                    var left = expr(d + 1);
                    if (!Word("equals", 0)) throw Syntax("Expected equals"); pos++;
                    var right = expr(d + 1);
                    var c = Node("join", s); c["name"] = name; c["source"] = src; c["left"] = left; c["right"] = right;
                    if (Word("into", 0)) { pos++; if (!Name(0)) throw Syntax("Expected a name after into"); c["into"] = Tok(0).v; pos++; }
                    clauses.Add(c);
                }
                else if (Word("orderby", 0)) {
                    pos++; var keys = new JArray();
                    while (true) {
                        var k = expr(d + 1); bool desc = false;
                        if (Word("descending", 0)) { desc = true; pos++; } else if (Word("ascending", 0)) pos++;
                        keys.Add(new JObject { ["expr"] = k, ["desc"] = desc });
                        if (!Op(",", 0)) break;
                        pos++;
                    }
                    var c = Node("orderby", s); c["keys"] = keys; clauses.Add(c);
                }
                else break;
            }
            int es = pos; JObject end;
            if (Word("select", 0)) { pos++; var e = expr(d + 1); end = Node("select", es); end["expr"] = e; }
            else if (Word("group", 0)) {
                pos++; var elem = expr(d + 1);
                if (!Word("by", 0)) throw Syntax("Expected by"); pos++;
                var key = expr(d + 1); end = Node("group", es); end["elem"] = elem; end["key"] = key;
            }
            else throw Syntax("A query ends with select or group");
            var body = new JObject { ["clauses"] = clauses, ["end"] = end };
            if (Word("into", 0)) {
                pos++; if (!Name(0)) throw Syntax("Expected a name after into");
                body["into"] = Tok(0).v; pos++;
                body["then"] = Body(d + 1);
            }
            return body;
        }
        Query = d => {
            tpCore.deeper(d);
            int s = pos; pos++;
            var name = Tok(0).v; pos += 2;
            var src = expr(d + 1);
            var body = Body(d + 1);
            var q = Node("query", s); q["name"] = name; q["source"] = src; q["body"] = body; return q;
        };
        var root = expr(1);
        if (Op(";", 0)) pos++;
        if (Tok(0).k != "eof") throw Syntax("Expected the end of the query");

        // ---------- lowering: the syntax tree's EF meaning, as model ----------
        // Shapes (what a LINQ value is while lowering): { s: "value", e } a model expression; { s: "row", alias, map } an entity
        // row (map: property -> { col, type, nullable }; nulls: on an outer join's null side); { s: "anon", members } an
        // anonymous object (transparent: query syntax's range variables); { s: "group", key, elem }; { s: "query", q }; an
        // array; and a few pseudo-values (string.Compare). A query q is { sel (FROM), where [], … } plus flags, below.
        var aliasTaken = new HashSet<string>(ci);
        string Unique(string name) { var b = string.IsNullOrEmpty(name) ? "t" : name; var n = b; int i = 2; while (!aliasTaken.Add(n)) n = b + (i++).ToString(inv); return n; }
        var modelParams = new JArray();
        var paramVars = new Dictionary<string, (string name, string type)>(StringComparer.Ordinal);
        if (opts["parameters"] is JArray declaredParams)
            foreach (var p in declaredParams.OfType<JObject>()) {
                var name = S(p["name"]); if (name == null) continue;
                // A declared parameter is a C# variable in the LINQ (its variable, or its name) and a parameter of the
                // query (its name): both must be identifiers (a letter or _, then letters, digits or _; @ allowed first).
                bool Identifier(string s) { var t = s.StartsWith("@", StringComparison.Ordinal) ? s.Substring(1) : s; return t.Length > 0 && (char.IsLetter(t[0]) || t[0] == '_') && t.All(c => char.IsLetterOrDigit(c) || c == '_'); }
                foreach (var (label, value) in new[] { ("name", name), ("variable", S(p["variable"])) })
                    if (value != null && !Identifier(value)) throw Fail("R-LINQ-PARAMNAME", "Parameter " + label + " '" + value + "' isn't a C# identifier (a letter or _, then letters, digits or _).", null);
                paramVars[(S(p["variable"]) ?? name).TrimStart('@')] = (name, S(p["type"]));
            }
        var usedParams = new HashSet<string>(ci);
        JObject Val(JToken e) { return new JObject { ["s"] = "value", ["e"] = e }; }
        JObject Lit(string type, string value) { var o = new JObject { ["kind"] = "literal", ["type"] = type }; if (value != null) o["value"] = value; return o; }
        JObject Cmp(string op, JToken l, JToken r) { return new JObject { ["kind"] = "compare", ["op"] = op, ["left"] = l, ["right"] = r }; }
        JObject CallOf(string fn, params JToken[] args) { return new JObject { ["kind"] = "call", ["fn"] = fn, ["args"] = new JArray(args) }; }
        JObject Keyword(string value) { return new JObject { ["kind"] = "keyword", ["value"] = value }; }
        JObject IsNullOf(JToken e, bool not) { return new JObject { ["kind"] = "isNull", ["operand"] = e, ["not"] = not }; }
        JToken AndOf(IEnumerable<JToken> parts) { return tpCore.junction(parts, "and"); }
        JToken OrOf(IEnumerable<JToken> parts) { return tpCore.junction(parts, "or"); }
        string T(JToken a) { return S(a?["t"]); }
        // A syntax subtree's identity (for matching the writer's idioms): its JSON without positions.
        string AstKey(JToken a) {
            JToken Strip(JToken t) {
                if (t is JObject o) return new JObject(o.Properties().Where(p => p.Name != "span").Select(p => new JProperty(p.Name, Strip(p.Value))));
                if (t is JArray arr) return new JArray(arr.Select(Strip));
                return t.DeepClone();
            }
            return Strip(a).ToString(Newtonsoft.Json.Formatting.None);
        }
        // Dotted names (Session.CompanyID, Math.Abs): the text, or null.
        string Dotted(JToken a) {
            if (T(a) == "id") return S(a["name"]);
            if (T(a) == "member") { var t = Dotted(a["target"]); return t == null ? null : t + "." + S(a["name"]); }
            return null;
        }

        // A table, as a query whose one source takes its alias from the first range variable or lambda that names it.
        JObject TableQuery(string dbSet, JObject at) {
            var rows = (lookup("dbSet", new JObject { ["name"] = dbSet }) as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            if (rows.Count == 0) throw Fail("R-UNKNOWNTABLE", "The context has no table " + dbSet + ".", at);
            if (rows.Count > 1) throw Fail("R-AMBIGTABLE", "More than one table is called " + dbSet + ".", at);
            var schema = S(rows[0]["schema"]); var table = S(rows[0]["table"]);
            var entity = lookup("entity", new JObject { ["schema"] = schema, ["table"] = table }) as JObject;
            var map = new JObject();
            var props = (entity?["properties"] as JObject) ?? new JObject();
            foreach (var c in ((lookup("columns", new JObject { ["schema"] = schema, ["table"] = table }) as JArray) ?? new JArray()).OfType<JObject>()) {
                var prop = S(props[S(c["name"])]) ?? S(c["name"]);
                map[prop] = new JObject { ["col"] = S(c["name"]), ["type"] = tpCore.logicalType(S(c["sqlType"])), ["nullable"] = c["nullable"] == null || B(c["nullable"]) };
            }
            var from = new JObject { ["kind"] = "table", ["schema"] = schema, ["name"] = table };
            var shape = new JObject { ["s"] = "row", ["map"] = map, ["table"] = table };
            // UD columns: the entity is split across this table and its _UD table (CATALOG.md, entity.splits), and the _UD
            // table's columns are the row's properties too (p.MyJobNum_c). SplitJoins joins the _UD table when one is used.
            var splits = new JArray();
            foreach (var sp in ((entity?["splits"] as JArray) ?? new JArray()).OfType<JObject>()) {
                var se = lookup("entity", new JObject { ["schema"] = S(sp["schema"]), ["table"] = S(sp["table"]) }) as JObject;
                var on = se?["split"]?["on"] as JArray; if (on == null) continue;
                var keyCols = new HashSet<string>(on.OfType<JArray>().Select(k => S(k[1])), ci);
                var sprops = (se["properties"] as JObject) ?? new JObject(); var smap = new JObject();
                foreach (var c in ((lookup("columns", new JObject { ["schema"] = S(sp["schema"]), ["table"] = S(sp["table"]) }) as JArray) ?? new JArray()).OfType<JObject>()) {
                    if (keyCols.Contains(S(c["name"]))) continue;
                    var prop = S(sprops[S(c["name"])]) ?? S(c["name"]);
                    if (map[prop] == null) smap[prop] = new JObject { ["col"] = S(c["name"]), ["type"] = tpCore.logicalType(S(c["sqlType"])), ["nullable"] = c["nullable"] == null || B(c["nullable"]) };
                }
                splits.Add(new JObject { ["schema"] = S(sp["schema"]), ["table"] = S(sp["table"]), ["on"] = on.DeepClone(), ["map"] = smap });
            }
            if (splits.Count > 0) shape["splits"] = splits;
            return new JObject { ["from"] = from, ["where"] = new JArray(), ["shape"] = shape, ["pending"] = true, ["single"] = true };
        }
        // Names a query's pending source (its table) after the range variable or lambda parameter that first uses it.
        void NameQuery(JObject q, string name) {
            if (!B(q["pending"])) return;
            var alias = Unique(name);
            q["from"]["alias"] = alias; q["shape"]["alias"] = alias; q["pending"] = false;
        }
        JObject Access(JObject row, string prop, JToken at) {
            JObject MapEntry(JObject m) { var e = m[prop] as JObject; if (e == null) e = m.Properties().FirstOrDefault(p => ci.Equals(p.Name, prop))?.Value as JObject; return e; }
            var entry = MapEntry((JObject)row["map"]);
            JObject split = null;
            if (entry == null && row["splits"] is JArray splits)
                foreach (var sp in splits.OfType<JObject>()) { entry = MapEntry((JObject)sp["map"]); if (entry != null) { split = new JObject { ["schema"] = sp["schema"], ["table"] = sp["table"], ["on"] = sp["on"].DeepClone() }; break; } }
            if (entry == null) throw Fail("R-UNKNOWNCOLUMN", (S(row["table"]) ?? S(row["alias"])) + " has no " + prop + ".", at);
            var c = new JObject { ["kind"] = "column", ["source"] = S(row["alias"]), ["name"] = S(entry["col"]) };
            if (split != null) c["split"] = split;
            if (S(entry["type"]) != null) c["type"] = S(entry["type"]);
            c["nullable"] = entry["nullable"] == null || B(entry["nullable"]) || B(row["nulls"]);
            return c;
        }
        // Whether a value can be NULL: binding's answer, else worked out from the parts (NULL in, NULL out).
        bool Nullable(JToken e) {
            var k = S(e?["kind"]);
            if (k == "literal") return S(e["type"]) == "null";
            if (k == "param" || k == "context" || k == "exists") return false;
            if (e?["nullable"] != null) return B(e["nullable"]);
            switch (k) {
                case "binary": return Nullable(e["left"]) || Nullable(e["right"]);
                case "unary": case "cast": return Nullable(e["operand"]);
                case "call": {
                    var fn = S(e["fn"]); var args = (e["args"] as JArray) ?? new JArray();
                    if (fn == "concat" || fn == "getdate" || fn == "getutcdate" || fn == "sysdatetime") return false;
                    if (fn == "coalesce" || fn == "isnull") return args.All(Nullable);
                    var strict = new HashSet<string>(StringComparer.Ordinal) { "upper", "lower", "trim", "ltrim", "rtrim", "len", "left", "substring", "replace", "year", "month", "day", "datepart", "dateadd", "abs", "round", "floor", "ceiling", "power", "sqrt", "sign", "charindex" };
                    return !strict.Contains(fn ?? "") || args.Any(x => S(x["kind"]) != "keyword" && Nullable(x));
                }
                case "case": return e["else"] == null || ((JArray)e["whens"]).Any(w => Nullable(w["then"])) || Nullable(e["else"]);
                default: return true;
            }
        }

        // ---------- queries ----------
        // Finalize: a query as model (select or setop). Wrap: the query as a derived table, when the next operator can't be
        // said at this query's level (a Where after Take, a join after Select, …); its shape is rebuilt over the table.
        void Flatten(JObject shape, string prefix, List<(string name, JToken e)> items, HashSet<string> names, JToken at) {
            // Duplicate names get "_", as the writer names them.
            string Claim(string n) { while (!names.Add(n)) n = n + "_"; return n; }
            switch (S(shape["s"])) {
                case "value": {
                    var e = shape["e"];
                    items.Add((Claim(prefix.Length > 0 ? prefix : S(e["kind"]) == "column" ? S(e["name"]) : "Value"), e)); return;
                }
                case "row":
                    foreach (var p in ((JObject)shape["map"]).Properties()) items.Add((Claim(prefix + p.Name), Access(shape, p.Name, at)));
                    return;
                case "anon":
                    foreach (var p in ((JObject)shape["members"]).Properties()) Flatten((JObject)p.Value, S(((JObject)p.Value)["s"]) == "value" ? prefix + p.Name : prefix + p.Name + "_", items, names, at);
                    return;
                case "group": throw Fail("R-LINQ-TYPE", "A group has to be projected (select g.Key, g.Count(), …) before it's a result.", at);
                default: throw Fail("R-LINQ-TYPE", "This value can't be a query's column.", at);
            }
        }
        JObject Rebuild(JObject shape, string prefix, string alias, List<(string name, JToken e)> items, ref int next) {
            switch (S(shape["s"])) {
                case "value": {
                    var item = items[next++];
                    var c = new JObject { ["kind"] = "column", ["source"] = alias, ["name"] = item.name };
                    if (S(item.e["type"]) != null) c["type"] = S(item.e["type"]);
                    return Val(c);
                }
                case "row": {
                    var map = new JObject();
                    foreach (var p in ((JObject)shape["map"]).Properties()) {
                        var item = items[next++];
                        map[p.Name] = new JObject { ["col"] = item.name, ["type"] = S(item.e["type"]) };
                    }
                    return new JObject { ["s"] = "row", ["alias"] = alias, ["map"] = map, ["table"] = S(shape["table"]) };
                }
                default: {
                    var members = new JObject();
                    foreach (var p in ((JObject)shape["members"]).Properties()) members[p.Name] = Rebuild((JObject)p.Value, "", alias, items, ref next);
                    var o = new JObject { ["s"] = "anon", ["members"] = members };
                    if (B(shape["transparent"])) o["transparent"] = true;
                    return o;
                }
            }
        }
        JObject Finalize(JObject q, JToken at) {
            if (q["setop"] != null) return (JObject)q["setop"];
            if (B(q["pending"])) NameQuery(q, S(q["shape"]["table"])?.ToLowerInvariant().Substring(0, 1) ?? "t");
            if (B(q["grouped"]) && !B(q["projected"])) throw Fail("R-LINQ-TYPE", "A group has to be projected (select g.Key, g.Count(), …) before it's a result.", at);
            var items = new List<(string name, JToken e)>();
            Flatten((JObject)q["shape"], "", items, new HashSet<string>(ci), at);
            var sel = new JObject { ["kind"] = "select" };
            if (B(q["distinct"])) sel["distinct"] = true;
            if (q["top"] != null) sel["top"] = q["top"].DeepClone();
            sel["items"] = new JArray(items.Select(i => new JObject { ["name"] = i.name, ["expr"] = i.e.DeepClone() }));
            sel["from"] = q["from"].DeepClone();
            var where = AndOf(((JArray)q["where"]).Select(x => x.DeepClone()));
            if (where != null) sel["where"] = where;
            if (q["groupBy"] is JArray gb && gb.Count > 0) sel["groupBy"] = gb.DeepClone();
            if (q["having"] is JArray hv && hv.Count > 0) sel["having"] = AndOf(hv.Select(x => x.DeepClone()));
            if (q["orderBy"] is JArray ob && ob.Count > 0) sel["orderBy"] = ob.DeepClone();
            if (q["offset"] != null) sel["offset"] = q["offset"].DeepClone();
            if (q["fetch"] != null) sel["fetch"] = q["fetch"].DeepClone();
            return sel;
        }
        JObject Wrap(JObject q, string name, JToken at) {
            // A derived table's rows have no order unless it takes TOP or OFFSET of them.
            if (q["top"] == null && q["offset"] == null) q.Remove("orderBy");
            var model = Finalize(q, at);
            var items = new List<(string name, JToken e)>();
            if (q["setop"] != null) {
                var first = model; while (S(first["kind"]) == "setop") first = (JObject)first["left"];
                var shapeOf = new JObject { ["s"] = "anon", ["members"] = new JObject() };
                foreach (var it in ((JArray)first["items"]).OfType<JObject>()) { items.Add((S(it["name"]), it["expr"])); shapeOf["members"][S(it["name"])] = Val(it["expr"]); }
                // A set operation of single values (Select(x => x.Col)) stays a single value.
                q["shape"] = S(q["shape"]?["s"]) == "value" && items.Count == 1 ? Val(items[0].e) : shapeOf;
            }
            else Flatten((JObject)q["shape"], "", items, new HashSet<string>(ci), at);
            var alias = Unique(name ?? "t");
            int next = 0;
            var shape = Rebuild((JObject)q["shape"], "", alias, items, ref next);
            return new JObject { ["from"] = new JObject { ["kind"] = "derived", ["query"] = model, ["alias"] = alias }, ["where"] = new JArray(), ["shape"] = shape, ["single"] = true };
        }
        bool Limited(JObject q) { return q["top"] != null || q["offset"] != null; }
        // Before an operator: the query itself, or wrapped when the operator can't be said at its level.
        JObject Prepare(JObject q, string op, string name, JToken at) {
            bool setop = q["setop"] != null, grouped = B(q["grouped"]), distinct = B(q["distinct"]), limited = Limited(q);
            bool wrap;
            switch (op) {
                case "source": wrap = setop || grouped || limited || distinct; break;
                case "where": case "select": wrap = setop || limited || distinct; break;
                case "orderby": case "skip": case "distinct": wrap = setop || limited; break;
                case "take": wrap = setop || q["top"] != null || q["fetch"] != null; break;
                case "group": wrap = setop || grouped || limited || distinct; break;
                default: wrap = false; break;
            }
            return wrap ? Wrap(q, name, at) : q;
        }
        Dictionary<string, JObject> With(Dictionary<string, JObject> env, string name, JObject shape) { var e = new Dictionary<string, JObject>(env, StringComparer.Ordinal); e[name] = shape; return e; }
        Dictionary<string, JObject> EnvOf(JObject q, Dictionary<string, JObject> env) {
            var e = new Dictionary<string, JObject>(env, StringComparer.Ordinal);
            if (B(q["shape"]["transparent"])) foreach (var p in ((JObject)q["shape"]["members"]).Properties()) e[p.Name] = (JObject)p.Value;
            return e;
        }
        // A one-parameter lambda argument.
        JObject Lambda(JToken a, int arity, string what) {
            if (T(a) != "lambda" || ((JArray)a["params"]).Count != arity) throw Fail("R-LINQ-PARSE", what + " takes a lambda (x => …).", a);
            return (JObject)a;
        }
        string Param0(JObject lambda) { return (string)((JArray)lambda["params"])[0]; }

        Func<JToken, Dictionary<string, JObject>, int, JObject> lower = null;
        JToken V(JToken a, Dictionary<string, JObject> env, int d) {
            var sh = lower(a, env, d);
            switch (S(sh["s"])) {
                case "value": return sh["e"];
                case "row": throw Fail("R-LINQ-TYPE", "A whole row isn't a value here; name a column.", a);
                case "query": throw Fail("R-LINQ-TYPE", "A query isn't a value here; use Count(), Any(), FirstOrDefault(), … on it.", a);
                case "cmp": throw Fail("R-LINQ-TYPE", "string.Compare(…) is only supported compared with 0.", a);
                default: throw Fail("R-LINQ-TYPE", "This isn't a value.", a);
            }
        }
        JObject Q(JToken a, Dictionary<string, JObject> env, int d) {
            var sh = lower(a, env, d);
            if (S(sh["s"]) != "query") throw Fail("R-LINQ-TYPE", "Expected a query (Db.Table, or a query over one).", a);
            return (JObject)sh["q"];
        }
        // The condition a lambda body or where clause states, with EF's meaning.
        JToken P(JToken a, Dictionary<string, JObject> env, int d) { return V(a, env, d); }

        // A scalar over a query's rows: COUNT, SUM, … (EF's Sum is 0 over no rows and over only NULLs: COALESCE(SUM(x), 0)).
        JObject Over(JObject q, string fn, JToken lambda, bool sqlSum, Dictionary<string, JObject> env, JToken at, int d) {
            var name = lambda != null ? Param0((JObject)lambda) : null;
            // q.Select(x => v).Distinct().Count() (or Sum, …) is the aggregate of DISTINCT v.
            if (B(q["distinct"]) && lambda == null && !B(q["grouped"]) && !Limited(q) && q["setop"] == null && S(q["shape"]["s"]) == "value" && fn != "any" && fn != "firstOrDefault") {
                var dagg = new JObject { ["kind"] = "aggregate", ["fn"] = fn, ["arg"] = AvgArg(fn, q["shape"]["e"]), ["distinct"] = true };
                q.Remove("distinct"); q["shape"] = Val(dagg); q["projected"] = true;
                JToken dsub = new JObject { ["kind"] = "subquery", ["query"] = Finalize(q, at) };
                return Val(fn == "sum" && !sqlSum ? CallOf("coalesce", dsub, Lit("int", "0")) : dsub);
            }
            // A projection is pure (its values are the rows' expressions), so a lambda over it reads through; groups, DISTINCT,
            // TOP and set operations change which rows there are, so those are counted as a derived table.
            if (B(q["grouped"]) || B(q["distinct"]) || Limited(q) || q["setop"] != null) q = Wrap(q, name, at);
            if (name != null) NameQuery(q, name);
            JToken arg = null;
            if (lambda != null) {
                var inner = With(env, name, (JObject)q["shape"]);
                if (fn == "count" || fn == "countBig" || fn == "any" || fn == "firstOrDefault") ((JArray)q["where"]).Add(P(lambda["body"], inner, d + 1));
                else arg = V(lambda["body"], inner, d + 1);
            }
            switch (fn) {
                case "any": q["shape"] = Val(Lit("int", "1")); q["projected"] = true; return Val(new JObject { ["kind"] = "exists", ["query"] = Finalize(q, at), ["not"] = false });
                case "firstOrDefault": {
                    if (S(q["shape"]["s"]) != "value") throw Fail("R-LINQ-TYPE", "FirstOrDefault() of a whole row isn't a value; select one column first.", at);
                    q["top"] = new JObject { ["count"] = Lit("int", "1") };
                    return Val(new JObject { ["kind"] = "subquery", ["query"] = Finalize(q, at) });
                }
            }
            if (arg == null && fn != "count" && fn != "countBig") {
                if (S(q["shape"]["s"]) != "value") throw Fail("R-LINQ-TYPE", "Sum, Min, Max and Average need a selector (x => x.Qty) over rows.", at);
                arg = q["shape"]["e"];
            }
            var agg = new JObject { ["kind"] = "aggregate", ["fn"] = fn };
            if (arg != null && fn != "count" && fn != "countBig") agg["arg"] = AvgArg(fn, arg);
            q["shape"] = Val(agg); q["projected"] = true;
            JToken sub = new JObject { ["kind"] = "subquery", ["query"] = Finalize(q, at) };
            if (fn == "sum" && !sqlSum) sub = CallOf("coalesce", sub, Lit("int", "0"));
            return Val(sub);
        }
        // EF averages whole numbers as float (AVG(CAST(x AS float))); SQL's AVG of an int is an int.
        JToken AvgArg(string fn, JToken arg) {
            var type = S(arg["type"]);
            if (fn == "avg" && (type == "int" || type == "long" || type == "short" || type == "byte"))
                return new JObject { ["kind"] = "cast", ["operand"] = arg, ["to"] = new JObject { ["type"] = "double" } };
            return arg;
        }
        // An aggregate over a group's rows (the query is grouped; the group variable's element shape binds the lambda).
        JObject GroupAgg(JObject group, string fn, JToken lambda, bool distinct, JToken selector, bool sqlSum, Dictionary<string, JObject> env, JToken at, int d) {
            JToken arg = null;
            if (selector != null) arg = selector;
            if (lambda != null) {
                var inner = With(env, Param0((JObject)lambda), (JObject)group["elem"]);
                var body = lambda["body"];
                if (fn == "count" || fn == "countBig") {
                    // COUNT(x) as the writer says it (g.Count(r => r.x != null)); any other condition counts its rows.
                    if (T(body) == "binary" && S(body["op"]) == "!=" && T(body["right"]) == "lit" && S(body["right"]["type"]) == "null") {
                        // g.Count(x => x != null) over an outer join's rows: COUNT of a column its rows never have NULL.
                        var counted = lower(body["left"], inner, d + 1);
                        arg = S(counted["s"]) == "row" ? RowIsNull(counted, true, body)["operand"] : V(body["left"], inner, d + 1);
                    }
                    else arg = new JObject { ["kind"] = "case", ["whens"] = new JArray(new JObject { ["when"] = P(body, inner, d + 1), ["then"] = Lit("int", "1") }) };
                }
                else arg = V(body, inner, d + 1);
            }
            var agg = new JObject { ["kind"] = "aggregate", ["fn"] = fn };
            if (arg != null) agg["arg"] = AvgArg(fn, arg);
            if (distinct) agg["distinct"] = true;
            // A group has rows, so SUM is NULL only when every value is NULL, where EF says 0.
            if (fn == "sum" && !sqlSum && (arg == null || Nullable(arg))) return Val(CallOf("coalesce", agg, Lit("int", "0")));
            return Val(agg);
        }
        bool IsSumGuard(JToken cond) {
            // The writer's SQL SUM: (rows.Count(…) == 0 ? (T?)null : rows.Sum(…)).
            if (T(cond) != "cond" || T(cond["test"]) != "binary" || S(cond["test"]["op"]) != "==") return false;
            var count = cond["test"]["left"]; var zero = cond["test"]["right"];
            if (T(count) != "call" || T(count["target"]) != "member" || S(count["target"]["name"]) != "Count" || T(zero) != "lit" || S(zero["value"]) != "0") return false;
            var then = cond["then"]; while (T(then) == "cast") then = then["operand"];
            if (T(then) != "lit" || S(then["type"]) != "null") return false;
            var sum = cond["else"];
            // rows.Select(x => (T?)x.v).Count(v => v != null) counts the same rows as rows.Count(x => x.v != null).
            var counted = count["target"]["target"];
            if (T(counted) == "call" && T(counted["target"]) == "member" && S(counted["target"]["name"]) == "Select") counted = counted["target"]["target"];
            return T(sum) == "call" && T(sum["target"]) == "member" && S(sum["target"]["name"]) == "Sum" && AstKey(sum["target"]["target"]) == AstKey(counted);
        }

        // Method calls on a query.
        JObject QueryMethod(JObject q, string name, JArray args, JObject at, Dictionary<string, JObject> env, int d, bool sqlSum) {
            JObject Out(JObject x) { return new JObject { ["s"] = "query", ["q"] = x }; }
            switch (name) {
                case "AsNoTracking": case "AsQueryable": case "AsNoTrackingWithIdentityResolution": return Out(q);
                case "ToList": case "ToArray": case "AsEnumerable": case "ToDictionary": case "ToLookup": case "ToListAsync": case "AsAsyncEnumerable":
                    throw Fail("R-LINQ-CLIENT", name + "() runs the query in C#; Fetch runs the query itself, so leave it out.", at);
                case "Where": {
                    var l = Lambda(args.FirstOrDefault(), 1, "Where"); var n = Param0(l);
                    q = Prepare(q, "where", n, at); NameQuery(q, n);
                    var cond = P(l["body"], With(env, n, (JObject)q["shape"]), d + 1);
                    if (B(q["grouped"])) { if (q["having"] == null) q["having"] = new JArray(); ((JArray)q["having"]).Add(cond); }
                    else ((JArray)q["where"]).Add(cond);
                    return Out(q);
                }
                case "Select": {
                    var l = Lambda(args.FirstOrDefault(), 1, "Select"); var n = Param0(l);
                    q = Prepare(q, "select", n, at); NameQuery(q, n);
                    q["shape"] = lower(l["body"], With(env, n, (JObject)q["shape"]), d + 1); q["projected"] = true;
                    if (S(q["shape"]["s"]) == "query") throw Fail("R-LINQ-TYPE", "A query inside Select (a nested collection) isn't supported.", at);
                    return Out(q);
                }
                case "OrderBy": case "OrderByDescending": case "ThenBy": case "ThenByDescending": {
                    var l = Lambda(args.FirstOrDefault(), 1, name); var n = Param0(l);
                    // A set operation sorts by its result columns (r => r.Num), as SQL's ORDER BY after UNION.
                    bool whole = T(l["body"]) == "id" && S(l["body"]["name"]) == n && S(q["shape"]["s"]) == "value";
                    if (q["setop"] != null && q["setop"]["offset"] == null && (whole || T(l["body"]) == "member" && T(l["body"]["target"]) == "id" && S(l["body"]["target"]["name"]) == n)) {
                        var setop = (JObject)q["setop"];
                        if (name.StartsWith("OrderBy", StringComparison.Ordinal) || setop["orderBy"] == null) setop["orderBy"] = new JArray();
                        var firstBranch = (JObject)setop; while (S(firstBranch["kind"]) == "setop") firstBranch = (JObject)firstBranch["left"];
                        var column = whole ? S(firstBranch["items"][0]["name"]) : S(l["body"]["name"]);
                        var setKey = new JObject { ["expr"] = new JObject { ["kind"] = "column", ["name"] = column } };
                        if (name.EndsWith("Descending", StringComparison.Ordinal)) setKey["desc"] = true;
                        ((JArray)setop["orderBy"]).Add(setKey);
                        return Out(q);
                    }
                    q = Prepare(q, "orderby", n, at); NameQuery(q, n);
                    var key = V(l["body"], With(env, n, (JObject)q["shape"]), d + 1);
                    if (name.StartsWith("OrderBy", StringComparison.Ordinal) || q["orderBy"] == null) q["orderBy"] = new JArray();
                    var item = new JObject { ["expr"] = key }; if (name.EndsWith("Descending", StringComparison.Ordinal)) item["desc"] = true;
                    ((JArray)q["orderBy"]).Add(item);
                    return Out(q);
                }
                case "Take": {
                    if (args.Count != 1) throw Fail("R-LINQ-PARSE", "Take takes one count.", at);
                    // The writer's TOP p PERCENT: q.Take((int)Math.Ceiling(q.Count() * (decimal)p / 100m)).
                    var arg = args[0];
                    if (T(arg) == "cast" && S(arg["type"]) == "int" && T(arg["operand"]) == "call" && Dotted(arg["operand"]["target"]) == "Math.Ceiling") {
                        var inside = arg["operand"]["args"].FirstOrDefault();
                        if (T(inside) == "binary" && S(inside["op"]) == "/" && T(inside["right"]) == "lit" && S(inside["right"]["value"]) == "100" && T(inside["left"]) == "binary" && S(inside["left"]["op"]) == "*") {
                            var count = inside["left"]["left"]; var pct = inside["left"]["right"]; while (T(pct) == "cast") pct = pct["operand"];
                            if (T(count) == "call" && T(count["target"]) == "member" && S(count["target"]["name"]) == "Count" && ((JArray)count["args"]).Count == 0 && AstKey(count["target"]["target"]) == AstKey(((JObject)at["target"])["target"])) {
                                q = Prepare(q, "take", null, at);
                                q["top"] = new JObject { ["count"] = V(pct, env, d + 1), ["percent"] = true };
                                return Out(q);
                            }
                        }
                    }
                    if (q["setop"] != null && q["setop"]["offset"] != null && q["setop"]["fetch"] == null) { q["setop"]["fetch"] = V(arg, env, d + 1); return Out(q); }
                    q = Prepare(q, "take", null, at);
                    var n = V(arg, env, d + 1);
                    if (q["offset"] != null) q["fetch"] = n; else q["top"] = new JObject { ["count"] = n };
                    return Out(q);
                }
                case "Skip": {
                    if (args.Count != 1) throw Fail("R-LINQ-PARSE", "Skip takes one count.", at);
                    if (q["setop"] != null && q["setop"]["orderBy"] != null && q["setop"]["offset"] == null) { q["setop"]["offset"] = V(args[0], env, d + 1); return Out(q); }
                    q = Prepare(q, "skip", null, at);
                    q["offset"] = V(args[0], env, d + 1);
                    return Out(q);
                }
                case "Distinct": {
                    if (args.Count != 0) throw Fail("R-LINQ-CALL", "Distinct with a comparer isn't supported.", at);
                    q = Prepare(q, "distinct", null, at); q["distinct"] = true;
                    if (S(q["shape"]["s"]) == "row" && !B(q["projected"])) q["projected"] = true;
                    return Out(q);
                }
                case "GroupBy": {
                    var key = Lambda(args.FirstOrDefault(), 1, "GroupBy"); var n = Param0(key);
                    if (args.Count > 2) throw Fail("R-LINQ-CALL", "GroupBy with a result selector or comparer isn't supported; Select after it.", at);
                    q = Prepare(q, "group", n, at); NameQuery(q, n);
                    var inner = With(env, n, (JObject)q["shape"]);
                    var keyShape = lower(key["body"], inner, d + 1);
                    var elem = (JObject)q["shape"];
                    if (args.Count == 2) { var el = Lambda(args[1], 1, "GroupBy's element selector"); elem = lower(el["body"], With(env, Param0(el), (JObject)q["shape"]), d + 1); }
                    q["groupBy"] = GroupKeys(keyShape, at);
                    q["shape"] = new JObject { ["s"] = "group", ["key"] = keyShape, ["elem"] = elem };
                    q["grouped"] = true; q["projected"] = false;
                    return Out(q);
                }
                case "Join": case "GroupJoin": {
                    // outer.Join(inner, o => key, i => key, (o, i) => result); GroupJoin's result gets the matching inner rows
                    // as a query (Count(), Sum(…), or .SelectMany(x => x.rows.DefaultIfEmpty(), …) for a left join).
                    if (args.Count != 4) throw Fail("R-LINQ-CALL", name + " takes the other query, two key selectors and a result selector.", at);
                    var outerKey = Lambda(args[1], 1, name + "'s outer key"); var innerKey = Lambda(args[2], 1, name + "'s inner key"); var result = Lambda(args[3], 2, name + "'s result");
                    var on = Param0(outerKey); var inn = Param0(innerKey);
                    q = Prepare(q, "source", on, at); NameQuery(q, on);
                    var outerShape = (JObject)q["shape"];
                    var inner = SourceQuery(args[0], env, inn, d + 1);
                    NameQuery(inner, inn);
                    if (!Joinable(inner)) inner = Wrap(inner, inn, at);
                    var keys = JoinKeys(lower(outerKey["body"], With(env, on, outerShape), d + 1), lower(innerKey["body"], With(env, inn, (JObject)inner["shape"]), d + 1), at);
                    inner["where"] = new JArray(new[] { keys }.Concat(((JArray)inner["where"]).Select(x => x.DeepClone())));
                    var rp = (JArray)result["params"];
                    JObject second;
                    if (name == "Join") { var added = AddSource(q, inner, inn, at, d); q = added.q; second = added.shape; }
                    else second = new JObject { ["s"] = "query", ["q"] = inner };
                    q["shape"] = lower(result["body"], With(With(env, (string)rp[0], outerShape), (string)rp[1], second), d + 1); q["projected"] = true;
                    return Out(q);
                }
                case "SelectMany": {
                    // q.SelectMany(x => rows [, (x, y) => result]): from x in q from y in rows select result.
                    if (args.Count < 1 || args.Count > 2) throw Fail("R-LINQ-CALL", "SelectMany takes a collection selector and optionally a result selector.", at);
                    var coll = Lambda(args[0], 1, "SelectMany"); var xn = Param0(coll);
                    var result = args.Count == 2 ? Lambda(args[1], 2, "SelectMany's result") : null;
                    var yn = result != null ? (string)result["params"][1] : "t";
                    q = Prepare(q, "source", xn, at); NameQuery(q, xn);
                    var before = (JObject)q["shape"];
                    var inner = SourceQuery(coll["body"], With(env, xn, before), yn, d + 1);
                    var added = AddSource(q, inner, yn, at, d);
                    q = added.q;
                    q["shape"] = result != null ? lower(result["body"], With(With(env, (string)result["params"][0], before), yn, added.shape), d + 1) : added.shape;
                    q["projected"] = true;
                    return Out(q);
                }
                case "Count": case "LongCount": case "Any":
                    if (args.Count > 1) throw Fail("R-LINQ-CALL", name + " takes at most a condition.", at);
                    return Over(q, name == "Count" ? "count" : name == "LongCount" ? "countBig" : "any", args.Count == 1 ? Lambda(args[0], 1, name) : null, sqlSum, env, at, d);
                case "Sum": case "Min": case "Max": case "Average":
                    if (args.Count > 1) throw Fail("R-LINQ-CALL", name + " takes at most a selector.", at);
                    return Over(q, name == "Average" ? "avg" : name.ToLowerInvariant(), args.Count == 1 ? Lambda(args[0], 1, name) : null, sqlSum, env, at, d);
                case "All": {
                    // All(p) is NOT EXISTS (rows where !p), with ! as C# means it.
                    var l = Lambda(args.FirstOrDefault(), 1, "All"); var n = Param0(l);
                    if (B(q["grouped"]) || B(q["distinct"]) || Limited(q) || q["setop"] != null) q = Wrap(q, n, at);
                    NameQuery(q, n);
                    ((JArray)q["where"]).Add(Not(P(l["body"], With(env, n, (JObject)q["shape"]), d + 1)));
                    q["shape"] = Val(Lit("int", "1")); q["projected"] = true;
                    return Val(new JObject { ["kind"] = "exists", ["query"] = Finalize(q, at), ["not"] = true });
                }
                case "FirstOrDefault": case "First": case "SingleOrDefault": case "Single":
                    if (args.Count > 1) throw Fail("R-LINQ-CALL", name + " takes at most a condition.", at);
                    return Over(q, "firstOrDefault", args.Count == 1 ? Lambda(args[0], 1, name) : null, sqlSum, env, at, d);
                case "Contains": {
                    if (args.Count != 1) throw Fail("R-LINQ-CALL", "Contains takes one value.", at);
                    var v = V(args[0], env, d + 1);
                    if (B(q["grouped"]) && !B(q["projected"])) throw Fail("R-LINQ-TYPE", "Contains on groups isn't supported.", at);
                    if (S(q["shape"]["s"]) != "value") throw Fail("R-LINQ-TYPE", "Contains needs a query of one column (Select(x => x.Col) first).", at);
                    return Val(new JObject { ["kind"] = "in", ["operand"] = v, ["query"] = Finalize(q, at), ["not"] = false });
                }
                case "DefaultIfEmpty": {
                    if (args.Count != 0) throw Fail("R-LINQ-CALL", "DefaultIfEmpty with a default value isn't supported.", at);
                    q["defaultIfEmpty"] = true; return Out(q);
                }
                case "Concat": case "Union": case "Except": case "Intersect": {
                    if (args.Count != 1) throw Fail("R-LINQ-CALL", name + " takes one query.", at);
                    var other = Q(args[0], env, d + 1);
                    var node = new JObject { ["kind"] = "setop", ["op"] = name == "Concat" || name == "Union" ? "union" : name.ToLowerInvariant(), ["left"] = Finalize(q, at), ["right"] = Finalize(other, at) };
                    if (name == "Concat") node["all"] = true;
                    return Out(new JObject { ["setop"] = node, ["where"] = new JArray(), ["shape"] = q["shape"] });
                }
                default: throw Fail("R-LINQ-CALL", name + "() isn't in the supported LINQ (docs/languages/LINQ.md).", at);
            }
        }
        JArray GroupKeys(JObject key, JToken at) {
            var list = new JArray();
            switch (S(key["s"])) {
                case "value": list.Add(key["e"].DeepClone()); break;
                case "anon":
                    foreach (var p in ((JObject)key["members"]).Properties()) {
                        if (S(((JObject)p.Value)["s"]) != "value") throw Fail("R-LINQ-TYPE", "A group key's members must be values.", at);
                        list.Add(p.Value["e"].DeepClone());
                    }
                    break;
                default: throw Fail("R-LINQ-TYPE", "Group by a value or an anonymous object of values.", at);
            }
            return list;
        }

        // Query syntax: from … in … [from | join | let | where | orderby]* (select | group) [into x …].
        JObject QuerySyntax(JObject a, Dictionary<string, JObject> env, int d) {
            var firstName = S(a["name"]);
            var q = SourceQuery(a["source"], env, firstName, d + 1);
            NameQuery(q, firstName);
            if (!Joinable(q)) q = Wrap(q, firstName, a["source"]);
            q = WithShape(q, new JObject { ["s"] = "anon", ["transparent"] = true, ["members"] = new JObject { [firstName] = q["shape"] } });
            return new JObject { ["s"] = "query", ["q"] = Clauses(q, (JObject)a["body"], env, d + 1) };
        }
        JObject WithShape(JObject q, JObject shape) { q["shape"] = shape; return q; }
        JObject Clauses(JObject q, JObject body, Dictionary<string, JObject> env, int d) {
            tpCore.deeper(d);
            foreach (var c in ((JArray)body["clauses"]).OfType<JObject>()) {
                switch (T(c)) {
                    case "from": case "join": {
                        var name = S(c["name"]);
                        q = Prepare(q, "source", null, c);
                        var outer = EnvOf(q, env);
                        var inner = SourceQuery(c["source"], outer, name, d + 1);
                        NameQuery(inner, name);
                        if (T(c) == "join") {
                            if (B(inner["defaultIfEmpty"])) throw Fail("R-LINQ-TYPE", "join … in ….DefaultIfEmpty() isn't supported; use join … into g, then from x in g.DefaultIfEmpty().", c);
                            if (!Joinable(inner)) inner = Wrap(inner, name, c);
                            var own = With(env, name, (JObject)inner["shape"]);
                            var keys = JoinKeys(lower(c["left"], outer, d + 1), lower(c["right"], own, d + 1), c);
                            inner["where"] = new JArray(new[] { keys }.Concat(((JArray)inner["where"]).Select(x => x.DeepClone())));
                            // join … into g: g is the inner rows that match, a query (g.Count(), from x in g.DefaultIfEmpty(), …).
                            if (c["into"] != null) { q["shape"]["members"][S(c["into"])] = new JObject { ["s"] = "query", ["q"] = inner }; continue; }
                        }
                        var added = AddSource(q, inner, name, c, d);
                        q = added.q;
                        q["shape"]["members"][name] = added.shape;
                        break;
                    }
                    case "let": {
                        var shape = lower(c["expr"], EnvOf(q, env), d + 1);
                        q["shape"]["members"][S(c["name"])] = shape;
                        break;
                    }
                    case "where": {
                        q = Prepare(q, "where", null, c);
                        var cond = P(c["expr"], EnvOf(q, env), d + 1);
                        if (B(q["grouped"])) { if (q["having"] == null) q["having"] = new JArray(); ((JArray)q["having"]).Add(cond); }
                        else ((JArray)q["where"]).Add(cond);
                        break;
                    }
                    case "orderby": {
                        q = Prepare(q, "orderby", null, c);
                        var keys = new JArray();
                        foreach (var k in ((JArray)c["keys"]).OfType<JObject>()) {
                            var item = new JObject { ["expr"] = V(k["expr"], EnvOf(q, env), d + 1) }; if (B(k["desc"])) item["desc"] = true; keys.Add(item);
                        }
                        q["orderBy"] = keys;
                        break;
                    }
                }
            }
            var end = (JObject)body["end"];
            if (T(end) == "select") {
                q = Prepare(q, "select", null, end);
                var shape = lower(end["expr"], EnvOf(q, env), d + 1);
                if (S(shape["s"]) == "query") throw Fail("R-LINQ-TYPE", "A query inside select (a nested collection) isn't supported.", end);
                q["shape"] = shape; q["projected"] = true;
            }
            else {
                q = Prepare(q, "group", null, end);
                var inner = EnvOf(q, env);
                var key = lower(end["key"], inner, d + 1);
                var elem = lower(end["elem"], inner, d + 1);
                q["groupBy"] = GroupKeys(key, end);
                q["shape"] = new JObject { ["s"] = "group", ["key"] = key, ["elem"] = elem };
                q["grouped"] = true; q["projected"] = false;
            }
            if (body["into"] != null) {
                var name = S(body["into"]);
                q["shape"] = new JObject { ["s"] = "anon", ["transparent"] = true, ["members"] = new JObject { [name] = q["shape"] } };
                q["intoGroup"] = B(q["grouped"]) && !B(q["projected"]);
                return Clauses(q, (JObject)body["then"], env, d + 1);
            }
            return q;
        }
        // Adds a source to a query's FROM (from, join, Join, SelectMany): a plain table or filtered one joins on its filter
        // (LEFT with DefaultIfEmpty); an uncorrelated query becomes a derived table; a correlated one that takes the first
        // rows of each outer row (….OrderBy(…).Take(n)) is SQL's APPLY, said with ROW_NUMBER (Apply). Returns the query and
        // the new source's shape; the caller decides what the query's rows are now.
        (JObject q, JObject shape) AddSource(JObject q, JObject inner, string name, JToken at, int d) {
            NameQuery(inner, name);
            bool left = B(inner["defaultIfEmpty"]);
            if (!Joinable(inner)) inner = Correlated(inner, q) ? Apply(inner, q, name, at) : Wrap(inner, name, at);
            var on = AndOf(((JArray)inner["where"]).Select(x => x.DeepClone()));
            var type = left ? "left" : on == null ? "cross" : "inner";
            if (left && on == null) on = Cmp("eq", Lit("int", "1"), Lit("int", "1"));
            // APPLY's "the first n rows": in the join for a left join, in WHERE otherwise (where the writer looks for it).
            if (inner["applyFilter"] != null) {
                if (left) on = AndOf(new[] { on, inner["applyFilter"].DeepClone() });
                else { ((JArray)q["where"]).Add(inner["applyFilter"].DeepClone()); if (type == "cross") { type = "inner"; on = Cmp("eq", Lit("int", "1"), Lit("int", "1")); } }
            }
            var join = new JObject { ["kind"] = "join", ["type"] = type, ["left"] = q["from"], ["right"] = inner["from"] };
            if (on != null) join["on"] = on;
            q["from"] = join;
            q["single"] = false;
            var shape = (JObject)inner["shape"];
            if (type == "left") { shape = (JObject)shape.DeepClone(); MarkNulls(shape); }
            return (q, shape);
        }
        // APPLY: a source over the outer rows that takes the first n of its rows (….Where(r => r.k == outer.k).OrderBy(o)
        // .Take(n)). With the outer rows met only by equalities, it's the rows numbered by k in the order o, up to n:
        // ROW_NUMBER() OVER (PARTITION BY k ORDER BY o) <= n, joined on k. Ties pick arbitrary rows in both.
        JObject Apply(JObject inner, JObject outer, string name, JToken at) {
            Exception No(string why) { return Fail("R-APPLY", "A from over a query that uses the outer rows is an APPLY; " + why, at); }
            if (inner["setop"] != null || B(inner["grouped"]) || B(inner["distinct"]) || !B(inner["single"])) throw No("only a filtered, ordered Take(n) of one table is supported.");
            if (inner["top"] == null || inner["offset"] != null || B(inner["top"]["percent"])) throw No("only ….OrderBy(…).Take(n) is supported.");
            if (!(inner["orderBy"] is JArray order) || order.Count == 0) throw No("Take(n) needs an OrderBy first, or which rows it takes isn't defined.");
            var outerAliases = new HashSet<string>(ci);
            foreach (var o in Descendants(outer["from"])) if (S(o["alias"]) != null && S(o["kind"]) != "column") outerAliases.Add(S(o["alias"]));
            bool UsesOuter(JToken e) { return Descendants(e).Any(o => S(o["kind"]) == "column" && outerAliases.Contains(S(o["source"]) ?? "")); }
            var local = new List<JToken>(); var keys = new List<(JToken inner, JToken outer, string op)>();
            foreach (var w in ((JArray)inner["where"]).SelectMany(x => S(x["kind"]) == "and" ? ((JArray)x["args"]).ToList() : new List<JToken> { x })) {
                if (!UsesOuter(w)) { local.Add(w); continue; }
                var op = S(w["op"]);
                if (S(w["kind"]) != "compare" || op != "eq" && op != "isNotDistinctFrom") throw No("the outer rows may only be met with == (…Where(r => r.Key == outer.Key)).");
                if (!UsesOuter(w["left"]) && UsesOuter(w["right"]) && !UsesOuter(w["left"])) keys.Add((w["left"], w["right"], op));
                else if (!UsesOuter(w["right"]) && UsesOuter(w["left"])) keys.Add((w["right"], w["left"], op));
                else throw No("each == must have the inner row on one side and the outer row on the other.");
            }
            if (UsesOuter(inner["shape"]) || UsesOuter(order) || UsesOuter(inner["top"])) throw No("only the Where may use the outer rows.");
            var count = inner["top"]["count"].DeepClone();
            inner.Remove("top"); inner.Remove("orderBy");
            inner["where"] = new JArray(local.Select(x => x.DeepClone()));
            var sel = Finalize(inner, at);
            var itemsArr = (JArray)sel["items"];
            var names = new HashSet<string>(itemsArr.Select(i => S(i["name"])), ci);
            string Claim(string n) { while (!names.Add(n)) n = n + "_"; return n; }
            var keyNames = keys.Select((k, i) => Claim("K" + (i + 1).ToString(inv))).ToList();
            for (int i = 0; i < keys.Count; i++) itemsArr.Add(new JObject { ["name"] = keyNames[i], ["expr"] = keys[i].inner.DeepClone() });
            var rnName = Claim("rn");
            itemsArr.Add(new JObject { ["name"] = rnName, ["expr"] = new JObject { ["kind"] = "window", ["fn"] = "rowNumber", ["partitionBy"] = new JArray(keys.Select(k => k.inner.DeepClone())), ["orderBy"] = order.DeepClone() } });
            var alias = Unique(name);
            var items = new List<(string name, JToken e)>();
            Flatten((JObject)inner["shape"], "", items, new HashSet<string>(ci), at);
            int next = 0;
            var shape = Rebuild((JObject)inner["shape"], "", alias, items, ref next);
            var on = new JArray(keys.Select((k, i) => (JToken)Cmp(k.op, k.outer.DeepClone(), new JObject { ["kind"] = "column", ["source"] = alias, ["name"] = keyNames[i] })));
            return new JObject { ["from"] = new JObject { ["kind"] = "derived", ["query"] = sel, ["alias"] = alias }, ["where"] = on, ["shape"] = shape, ["single"] = true,
                ["applyFilter"] = Cmp("le", new JObject { ["kind"] = "column", ["source"] = alias, ["name"] = rnName }, count) };
        }
        // A from's source: X.Where(x => …)[.DefaultIfEmpty()] filters X's rows, so when X isn't a plain table it becomes a
        // derived table first, and the filter stays a filter (the join's ON), not a HAVING.
        JObject SourceQuery(JToken src, Dictionary<string, JObject> env, string name, int d) {
            tpCore.deeper(d);
            if (T(src) == "call" && T(src["target"]) == "member" && S(src["target"]["name"]) == "DefaultIfEmpty" && ((JArray)src["args"]).Count == 0) {
                var q = SourceQuery(src["target"]["target"], env, name, d + 1); q["defaultIfEmpty"] = true; return q;
            }
            if (T(src) == "call" && T(src["target"]) == "member" && S(src["target"]["name"]) == "Where" && ((JArray)src["args"]).Count == 1 && T(src["args"][0]) == "lambda") {
                var q = SourceQuery(src["target"]["target"], env, name, d + 1);
                var l = (JObject)src["args"][0];
                if (!Joinable(q)) q = Wrap(q, Param0(l), src);
                return (JObject)QueryMethod(q, "Where", (JArray)src["args"], (JObject)src, env, d, false)["q"];
            }
            return Q(src, env, d + 1);
        }
        // A query that can be a join's right side as it is: one table or derived table, with at most a filter.
        bool Joinable(JObject q) { return q["setop"] == null && B(q["single"]) && !B(q["projected"]) && !B(q["grouped"]) && !Limited(q) && !B(q["distinct"]); }
        bool Correlated(JObject inner, JObject outer) {
            var declared = new HashSet<string>(ci);
            var outerAliases = new HashSet<string>(ci);
            void Aliases(JToken t, HashSet<string> into) { var st = new Stack<JToken>(); st.Push(t); while (st.Count > 0) { var x = st.Pop(); if (x is JArray arr) { foreach (var y in arr) st.Push(y); continue; } if (x is JObject o) { if (S(o["alias"]) != null && S(o["kind"]) != "column") into.Add(S(o["alias"])); foreach (var p in o.Properties()) if (p.Value is JContainer) st.Push(p.Value); } } }
            Aliases(outer["from"], outerAliases);
            var st2 = new Stack<JToken>(); st2.Push(inner["where"]); st2.Push(inner["shape"]);
            while (st2.Count > 0) { var x = st2.Pop(); if (x is JArray arr) { foreach (var y in arr) st2.Push(y); continue; } if (x is JObject o) { if (S(o["kind"]) == "column" && outerAliases.Contains(S(o["source"]) ?? "")) return true; foreach (var p in o.Properties()) if (p.Value is JContainer) st2.Push(p.Value); } }
            return false;
        }

        void MarkNulls(JObject shape) {
            if (S(shape["s"]) == "row") { shape["nulls"] = true; return; }
            if (S(shape["s"]) == "value") { shape["e"]["nullable"] = true; return; }
            if (shape["members"] is JObject ms) foreach (var p in ms.Properties()) MarkNulls((JObject)p.Value);
        }
        JToken JoinKeys(JObject left, JObject right, JToken at) {
            // join … on a equals b: SQL's =, as EF writes it (join keys never match NULL with NULL); anonymous keys pairwise.
            if (S(left["s"]) == "value" && S(right["s"]) == "value") return Cmp("eq", left["e"], right["e"]);
            if (S(left["s"]) == "anon" && S(right["s"]) == "anon") {
                var l = ((JObject)left["members"]).Properties().ToList(); var r = ((JObject)right["members"]).Properties().ToList();
                if (l.Count != r.Count || l.Count == 0) throw Fail("R-LINQ-TYPE", "The join keys' anonymous objects need the same members.", at);
                return AndOf(l.Select((p, i) => (JToken)JoinKeys((JObject)p.Value, (JObject)r[i].Value, at)));
            }
            throw Fail("R-LINQ-TYPE", "Join on values, or on anonymous objects of values.", at);
        }
        JToken RowIsNull(JObject row, bool not, JToken at) {
            // row == null: the outer join found no row. A column the database keeps NOT NULL is NULL exactly then.
            var map = ((JObject)row["map"]).Properties().ToList();
            var pick = map.FirstOrDefault(p => p.Value["nullable"] != null && !B(p.Value["nullable"]) && S(p.Value["type"]) != "string" && S(p.Value["type"]) != "binary")
                ?? map.FirstOrDefault(p => p.Value["nullable"] != null && !B(p.Value["nullable"]));
            if (pick == null) throw Fail("R-LINQ-TYPE", "row == null needs a column the database keeps NOT NULL; compare a column instead.", at);
            return IsNullOf(Access(row, pick.Name, at), not);
        }
        // !condition as C# (and EF) mean it: false for a condition SQL finds unknown because a value is NULL, so
        // !(x < 5) is also true when x is NULL. Each negation says so with IS NULL; the simplifier drops those that can't
        // happen. De Morgan over AND and OR.
        JToken Not(JToken e) {
            switch (S(e["kind"])) {
                case "exists": case "isNull": { var c = e.DeepClone(); c["not"] = !B(e["not"]); return c; }
                case "not": return e["operand"].DeepClone();
                case "compare":
                    if (S(e["op"]) == "isDistinctFrom" || S(e["op"]) == "isNotDistinctFrom") { var c = e.DeepClone(); c["op"] = S(e["op"]) == "isDistinctFrom" ? "isNotDistinctFrom" : "isDistinctFrom"; return c; }
                    break;
            }
            // Whether a NULL can make it unknown is known only after binding; Simplify settles it (CSharpNot).
            return new JObject { ["kind"] = "not", ["operand"] = e, ["annotations"] = new JObject { ["linq"] = new JObject { ["csharp"] = true } } };
        }
        JToken CSharpNot(JToken e) {
            JToken OrNull(JToken negated, params JToken[] values) {
                var parts = new List<JToken> { negated };
                foreach (var v in values) if (v != null && !IsConst(v)) parts.Add(IsNullOf(v.DeepClone(), false));
                return OrOf(parts);
            }
            switch (S(e["kind"])) {
                case "exists": case "isNull": { var c = e.DeepClone(); c["not"] = !B(e["not"]); return c; }
                case "in":
                    // !list.Contains(x) in C# is x != each item with null == null: x IS DISTINCT FROM each, which SQL's
                    // NOT IN (unknown for any NULL) isn't, once an item can be NULL.
                    if (!B(e["not"]) && e["list"] is JArray items && items.Any(Nullable))
                        return AndOf(items.Select(i => IsConst(i) && S(i["type"]) == "null" ? IsNullOf(e["operand"].DeepClone(), true)
                            : (JToken)new JObject { ["kind"] = "compare", ["op"] = "isDistinctFrom", ["left"] = e["operand"].DeepClone(), ["right"] = i.DeepClone() }));
                    goto case "like";
                case "like": { var c = e.DeepClone(); c["not"] = !B(e["not"]); return B(e["not"]) ? c : OrNull(c, e["operand"]); }
                case "between": { var c = e.DeepClone(); c["not"] = !B(e["not"]); return B(e["not"]) ? c : OrNull(c, e["operand"], e["low"], e["high"]); }
                case "compare": {
                    var op = S(e["op"]); var c = e.DeepClone();
                    var negated = new Dictionary<string, string> { ["isDistinctFrom"] = "isNotDistinctFrom", ["isNotDistinctFrom"] = "isDistinctFrom", ["eq"] = "ne", ["ne"] = "eq", ["lt"] = "ge", ["le"] = "gt", ["gt"] = "le", ["ge"] = "lt" };
                    c["op"] = negated[op];
                    return op == "isDistinctFrom" || op == "isNotDistinctFrom" ? c : OrNull(c, e["left"], e["right"]);
                }
                case "and": return OrOf(((JArray)e["args"]).Select(CSharpNot));
                case "or": return AndOf(((JArray)e["args"]).Select(CSharpNot));
                case "not": return e["operand"].DeepClone();
            }
            return new JObject { ["kind"] = "not", ["operand"] = e };
        }
        // Can a NULL make this condition unknown in SQL (so that its negation differs from C#'s)?
        bool Unknowable(JToken e) {
            switch (S(e["kind"])) {
                case "exists": case "isNull": return false;
                case "and": case "or": return ((JArray)e["args"]).Any(Unknowable);
                case "not": return Unknowable(e["operand"]);
                case "compare": return S(e["op"]) != "isDistinctFrom" && S(e["op"]) != "isNotDistinctFrom" && (Nullable(e["left"]) || Nullable(e["right"]));
                case "in": return Nullable(e["operand"]) || e["list"] is JArray l && l.Any(Nullable);
                case "like": return Nullable(e["operand"]) || Nullable(e["pattern"]);
                case "between": return Nullable(e["operand"]) || Nullable(e["low"]) || Nullable(e["high"]);
                default: return Nullable(e);
            }
        }
        JToken Literal(JToken a) {
            var type = S(a["type"]);
            if (type == "null") return Lit("null", null);
            if (type == "bool") return new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = B(a["value"]) };
            return Lit(type, S(a["value"]));
        }
        JToken ParamOf(string variable) {
            var p = paramVars[variable];
            if (usedParams.Add(p.name)) { var decl = new JObject { ["name"] = p.name }; if (p.type != null) decl["type"] = p.type; modelParams.Add(decl); }
            return new JObject { ["kind"] = "param", ["name"] = p.name };
        }
        bool IsConst(JToken e) { var k = S(e?["kind"]); return k == "literal" || k == "param" || k == "context"; }

        JObject ValueMember(JToken e, string name, JToken at) {
            switch (name) {
                case "Year": case "Month": case "Day": return Val(CallOf(name.ToLowerInvariant(), e));
                case "Hour": case "Minute": case "Second": return Val(CallOf("datepart", Keyword(name.ToLowerInvariant()), e));
                case "Length": return Val(CallOf("len", e));
                case "Value": return Val(e);
                case "HasValue": return Val(IsNullOf(e, true));
                case "Date": return Val(new JObject { ["kind"] = "cast", ["operand"] = e, ["to"] = new JObject { ["type"] = "date" } });
                default: throw Fail("R-LINQ-CALL", "." + name + " isn't a supported property.", at);
            }
        }
        string LikeEscape(string s) { return s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]"); }
        JObject ValueMethod(JToken e, string name, JArray args, JObject at, Dictionary<string, JObject> env, int d) {
            JToken A(int i) { if (i >= args.Count) throw Fail("R-LINQ-CALL", name + " needs more arguments.", at); return V(args[i], env, d + 1); }
            void Arity(params int[] n) { if (!n.Contains(args.Count)) throw Fail("R-LINQ-CALL", name + " with " + args.Count.ToString(inv) + " arguments isn't supported.", at); }
            switch (name) {
                case "ToUpper": Arity(0); return Val(CallOf("upper", e));
                case "ToLower": Arity(0); return Val(CallOf("lower", e));
                case "Trim": Arity(0); return Val(CallOf("trim", e));
                case "TrimStart": Arity(0); return Val(CallOf("ltrim", e));
                case "TrimEnd": Arity(0); return Val(CallOf("rtrim", e));
                case "Replace": Arity(2); return Val(CallOf("replace", e, A(0), A(1)));
                case "Substring": {
                    Arity(1, 2);
                    var start = A(0);
                    var from1 = S(start["kind"]) == "literal" && S(start["type"]) == "int" ? Lit("int", (int.Parse(S(start["value"]), inv) + 1).ToString(inv)) : (JToken)new JObject { ["kind"] = "binary", ["op"] = "add", ["left"] = start, ["right"] = Lit("int", "1") };
                    return Val(CallOf("substring", e, from1, args.Count == 2 ? A(1) : CallOf("len", e.DeepClone())));
                }
                case "IndexOf": {
                    Arity(1);
                    return Val(new JObject { ["kind"] = "binary", ["op"] = "sub", ["left"] = CallOf("charindex", A(0), e), ["right"] = Lit("int", "1") });
                }
                case "StartsWith": case "EndsWith": case "Contains": {
                    Arity(1);
                    var arg = A(0);
                    if (S(arg["kind"]) == "literal" && S(arg["type"]) == "string") {
                        var s = LikeEscape(S(arg["value"]));
                        var pattern = name == "StartsWith" ? s + "%" : name == "EndsWith" ? "%" + s : "%" + s + "%";
                        return Val(new JObject { ["kind"] = "like", ["operand"] = e, ["pattern"] = Lit("string", pattern), ["not"] = false });
                    }
                    // StartsWith(value): LIKE value-with-its-wildcards-escaped + '%'. Not LEFT(x, LEN(value)) = value: LEN and =
                    // ignore trailing spaces, so "abc " would match "abc".
                    if (name == "StartsWith") {
                        JToken esc = arg;
                        foreach (var (wild, escaped) in new[] { ("[", "[[]"), ("%", "[%]"), ("_", "[_]") }) esc = CallOf("replace", esc, Lit("string", wild), Lit("string", escaped));
                        return Val(new JObject { ["kind"] = "like", ["operand"] = e, ["pattern"] = CallOf("concat", esc, Lit("string", "%")), ["not"] = false });
                    }
                    if (name == "Contains") return Val(OrOf(new JToken[] { Cmp("eq", arg, Lit("string", "")), Cmp("gt", CallOf("charindex", arg.DeepClone(), e), Lit("int", "0")) }));
                    throw Fail("R-LINQ-CALL", "EndsWith needs a literal text.", at);
                }
                case "ToString": Arity(0); return Val(new JObject { ["kind"] = "cast", ["operand"] = e, ["to"] = new JObject { ["type"] = "string" } });
                case "CompareTo": Arity(1); return new JObject { ["s"] = "cmp", ["l"] = e, ["r"] = A(0) };
                case "AddDays": case "AddMonths": case "AddYears": case "AddHours": case "AddMinutes": case "AddSeconds": case "AddMilliseconds": {
                    Arity(1);
                    return Val(CallOf("dateadd", Keyword(name.Substring(3, name.Length - 4).ToLowerInvariant()), A(0), e));
                }
                case "Equals": Arity(1); return Val(Cmp("isNotDistinctFrom", e, A(0)));
                case "GetValueOrDefault": {
                    Arity(0, 1);
                    if (args.Count == 1) return Val(CallOf("coalesce", e, A(0)));
                    var zero = new Dictionary<string, (string type, string value)> { ["int"] = ("int", "0"), ["short"] = ("int", "0"), ["byte"] = ("int", "0"), ["long"] = ("long", "0"), ["decimal"] = ("decimal", "0"), ["double"] = ("double", "0"), ["float"] = ("float", "0") };
                    var type = S(e["type"]);
                    if (type == "bool") return Val(CallOf("coalesce", e, new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = false }));
                    if (type == null || !zero.ContainsKey(type)) throw Fail("R-LINQ-TYPE", "GetValueOrDefault() of this value needs the default given (GetValueOrDefault(x)).", at);
                    return Val(CallOf("coalesce", e, Lit(zero[type].type, zero[type].value)));
                }
                default: throw Fail("R-LINQ-CALL", name + "() isn't a supported method.", at);
            }
        }
        JObject StaticCall(string target, string name, JArray args, JObject at, Dictionary<string, JObject> env, int d) {
            JToken A(int i) { if (i >= args.Count) throw Fail("R-LINQ-CALL", target + "." + name + " needs more arguments.", at); return V(args[i], env, d + 1); }
            switch (target + "." + name) {
                // EF.Parameter(x) and EF.Constant(x) are x, sent to SQL as a parameter or a literal (the writer's forms
                // for a value with no FROM).
                case "EF.Parameter": case "EF.Constant": {
                    if (args.Count != 1) throw Fail("R-LINQ-CALL", "EF." + name + " takes one value.", at);
                    return Val(A(0));
                }
                // Text read as a GUID or a date (the writer's form for a text parameter): CAST.
                case "Guid.Parse": {
                    if (args.Count != 1) throw Fail("R-LINQ-CALL", "Guid.Parse takes one text.", at);
                    return Val(new JObject { ["kind"] = "cast", ["operand"] = A(0), ["to"] = new JObject { ["type"] = "guid" } });
                }
                case "DateTime.Parse": {
                    if (args.Count == 2 && Dotted(args[1]) != "System.Globalization.CultureInfo.InvariantCulture" && Dotted(args[1]) != "CultureInfo.InvariantCulture")
                        throw Fail("R-LINQ-CALL", "DateTime.Parse takes a text and, optionally, CultureInfo.InvariantCulture.", at);
                    if (args.Count < 1 || args.Count > 2) throw Fail("R-LINQ-CALL", "DateTime.Parse takes a text.", at);
                    return Val(new JObject { ["kind"] = "cast", ["operand"] = A(0), ["to"] = new JObject { ["type"] = "datetime" } });
                }
                case "string.Join": case "String.Join": {
                    // STRING_AGG, as the writer says it: string.Join(sep, g.Where(x => v != null)[.OrderBy(…)].Select(x => v)).
                    if (args.Count != 2) throw Fail("R-LINQ-CALL", "string.Join takes a separator and a group's values.", at);
                    var seq = lower(args[1], env, d + 1);
                    if (S(seq["s"]) != "groupseq" || B(seq["distinct"])) throw Fail("R-LINQ-CALL", "string.Join is supported over a group's values (STRING_AGG).", at);
                    if (S(seq["nonNull"]) == null || S(seq["nonNull"]) != S(seq["selKey"]))
                        throw Fail("R-LINQ-CALL", "string.Join over a group's values needs the NULLs left out first (g.Where(x => value != null)), as SQL's STRING_AGG does.", at);
                    var agg = new JObject { ["kind"] = "aggregate", ["fn"] = "stringAgg", ["arg"] = seq["sel"].DeepClone(), ["separator"] = A(0) };
                    if (seq["order"] is JArray within && within.Count > 0) agg["orderBy"] = within.DeepClone();
                    return Val(agg);
                }
                case "EF.Functions.DateDiffYear": case "EF.Functions.DateDiffMonth": case "EF.Functions.DateDiffWeek": case "EF.Functions.DateDiffDay":
                case "EF.Functions.DateDiffHour": case "EF.Functions.DateDiffMinute": case "EF.Functions.DateDiffSecond": case "EF.Functions.DateDiffMillisecond": {
                    // DATEDIFF(unit, start, end), as the writer says it.
                    if (args.Count != 2) throw Fail("R-LINQ-CALL", name + " takes a start and an end.", at);
                    return Val(CallOf("datediff", Keyword(name.Substring("DateDiff".Length).ToLowerInvariant()), A(0), A(1)));
                }
                case "EF.Functions.Like": {
                    if (args.Count < 2 || args.Count > 3) throw Fail("R-LINQ-CALL", "EF.Functions.Like takes a value, a pattern and optionally an escape.", at);
                    var like = new JObject { ["kind"] = "like", ["operand"] = A(0), ["pattern"] = A(1), ["not"] = false };
                    if (args.Count == 3) like["escape"] = A(2);
                    return Val(like);
                }
                case "Math.Abs": return Val(CallOf("abs", A(0)));
                case "Math.Round": return Val(CallOf("round", A(0), args.Count > 1 ? A(1) : Lit("int", "0")));
                case "Math.Floor": return Val(CallOf("floor", A(0)));
                case "Math.Ceiling": return Val(CallOf("ceiling", A(0)));
                case "Math.Pow": return Val(CallOf("power", A(0), A(1)));
                case "Math.Sqrt": return Val(CallOf("sqrt", A(0)));
                case "Math.Sign": return Val(CallOf("sign", A(0)));
                case "string.Compare": case "String.Compare": if (args.Count != 2) throw Fail("R-LINQ-CALL", "string.Compare takes two values.", at); return new JObject { ["s"] = "cmp", ["l"] = A(0), ["r"] = A(1) };
                case "string.IsNullOrEmpty": case "String.IsNullOrEmpty": { var v = A(0); return Val(OrOf(new JToken[] { IsNullOf(v, false), Cmp("eq", v.DeepClone(), Lit("string", "")) })); }
                case "string.IsNullOrWhiteSpace": case "String.IsNullOrWhiteSpace": { var v = A(0); return Val(OrOf(new JToken[] { IsNullOf(v, false), Cmp("eq", CallOf("trim", v.DeepClone()), Lit("string", "")) })); }
                case "string.Concat": case "String.Concat": return Val(CallOf("concat", Enumerable.Range(0, args.Count).Select(A).ToArray()));
            }
            if (target == "Convert") {
                var to = new Dictionary<string, string> { ["ToString"] = "string", ["ToInt32"] = "int", ["ToInt64"] = "long", ["ToInt16"] = "short", ["ToByte"] = "byte", ["ToDecimal"] = "decimal", ["ToDouble"] = "double", ["ToBoolean"] = "bool", ["ToDateTime"] = "datetime" };
                string type;
                // Convert.ToDecimal is EF's CONVERT(decimal(18, 2), x): the model says so, so SQL doesn't read it as a bare
                // decimal, which is decimal(18, 0).
                if (to.TryGetValue(name, out type) && args.Count == 1)
                    return Val(new JObject { ["kind"] = "cast", ["operand"] = A(0), ["to"] = type == "decimal" ? new JObject { ["type"] = type, ["precision"] = 18, ["scale"] = 2 } : new JObject { ["type"] = type } });
                // Convert.ToHexString(bytes) is CONVERT(nvarchar(max), bytes, 2): what the writer says for style 2.
                if (name == "ToHexString" && args.Count == 1) return Val(new JObject { ["kind"] = "cast", ["operand"] = A(0), ["to"] = new JObject { ["type"] = "string" }, ["style"] = Lit("int", "2") });
            }
            throw Fail("R-LINQ-CALL", target + "." + name + "() isn't in the supported LINQ (docs/languages/LINQ.md).", at);
        }

        lower = (t, env, d) => {
            tpCore.deeper(d);
            var a = (JObject)t;
            switch (T(a)) {
                case "lit": return Val(Literal(a));
                case "id": {
                    var n = S(a["name"]);
                    JObject sh;
                    if (env.TryGetValue(n, out sh)) return S(sh["s"]) == "query" ? new JObject { ["s"] = "query", ["q"] = sh["q"].DeepClone() } : sh;
                    if (paramVars.ContainsKey(n)) return Val(ParamOf(n));
                    if (sessionTexts.ContainsKey(n)) return Val(new JObject { ["kind"] = "context", ["name"] = sessionTexts[n] });
                    if (n == dbName) throw Fail("R-LINQ-PARSE", dbName + " is the database; name a table (" + dbName + ".Part).", a);
                    throw Fail("R-LINQ-PARSE", "Unknown name " + n + " (declare it as a parameter).", a);
                }
                case "member": {
                    var dotted = Dotted(a);
                    if (dotted != null) {
                        if (sessionTexts.ContainsKey(dotted)) return Val(new JObject { ["kind"] = "context", ["name"] = sessionTexts[dotted] });
                        // Session's other values (Session.WorkstationID, …): the BAQ constants of the same name.
                        var sessionObj = Opt("session", "Session") + ".";
                        if (dotted.StartsWith(sessionObj, StringComparison.Ordinal) && tpLinqWrite.session.ContainsValue(dotted.Substring(sessionObj.Length)))
                            return Val(new JObject { ["kind"] = "context", ["name"] = "baq", ["constant"] = dotted.Substring(sessionObj.Length) });
                        switch (dotted) {
                            case "DateTime.Today": case "System.DateTime.Today": return Val(new JObject { ["kind"] = "context", ["name"] = "today" });
                            case "DateTime.Now": case "System.DateTime.Now": return Val(CallOf("getdate"));
                            case "DateTime.UtcNow": case "System.DateTime.UtcNow": return Val(CallOf("getutcdate"));
                            case "string.Empty": case "String.Empty": return Val(Lit("string", ""));
                        }
                        if (Dotted(a["target"]) == dbName && !paramVars.ContainsKey(dbName)) return new JObject { ["s"] = "query", ["q"] = TableQuery(S(a["name"]), a) };
                    }
                    var target = lower(a["target"], env, d + 1);
                    var name = S(a["name"]);
                    switch (S(target["s"])) {
                        case "row": return Val(Access(target, name, a));
                        case "anon": {
                            var m = target["members"][name] as JObject;
                            if (m == null) throw Fail("R-UNKNOWNCOLUMN", "The anonymous object has no member " + name + ".", a);
                            return S(m["s"]) == "query" ? new JObject { ["s"] = "query", ["q"] = m["q"].DeepClone() } : m;
                        }
                        case "group": if (name == "Key") return (JObject)target["key"]; throw Fail("R-LINQ-TYPE", "A group has Key; aggregate it for anything else (g.Count(), g.Sum(x => …)).", a);
                        case "value": return ValueMember(target["e"], name, a);
                        default: throw Fail("R-LINQ-CALL", "." + name + " isn't supported here.", a);
                    }
                }
                case "call": {
                    var m = a["target"];
                    if (T(m) != "member") throw Fail("R-LINQ-CALL", "Only method calls (x.Method(…)) are supported.", a);
                    var name = S(m["name"]); var args = (JArray)a["args"];
                    var targetText = Dotted(m["target"]);
                    if (targetText != null && !env.ContainsKey(targetText.Split('.')[0]) && (targetText == "EF.Functions" || targetText == "EF" && (name == "Parameter" || name == "Constant") || targetText == "Math" || targetText == "System.Math" || targetText == "Convert" || targetText == "System.Convert" || targetText == "string" || targetText == "String"
                        || (targetText == "Guid" || targetText == "System.Guid" || targetText == "DateTime" || targetText == "System.DateTime") && name == "Parse"))
                        return StaticCall(targetText.Replace("System.", ""), name, args, a, env, d);
                    // The writer's BAQ constants: DateTime.Today.AddDays(±1).
                    if (Dotted(m["target"]) == "DateTime.Today" && name == "AddDays" && args.Count == 1) {
                        var n1 = args[0]; bool negative = T(n1) == "unary" && S(n1["op"]) == "-"; var digits = negative ? n1["operand"] : n1;
                        if (T(digits) == "lit" && S(digits["value"]) == "1") return Val(new JObject { ["kind"] = "context", ["name"] = "baq", ["constant"] = negative ? "Yesterday" : "Tomorrow", ["type"] = "date" });
                    }
                    var target = lower(m["target"], env, d + 1);
                    switch (S(target["s"])) {
                        case "query": return QueryMethod((JObject)target["q"], name, args, a, env, d, false);
                        case "group": case "groupseq": {
                            var g = S(target["s"]) == "group" ? target : (JObject)target["group"];
                            var sel = S(target["s"]) == "groupseq" ? target["sel"] : null; var distinct = B(target["distinct"]);
                            switch (name) {
                                case "Select": {
                                    var l = Lambda(args.FirstOrDefault(), 1, "Select");
                                    var seq = new JObject { ["s"] = "groupseq", ["group"] = g, ["sel"] = V(l["body"], With(env, Param0(l), (JObject)g["elem"]), d + 1), ["selKey"] = AstKey(l["body"]) };
                                    if (g["order"] != null) seq["order"] = g["order"];
                                    if (g["nonNull"] != null) seq["nonNull"] = g["nonNull"];
                                    return seq;
                                }
                                // Only for string.Join (STRING_AGG), as the writer says it: the rows whose value isn't NULL, in an order.
                                case "Where": {
                                    if (sel != null) throw Fail("R-LINQ-CALL", "Where after Select on a group isn't supported.", a);
                                    var l = Lambda(args.FirstOrDefault(), 1, "Where"); var body = l["body"];
                                    if (!(T(body) == "binary" && S(body["op"]) == "!=" && T(body["right"]) == "lit" && S(body["right"]["type"]) == "null"))
                                        throw Fail("R-LINQ-CALL", "Where on a group's rows is supported only before string.Join, as x => value != null.", a);
                                    var ng = (JObject)g.DeepClone(); ng["nonNull"] = AstKey(body["left"]); return ng;
                                }
                                case "OrderBy": case "OrderByDescending": case "ThenBy": case "ThenByDescending": {
                                    if (sel != null) throw Fail("R-LINQ-CALL", name + " after Select on a group isn't supported.", a);
                                    var l = Lambda(args.FirstOrDefault(), 1, name);
                                    var key = V(l["body"], With(env, Param0(l), (JObject)g["elem"]), d + 1);
                                    var ng = (JObject)g.DeepClone();
                                    var order = name.StartsWith("ThenBy", StringComparison.Ordinal) && ng["order"] is JArray had ? had : new JArray();
                                    order.Add(new JObject { ["expr"] = key, ["desc"] = name.EndsWith("Descending", StringComparison.Ordinal) });
                                    ng["order"] = order; return ng;
                                }
                                case "Distinct": if (sel == null) throw Fail("R-LINQ-CALL", "Distinct over a group needs a Select first.", a); return new JObject { ["s"] = "groupseq", ["group"] = g, ["sel"] = sel, ["distinct"] = true };
                                case "Count": case "LongCount": case "Sum": case "Min": case "Max": case "Average": {
                                    if (g["nonNull"] != null || g["order"] != null) throw Fail("R-LINQ-CALL", name + " after Where or OrderBy on a group isn't supported.", a);
                                    var fn = name == "Count" ? "count" : name == "LongCount" ? "countBig" : name == "Average" ? "avg" : name.ToLowerInvariant();
                                    // g.Select(x => v).Count(y => y != null) is COUNT(v): what the writer says for a value that is
                                    // NULL in SQL but not in its C# type (testing it directly is warning CS0472).
                                    if (sel != null && args.Count == 1 && (name == "Count" || name == "LongCount") && !distinct) {
                                        var nl = Lambda(args[0], 1, name); var body = nl["body"] as JObject; var p0 = Param0(nl);
                                        if (T(body) == "binary" && S(body["op"]) == "!=" && T(body["left"]) == "id" && S(body["left"]["name"]) == p0 && T(body["right"]) == "lit" && S(body["right"]["type"]) == "null")
                                            return Val(new JObject { ["kind"] = "aggregate", ["fn"] = fn, ["arg"] = sel.DeepClone() });
                                    }
                                    if (sel != null && args.Count > 0) throw Fail("R-LINQ-CALL", name + " after Select takes no arguments.", a);
                                    return GroupAgg(g, fn, args.Count > 0 ? Lambda(args[0], 1, name) : null, distinct, sel, false, env, a, d);
                                }
                                case "Any": case "All": {
                                    // g.Any(c): some row meets c (COUNT of them > 0); g.All(c): none fails it, with ! as C# means it.
                                    if (sel != null) throw Fail("R-LINQ-CALL", name + " after Select isn't supported; give it the condition.", a);
                                    JToken counted = null;
                                    if (args.Count == 1) {
                                        var l = Lambda(args[0], 1, name);
                                        var cond = P(l["body"], With(env, Param0(l), (JObject)g["elem"]), d + 1);
                                        counted = new JObject { ["kind"] = "case", ["whens"] = new JArray(new JObject { ["when"] = name == "All" ? Not(cond) : cond, ["then"] = Lit("int", "1") }) };
                                    }
                                    else if (name == "All") throw Fail("R-LINQ-CALL", "All takes a condition.", a);
                                    var agg = new JObject { ["kind"] = "aggregate", ["fn"] = "count" };
                                    if (counted != null) agg["arg"] = counted;
                                    return Val(Cmp(name == "Any" ? "gt" : "eq", agg, Lit("int", "0")));
                                }
                                default: throw Fail("R-LINQ-CALL", name + "() on a group isn't supported.", a);
                            }
                        }
                        case "array": {
                            if (name != "Contains" || args.Count != 1) throw Fail("R-LINQ-CALL", "Only Contains is supported on an array.", a);
                            // C#'s Contains finds a null x when the array holds a null; SQL's IN never does: say it with IS NULL.
                            var inOperand = V(args[0], env, d + 1);
                            var inItems = (JArray)target["items"].DeepClone();
                            var nullItems = inItems.Where(i => S(i["kind"]) == "literal" && S(i["type"]) == "null").ToList();
                            if (nullItems.Count == 0) return Val(new JObject { ["kind"] = "in", ["operand"] = inOperand, ["list"] = inItems, ["not"] = false });
                            foreach (var i in nullItems) i.Remove();
                            JToken inList = inItems.Count == 0 ? null : new JObject { ["kind"] = "in", ["operand"] = inOperand, ["list"] = inItems, ["not"] = false };
                            return Val(OrOf(new[] { inList, IsNullOf(inOperand.DeepClone(), false) }));
                        }
                        case "value": return ValueMethod(target["e"], name, args, a, env, d);
                        default: throw Fail("R-LINQ-CALL", name + "() isn't supported here.", a);
                    }
                }
                case "query": return QuerySyntax(a, env, d);
                case "anon": {
                    var members = new JObject();
                    foreach (var m in ((JArray)a["members"]).OfType<JObject>()) {
                        if (members[S(m["name"])] != null) throw Fail("R-LINQ-PARSE", "The anonymous object names " + S(m["name"]) + " twice.", m["expr"]);
                        members[S(m["name"])] = lower(m["expr"], env, d + 1);
                    }
                    return new JObject { ["s"] = "anon", ["members"] = members };
                }
                case "array": return new JObject { ["s"] = "array", ["items"] = new JArray(((JArray)a["items"]).Select(x => V(x, env, d + 1))) };
                case "ctor": {
                    var type = S(a["type"]); var args = (JArray)a["args"];
                    if (typeNames.ContainsKey(type) && typeNames[type] == "datetime" && (args.Count == 3 || args.Count == 6 || args.Count == 7)) {
                        if (args.All(x => T(x) == "lit" && S(x["type"]) == "int")) {
                            var n = args.Select(x => int.Parse(S(x["value"]), inv)).ToList();
                            try {
                                var dt = args.Count == 3 ? new DateTime(n[0], n[1], n[2]) : args.Count == 6 ? new DateTime(n[0], n[1], n[2], n[3], n[4], n[5]) : new DateTime(n[0], n[1], n[2], n[3], n[4], n[5], n[6]);
                                return Val(args.Count == 3 ? Lit("date", dt.ToString("yyyy-MM-dd", inv)) : Lit("datetime", dt.ToString(args.Count == 7 ? "yyyy-MM-ddTHH:mm:ss.fff" : "yyyy-MM-ddTHH:mm:ss", inv)));
                            }
                            catch (ArgumentOutOfRangeException) { throw Fail("R-LINQ-TYPE", "That date doesn't exist.", a); }
                        }
                        // The writer's FirstDayOfMonth: new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).
                        if (args.Count == 3 && Dotted(args[0]) == "DateTime.Today.Year" && Dotted(args[1]) == "DateTime.Today.Month" && T(args[2]) == "lit" && S(args[2]["value"]) == "1")
                            return Val(new JObject { ["kind"] = "context", ["name"] = "baq", ["constant"] = "FirstDayOfMonth", ["type"] = "date" });
                        if (args.Count == 3) return Val(CallOf("datefromparts", V(args[0], env, d + 1), V(args[1], env, d + 1), V(args[2], env, d + 1)));
                    }
                    if (typeNames.ContainsKey(type) && typeNames[type] == "guid" && args.Count == 1 && T(args[0]) == "lit" && S(args[0]["type"]) == "string") {
                        Guid g;
                        if (!Guid.TryParse(S(args[0]["value"]), out g)) throw Fail("R-LINQ-TYPE", "That isn't a GUID.", a);
                        return Val(Lit("guid", g.ToString("D")));
                    }
                    throw Fail("R-LINQ-CALL", "new " + type + "(…) isn't supported.", a);
                }
                case "unary": {
                    var op = S(a["op"]);
                    if (op == "!") return Val(Not(P(a["operand"], env, d + 1)));
                    var v = V(a["operand"], env, d + 1);
                    if (op == "+") return Val(v);

                    return Val(new JObject { ["kind"] = "unary", ["op"] = "neg", ["operand"] = v });
                }
                case "cond": {
                    if (IsSumGuard(a)) {
                        // SUM with SQL's NULL for no rows: the Sum call, without EF's COALESCE.
                        var sum = a["else"]; var st = lower(sum["target"]["target"], env, d + 1);
                        var sargs = (JArray)sum["args"];
                        if (S(st["s"]) == "query") return QueryMethod((JObject)st["q"], "Sum", sargs, (JObject)sum, env, d, true);
                        if (S(st["s"]) == "group") return GroupAgg(st, "sum", sargs.Count > 0 ? Lambda(sargs[0], 1, "Sum") : null, false, null, true, env, sum, d);
                    }
                    // The writer's NULLIF: (a == b ? (T?)null : a).
                    {
                        var then = a["then"]; while (T(then) == "cast") then = then["operand"];
                        var alt = a["else"]; while (T(alt) == "cast") alt = alt["operand"];
                        if (T(a["test"]) == "binary" && S(a["test"]["op"]) == "==" && T(then) == "lit" && S(then["type"]) == "null" && AstKey(alt) == AstKey(a["test"]["left"]))
                            return Val(CallOf("nullif", V(a["test"]["left"], env, d + 1), V(a["test"]["right"], env, d + 1)));
                    }
                    var whens = new JArray(); JToken otherwise = a;
                    while (T(otherwise) == "cond") {
                        whens.Add(new JObject { ["when"] = P(otherwise["test"], env, d + 1), ["then"] = V(otherwise["then"], env, d + 1) });
                        otherwise = otherwise["else"];
                    }
                    var c = new JObject { ["kind"] = "case", ["whens"] = whens };
                    var last = V(otherwise, env, d + 1);
                    if (!(S(last["kind"]) == "literal" && S(last["type"]) == "null")) c["else"] = last;
                    return Val(c);
                }
                case "cast": {
                    var typeText = S(a["type"]).TrimEnd('?');
                    var logical = typeNames[typeText];
                    var inner = a["operand"];
                    // The writer's AVG of whole numbers: (int?)g.Average(x => (int?)x.q) is SQL's AVG(q).
                    if ((logical == "int" || logical == "long" || logical == "short") && T(inner) == "call" && T(inner["target"]) == "member" && S(inner["target"]["name"]) == "Average") {
                        var sargs = (JArray)inner["args"];
                        var l = sargs.Count == 1 && T(sargs[0]) == "lambda" ? (JObject)sargs[0] : null;
                        if (l != null && T(l["body"]) == "cast" && typeNames[S(l["body"]["type"]).TrimEnd('?')] == logical) {
                            var st = lower(inner["target"]["target"], env, d + 1);
                            var plain = new JObject { ["t"] = "lambda", ["params"] = l["params"].DeepClone(), ["body"] = l["body"]["operand"].DeepClone(), ["span"] = l["span"]?.DeepClone() };
                            if (S(st["s"]) == "group") { var agg = GroupAgg(st, "avg", plain, false, null, false, env, inner, d); var e = (JObject)agg["e"]; if (e["arg"] is JObject arg && S(arg["kind"]) == "cast" && S(arg["to"]["type"]) == "double") e["arg"] = arg["operand"]; return agg; }
                        }
                    }
                    var v = V(inner, env, d + 1);
                    if (S(v["kind"]) == "literal" && S(v["type"]) == "null") return Val(v);
                    return Val(new JObject { ["kind"] = "cast", ["operand"] = v, ["to"] = new JObject { ["type"] = logical }, ["linqCast"] = true });
                }
                case "binary": {
                    var op = S(a["op"]);
                    switch (op) {
                        case "&&": case "||": {
                            // A chain of one operator is one AND / OR, walked iteratively (a long chain mustn't recurse per
                            // term); brackets end it, so (x >= a && x <= b) stays together.
                            var terms = new List<JToken>(); JToken x = a;
                            while (T(x) == "binary" && S(x["op"]) == op && (x == a || !B(x["paren"]))) { terms.Add(x["right"]); x = x["left"]; }
                            terms.Add(x); terms.Reverse();
                            if (terms.Count > 2 || op == "||") {
                                var parts = terms.Select(term => P(term, env, d + 1)).ToList();
                                return Val(op == "&&" ? AndOf(parts) : OrOf(parts));
                            }
                            var l = P(a["left"], env, d + 1); var r = P(a["right"], env, d + 1);
                            // x >= a && x <= b is BETWEEN (as the writer says it).
                            if (S(l["kind"]) == "compare" && S(l["op"]) == "ge" && S(r["kind"]) == "compare" && S(r["op"]) == "le" && l["left"].ToString(Newtonsoft.Json.Formatting.None) == r["left"].ToString(Newtonsoft.Json.Formatting.None))
                                return Val(new JObject { ["kind"] = "between", ["operand"] = l["left"], ["low"] = l["right"], ["high"] = r["right"], ["not"] = false });
                            return Val(AndOf(new[] { l, r }));
                        }

                        case "??": {
                            var args = new List<JToken>(); JToken x = a;
                            while (T(x) == "binary" && S(x["op"]) == "??") { args.Add(V(x["left"], env, d + 1)); x = x["right"]; }
                            args.Add(V(x, env, d + 1));
                            return Val(CallOf("coalesce", args.ToArray()));
                        }
                        case "==": case "!=": {
                            var ls = lower(a["left"], env, d + 1); var rs = lower(a["right"], env, d + 1);
                            bool not = op == "!=";
                            bool NullLit(JObject sh) { return S(sh["s"]) == "value" && S(sh["e"]["kind"]) == "literal" && S(sh["e"]["type"]) == "null"; }
                            if (NullLit(rs) || NullLit(ls)) {
                                var other = NullLit(rs) ? ls : rs;
                                if (S(other["s"]) == "row") return Val(RowIsNull(other, not, a));
                                if (S(other["s"]) != "value") throw Fail("R-LINQ-TYPE", "Compare a value with null.", a);
                                return Val(IsNullOf(other["e"], not));
                            }
                            if (S(ls["s"]) == "cmp" || S(rs["s"]) == "cmp") {
                                var cmp = S(ls["s"]) == "cmp" ? ls : rs; var zero = S(ls["s"]) == "cmp" ? rs : ls;
                                if (S(zero["s"]) != "value" || S(zero["e"]["value"]) != "0") throw Fail("R-LINQ-TYPE", "string.Compare(…) is only supported compared with 0.", a);
                                return Val(Cmp(not ? "ne" : "eq", cmp["l"], cmp["r"]));
                            }
                            if (S(ls["s"]) == "anon" && S(rs["s"]) == "anon") {
                                var eq = JoinKeys(ls, rs, a);
                                return Val(not ? Not(eq) : eq);
                            }
                            if (S(ls["s"]) != "value" || S(rs["s"]) != "value") throw Fail("R-LINQ-TYPE", "Compare values.", a);
                            var l = ls["e"]; var r = rs["e"];
                            // EF's == matches NULL with NULL, and != is true when one side is NULL (IS [NOT] DISTINCT FROM);
                            // binding and the simplifier below reduce these to = and <> where no side can be NULL.
                            if (!not && (IsConst(l) || IsConst(r))) return Val(Cmp("eq", l, r));
                            return Val(Cmp(not ? "isDistinctFrom" : "isNotDistinctFrom", l, r));
                        }
                        case "<": case "<=": case ">": case ">=": {
                            var ls = lower(a["left"], env, d + 1); var rs = lower(a["right"], env, d + 1);
                            var ops = new Dictionary<string, string> { ["<"] = "lt", ["<="] = "le", [">"] = "gt", [">="] = "ge" };
                            var flip = new Dictionary<string, string> { ["lt"] = "gt", ["le"] = "ge", ["gt"] = "lt", ["ge"] = "le" };
                            if (S(ls["s"]) == "cmp" && S(rs["s"]) == "value" && S(rs["e"]["value"]) == "0") return Val(Cmp(ops[op], ls["l"], ls["r"]));
                            if (S(rs["s"]) == "cmp" && S(ls["s"]) == "value" && S(ls["e"]["value"]) == "0") return Val(Cmp(flip[ops[op]], rs["l"], rs["r"]));
                            if (S(ls["s"]) != "value" || S(rs["s"]) != "value") throw Fail("R-LINQ-TYPE", "Compare values.", a);
                            return Val(Cmp(ops[op], ls["e"], rs["e"]));
                        }
                        case "&": case "|": case "^": {
                            var l = V(a["left"], env, d + 1); var r = V(a["right"], env, d + 1);
                            if (predicateKinds.Contains(S(l["kind"]) ?? "") && predicateKinds.Contains(S(r["kind"]) ?? "") && op != "^") return Val(op == "&" ? AndOf(new[] { l, r }) : OrOf(new[] { l, r }));
                            return Val(new JObject { ["kind"] = "binary", ["op"] = op == "&" ? "bitand" : op == "|" ? "bitor" : "bitxor", ["left"] = l, ["right"] = r });
                        }
                        default: {
                            var names = new Dictionary<string, string> { ["+"] = "add", ["-"] = "sub", ["*"] = "mul", ["/"] = "div", ["%"] = "mod" };
                            var l = V(a["left"], env, d + 1); var r = V(a["right"], env, d + 1);
                            // (E - 1) + 1, the writer's CHARINDEX through IndexOf, is E.
                            if (op == "+" && S(r["kind"]) == "literal" && S(r["value"]) == "1" && S(l["kind"]) == "binary" && S(l["op"]) == "sub" && S(l["right"]["kind"]) == "literal" && S(l["right"]["value"]) == "1") return Val(l["left"]);
                            return Val(new JObject { ["kind"] = "binary", ["op"] = names[op], ["left"] = l, ["right"] = r });
                        }
                    }
                }
                case "lambda": throw Fail("R-LINQ-PARSE", "A lambda isn't a value here.", a);
                default: throw Fail("R-LINQ-PARSE", "This isn't supported LINQ.", a);
            }
        };


        // Writes (MODEL.md section 10), as the LINQ writer says them:
        //   (rows).ExecuteUpdate(s => s.SetProperty(p => p.X, p => value)…)   (rows).ExecuteDelete()
        //   Db.T.AddRange((query).AsEnumerable().Select(r => new Entity { X = r.M, … }))   Db.T.Add(new Entity { X = value, … })
        // The rows are one table's (UPDATE, DELETE); the model's query gives the new values, or the rows to insert.
        JObject writeHeader = null, writeQuery = null;
        {
            var env0 = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var rm = T(root) == "call" && T(root["target"]) == "member" ? S(root["target"]["name"]) : null;
            var rargs = rm != null ? (JArray)root["args"] : null;
            JObject OneTable(JObject q) {
                var fin = Finalize(q, root);
                if (S(fin["from"]?["kind"]) != "table" || fin["groupBy"] != null || fin["having"] != null || fin["top"] != null || B(fin["distinct"]) || fin["orderBy"] != null)
                    throw Fail("R-WRITE-SHAPE", "An update or delete works on one table's rows: (from p in Db.T where … select p).", root);
                return fin;
            }
            if (rm == "ExecuteUpdate" || rm == "ExecuteDelete") {
                var q = Q(root["target"]["target"], env0, 2);
                if (S(q["shape"]?["s"]) != "row") throw Fail("R-WRITE-SHAPE", rm + " works on a table's rows: (from p in Db.T where … select p)." + rm + "(…).", root);
                if (B(q["pending"])) NameQuery(q, S(q["shape"]["table"])?.ToLowerInvariant().Substring(0, 1) ?? "t");
                var rowShape = (JObject)q["shape"];
                var members = new JObject(); var set = new JArray();
                if (rm == "ExecuteUpdate") {
                    if (rargs.Count != 1) throw Fail("R-LINQ-CALL", "ExecuteUpdate takes s => s.SetProperty(…)….", root);
                    var sl = Lambda(rargs[0], 1, "ExecuteUpdate"); var sname = Param0(sl);
                    var calls = new List<JArray>();
                    for (var c = sl["body"]; !(T(c) == "id" && S(c["name"]) == sname); c = c["target"]["target"]) {
                        if (T(c) != "call" || T(c["target"]) != "member" || S(c["target"]["name"]) != "SetProperty" || ((JArray)c["args"]).Count != 2)
                            throw Fail("R-LINQ-CALL", "ExecuteUpdate takes s => s.SetProperty(p => p.Column, p => value)….", c);
                        calls.Insert(0, (JArray)c["args"]);
                    }
                    foreach (var a in calls) {
                        var pl = Lambda(a[0], 1, "SetProperty");
                        var col = V(pl["body"], With(env0, Param0(pl), rowShape), 3);
                        if (S(col["kind"]) != "column") throw Fail("R-LINQ-CALL", "SetProperty's first lambda names a column (p => p.Column).", a[0]);
                        var colName = S(col["name"]);
                        if (set.Any(x => string.Equals((string)x, colName, StringComparison.OrdinalIgnoreCase))) throw Fail("R-WRITE-SHAPE", "Column " + colName + " is set twice.", a[0]);
                        JToken value;
                        if (T(a[1]) == "lambda") { var vl = Lambda(a[1], 1, "SetProperty"); value = V(vl["body"], With(env0, Param0(vl), rowShape), 3); }
                        else value = V(a[1], env0, 3);
                        set.Add(colName);
                        members[colName] = Val(value);
                    }
                    writeHeader = new JObject { ["kind"] = "update", ["set"] = set };
                }
                else {
                    if (rargs.Count != 0) throw Fail("R-LINQ-CALL", "ExecuteDelete takes no arguments.", root);
                    members["one"] = Val(Lit("int", "1"));
                    writeHeader = new JObject { ["kind"] = "delete" };
                }
                q["shape"] = new JObject { ["s"] = "anon", ["members"] = members };
                writeQuery = OneTable(q);
            }
            else if ((rm == "AddRange" || rm == "Add") && Dotted(root["target"]["target"]) is string setText && setText.StartsWith(Opt("db", "Db") + ".", StringComparison.Ordinal)) {
                var dbSetName = setText.Substring(Opt("db", "Db").Length + 1);
                var hits = (lookup("dbSet", new JObject { ["name"] = dbSetName }) as JArray) ?? new JArray();
                if (hits.Count == 0) throw Fail("R-UNKNOWNTABLE", "There's no table " + dbSetName + ".", root);
                var tt = (JObject)hits[0];
                var ent = lookup("entity", new JObject { ["schema"] = tt["schema"], ["table"] = tt["table"] }) as JObject;
                var colOf = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in ((ent?["properties"] as JObject) ?? new JObject()).Properties()) colOf[S(p.Value) ?? p.Name] = p.Name;
                string ColumnOf(string prop, JToken at) { string c; if (!colOf.TryGetValue(prop, out c)) throw Fail("R-UNKNOWNCOLUMN", dbSetName + " has no property " + prop + ".", at); return c; }
                if (rargs.Count != 1) throw Fail("R-LINQ-CALL", rm + " takes one argument.", root);
                var cols = new JArray(); var members = new JObject();
                if (rm == "Add") {
                    var init = rargs[0];
                    if (T(init) != "init") throw Fail("R-LINQ-CALL", "Add takes a new entity: Db.T.Add(new T { Column = value, … }).", init);
                    foreach (var m in ((JArray)init["members"]).OfType<JObject>()) { var c = ColumnOf(S(m["name"]), m); cols.Add(c); members[c] = Val(V(m["expr"], env0, 3)); }
                    writeQuery = new JObject { ["kind"] = "select", ["items"] = new JArray(members.Properties().Select(p => (JToken)new JObject { ["name"] = p.Name, ["expr"] = ((JObject)p.Value)["e"].DeepClone() })) };
                }
                else {
                    // (query).AsEnumerable().Select(r => new Entity { Column = r.Member, … })
                    var sel = rargs[0];
                    if (T(sel) != "call" || S(sel["target"]?["name"]) != "Select" || T(sel["target"]["target"]) != "call" || S(sel["target"]["target"]["target"]?["name"]) != "AsEnumerable")
                        throw Fail("R-LINQ-CALL", "AddRange takes (query).AsEnumerable().Select(r => new T { Column = r.Member, … }).", sel);
                    var q = Q(sel["target"]["target"]["target"]["target"], env0, 2);
                    if (B(q["pending"])) NameQuery(q, S(q["shape"]["table"])?.ToLowerInvariant().Substring(0, 1) ?? "t");
                    var shape = q["shape"] as JObject;
                    var sl = Lambda(((JArray)sel["args"])[0], 1, "Select"); var r = Param0(sl);
                    if (T(sl["body"]) != "init") throw Fail("R-LINQ-CALL", "AddRange's Select makes a new entity: r => new T { Column = r.Member, … }.", sl["body"]);
                    foreach (var m in ((JArray)sl["body"]["members"]).OfType<JObject>()) {
                        var v = m["expr"];
                        while (T(v) == "cast") v = v["operand"];   // (decimal)r.Price: the writer's conversion to the column's type
                        if (T(v) != "member" || T(v["target"]) != "id" || S(v["target"]["name"]) != r) throw Fail("R-LINQ-CALL", "Each entity member takes a member of the row (Column = r.Member).", m);
                        var memberName = S(v["name"]);
                        var src = S(shape?["s"]) == "anon" ? shape["members"]?[memberName] as JObject : null;
                        if (src == null) throw Fail("R-UNKNOWNCOLUMN", "The rows have no member " + memberName + ".", v);
                        var c = ColumnOf(S(m["name"]), m); cols.Add(c); members[c] = src.DeepClone();
                    }
                    q["shape"] = new JObject { ["s"] = "anon", ["members"] = members };
                    writeQuery = Finalize(q, root);
                }
                writeHeader = new JObject { ["kind"] = "insert", ["schema"] = tt["schema"], ["name"] = tt["table"], ["columns"] = cols };
            }
        }
        var top = writeQuery != null ? null : lower(root, new Dictionary<string, JObject>(StringComparer.Ordinal), 1);
        // A single value (Db.Part.Count(), Db.PartBin.Sum(b => b.OnhandQty), Db.Part.Any(…)) is a one-row query: the
        // aggregate's own SELECT where there is one, else a SELECT with no FROM.
        JObject single = null;
        if (top != null && S(top["s"]) == "value") {
            var e = top["e"];
            if (S(e["kind"]) == "subquery" && S(e["query"]["kind"]) == "select") single = (JObject)e["query"].DeepClone();
            else if (S(e["kind"]) == "call" && S(e["fn"]) == "coalesce" && e["args"] is JArray ca && ca.Count == 2 && S(ca[0]["kind"]) == "subquery" && S(ca[0]["query"]["kind"]) == "select" && ((JArray)ca[0]["query"]["items"]).Count == 1) {
                single = (JObject)ca[0]["query"].DeepClone();
                single["items"][0]["expr"] = CallOf("coalesce", single["items"][0]["expr"].DeepClone(), ca[1].DeepClone());
            }
            else single = new JObject { ["kind"] = "select", ["items"] = new JArray(new JObject { ["name"] = "Value", ["expr"] = e.DeepClone() }) };
        }
        else if (top != null && S(top["s"]) != "query") throw Fail("R-LINQ-TYPE", "The text has to be a query (Db.Table…, or from … in Db.Table …) or a value over one (….Count()).", root);
        var document = new JObject { ["$model"] = tpCore.modelVersion, ["scope"] = new JObject { ["company"] = Opt("scope", "") == "guard" ? "current" : "any" } };
        if (modelParams.Count > 0) document["parameters"] = modelParams;
        document["query"] = writeQuery ?? single ?? Finalize((JObject)top["q"], root);
        if (writeHeader != null) document["write"] = writeHeader;
        // Marks the lowering used, which the model doesn't have.
        foreach (var o in Descendants(document).Where(o => o["linqCast"] != null).ToList()) o.Remove("linqCast");
        SplitJoins(document);
        var bound = tpCore.bind(document, lookup, warnings);
        var rebound = (JObject)Simplify(bound, false, 1);
        // Simplify's new nodes are conditions, CONCATs and CASEs over bound parts: typed here, instead of binding it all again.
        foreach (var o in Descendants(rebound))
            if (o["type"] == null && S(o["kind"]) != null) {
                if (predicateKinds.Contains(S(o["kind"]))) o["type"] = "bool";
                else if (S(o["kind"]) == "call" && S(o["fn"]) == "concat") o["type"] = "string";
                else if (S(o["kind"]) == "case" && o["else"] is JObject el && S(el["type"]) == "bool") o["type"] = "bool";
            }
        return S(rebound["scope"]["company"]) == "current" ? rebound : tpCore.liftScope(rebound, lookup, warnings);

        // UD columns (p.MyJobNum_c, marked by Access): the model says what the SQL does. The row's table becomes
        // (T INNER JOIN T_UD ON T.SysRowID = T_UD.ForeignSysRowID), once per row, in the query that has the row, also when a
        // subquery uses the column; the column is T_UD's. Joined next to the table, so a row on the null side of a LEFT JOIN
        // stays there. The LINQ writer folds the pair back into the row.
        void SplitJoins(JObject doc) {
            var scopes = new List<Dictionary<string, List<JObject>>>();   // per query: table alias -> [its table node, its joins]
            void SjQuery(JToken t, int depth) {
                tpCore.deeper(depth);
                var q = t as JObject; if (q == null) return;
                if (S(q["kind"]) == "setop") { SjQuery(q["left"], depth + 1); SjQuery(q["right"], depth + 1); foreach (var f in new[] { "orderBy", "offset", "fetch" }) if (q[f] != null) SjExpr(q[f], depth + 1); return; }
                var scope = new Dictionary<string, List<JObject>>(ci); var derived = new List<JObject>();
                void SjDeclare(JObject src) {
                    var k = S(src["kind"]);
                    if (k == "join") { SjDeclare((JObject)src["left"]); SjDeclare((JObject)src["right"]); return; }
                    if (k == "table" && S(src["alias"]) != null) scope[S(src["alias"])] = new List<JObject> { src };
                    if (k == "derived") derived.Add(src);
                }
                void SjOns(JObject src) { if (S(src["kind"]) != "join") return; SjOns((JObject)src["left"]); SjOns((JObject)src["right"]); if (src["on"] != null) SjExpr(src["on"], depth + 1); }
                if (q["from"] is JObject from) SjDeclare(from);
                scopes.Add(scope);
                try {
                    foreach (var d in derived) SjQuery(d["query"], depth + 1);
                    foreach (var p in q.Properties().ToList()) if (p.Name != "from") SjExpr(p.Value, depth + 1);
                    if (q["from"] is JObject from2) SjOns(from2);
                } finally { scopes.RemoveAt(scopes.Count - 1); }
                foreach (var kv in scope) {
                    if (kv.Value.Count == 1) continue;
                    JToken node = kv.Value[0]; var left = node.DeepClone();
                    foreach (var j in kv.Value.Skip(1)) {
                        var on = AndOf(((JArray)j["on"]).OfType<JArray>().Select(k => (JToken)Cmp("eq", new JObject { ["kind"] = "column", ["source"] = kv.Key, ["name"] = S(k[0]) }, new JObject { ["kind"] = "column", ["source"] = S(j["alias"]), ["name"] = S(k[1]) })));
                        left = new JObject { ["kind"] = "join", ["type"] = "inner", ["left"] = left, ["right"] = new JObject { ["kind"] = "table", ["schema"] = j["schema"], ["name"] = j["table"], ["alias"] = j["alias"] }, ["on"] = on };
                    }
                    node.Replace(left);
                }
            }
            void SjExpr(JToken t, int depth) {
                tpCore.deeper(depth);
                if (t is JArray arr) { foreach (var x in arr.ToList()) SjExpr(x, depth + 1); return; }
                var o = t as JObject; if (o == null) return;
                var kind = S(o["kind"]);
                if (kind == "column" && o["split"] is JObject sp) {
                    List<JObject> owner = null;
                    for (int i = scopes.Count - 1; i >= 0 && owner == null; i--) scopes[i].TryGetValue(S(o["source"]) ?? "", out owner);
                    if (owner == null) throw Fail("R-LINQ-TYPE", "The UD column " + S(o["name"]) + " is read from a row Transpose can't join its UD table to.", null);
                    var join = owner.Skip(1).FirstOrDefault(j => ci.Equals(S(j["schema"]), S(sp["schema"])) && ci.Equals(S(j["table"]), S(sp["table"])));
                    if (join == null) { join = new JObject { ["schema"] = sp["schema"], ["table"] = sp["table"], ["on"] = sp["on"], ["alias"] = Unique(S(o["source"]) + "_UD") }; owner.Add(join); }
                    o["source"] = S(join["alias"]); o.Remove("split");
                    return;
                }
                foreach (var p in o.Properties().ToList()) {
                    if (p.Name == "query" && (kind == "exists" || kind == "in" || kind == "subquery" || kind == "quantified")) SjQuery(p.Value, depth + 1);
                    else if (p.Value is JContainer) SjExpr(p.Value, depth + 1);
                }
            }
            if (doc["with"] is JArray with) foreach (var cte in with.OfType<JObject>()) SjQuery(cte["query"], 2);
            SjQuery(doc["query"], 1);
        }
        List<JObject> Descendants(JToken t) {
            var list = new List<JObject>(); var st = new Stack<JToken>(); st.Push(t);
            while (st.Count > 0) { var x = st.Pop(); if (x is JArray arr) { for (int i = arr.Count - 1; i >= 0; i--) st.Push(arr[i]); continue; } if (x is JObject o) { list.Add(o); foreach (var p in o.Properties().Reverse()) if (p.Value is JContainer) st.Push(p.Value); } }
            return list;
        }
        // After binding (types known): conditions in SQL's terms. A bool column used as a condition is = 1; IS [NOT] DISTINCT
        // FROM is = / <> where no side can be NULL; the writer's null guards (a <> b AND a IS NOT NULL) fold back; a cast to
        // the type a value already has goes; string + with a side that can be NULL is CONCAT (EF treats NULL as empty).
        JToken Simplify(JToken t, bool condition, int d) {
            var r = SimplifyNode(t, condition, d);
            // A condition used as a value (select new { Late = a > b }) is EF's CASE WHEN … THEN 1 ELSE 0 END: unknown is false.
            if (!condition && r is JObject ro && predicateKinds.Contains(S(ro["kind"]) ?? ""))
                return new JObject { ["kind"] = "case", ["whens"] = new JArray(new JObject { ["when"] = ro, ["then"] = new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = true } }), ["else"] = new JObject { ["kind"] = "literal", ["type"] = "bool", ["value"] = false } };
            return r;
        }
        JToken SimplifyNode(JToken t, bool condition, int d) {
            tpCore.deeper(d);
            if (t is JArray arr) return new JArray(arr.Select(x => Simplify(x, condition, d + 1)));
            var o = t as JObject; if (o == null) return t?.DeepClone();
            var kind = S(o["kind"]);
            JToken Cond(JToken x) { return x == null ? null : Simplify(x, true, d + 1); }
            JToken Value(JToken x) { return x == null ? null : Simplify(x, false, d + 1); }
            JObject copy;
            switch (kind) {
                case "select": {
                    copy = new JObject();
                    foreach (var p in o.Properties()) copy[p.Name] = p.Name == "where" || p.Name == "having" ? Cond(p.Value) : Value(p.Value);
                    return copy;
                }
                case "join": { copy = (JObject)o.DeepClone(); copy["left"] = Value(o["left"]); copy["right"] = Value(o["right"]); if (o["on"] != null) copy["on"] = Cond(o["on"]); return copy; }
                case "and": case "or": {
                    var args = ((JArray)o["args"]).Select(Cond).ToList();

                    if (kind == "and") args = Guards(args);
                    var j = kind == "and" ? AndOf(args) : OrOf(args);
                    return j ?? Cmp("eq", Lit("int", "1"), Lit("int", kind == "and" ? "1" : "0"));
                }
                case "not": {
                    var inner = Cond(o["operand"]);
                    if (B(o["annotations"]?["linq"]?["csharp"])) {
                        // C#'s !: where a NULL can make the condition unknown, say what C# means; otherwise SQL's NOT is it.
                        if (Unknowable(inner)) return Cond(CSharpNot(inner));
                        if (S(inner["kind"]) == "in" || S(inner["kind"]) == "like" || S(inner["kind"]) == "between") { var flipped = inner.DeepClone(); flipped["not"] = !B(inner["not"]); return flipped; }
                    }
                    if (S(inner["kind"]) == "compare" && S(inner["op"]) == "eq" && S(inner["left"]["type"]) == "bool" && !Nullable(inner["left"]) && S(inner["right"]["kind"]) == "literal" && (S(inner["right"]["value"]) == "1" || S(inner["right"]["value"]) == "0"))
                        return Cmp("eq", inner["left"], Lit("int", S(inner["right"]["value"]) == "1" ? "0" : "1"));
                    return new JObject { ["kind"] = "not", ["operand"] = inner };
                }
                case "case": {
                    copy = new JObject { ["kind"] = "case" };
                    if (o["operand"] != null) copy["operand"] = Value(o["operand"]);
                    copy["whens"] = new JArray(((JArray)o["whens"]).OfType<JObject>().Select(w => new JObject { ["when"] = o["operand"] != null ? Value(w["when"]) : Cond(w["when"]), ["then"] = Value(w["then"]) }));
                    if (o["else"] != null) copy["else"] = Value(o["else"]);
                    return Condition(copy, condition);
                }
                case "compare": {
                    copy = (JObject)o.DeepClone(); copy["left"] = Value(o["left"]); copy["right"] = Value(o["right"]);
                    var op = S(copy["op"]); var l = copy["left"]; var r = copy["right"];
                    if (op == "isNotDistinctFrom" && (!Nullable(l) || !Nullable(r))) copy["op"] = op = "eq";
                    if (op == "isDistinctFrom" && !Nullable(l) && !Nullable(r)) copy["op"] = op = "ne";
                    // bool = true / false as SQL says it: = 1 / = 0.
                    foreach (var side in new[] { "left", "right" }) {
                        var x = copy[side];
                        if (S(x["kind"]) == "literal" && S(x["type"]) == "bool" && (op == "eq" || op == "ne")) copy[side] = Lit("int", B(x["value"]) ? "1" : "0");
                    }
                    return copy;
                }
                case "isNull": case "like": case "in": case "exists": case "between": case "quantified": {
                    copy = new JObject();
                    foreach (var p in o.Properties()) copy[p.Name] = p.Name == "query" || p.Name == "list" ? Value(p.Value) : p.Value is JContainer ? Value(p.Value) : p.Value.DeepClone();
                    return copy;
                }
                case "cast": {
                    var operand = Value(o["operand"]);
                    var to = S(o["to"]["type"]); var from = S(operand["type"]);
                    bool dates = (to == "datetime" || to == "date") && (from == "date" || from == "datetime") && to == "datetime";
                    if (to == from || dates || S(operand["kind"]) == "literal" && S(operand["type"]) == "null") return Condition(operand, condition);
                    copy = (JObject)o.DeepClone(); copy["operand"] = operand;
                    return Condition(copy, condition);
                }
                case "binary": {
                    copy = (JObject)o.DeepClone(); copy["left"] = Value(o["left"]); copy["right"] = Value(o["right"]);
                    if (S(copy["op"]) == "add" && (S(copy["left"]["type"]) == "string" || S(copy["right"]["type"]) == "string") && (Nullable(copy["left"]) || Nullable(copy["right"]))) {
                        // EF's string + treats NULL as empty: CONCAT (with no NULL possible, SQL's + is the same). One CONCAT per chain.
                        var parts = new List<JToken>();
                        foreach (var side in new[] { copy["left"], copy["right"] })
                            if (S(side["kind"]) == "call" && S(side["fn"]) == "concat") parts.AddRange((JArray)side["args"]); else parts.Add(side);
                        return CallOf("concat", parts.ToArray());
                    }
                    return Condition(copy, condition);
                }
                case "call": {
                    copy = (JObject)o.DeepClone(); copy["args"] = Value(o["args"]);
                    // COALESCE of a value that can't be NULL is that value (EF's Sum over a group of NOT NULL values).
                    if (S(copy["fn"]) == "coalesce" && copy["args"] is JArray ca && ca.Count == 2 && !Nullable(ca[0]) && S(ca[0]["kind"]) != "subquery") return Condition(ca[0], condition);
                    return Condition(copy, condition);
                }
                default: {
                    copy = new JObject();
                    foreach (var p in o.Properties()) copy[p.Name] = p.Value is JContainer ? Simplify(p.Value, false, d + 1) : p.Value.DeepClone();
                    return Condition(copy, condition);
                }
            }
        }
        // A value where a condition belongs: a bool column (or bool literal) is SQL's = 1.
        JToken Condition(JToken e, bool condition) {
            if (!condition || predicateKinds.Contains(S(e["kind"]) ?? "") || S(e["kind"]) == "sqlText") return e;
            if (S(e["kind"]) == "literal" && S(e["type"]) == "bool") return e;
            return Cmp("eq", e, Lit("int", "1"));
        }
        // In one AND: x IS NOT NULL makes x's IS [NOT] DISTINCT FROM plain = / <> and drops x IS NULL from sibling ORs; then it
        // goes when a sibling already implies it (a comparison or IN over x is never true for a NULL x).
        List<JToken> Guards(List<JToken> args) {
            string Key(JToken e) {
                JToken Strip(JToken t) {
                    if (t is JObject ob) return new JObject(ob.Properties().Where(p => p.Name != "span" && p.Name != "type" && p.Name != "sqlType" && p.Name != "nullable").Select(p => new JProperty(p.Name, Strip(p.Value))));
                    if (t is JArray ar) return new JArray(ar.Select(Strip));
                    return t.DeepClone();
                }
                return Strip(e).ToString(Newtonsoft.Json.Formatting.None);
            }
            var notNull = new HashSet<string>(args.Where(x => S(x["kind"]) == "isNull" && B(x["not"])).Select(x => Key(x["operand"])), StringComparer.Ordinal);
            if (notNull.Count == 0) return args;
            bool Known(JToken e) { return !Nullable(e) || notNull.Contains(Key(e)); }
            var result = new List<JToken>();
            foreach (var x in args) {
                var y = x;
                if (S(x["kind"]) == "compare" && S(x["op"]) == "isNotDistinctFrom" && (Known(x["left"]) || Known(x["right"]))) { y = x.DeepClone(); y["op"] = "eq"; }
                if (S(x["kind"]) == "compare" && S(x["op"]) == "isDistinctFrom" && Known(x["left"]) && Known(x["right"])) { y = x.DeepClone(); y["op"] = "ne"; }
                if (S(x["kind"]) == "or") {
                    var kept = ((JArray)x["args"]).Where(z => !(S(z["kind"]) == "isNull" && !B(z["not"]) && notNull.Contains(Key(z["operand"])))).ToList();
                    y = kept.Count == ((JArray)x["args"]).Count ? x : (OrOf(kept) ?? Cmp("eq", Lit("int", "1"), Lit("int", "0")));
                }
                result.Add(y);
            }
            // Drop the guards other conditions imply.
            bool Implies(JToken c, string key) {
                var k = S(c["kind"]);
                if (k == "compare" && S(c["op"]) != "isDistinctFrom" && S(c["op"]) != "isNotDistinctFrom") return Key(c["left"]) == key || Key(c["right"]) == key;
                if ((k == "like" || k == "in" || k == "between") && !B(c["not"])) return Key(c["operand"]) == key;
                if ((k == "in" || k == "like" || k == "between") && B(c["not"])) return Key(c["operand"]) == key;
                return false;
            }
            return result.Where(x => !(S(x["kind"]) == "isNull" && B(x["not"]) && result.Any(c => c != x && Implies(c, Key(x["operand"]))))).ToList();
        }
    }
    return Read;
})();
