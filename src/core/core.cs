// Transpose core (src/core/core.cs): the query model's shared machinery (docs/MODEL.md).
// Refusals and the entry point, bounded text and JSON checks, validation, canonical form and equality, binding, literal
// lifting, company scope and alias renaming. Pure: no file, database or ERP access; metadata comes only through the
// injected catalog lookup (docs/CATALOG.md). Needs only the standard usings. Exposes tpCore.
var tpCore = new Func<(
    string modelVersion,
    (int maxJsonDepth, int maxBrackets) limits,
    Func<string, string, JObject, Exception> refuse,
    Action<List<JObject>, string, string, JObject> warn,
    Func<Func<List<JObject>, JObject>, JObject> run,
    Action<int> deeper,
    Action<string, string> checkText,
    Func<string, JToken> parseJson,
    Func<JToken, JObject> validate,
    Func<JToken, JObject> canonicalize,
    Func<JToken, string> canonical,
    Func<JToken, JToken, bool> equal,
    Func<JObject, Func<string, JObject, JToken>, List<JObject>, JObject> bind,
    Func<JObject, JObject> liftLiterals,
    Func<JObject, Func<string, JObject, JToken>, List<JObject>, JObject> liftScope,
    Func<JObject, Func<string, JObject, JToken>, JObject> lowerScope,
    Func<JObject, Func<string, string>, JObject> renameAliases,
    Func<IEnumerable<JToken>, string, JToken> junction,
    Func<string, string> logicalType,
    IReadOnlyDictionary<string, (int min, int max, string result)> functions,
    IReadOnlyDictionary<string, (string context, string type)> baqConstants,
    Func<JObject, string> sqlTypeOf)>(() => {
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    var ci = StringComparer.OrdinalIgnoreCase;
    var modelVersion = "transpose/query/1";
    // Depth checks, and only depth: a stack overflow can't be caught and ends the app server's process, and Newtonsoft's
    // clone and write and ScriptDom's parser recurse where Deeper can't reach. Size alone never crashes anything, so
    // there are no size limits. Bounds: an Epicor Function has about 16 MB of stack; on
    // 16 MB, Newtonsoft's DeepClone and writer survive 20,000 JSON levels and ScriptDom overflows at 73,700 nested
    // brackets. Each value is half of that bound.
    var limits = (maxJsonDepth: 10000, maxBrackets: 35000);

    // ---------- small helpers ----------
    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    bool B(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
    string KindOf(JToken t) { var o = t as JObject; return o == null ? null : S(o["kind"]); }
    bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    string Num(int n) { return n.ToString(inv); }

    // ---------- refusals, warnings and the entry point ----------
    Exception Refuse(string code, string message, JObject span) {
        var ex = new InvalidOperationException(message);
        ex.Data["transpose.code"] = code;
        if (span != null) ex.Data["transpose.span"] = span.ToString(Newtonsoft.Json.Formatting.None);
        return ex;
    }
    string CodeOf(Exception ex) { return ex.Data.Contains("transpose.code") ? ex.Data["transpose.code"] as string : null; }
    JObject SpanOf(JToken t) { var o = t as JObject; return o == null ? null : o["span"] as JObject; }
    void Warn(List<JObject> warnings, string code, string message, JObject span) {
        if (warnings == null || warnings.Any(x => S(x["code"]) == code && S(x["message"]) == message)) return;
        var w = new JObject { ["code"] = code, ["message"] = message };
        if (span != null) w["span"] = span.DeepClone();
        warnings.Add(w);
    }
    JObject Run(Func<List<JObject>, JObject> body) {
        var warnings = new List<JObject>();
        JObject error;
        try {
            var result = body(warnings) ?? new JObject();
            result["warnings"] = new JArray(warnings);
            return result;
        }
        catch (InsufficientExecutionStackException) { error = new JObject { ["code"] = "R-LIMIT-DEPTH", ["message"] = "The input nests too deeply to process safely." }; }
        catch (Exception ex) when (CodeOf(ex) != null) {
            error = new JObject { ["code"] = CodeOf(ex), ["message"] = ex.Message };
            var span = ex.Data["transpose.span"] as string;
            if (span != null) error["span"] = JObject.Parse(span);
        }
        catch (Exception ex) { error = new JObject { ["code"] = "INTERNAL", ["message"] = "Transpose bug: " + ex.Message }; }
        return new JObject { ["error"] = error, ["warnings"] = new JArray(warnings) };
    }
    // Every recursive walk calls this first: a limit on depth, and a stack check so the app server never overflows.
    void Deeper(int depth) {
        if (depth > limits.maxJsonDepth) throw Refuse("R-LIMIT-DEPTH", "The input nests more than " + Num(limits.maxJsonDepth) + " levels deep.", null);
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
    }

    // ---------- bounded text and JSON ----------
    void CheckText(string text, string what) {
        if (text == null) return;
        int depth = 0, line = 1, col = 0;
        foreach (var ch in text) {
            col++;
            if (ch == '\n') { line++; col = 0; }
            else if (ch == '(' || ch == '[' || ch == '{') {
                if (++depth > limits.maxBrackets)
                    throw Refuse("R-LIMIT-DEPTH", "The " + what + " nests brackets more than " + Num(limits.maxBrackets) + " deep.", new JObject { ["line"] = line, ["col"] = col, ["length"] = 1 });
            }
            else if (ch == ')' || ch == ']' || ch == '}') depth--;
        }
    }
    JToken ParseJson(string text) {
        if (string.IsNullOrWhiteSpace(text)) throw Refuse("R-JSON", "No JSON was given.", null);
        int depth = 0; bool inString = false, escaped = false;
        foreach (var ch in text) {
            if (inString) { if (escaped) escaped = false; else if (ch == '\\') escaped = true; else if (ch == '"') inString = false; continue; }
            if (ch == '"') inString = true;
            else if (ch == '{' || ch == '[') { if (++depth > limits.maxJsonDepth) throw Refuse("R-LIMIT-DEPTH", "The JSON nests more than " + Num(limits.maxJsonDepth) + " levels deep.", null); }
            else if (ch == '}' || ch == ']') depth--;
        }
        using (var sr = new System.IO.StringReader(text))
        using (var reader = new Newtonsoft.Json.JsonTextReader(sr)) {
            reader.DateParseHandling = Newtonsoft.Json.DateParseHandling.None;
            reader.FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal;
            reader.MaxDepth = limits.maxJsonDepth + 1;
            try {
                var token = JToken.ReadFrom(reader, new JsonLoadSettings { LineInfoHandling = LineInfoHandling.Ignore, CommentHandling = CommentHandling.Ignore, DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                while (reader.Read()) if (reader.TokenType != Newtonsoft.Json.JsonToken.Comment) throw Refuse("R-JSON", "There is more text after the JSON value.", null);
                return token;
            }
            catch (Newtonsoft.Json.JsonReaderException ex) {
                throw Refuse("R-JSON", "The JSON doesn't parse: " + ex.Message, ex.LineNumber > 0 ? new JObject { ["line"] = ex.LineNumber, ["col"] = Math.Max(1, ex.LinePosition) } : null);
            }
        }
    }

    // ---------- types and functions ----------
    string LogicalType(string sqlType) {
        if (string.IsNullOrEmpty(sqlType)) return null;
        var p = sqlType.IndexOf('(');
        switch ((p < 0 ? sqlType : sqlType.Substring(0, p)).Trim().ToLowerInvariant()) {
            case "nvarchar": case "varchar": case "nchar": case "char": case "ntext": case "text": case "xml": case "sysname": return "string";
            case "int": return "int";
            case "bigint": return "long";
            case "smallint": return "short";
            case "tinyint": return "byte";
            case "decimal": case "numeric": case "money": case "smallmoney": return "decimal";
            case "float": return "double";
            case "real": return "float";
            case "bit": return "bool";
            case "date": return "date";
            case "datetime": case "datetime2": case "smalldatetime": return "datetime";
            case "datetimeoffset": return "datetimeoffset";
            case "time": return "time";
            case "uniqueidentifier": return "guid";
            case "varbinary": case "binary": case "image": case "timestamp": case "rowversion": return "binary";
            default: return null;
        }
    }
    // SQL Server's data type precedence, lowest first, in logical types.
    var precedence = new List<string> { "null", "binary", "string", "guid", "bool", "byte", "short", "int", "long", "decimal", "float", "double", "time", "date", "datetime", "datetimeoffset" };
    string Higher(string a, string b) {
        if (a == null || b == null) return null;
        return precedence.IndexOf(a) >= precedence.IndexOf(b) ? a : b;
    }
    // Fixed function catalog (docs/FUNCTIONS.md): name -> arity and result rule (a logical type, T = first argument's type,
    // A2 = third argument's type, common = highest-precedence argument type).
    var functions = new Dictionary<string, (int min, int max, string result)>(StringComparer.Ordinal) {
        ["len"] = (1, 1, "int"), ["left"] = (2, 2, "string"), ["right"] = (2, 2, "string"), ["substring"] = (3, 3, "string"),
        ["upper"] = (1, 1, "string"), ["lower"] = (1, 1, "string"), ["ltrim"] = (1, 1, "string"), ["rtrim"] = (1, 1, "string"), ["trim"] = (1, 1, "string"),
        ["replace"] = (3, 3, "string"), ["charindex"] = (2, 2, "int"), ["concat"] = (2, 254, "string"), ["replicate"] = (2, 2, "string"),
        ["reverse"] = (1, 1, "string"), ["stuff"] = (4, 4, "string"), ["space"] = (1, 1, "string"),
        ["isnull"] = (2, 2, "T"), ["coalesce"] = (2, 254, "common"), ["nullif"] = (2, 2, "T"),
        ["getdate"] = (0, 0, "datetime"), ["sysdatetime"] = (0, 0, "datetime"), ["getutcdate"] = (0, 0, "datetime"),
        ["year"] = (1, 1, "int"), ["month"] = (1, 1, "int"), ["day"] = (1, 1, "int"), ["datepart"] = (2, 2, "int"),
        ["dateadd"] = (3, 3, "A2"), ["datediff"] = (3, 3, "int"), ["eomonth"] = (1, 1, "date"), ["datefromparts"] = (3, 3, "date"),
        ["abs"] = (1, 1, "T"), ["round"] = (2, 2, "T"), ["floor"] = (1, 1, "T"), ["ceiling"] = (1, 1, "T"),
        ["power"] = (2, 2, "T"), ["sqrt"] = (1, 1, "double"), ["sign"] = (1, 1, "T")
    };
    var unitFunctions = new HashSet<string>(StringComparer.Ordinal) { "datepart", "dateadd", "datediff" };
    // The arguments that are numbers (lengths, positions, counts, places, amounts), by function.
    var numberSlots = new Dictionary<string, int[]>(StringComparer.Ordinal) {
        ["left"] = new[] { 1 }, ["right"] = new[] { 1 }, ["substring"] = new[] { 1, 2 }, ["replicate"] = new[] { 1 }, ["stuff"] = new[] { 1, 2 },
        ["space"] = new[] { 0 }, ["round"] = new[] { 1 }, ["dateadd"] = new[] { 1 }, ["datefromparts"] = new[] { 0, 1, 2 }
    };
    // The BAQ constants: the model's context name for each ("baq" for the rest), and its logical type.
    var baqConstants = new Dictionary<string, (string context, string type)>(StringComparer.OrdinalIgnoreCase) {
        ["CompanyID"] = ("company", "string"), ["CurComp"] = ("company", "string"), ["CurrentCompany"] = ("company", "string"),
        ["UserID"] = ("user", "string"), ["CurrentUserID"] = ("user", "string"), ["PlantID"] = ("plant", "string"), ["CurrentPlant"] = ("plant", "string"),
        ["Today"] = ("today", "date")
    };
    foreach (var name in ("Tomorrow Yesterday FirstDayOfMonth LastDayOfMonth FirstDayOfNextMonth LastDayOfNextMonth FirstDayOfPrevMonth LastDayOfPrevMonth FirstDayOfWeek LastDayOfWeek "
        + "FirstDayOfNextWeek LastDayOfNextWeek FirstDayOfPrevWeek LastDayOfPrevWeek FirstDayOfUserCultureWeek").Split(' ')) baqConstants[name] = ("baq", "date");
    foreach (var name in "Week DayOfWeek Month Day Year CurrentTime DEC_COST DEC_GENERAL DEC_PRICE".Split(' ')) baqConstants[name] = ("baq", "int");
    foreach (var name in "DesignMode IsMultiTenant MobileConnect GlobalSecurityManager SecurityManager".Split(' ')) baqConstants[name] = ("baq", "bool");
    foreach (var name in ("CompanyName CountryCode CountryGroupCode DefaultUOM EmployeeID LanguageID ProductCode ProductName VersionString WorkstationDescription WorkstationID "
        + "CurCompName CurLangID CurrentCompanyName CurrentEmployeeID CurrentLanguageID DefUM DefaultUM").Split(' ')) baqConstants[name] = ("baq", "string");
    // The SQL Server spelling of a type object (MODEL.md section 6), when it doesn't carry one.
    string SqlTypeOf(JObject to) {
        if (S(to["sqlType"]) != null) return S(to["sqlType"]);
        switch (S(to["type"])) {
            case "string": {
                var length = to["length"] != null && to["length"].Type == JTokenType.Integer ? (int)to["length"] : -1;
                return (to["unicode"] != null && !B(to["unicode"]) ? "varchar" : "nvarchar") + "(" + (length < 0 ? "max" : Num(length)) + ")";
            }
            case "int": return "int";
            case "long": return "bigint";
            case "short": return "smallint";
            case "byte": return "tinyint";
            case "decimal":
                return to["precision"] == null ? "decimal" : "decimal(" + Num((int)to["precision"]) + (to["scale"] == null ? "" : "," + Num((int)to["scale"])) + ")";
            case "double": return "float";
            case "float": return "real";
            case "bool": return "bit";
            case "date": return "date";
            case "datetime": return "datetime";
            case "datetimeoffset": return "datetimeoffset";
            case "time": return "time";
            case "guid": return "uniqueidentifier";
            case "binary": return "varbinary(max)";
            default: return null;
        }
    }

    // ---------- validation (MODEL.md section 9; the same rules as docs/model.schema.json) ----------
    // A spec is "field:category", with "!" marking a required field.
    Func<string, List<(string field, string cat, bool required)>> spec = text => text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(f => {
        var colon = f.IndexOf(':'); var name = f.Substring(0, colon); var req = name.EndsWith("!", StringComparison.Ordinal);
        return (req ? name.Substring(0, name.Length - 1) : name, f.Substring(colon + 1), req);
    }).ToList();
    var logical = "enum(string|int|long|short|byte|decimal|double|float|bool|date|datetime|datetimeoffset|time|guid|binary|null)";
    var exprCommon = spec("type:" + logical + " sqlType:string nullable:bool span:span annotations:annotations");
    var nodeCommon = spec("span:span annotations:annotations");
    var exprSpecs = new Dictionary<string, List<(string field, string cat, bool required)>>(StringComparer.Ordinal) {
        ["column"] = spec("source:name name!:name"),
        ["literal"] = spec("type!:" + logical + " value:value unicode:bool"),
        ["param"] = spec("name!:name"),
        ["context"] = spec("name!:enum(company|user|plant|today|now|baq) constant:name"),
        ["unary"] = spec("op!:enum(neg|plus|bitnot) operand!:expr"),
        ["binary"] = spec("op!:enum(add|sub|mul|div|mod|bitand|bitor|bitxor) left!:expr right!:expr"),
        ["compare"] = spec("op!:enum(eq|ne|lt|le|gt|ge|isDistinctFrom|isNotDistinctFrom) left!:expr right!:expr"),
        ["quantified"] = spec("op!:enum(eq|ne|lt|le|gt|ge) quantifier!:enum(all|any) left!:expr query!:query"),
        ["and"] = spec("args!:exprs2"), ["or"] = spec("args!:exprs2"),
        ["not"] = spec("operand!:expr"),
        ["isNull"] = spec("operand!:expr not:bool"),
        ["like"] = spec("operand!:expr pattern!:expr escape:expr not:bool"),
        ["in"] = spec("operand!:expr list:exprs1 query:query not:bool"),
        ["exists"] = spec("query!:query not:bool"),
        ["between"] = spec("operand!:expr low!:expr high!:expr not:bool"),
        ["case"] = spec("operand:expr whens!:whens else:expr"),
        ["cast"] = spec("operand!:expr to!:typeobj style:expr try:bool"),
        ["call"] = spec("fn!:fn args:callargs"),
        ["keyword"] = spec("value!:word"),
        ["aggregate"] = spec("fn!:enum(count|countBig|sum|avg|min|max|stdev|stdevp|var|varp|stringAgg) arg:expr distinct:bool separator:expr orderBy:orderBy"),
        ["window"] = spec("fn!:enum(rowNumber|rank|denseRank|ntile|lag|lead|firstValue|lastValue|count|countBig|sum|avg|min|max|stdev|stdevp|var|varp) args:exprs distinct:bool partitionBy:exprs orderBy:orderBy frame:frame"),
        ["subquery"] = spec("query!:query"),
        ["sqlText"] = spec("text!:text refs:refs")
    };
    var querySpecs = new Dictionary<string, List<(string field, string cat, bool required)>>(StringComparer.Ordinal) {
        ["select"] = spec("distinct:bool top:top items!:items from:source where:expr groupBy:exprs having:expr orderBy:orderBy offset:expr fetch:expr"),
        ["setop"] = spec("op!:enum(union|except|intersect) all:bool left!:query right!:query orderBy:orderBy offset:expr fetch:expr")
    };
    var sourceSpecs = new Dictionary<string, List<(string field, string cat, bool required)>>(StringComparer.Ordinal) {
        ["table"] = spec("schema:name name!:name alias:name"),
        ["join"] = spec("type!:enum(inner|left|right|full|cross) left!:source right!:source on:expr"),
        ["derived"] = spec("query!:query alias!:name columns:names"),
        ["cte"] = spec("name!:name alias:name")
    };
    var objSpecs = new Dictionary<string, List<(string field, string cat, bool required)>>(StringComparer.Ordinal) {
        ["document"] = spec("$model!:model scope!:scope parameters:params with:ctes query!:query write:write annotations:annotations"),
        // A write (MODEL.md section 10): the query gives the rows (UPDATE: the target table and the new values, in set's order;
        // DELETE: the target table; INSERT: the rows, in columns' order).
        ["write"] = spec("kind!:enum(update|delete|insert) set:names schema:name name:name columns:names span:span"),
        ["scope"] = spec("company!:enum(current|any)"),
        ["param"] = spec("name!:name type:" + logical + " sqlType:string value:any lifted:bool annotations:annotations"),
        ["cteDef"] = spec("name!:name columns:names recursive:bool query!:query span:span annotations:annotations"),
        ["top"] = spec("count!:expr percent:bool withTies:bool"),
        ["item"] = spec("name:name expr:expr star:true source:name span:span annotations:annotations"),
        ["order"] = spec("expr!:expr desc:bool span:span"),
        ["when"] = spec("when!:expr then!:expr"),
        ["typeobj"] = spec("type!:" + logical + " precision:int scale:int length:int unicode:bool sqlType:string"),
        ["frame"] = spec("unit!:enum(rows|range) start!:bound end:bound"),
        ["ref"] = spec("source:name name:name param:name"),
        ["span"] = spec("line!:pos col!:pos length:nat")
    };

    JObject Validate(JToken input) {
        var doc = input as JObject;
        if (doc == null || S(doc["$model"]) != modelVersion)
            throw Refuse("R-MODEL", "This isn't a " + modelVersion + " model" + (doc != null && S(doc["$model"]) != null ? " (it says " + S(doc["$model"]) + ")" : "") + ".", null);
        // Depth first, iteratively, so nothing below (ours or Newtonsoft's) recurses into a shape too deep for the stack.
        var stack = new Stack<(JToken token, int depth)>();
        stack.Push((doc, 1));
        while (stack.Count > 0) {
            var (t, d) = stack.Pop();
            if (d > limits.maxJsonDepth) throw Refuse("R-LIMIT-DEPTH", "The model nests more than " + Num(limits.maxJsonDepth) + " levels deep.", null);
            if (t is JObject o) { foreach (var p in o.Properties()) stack.Push((p.Value, d + 1)); }
            else if (t is JArray a) foreach (var x in a) stack.Push((x, d + 1));
        }
        // In a write statement, every number literal, anywhere (a SET value, an INSERT row, a CASE branch, arithmetic,
        // a CAST, the WHERE), must be one a C# decimal holds exactly: at most 28 places, and at most 29 significant
        // digits within its 96 bits. Any other is refused here, before any reader's or writer's conversion, because C#
        // would round it before SQL Server's own rules see it (1.23456789049999999999999999999 + 0.0 stored …891 where
        // SQL stores …890; CAST(1.999…9 AS int) gave 2 where SQL gives 1). A float literal (1e2) is a float, which C#
        // reads to SQL's own double: not checked. The same digits in quotes are text, converted exactly by the writer:
        // not checked either.
        if (doc["write"] != null) {
            var scan = new Stack<JToken>(); scan.Push(doc);
            while (scan.Count > 0) {
                var t = scan.Pop();
                if (t is JArray arr) { foreach (var x in arr) scan.Push(x); continue; }
                if (!(t is JObject o)) continue;
                var lt = S(o["type"]);
                // A float literal without an exponent is a decimal the SQL reader folded from CAST(<decimal> AS float):
                // its digits are the user's decimal's, checked the same.
                bool foldedFloat = (lt == "double" || lt == "float") && (S(o["value"]) ?? "").IndexOfAny(new[] { 'e', 'E' }) < 0;
                if (S(o["kind"]) == "literal" && (lt == "decimal" || lt == "int" || lt == "long" || lt == "short" || lt == "byte" || foldedFloat)) {
                    var text = (S(o["value"]) ?? "").TrimStart('-', '+');
                    var point = text.IndexOf('.');
                    var whole = point < 0 ? text : text.Substring(0, point); var frac = point < 0 ? "" : text.Substring(point + 1);
                    var digits = (whole + frac).TrimStart('0');
                    if (frac.Length > 28 || digits.Length > 29 || digits.Length == 29 && string.CompareOrdinal(digits, "79228162514264337593543950335") > 0)
                        throw Refuse("R-WRITE-NUMBER", "The number " + S(o["value"]) + " has more digits than a write takes exactly (at most 28 after the point and 29 in all, as a C# decimal holds them). Write fewer digits, or put the number in quotes when it goes into a decimal column.", SpanOf(o));
                }
                foreach (var p in o.Properties()) scan.Push(p.Value);
            }
        }
        var parameters = new HashSet<string>(ci);
        var ctes = new HashSet<string>(ci);
        Exception Bad(string path, string problem, JToken at) { return Refuse("R-INVALID", path + ": " + problem, SpanOf(at)); }
        // Text written into SQL or C# as it is must be exactly what its kind allows.
        var reOpts = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        var wholeText = new System.Text.RegularExpressions.Regex(@"\A-?[0-9]+\z", reOpts);
        var decimalText = new System.Text.RegularExpressions.Regex(@"\A-?([0-9]+(\.[0-9]*)?|\.[0-9]+)\z", reOpts);
        var floatText = new System.Text.RegularExpressions.Regex(@"\A-?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?\z", reOpts);
        var binaryText = new System.Text.RegularExpressions.Regex(@"\A0[xX][0-9A-Fa-f]*\z", reOpts);
        var paramName = new System.Text.RegularExpressions.Regex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", reOpts);
        var sqlTypeText = new System.Text.RegularExpressions.Regex(@"\A[A-Za-z][A-Za-z0-9_]*(\s*\(\s*([0-9]+|max)\s*(,\s*[0-9]+\s*)?\))?\z", reOpts | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // A table or query hint as SQL Server spells one (NOLOCK, INDEX(IX_Part), MAXDOP 1, OPTIMIZE FOR (@p = 1),
        // USE HINT('…')): words, numbers, @names, [names] and 'text' (both with their doubled-quote escapes), whitespace,
        // and ( ) , = . -, with brackets that balance and never close more than they opened. No ; and no comment can
        // appear outside quotes, so the text can't leave the WITH (…) or OPTION (…) it's written into.
        bool HintText(string s) {
            if (string.IsNullOrEmpty(s)) return false;
            int depth = 0, i = 0;
            bool Word(char c) { return c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_'; }
            while (i < s.Length) {
                var c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { i++; continue; }
                if (Word(c) || c == '@') { i++; while (i < s.Length && Word(s[i])) i++; continue; }
                if (c == '[' || c == '\'') {   // (N'…' is the word N, then the text)
                    var close = c == '[' ? ']' : '\'';
                    i++;
                    while (true) {
                        if (i >= s.Length) return false;
                        if (s[i] == close) { if (i + 1 < s.Length && s[i + 1] == close) { i += 2; continue; } i++; break; }
                        i++;
                    }
                    continue;
                }
                if (c == '(') { depth++; i++; continue; }
                if (c == ')') { if (--depth < 0) return false; i++; continue; }
                if (c == ',' || c == '=' || c == '.') { i++; continue; }
                if (c == '-' && !(i + 1 < s.Length && s[i + 1] == '-')) { i++; continue; }
                return false;
            }
            return depth == 0;
        }

        void Fields(JObject o, List<(string field, string cat, bool required)> fields, List<(string field, string cat, bool required)> common, string path, int depth) {
            foreach (var f in fields) if (f.required && o[f.field] == null) throw Bad(path, "missing \"" + f.field + "\".", o);
            foreach (var p in o.Properties()) {
                if (p.Name == "kind") continue;
                var f = fields.FirstOrDefault(x => x.field == p.Name);
                if (f.field == null && common != null) f = common.FirstOrDefault(x => x.field == p.Name);
                if (f.field == null) throw Bad(path, "unknown field \"" + p.Name + "\".", o);
                Value(p.Value, f.cat, path + "." + p.Name, depth + 1, false);
            }
        }
        JObject Obj(JToken t, string path) { var o = t as JObject; if (o == null) throw Bad(path, "expected an object.", null); return o; }
        JArray Arr(JToken t, string path, int min) {
            var a = t as JArray; if (a == null) throw Bad(path, "expected an array.", null);
            if (a.Count < min) throw Bad(path, "needs at least " + Num(min) + " entr" + (min == 1 ? "y" : "ies") + ".", null);
            return a;
        }
        void Each(JToken t, string path, int min, string cat, int depth, bool keywordOk) { var a = Arr(t, path, min); for (int i = 0; i < a.Count; i++) Value(a[i], cat, path + "[" + Num(i) + "]", depth + 1, keywordOk); }
        void Kinded(JToken t, Dictionary<string, List<(string field, string cat, bool required)>> specs, List<(string field, string cat, bool required)> common, string what, string path, int depth) {
            var o = Obj(t, path); var kind = S(o["kind"]);
            List<(string field, string cat, bool required)> fields;
            if (kind == null || !specs.TryGetValue(kind, out fields)) throw Bad(path, "\"" + (kind ?? "(no kind)") + "\" isn't a kind of " + what + ".", o);
            Fields(o, fields, common, path, depth);
        }
        void Value(JToken t, string cat, string path, int depth, bool keywordOk) {
            Deeper(depth);
            if (cat.StartsWith("enum(", StringComparison.Ordinal)) {
                var s = S(t);
                if (s == null || !cat.Substring(5, cat.Length - 6).Split('|').Contains(s)) throw Bad(path, "must be one of " + cat.Substring(5, cat.Length - 6).Replace("|", ", ") + ".", null);
                return;
            }
            switch (cat) {
                case "expr": {
                    Kinded(t, exprSpecs, exprCommon, "expression", path, depth);
                    var o = (JObject)t; var kind = S(o["kind"]);
                    switch (kind) {
                        case "literal": {
                            var type = S(o["type"]); var v = o["value"];
                            if (type == "null") { if (v != null) throw Bad(path, "a null literal has no value.", o); }
                            else if (type == "bool") { if (v == null || v.Type != JTokenType.Boolean) throw Bad(path, "a bool literal's value is true or false.", o); }
                            else if (v == null || v.Type != JTokenType.String) throw Bad(path, "a " + type + " literal's value is a string.", o);
                            // A number's text is written into SQL and C# as it is, so it must be a number
                            // ("0; SELECT 2;--" as an int literal would make a second statement).
                            else if ((type == "int" || type == "long" || type == "short" || type == "byte") && !wholeText.IsMatch(S(v))) throw Bad(path, "a " + type + " literal's value is a whole number.", o);
                            else if (type == "decimal" && !decimalText.IsMatch(S(v))) throw Bad(path, "a decimal literal's value is a number.", o);
                            else if ((type == "double" || type == "float") && !floatText.IsMatch(S(v))) throw Bad(path, "a " + type + " literal's value is a number.", o);
                            else if (type == "binary" && !binaryText.IsMatch(S(v))) throw Bad(path, "a binary literal's value is 0x and hex digits.", o);
                            break;
                        }
                        case "param": if (!parameters.Contains(S(o["name"]))) throw Refuse("R-UNKNOWNPARAM", path + ": parameter \"" + S(o["name"]) + "\" isn't declared.", SpanOf(o)); break;
                        case "context":
                            if ((S(o["name"]) == "baq") != (o["constant"] != null)) throw Bad(path, "a context node names a constant exactly when its name is \"baq\".", o);
                            // Written after @ in SQL and as a name in a BAQ: only a cataloged BAQ constant, never
                            // other text ("@ROWCOUNT; SELECT 2;--" would make a second statement).
                            if (o["constant"] != null && (!paramName.IsMatch(S(o["constant"]) ?? "") || !baqConstants.ContainsKey(S(o["constant"]))))
                                throw Bad(path + ".constant", "\"" + S(o["constant"]) + "\" isn't a BAQ constant.", o);
                            break;
                        case "sqlText": {
                            var refs = (o["refs"] as JArray) ?? new JArray();
                            for (int i = 0; i < refs.Count; i++) {
                                var r = (JObject)refs[i];
                                if ((r["name"] == null) == (r["param"] == null) || (r["param"] != null && r["source"] != null)) throw Bad(path + ".refs[" + Num(i) + "]", "a reference is a column (source, name) or a parameter (param).", o);
                                if (r["param"] != null && !parameters.Contains(S(r["param"]))) throw Refuse("R-UNKNOWNPARAM", path + ": parameter \"" + S(r["param"]) + "\" isn't declared.", SpanOf(o));
                            }
                            var placeholders = System.Text.RegularExpressions.Regex.Matches(S(o["text"]).Replace("{{", "").Replace("}}", ""), @"\{(\d+)\}").Cast<System.Text.RegularExpressions.Match>().Select(mt => int.Parse(mt.Groups[1].Value, inv));
                            if (placeholders.Any(n => n >= refs.Count)) throw Bad(path, "a placeholder has no reference.", o);
                            break;
                        }
                        case "in": if ((o["list"] == null) == (o["query"] == null)) throw Bad(path, "an IN has either a list or a query.", o); break;
                        case "keyword": if (!keywordOk) throw Bad(path, "a keyword can only be a function argument.", o); break;
                        case "aggregate": {
                            var fn = S(o["fn"]);
                            if (o["arg"] == null && fn != "count" && fn != "countBig") throw Bad(path, fn + " needs an argument.", o);
                            if (fn == "stringAgg" && o["separator"] == null) throw Bad(path, "stringAgg needs a separator.", o);
                            break;
                        }
                        case "call": {
                            var fn = S(o["fn"]); var args = o["args"] as JArray; var n = args == null ? 0 : args.Count; var f = functions[fn];
                            if (n < f.min || n > f.max) throw Bad(path, fn + " takes " + (f.min == f.max ? Num(f.min) : Num(f.min) + " to " + Num(f.max)) + " arguments, not " + Num(n) + ".", o);
                            if (unitFunctions.Contains(fn) && KindOf(args[0]) != "keyword") throw Bad(path, fn + "'s first argument is a unit keyword.", o);
                            // A number argument (a length, a count) holds no text, date or bit literal: writers put a number
                            // literal's validated digits there (a string literal there would reach the C#).
                            int[] slots;
                            if (numberSlots.TryGetValue(fn, out slots))
                                foreach (var i in slots) {
                                    if (i >= n) continue;
                                    var a = args[i];
                                    while (KindOf(a) == "unary" && a["operand"] != null) a = a["operand"];
                                    var lt = KindOf(a) == "literal" ? S(a["type"]) : null;
                                    if (lt != null && lt != "int" && lt != "long" && lt != "short" && lt != "byte" && lt != "decimal" && lt != "double" && lt != "float" && lt != "null")
                                        throw Bad(path + ".args[" + Num(i) + "]", fn + " takes a number here, not a " + lt + " literal.", o);
                                }
                            break;
                        }
                    }
                    return;
                }
                case "query": {
                    Kinded(t, querySpecs, nodeCommon, "query", path, depth);
                    var o = (JObject)t;
                    if (S(o["kind"]) == "select" && o["from"] != null) {
                        var seen = new HashSet<string>(ci);
                        void Declare(JObject src) {
                            var kind = S(src["kind"]);
                            if (kind == "join") { Declare((JObject)src["left"]); Declare((JObject)src["right"]); return; }
                            var alias = S(src["alias"]) ?? S(src["name"]);
                            if (alias != null && !seen.Add(alias)) throw Refuse("R-DUPALIAS", path + ": two sources are called \"" + alias + "\".", SpanOf(src));
                        }
                        Declare((JObject)o["from"]);
                    }
                    return;
                }
                case "source": {
                    Kinded(t, sourceSpecs, nodeCommon, "source", path, depth);
                    var o = (JObject)t; var kind = S(o["kind"]);
                    if (kind == "join" && (S(o["type"]) == "cross") != (o["on"] == null)) throw Bad(path, S(o["type"]) == "cross" ? "a cross join has no ON." : "a " + S(o["type"]) + " join needs an ON.", o);
                    if (kind == "cte" && !ctes.Contains(S(o["name"]))) throw Bad(path, "\"" + S(o["name"]) + "\" isn't a CTE declared before this point.", o);
                    return;
                }
                case "exprs": Each(t, path, 0, "expr", depth, false); return;
                case "exprs1": Each(t, path, 1, "expr", depth, false); return;
                case "exprs2": Each(t, path, 2, "expr", depth, false); return;
                case "callargs": Each(t, path, 0, "expr", depth, true); return;
                case "orderBy": Each(t, path, 0, "order", depth, false); return;
                case "whens": Each(t, path, 1, "when", depth, false); return;
                case "names": Each(t, path, 0, "name", depth, false); return;
                case "refs": Each(t, path, 0, "ref", depth, false); return;
                case "items": {
                    var a = Arr(t, path, 1);
                    for (int i = 0; i < a.Count; i++) {
                        var p = path + "[" + Num(i) + "]"; var o = Obj(a[i], p);
                        Fields(o, objSpecs["item"], null, p, depth + 1);
                        if ((o["expr"] == null) == (o["star"] == null)) throw Bad(p, "an item has either an expression or a star.", o);
                        if (o["star"] != null && o["name"] != null) throw Bad(p, "a star item has no name.", o);
                        if (o["star"] == null && o["source"] != null) throw Bad(p, "only a star item has a source.", o);
                    }
                    return;
                }
                case "params": {
                    var a = Arr(t, path, 0);
                    for (int i = 0; i < a.Count; i++) {
                        var p = path + "[" + Num(i) + "]"; var o = Obj(a[i], p);
                        Fields(o, objSpecs["param"], null, p, depth + 1);
                        // Written as @name in SQL and as a variable in C#: a name, nothing else.
                        if (!paramName.IsMatch(S(o["name"]) ?? "")) throw Bad(p + ".name", "a parameter's name is letters, digits and _, starting with a letter or _.", o);
                        if (!parameters.Add(S(o["name"]))) throw Bad(p, "parameter \"" + S(o["name"]) + "\" is declared twice.", o);
                    }
                    return;
                }
                case "ctes": {
                    var a = Arr(t, path, 0);
                    for (int i = 0; i < a.Count; i++) {
                        var p = path + "[" + Num(i) + "]"; var o = Obj(a[i], p);
                        Fields(o, objSpecs["cteDef"], null, p, depth + 1);
                        if (!ctes.Add(S(o["name"]))) throw Bad(p, "CTE \"" + S(o["name"]) + "\" is declared twice.", o);
                    }
                    return;
                }
                case "bound": {
                    if (S(t) != null) { Value(t, "enum(unboundedPreceding|currentRow|unboundedFollowing)", path, depth, false); return; }
                    var o = Obj(t, path);
                    if (o.Count != 1 || (o["preceding"] == null && o["following"] == null)) throw Bad(path, "a frame bound is a keyword, {\"preceding\": n} or {\"following\": n}.", null);
                    Value(o.Properties().First().Value, "nat", path, depth + 1, false);
                    return;
                }
                case "name": { var s = S(t); if (s == null || s.Length == 0 || s.Length > 128) throw Bad(path, "a name is 1 to 128 characters.", null); return; }
                case "string": if (S(t) == null) throw Bad(path, "expected a string.", null); return;
                case "text": if (string.IsNullOrEmpty(S(t))) throw Bad(path, "expected text.", null); return;
                case "word": { var s = S(t); if (s == null || s.Length == 0 || !char.IsLower(s[0]) || !s.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))) throw Bad(path, "a keyword is lower-case letters and digits.", null); return; }
                case "fn": { var s = S(t); if (s == null || !functions.ContainsKey(s)) throw Bad(path, "\"" + (s ?? "") + "\" isn't in the function catalog (docs/FUNCTIONS.md).", null); return; }
                case "bool": if (t.Type != JTokenType.Boolean) throw Bad(path, "expected true or false.", null); return;
                case "true": if (!B(t)) throw Bad(path, "expected true.", null); return;
                case "int": if (t.Type != JTokenType.Integer) throw Bad(path, "expected an integer.", null); return;
                case "pos": if (t.Type != JTokenType.Integer || (long)t < 1) throw Bad(path, "expected a positive integer.", null); return;
                case "nat": if (t.Type != JTokenType.Integer || (long)t < 0) throw Bad(path, "expected a whole number.", null); return;
                case "value": if (t.Type != JTokenType.String && t.Type != JTokenType.Boolean) throw Bad(path, "expected a string or true/false.", null); return;
                case "any": return;
                case "model": return;
                case "annotations": {
                    var o = Obj(t, path); foreach (var p in o.Properties()) if (!(p.Value is JObject)) throw Bad(path + "." + p.Name, "annotations are grouped in objects by language.", null);
                    // The SQL hints are written into SQL and BAQ as they are: a table's WITH (…), a join's hint word and the
                    // query's OPTION (…). Each must stay inside its own brackets.
                    if (o["sql"] is JObject sqlNotes) {
                        if (sqlNotes["joinHint"] != null) Value(sqlNotes["joinHint"], "enum(LOOP|HASH|MERGE|REMOTE)", path + ".sql.joinHint", depth + 1, false);
                        foreach (var f in new[] { "hints", "option" }) {
                            if (sqlNotes[f] == null) continue;
                            var list = Arr(sqlNotes[f], path + ".sql." + f, 1);
                            for (int i = 0; i < list.Count; i++)
                                if (!HintText(S(list[i]))) throw Bad(path + ".sql." + f + "[" + Num(i) + "]", "isn't a SQL Server hint (words, numbers, @names, [names], 'text', ( ) , = . and -).", null);
                        }
                    }
                    return;
                }
                default: {
                    List<(string field, string cat, bool required)> fields;
                    if (!objSpecs.TryGetValue(cat, out fields)) throw Refuse("INTERNAL", "Transpose bug: no validation rule \"" + cat + "\".", null);
                    Fields(Obj(t, path), fields, null, path, depth);
                    // A type's SQL spelling is written into SQL as it is: only a SQL Server type name, with its length or
                    // precision and scale (a model is input, and text here would be code).
                    if (cat == "typeobj" && S(((JObject)t)["sqlType"]) != null && !sqlTypeText.IsMatch(S(((JObject)t)["sqlType"])))
                        throw Bad(path + ".sqlType", "isn't a SQL Server type (a name, with (n), (max) or (p, s)).", t);
                    // A type given twice says one thing: SQL writes sqlType, so length, precision and scale must agree with it
                    // (otherwise varchar(3) with no length would skip the LINQ writer's length check).
                    if (cat == "typeobj" && S(((JObject)t)["sqlType"]) != null) {
                        var to = (JObject)t;
                        var args = System.Text.RegularExpressions.Regex.Match(S(to["sqlType"]), @"\(\s*([0-9]+|max)\s*(,\s*([0-9]+)\s*)?\)", reOpts | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        string first = args.Success ? args.Groups[1].Value.ToLowerInvariant() : null, second = args.Success && args.Groups[3].Success ? args.Groups[3].Value : null;
                        bool SameNumber(string text, JToken v) { long x; return text != null && long.TryParse(text, System.Globalization.NumberStyles.None, inv, out x) && x == (long)v; }
                        if (to["length"] != null && (first == null || second != null || ((long)to["length"] < 0 ? first != "max" : !SameNumber(first, to["length"]))))
                            throw Bad(path + ".length", "doesn't match sqlType " + S(to["sqlType"]) + ".", t);
                        if (to["precision"] != null && !SameNumber(first, to["precision"]))
                            throw Bad(path + ".precision", "doesn't match sqlType " + S(to["sqlType"]) + ".", t);
                        if (to["scale"] != null && !SameNumber(second ?? "0", to["scale"]))
                            throw Bad(path + ".scale", "doesn't match sqlType " + S(to["sqlType"]) + ".", t);
                    }
                    return;
                }
            }
        }
        // Parameters and CTEs are declared before anything refers to them.
        if (doc["parameters"] != null) Value(doc["parameters"], "params", "parameters", 1, false);
        foreach (var p in doc.Properties()) if (p.Name != "parameters" && p.Name != "with" && !objSpecs["document"].Any(f => f.field == p.Name)) throw Bad("model", "unknown field \"" + p.Name + "\".", null);
        Value(doc["scope"], "scope", "scope", 1, false);
        if (doc["with"] != null) {
            // CTEs one at a time, so each sees only the ones before it (and itself, when it's recursive).
            var list = Arr(doc["with"], "with", 0);
            for (int i = 0; i < list.Count; i++) {
                var p = "with[" + Num(i) + "]"; var o = Obj(list[i], p);
                var cteName = S(o["name"]);
                if (cteName != null && ctes.Contains(cteName)) throw Bad(p, "CTE \"" + cteName + "\" is declared twice.", o);
                bool recursive = B(o["recursive"]);
                if (recursive && cteName != null) {
                    // A recursive CTE is an anchor UNION ALL the part that refers to it (MODEL.md section 3).
                    if (KindOf(o["query"]) != "setop" || S(o["query"]["op"]) != "union" || !B(o["query"]["all"])) throw Bad(p, "a recursive CTE is an anchor query UNION ALL a recursive part.", o);
                    ctes.Add(cteName);
                }
                Fields(o, objSpecs["cteDef"], null, p, 2);
                if (!recursive) ctes.Add(cteName);
            }
        }
        Value(doc["query"], "query", "query", 1, false);
        if (doc["annotations"] != null) Value(doc["annotations"], "annotations", "annotations", 1, false);
        return doc;
    }

    // ---------- canonical form and equality ----------
    var defaultFalse = new HashSet<string>(StringComparer.Ordinal) { "distinct", "all", "desc", "not", "percent", "withTies", "try", "unicode", "lifted", "recursive" };
    JToken Canon(JToken t, int depth) {
        Deeper(depth);
        if (t is JObject o) {
            var kind = KindOf(o);
            var props = new List<JProperty>();
            foreach (var p in o.Properties()) {
                var v = p.Value;
                if (p.Name == "span" || p.Name == "annotations" || v.Type == JTokenType.Null) continue;
                if (v.Type == JTokenType.Boolean && !(bool)v && defaultFalse.Contains(p.Name)) continue;
                if (v is JArray empty && empty.Count == 0) continue;
                var cv = Canon(v, depth + 1);
                if ((kind == "and" || kind == "or") && p.Name == "args" && cv is JArray args) {
                    var flat = new JArray();
                    foreach (var x in args) { if (KindOf(x) == kind && x["args"] is JArray inner) foreach (var y in inner) flat.Add(y); else flat.Add(x); }
                    cv = flat;
                }
                props.Add(new JProperty(p.Name, cv));
            }
            props.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
            var result = new JObject(props);
            // A negated number is a negative number: -30 has one form, whether it was written as a literal or as - 30.
            if (kind == "unary" && S(result["op"]) == "neg" && result["operand"] is JObject lit && KindOf(lit) == "literal") {
                var lt = S(lit["type"]); var lv = S(lit["value"]);
                if (lv != null && (lt == "int" || lt == "long" || lt == "decimal" || lt == "double" || lt == "float")) {
                    var negated = new List<JProperty>(lit.Properties().Where(x => x.Name != "value").Select(x => new JProperty(x.Name, x.Value))) { new JProperty("value", lv.StartsWith("-", StringComparison.Ordinal) ? lv.Substring(1) : "-" + lv) };
                    negated.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
                    return new JObject(negated);
                }
            }
            // NOT over a predicate that has its own "not" is that predicate negated: NOT EXISTS and exists{not} are one
            // form, whichever reader wrote it. NOT NOT x is x.
            if (kind == "not" && result["operand"] is JObject operand) {
                var innerKind = KindOf(operand);
                if (innerKind == "not") return operand["operand"].DeepClone();
                if (innerKind == "exists" || innerKind == "in" || innerKind == "like" || innerKind == "isNull" || innerKind == "between") {
                    var flipped = operand.Properties().Where(x => x.Name != "not").Select(x => new JProperty(x.Name, x.Value)).ToList();
                    if (!B(operand["not"])) flipped.Add(new JProperty("not", true));
                    flipped.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
                    return new JObject(flipped);
                }
            }
            return result;
        }
        if (t is JArray a) return new JArray(a.Select(x => Canon(x, depth + 1)));
        return t.DeepClone();
    }
    JObject Canonicalize(JToken model) { return (JObject)Canon(Validate(model), 1); }
    string Canonical(JToken model) { return Canonicalize(model).ToString(Newtonsoft.Json.Formatting.None); }

    // ---------- alias renaming ----------
    // namer maps each declared alias to its new name; null renames by position (t1, t2, ...; CTEs c1, c2, ...).
    JObject RenameAliases(JObject model, Func<string, string> namer) {
        var m = (JObject)Validate(model).DeepClone();
        int tables = 0, cteCount = 0;
        Func<string, string> next = namer ?? (old => "t" + Num(++tables));
        var cteMap = new Dictionary<string, string>(ci);
        string Find(List<Dictionary<string, string>> chain, string old) {
            for (int i = chain.Count - 1; i >= 0; i--) { string nw; if (chain[i].TryGetValue(old, out nw)) return nw; }
            return null;
        }
        void Expr(JToken t, List<Dictionary<string, string>> chain, int depth) {
            Deeper(depth);
            if (t is JArray a) { foreach (var x in a) Expr(x, chain, depth + 1); return; }
            var o = t as JObject; if (o == null) return;
            var kind = KindOf(o);
            if (kind == "column" && S(o["source"]) != null) { var nw = Find(chain, S(o["source"])); if (nw != null) o["source"] = nw; }
            // sqlText holds its references as {n} placeholders, so renaming touches only the refs.
            if (kind == "sqlText" && o["refs"] is JArray refs)
                foreach (var r in refs.OfType<JObject>()) { var nw = S(r["source"]) == null ? null : Find(chain, S(r["source"])); if (nw != null) r["source"] = nw; }
            foreach (var p in o.Properties().ToList()) {
                if (p.Name == "query" && (kind == "exists" || kind == "in" || kind == "subquery" || kind == "quantified")) Query(p.Value, chain, depth + 1);
                else if (p.Value is JObject || p.Value is JArray) Expr(p.Value, chain, depth + 1);
            }
        }
        void Declare(JObject src, Dictionary<string, string> scope, List<JObject> derived) {
            var kind = S(src["kind"]);
            if (kind == "join") { Declare((JObject)src["left"], scope, derived); Declare((JObject)src["right"], scope, derived); return; }
            if (kind == "cte") { string nw; if (cteMap.TryGetValue(S(src["name"]), out nw)) { if (src["alias"] == null) src["alias"] = S(src["name"]); src["name"] = nw; } }
            if (kind == "derived") derived.Add(src);
            var old = S(src["alias"]) ?? S(src["name"]);
            var renamed = next(old);
            scope[old] = renamed;
            src["alias"] = renamed;
        }
        void Ons(JObject src, List<Dictionary<string, string>> chain, int depth) {
            if (S(src["kind"]) != "join") return;
            Ons((JObject)src["left"], chain, depth + 1); Ons((JObject)src["right"], chain, depth + 1);
            if (src["on"] != null) Expr(src["on"], chain, depth + 1);
        }
        void Query(JToken t, List<Dictionary<string, string>> chain, int depth) {
            Deeper(depth);
            var q = (JObject)t;
            if (S(q["kind"]) == "setop") {
                Query(q["left"], chain, depth + 1); Query(q["right"], chain, depth + 1);
                foreach (var f in new[] { "orderBy", "offset", "fetch" }) if (q[f] != null) Expr(q[f], chain, depth + 1);
                return;
            }
            var scope = new Dictionary<string, string>(ci);
            var derived = new List<JObject>();
            if (q["from"] != null) Declare((JObject)q["from"], scope, derived);
            foreach (var d in derived) Query(d["query"], chain, depth + 1);
            var inner = new List<Dictionary<string, string>>(chain) { scope };
            if (q["from"] != null) Ons((JObject)q["from"], inner, depth + 1);
            foreach (var item in ((JArray)q["items"]).OfType<JObject>()) {
                if (S(item["source"]) != null) { string nw; if (scope.TryGetValue(S(item["source"]), out nw)) item["source"] = nw; }
                if (item["expr"] != null) Expr(item["expr"], inner, depth + 1);
            }
            foreach (var f in new[] { "top", "where", "groupBy", "having", "orderBy", "offset", "fetch" }) if (q[f] != null) Expr(q[f], inner, depth + 1);
        }
        if (m["with"] is JArray with)
            foreach (var cte in with.OfType<JObject>()) {
                // Mapped before its query is walked: a recursive CTE refers to itself.
                var old = S(cte["name"]); var nw = namer == null ? "c" + Num(++cteCount) : old;
                cteMap[old] = nw;
                Query(cte["query"], new List<Dictionary<string, string>>(), 2);
                cte["name"] = nw;
            }
        Query(m["query"], new List<Dictionary<string, string>>(), 1);
        return m;
    }
    bool Equal(JToken a, JToken b) {
        return Canonical(RenameAliases(Validate(a), null)) == Canonical(RenameAliases(Validate(b), null));
    }

    // ---------- builders ----------
    // and/or over any number of conditions: flattens nested ones of the same kind, drops nulls, and returns the single
    // condition itself (or null) when there are fewer than two.
    JToken Junction(IEnumerable<JToken> parts, string kind) {
        var args = new JArray();
        foreach (var p in parts) {
            if (p == null || p.Type == JTokenType.Null) continue;
            if (KindOf(p) == kind && p["args"] is JArray inner) foreach (var x in inner) args.Add(x); else args.Add(p);
        }
        if (args.Count == 0) return null;
        if (args.Count == 1) return args[0];
        return new JObject { ["kind"] = kind, ["args"] = args };
    }
    IEnumerable<JToken> Conjuncts(JToken e) { if (e == null) return Enumerable.Empty<JToken>(); if (KindOf(e) == "and") return ((JArray)e["args"]).ToList(); return new[] { e }; }

    // ---------- binding ----------
    // A source's columns: name, logical type, SQL type, nullability (null = unknown).
    JObject Col(string name, string type, string sqlType, bool? nullable) {
        var c = new JObject { ["name"] = name };
        if (type != null) c["type"] = type;
        if (sqlType != null) c["sqlType"] = sqlType;
        if (nullable.HasValue) c["nullable"] = nullable.Value;
        return c;
    }
    JObject Bind(JObject model, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var m = (JObject)Validate(model).DeepClone();
        var paramTypes = new Dictionary<string, string>(ci);
        if (m["parameters"] is JArray ps) foreach (var p in ps.OfType<JObject>()) paramTypes[S(p["name"])] = S(p["type"]);
        var cteColumns = new Dictionary<string, List<JObject>>(ci);
        var tableRows = new Dictionary<string, List<JObject>>(ci);
        var columnRows = new Dictionary<string, List<JObject>>(ci);
        List<JObject> Tables(string schema, string name) {
            var key = (schema ?? "") + "." + name; List<JObject> r;
            if (!tableRows.TryGetValue(key, out r)) tableRows[key] = r = ((lookup("tables", new JObject { ["schema"] = schema, ["name"] = name }) as JArray) ?? new JArray()).OfType<JObject>().ToList();
            return r;
        }
        List<JObject> Columns(string schema, string table) {
            var key = schema + "." + table; List<JObject> r;
            if (!columnRows.TryGetValue(key, out r)) columnRows[key] = r = ((lookup("columns", new JObject { ["schema"] = schema, ["table"] = table }) as JArray) ?? new JArray()).OfType<JObject>()
                .Select(c => Col(S(c["name"]), LogicalType(S(c["sqlType"])), S(c["sqlType"]), c["nullable"] != null && c["nullable"].Type == JTokenType.Boolean ? (bool?)(bool)c["nullable"] : null)).ToList();
            return r;
        }
        // A scope is the list of sources one SELECT's FROM declares: (alias, columns, on the null side of an outer join).
        List<JObject> OutputOf(JObject q, List<List<(string alias, List<JObject> cols, bool nulls)>> chain, int depth) { return BindQuery(q, chain, depth); }
        (string alias, List<JObject> cols, bool nulls) Entry(string alias, List<JObject> cols, bool nulls) { return (alias, cols, nulls); }
        void Type(JObject e, string type, string sqlType, bool? nullable) {
            if (type != null) e["type"] = type;
            if (sqlType != null) e["sqlType"] = sqlType;
            if (nullable.HasValue) e["nullable"] = nullable.Value;
        }
        (string alias, JObject col, bool nulls) Resolve(string source, string name, List<List<(string alias, List<JObject> cols, bool nulls)>> chain, JObject at) {
            for (int i = chain.Count - 1; i >= 0; i--) {
                if (source != null) {
                    foreach (var en in chain[i]) {
                        if (!Same(en.alias, source)) continue;
                        var col = en.cols.FirstOrDefault(c => Same(S(c["name"]), name));
                        if (col == null) throw Refuse("R-UNKNOWNCOLUMN", "Column " + source + "." + name + " doesn't exist.", SpanOf(at));
                        return (en.alias, col, en.nulls);
                    }
                    continue;
                }
                var hits = chain[i].Where(en => en.cols.Any(c => Same(S(c["name"]), name))).ToList();
                if (hits.Count > 1) throw Refuse("R-AMBIGUOUS", "Column " + name + " is in more than one table (" + string.Join(", ", hits.Select(h => h.alias)) + "); qualify it.", SpanOf(at));
                if (hits.Count == 1) return (hits[0].alias, hits[0].cols.First(c => Same(S(c["name"]), name)), hits[0].nulls);
            }
            throw Refuse("R-UNKNOWNCOLUMN", source == null ? "No table in scope has a column " + name + "." : "No table in scope is called " + source + ".", SpanOf(at));
        }
        string AggregateType(string fn, string argType) {
            switch (fn) {
                case "count": return "int";
                case "countBig": return "long";
                case "sum": case "avg": return argType == "byte" || argType == "short" ? "int" : argType == "float" ? "double" : argType;
                case "stdev": case "stdevp": case "var": case "varp": return "double";
                case "stringAgg": return "string";
                default: return argType;
            }
        }
        void BindExpr(JToken t, List<List<(string alias, List<JObject> cols, bool nulls)>> chain, int depth) {
            Deeper(depth);
            if (t is JArray list) { foreach (var x in list) BindExpr(x, chain, depth + 1); return; }
            var e = t as JObject; if (e == null) return;
            var kind = KindOf(e);
            string TypeOf(JToken x) { return S(x?["type"]); }
            void All(params string[] fields) { foreach (var f in fields) { var v = e[f]; if (v is JArray a) foreach (var x in a) BindExpr(x, chain, depth + 1); else if (v is JObject) BindExpr(v, chain, depth + 1); } }
            switch (kind) {
                case "column": {
                    var r = Resolve(S(e["source"]), S(e["name"]), chain, e);
                    if (r.alias.Length == 0) e.Remove("source"); else e["source"] = r.alias;
                    e["name"] = S(r.col["name"]);
                    bool? nullable = r.nulls ? true : r.col["nullable"] == null ? (bool?)null : (bool)r.col["nullable"];
                    // A column's SQL type is the catalog's, never the input's: writers take it as the value's range.
                    e.Remove("sqlType");
                    Type(e, S(r.col["type"]), S(r.col["sqlType"]), nullable);
                    return;
                }
                case "literal": case "keyword": return;
                case "param": Type(e, paramTypes.TryGetValue(S(e["name"]), out var pt) ? pt : null, null, null); return;
                case "context": {
                    (string context, string type) constant;
                    if (S(e["name"]) != "baq") Type(e, S(e["name"]) == "today" ? "date" : S(e["name"]) == "now" ? "datetime" : "string", null, false);
                    else if (e["type"] == null && baqConstants.TryGetValue(S(e["constant"]), out constant)) Type(e, constant.type, null, null);
                    return;
                }
                case "quantified": {
                    All("left");
                    var cols = OutputOf((JObject)e["query"], chain, depth + 1);
                    if (cols.Count != 1) throw Refuse("R-INVALID", "ALL/ANY (subquery) needs a subquery that returns one column, not " + Num(cols.Count) + ".", SpanOf(e));
                    Type(e, "bool", null, null); return;
                }
                case "unary": All("operand"); Type(e, TypeOf(e["operand"]), null, null); return;
                case "binary": {
                    All("left", "right");
                    var lt = TypeOf(e["left"]); var rt = TypeOf(e["right"]);
                    // + is text concatenation only between text (or text and NULL). Text plus a number is arithmetic in SQL
                    // Server, which converts the text to the number's type by type precedence: '10' + 5 is 15, not '105'.
                    var numeric = new[] { "int", "long", "short", "byte", "decimal", "double", "float" };
                    bool textAndNumber = lt == "string" && numeric.Contains(rt) || rt == "string" && numeric.Contains(lt);
                    Type(e, S(e["op"]) == "add" && (lt == "string" || rt == "string") && !textAndNumber ? "string" : Higher(lt, rt), null, null);
                    return;
                }
                case "compare": case "and": case "or": case "not": case "isNull": case "like": case "between":
                    All("left", "right", "args", "operand", "pattern", "escape", "low", "high"); Type(e, "bool", null, null); return;
                case "in": {
                    All("operand", "list");
                    if (e["query"] != null) { var cols = OutputOf((JObject)e["query"], chain, depth + 1); if (cols.Count != 1) throw Refuse("R-INVALID", "IN (subquery) needs a subquery that returns one column, not " + Num(cols.Count) + ".", SpanOf(e)); }
                    Type(e, "bool", null, null); return;
                }
                case "exists": OutputOf((JObject)e["query"], chain, depth + 1); Type(e, "bool", null, null); return;
                case "case": {
                    All("operand", "else");
                    string type = null; bool first = true;
                    foreach (var w in ((JArray)e["whens"]).OfType<JObject>()) {
                        BindExpr(w["when"], chain, depth + 1); BindExpr(w["then"], chain, depth + 1);
                        var tt = TypeOf(w["then"]); if (tt == "null") continue;
                        type = first ? tt : Higher(type, tt); first = false;
                    }
                    if (e["else"] != null && TypeOf(e["else"]) != "null") type = first ? TypeOf(e["else"]) : Higher(type, TypeOf(e["else"]));
                    Type(e, type, null, null); return;
                }
                case "cast": {
                    All("operand", "style");
                    var to = (JObject)e["to"];
                    var sqlType = SqlTypeOf(to);
                    if (to["sqlType"] == null && sqlType != null) to["sqlType"] = sqlType;
                    Type(e, S(to["type"]), sqlType, null); return;
                }
                case "call": {
                    All("args");
                    var args = (e["args"] as JArray) ?? new JArray(); var rule = functions[S(e["fn"])].result;
                    // A2 (DATEADD): the date argument's type, except text, which SQL Server reads as a datetime and
                    // returns as one (DATEADD(day, 1, CONVERT(varchar(8), d, 112)) is a datetime; typed as text, the
                    // LINQ written for it doesn't compile).
                    var a2 = rule == "A2" ? TypeOf(args.ElementAtOrDefault(2)) : null;
                    string type = rule == "T" ? TypeOf(args.FirstOrDefault()) : rule == "A2" ? (a2 == "string" ? "datetime" : a2) : rule == "common" ? args.Select(TypeOf).Where(x => x != "null").Aggregate((string)null, (acc, x) => acc == null ? x : Higher(acc, x)) : rule;
                    Type(e, type, null, null); return;
                }
                case "aggregate": {
                    All("arg", "separator", "orderBy");
                    var fn = S(e["fn"]);
                    Type(e, AggregateType(fn, TypeOf(e["arg"])), null, fn == "count" || fn == "countBig" ? false : true); return;
                }
                case "window": {
                    All("args", "partitionBy", "orderBy");
                    var fn = S(e["fn"]); var first = TypeOf((e["args"] as JArray)?.FirstOrDefault());
                    var type = fn == "rowNumber" || fn == "rank" || fn == "denseRank" || fn == "ntile" ? "long" : fn == "lag" || fn == "lead" || fn == "firstValue" || fn == "lastValue" ? first : AggregateType(fn, first);
                    Type(e, type, null, null); return;
                }
                case "subquery": {
                    var cols = OutputOf((JObject)e["query"], chain, depth + 1);
                    if (cols.Count != 1) throw Refuse("R-INVALID", "A scalar subquery returns one column, not " + Num(cols.Count) + ".", SpanOf(e));
                    Type(e, S(cols[0]["type"]), S(cols[0]["sqlType"]), true); return;
                }
                case "sqlText": {
                    if (e["refs"] is JArray refs) foreach (var r in refs.OfType<JObject>().Where(x => x["name"] != null)) { var hit = Resolve(S(r["source"]), S(r["name"]), chain, e); if (hit.alias.Length == 0) r.Remove("source"); else r["source"] = hit.alias; r["name"] = S(hit.col["name"]); }
                    return;
                }
                default: {
                    // Order items and other plain objects: bind what they hold.
                    foreach (var p in e.Properties().ToList()) if (p.Value is JObject || p.Value is JArray) BindExpr(p.Value, chain, depth + 1);
                    return;
                }
            }
        }
        void BindExprs(JToken t, List<List<(string alias, List<JObject> cols, bool nulls)>> chain, int depth) {
            if (t is JArray a) foreach (var x in a) BindExpr(x, chain, depth); else BindExpr(t, chain, depth);
        }
        List<(string alias, List<JObject> cols, bool nulls)> BindSource(JObject src, List<List<(string alias, List<JObject> cols, bool nulls)>> chain, bool nulls, int depth) {
            Deeper(depth);
            switch (S(src["kind"])) {
                case "table": {
                    var schema = S(src["schema"]); var name = S(src["name"]);
                    var rows = Tables(schema, name);
                    if (rows.Count == 0) throw Refuse("R-UNKNOWNTABLE", "Table " + (schema == null ? "" : schema + ".") + name + " doesn't exist.", SpanOf(src));
                    if (rows.Count > 1) throw Refuse("R-AMBIGTABLE", "Table " + name + " is in more than one schema (" + string.Join(", ", rows.Select(r => S(r["schema"]))) + "); name the schema.", SpanOf(src));
                    var row = rows[0];
                    if (schema == null) Warn(warnings, "W-SCHEMA", "Table " + name + " was taken to be " + S(row["schema"]) + "." + S(row["table"]) + ".", SpanOf(src));
                    src["schema"] = S(row["schema"]); src["name"] = S(row["table"]);
                    if (src["alias"] == null) src["alias"] = S(row["table"]);
                    var cols = Columns(S(row["schema"]), S(row["table"])).Select(c => (JObject)c.DeepClone()).ToList();
                    return new List<(string alias, List<JObject> cols, bool nulls)> { Entry(S(src["alias"]), cols, nulls) };
                }
                case "derived": {
                    var cols = OutputOf((JObject)src["query"], chain, depth + 1);
                    if (src["columns"] is JArray names) {
                        if (names.Count != cols.Count) throw Refuse("R-INVALID", "Derived table " + S(src["alias"]) + " names " + Num(names.Count) + " columns but returns " + Num(cols.Count) + ".", SpanOf(src));
                        for (int i = 0; i < cols.Count; i++) cols[i]["name"] = S(names[i]);
                    }
                    return new List<(string alias, List<JObject> cols, bool nulls)> { Entry(S(src["alias"]), cols, nulls) };
                }
                case "cte": {
                    if (src["alias"] == null) src["alias"] = S(src["name"]);
                    var cols = cteColumns[S(src["name"])].Select(c => (JObject)c.DeepClone()).ToList();
                    return new List<(string alias, List<JObject> cols, bool nulls)> { Entry(S(src["alias"]), cols, nulls) };
                }
                default: {
                    var type = S(src["type"]);
                    var left = BindSource((JObject)src["left"], chain, nulls || type == "right" || type == "full", depth + 1);
                    var right = BindSource((JObject)src["right"], chain, nulls || type == "left" || type == "full", depth + 1);
                    var both = left.Concat(right).ToList();
                    if (src["on"] != null) BindExpr(src["on"], new List<List<(string alias, List<JObject> cols, bool nulls)>>(chain) { both }, depth + 1);
                    return both;
                }
            }
        }
        List<JObject> BindQuery(JObject q, List<List<(string alias, List<JObject> cols, bool nulls)>> chain, int depth) {
            Deeper(depth);
            if (S(q["kind"]) == "setop") {
                var l = BindQuery((JObject)q["left"], chain, depth + 1);
                var r = BindQuery((JObject)q["right"], chain, depth + 1);
                if (l.Count != r.Count) throw Refuse("R-UNIONCOLS", "Both sides of " + S(q["op"]).ToUpperInvariant() + " need the same number of columns (" + Num(l.Count) + " and " + Num(r.Count) + ").", SpanOf(q));
                var output = l.Select((c, i) => Col(S(c["name"]), Higher(S(c["type"]) == "null" ? S(r[i]["type"]) : S(c["type"]), S(r[i]["type"]) == "null" ? S(c["type"]) : S(r[i]["type"])), null,
                    B(c["nullable"]) || B(r[i]["nullable"]) ? (bool?)true : null)).ToList();
                // ORDER BY on a set operation names result columns, bare or inside expressions: they're the one scope,
                // a source with no alias (so a resolved column keeps no source).
                var outScope = new List<List<(string alias, List<JObject> cols, bool nulls)>>(chain) { new List<(string alias, List<JObject> cols, bool nulls)> { ("", output, false) } };
                if (q["orderBy"] is JArray obs) foreach (var ob in obs.OfType<JObject>()) BindExpr(ob["expr"], outScope, depth + 1);
                foreach (var f in new[] { "offset", "fetch" }) if (q[f] != null) BindExpr(q[f], chain, depth + 1);
                return output;
            }
            var scope = q["from"] == null ? new List<(string alias, List<JObject> cols, bool nulls)>() : BindSource((JObject)q["from"], chain, false, depth + 1);
            var inner = new List<List<(string alias, List<JObject> cols, bool nulls)>>(chain) { scope };
            var items = new JArray();
            foreach (var item in ((JArray)q["items"]).OfType<JObject>()) {
                if (B(item["star"])) {
                    var src = S(item["source"]);
                    if (scope.Count == 0) throw Refuse("R-INVALID", "SELECT * needs a FROM.", SpanOf(item));
                    var picked = src == null ? scope : scope.Where(en => Same(en.alias, src)).ToList();
                    if (picked.Count == 0) throw Refuse("R-UNKNOWNCOLUMN", "No table in scope is called " + src + ".", SpanOf(item));
                    foreach (var en in picked) foreach (var c in en.cols) {
                        var col = new JObject { ["kind"] = "column", ["source"] = en.alias, ["name"] = S(c["name"]) };
                        Type(col, S(c["type"]), S(c["sqlType"]), en.nulls ? true : c["nullable"] == null ? (bool?)null : (bool)c["nullable"]);
                        items.Add(new JObject { ["name"] = S(c["name"]), ["expr"] = col });
                    }
                    continue;
                }
                BindExpr(item["expr"], inner, depth + 1);
                if (item["name"] == null && KindOf(item["expr"]) == "column") item.AddFirst(new JProperty("name", S(item["expr"]["name"])));
                items.Add(item);
            }
            q["items"] = items;
            foreach (var f in new[] { "where", "groupBy", "having", "orderBy", "top", "offset", "fetch" }) if (q[f] != null) BindExprs(q[f], inner, depth + 1);
            return items.OfType<JObject>().Select(it => Col(S(it["name"]), S(it["expr"]["type"]), S(it["expr"]["sqlType"]), it["expr"]["nullable"] == null ? (bool?)null : (bool)it["expr"]["nullable"])).ToList();
        }
        if (m["with"] is JArray with)
            foreach (var cte in with.OfType<JObject>()) {
                var empty = new List<List<(string alias, List<JObject> cols, bool nulls)>>();
                List<JObject> cols;
                if (B(cte["recursive"])) {
                    // The anchor (left of the UNION ALL) gives the columns; the recursive part then sees them.
                    var anchor = BindQuery((JObject)cte["query"]["left"], empty, 3);
                    if (cte["columns"] is JArray anchorNames && anchorNames.Count == anchor.Count) for (int i = 0; i < anchor.Count; i++) anchor[i]["name"] = S(anchorNames[i]);
                    cteColumns[S(cte["name"])] = anchor;
                }
                cols = BindQuery((JObject)cte["query"], empty, 2);
                if (cte["columns"] is JArray names) {
                    if (names.Count != cols.Count) throw Refuse("R-INVALID", "CTE " + S(cte["name"]) + " names " + Num(names.Count) + " columns but returns " + Num(cols.Count) + ".", SpanOf(cte));
                    for (int i = 0; i < cols.Count; i++) cols[i]["name"] = S(names[i]);
                }
                cteColumns[S(cte["name"])] = cols;
            }
        BindQuery((JObject)m["query"], new List<List<(string alias, List<JObject> cols, bool nulls)>>(), 1);
        return m;
    }

    // ---------- literal lifting ----------
    // A number's significant digits as written (digits only; leading zeros don't count, trailing ones do).
    int SignificantDigits(string text) { return new string((text ?? "").Where(char.IsDigit).ToArray()).TrimStart('0').Length; }
    JObject LiftLiterals(JObject model) {
        var m = Canonicalize(model);
        var taken = new HashSet<string>(ci);
        var parameters = (m["parameters"] as JArray) ?? new JArray();
        foreach (var p in parameters.OfType<JObject>()) taken.Add(S(p["name"]));
        var found = new List<JObject>();
        // A literal compared with a boolean (a bit column: x = 1, x = 0) stays: it decides the query's shape, not a value
        // (LINQ writes x or !x), and as a parameter it would be an int compared with a bool.
        var structural = new HashSet<JObject>();
        void Find(JToken t, string field, int depth) {
            Deeper(depth);
            if (t is JArray a) { foreach (var x in a) Find(x, field, depth + 1); return; }
            var o = t as JObject; if (o == null) return;
            if (KindOf(o) == "compare") {
                var l = o["left"] as JObject; var r = o["right"] as JObject;
                if (KindOf(l) == "literal" && S(r?["type"]) == "bool") structural.Add(l);
                if (KindOf(r) == "literal" && S(l?["type"]) == "bool") structural.Add(r);
            }
            // ROUND's number and places stay literals: SQL's result keeps the number's literal type (ROUND(999.99, 0)
            // fails, ROUND(2.345, 2) is 2.350), which a parameter loses.
            if (KindOf(o) == "call" && S(o["fn"]) == "round" && o["args"] is JArray ra && ra.Count >= 2) {
                var x0 = ra[0] as JObject;
                while (KindOf(x0) == "unary" && (S(x0["op"]) == "neg" || S(x0["op"]) == "plus")) x0 = x0["operand"] as JObject;
                if (KindOf(x0) == "literal") structural.Add(x0);
                if (KindOf(ra[1] as JObject) == "literal") structural.Add((JObject)ra[1]);
            }
            // ISNULL's number after a decimal stays a literal: SQL converts it to the first argument's precision and
            // scale (ISNULL(dec(10,2), 1.239) is 1.24), which the writer can do only with the number in hand.
            if (KindOf(o) == "call" && S(o["fn"]) == "isnull" && o["args"] is JArray ia && ia.Count == 2 && S(ia[0]?["type"]) == "decimal") {
                var x1 = ia[1] as JObject;
                while (KindOf(x1) == "unary" && (S(x1["op"]) == "neg" || S(x1["op"]) == "plus")) x1 = x1["operand"] as JObject;
                if (KindOf(x1) == "literal") structural.Add(x1);
            }
            // Two kinds stay literals, so the writer converts them exactly instead of a caller parsing a parameter's text:
            // - a number, or text that is one, with more significant digits than a C# decimal carries (29 or more): as a
            //   parameter it would be rounded once in C# and again by the column;
            // - a literal folded from a typed CAST (CAST('…' AS datetime)): its SQL type decides its range and precision,
            //   which a parameter's value loses.
            bool keep = (S(o["type"]) == "decimal" || S(o["type"]) == "string" && System.Text.RegularExpressions.Regex.IsMatch((S(o["value"]) ?? "").Trim(), @"\A[+-]?[0-9]*\.?[0-9]*\z")) && SignificantDigits(S(o["value"])) > 28 || o["sqlType"] != null;
            if (KindOf(o) == "literal") { if (S(o["type"]) != "null" && field != "style" && !structural.Contains(o) && !keep) found.Add(o); return; }
            if (KindOf(o) == "sqlText") return;
            foreach (var p in o.Properties()) Find(p.Value, p.Name, depth + 1);
        }
        Find(m["query"], "query", 1);
        if (m["with"] != null) Find(m["with"], "with", 1);
        var byValue = new Dictionary<string, string>(StringComparer.Ordinal);
        int n = 0;
        foreach (var lit in found) {
            var type = S(lit["type"]); var value = lit["value"];
            var key = type + "\u0001" + (B(lit["unicode"]) ? "N" : "") + "\u0001" + value.ToString(Newtonsoft.Json.Formatting.None);
            string name;
            if (!byValue.TryGetValue(key, out name)) {
                do name = "p" + Num(n++); while (taken.Contains(name));
                taken.Add(name); byValue[key] = name;
                parameters.Add(new JObject { ["lifted"] = true, ["name"] = name, ["type"] = type, ["value"] = value.DeepClone() });
            }
            lit.Replace(new JObject { ["kind"] = "param", ["name"] = name, ["type"] = type });
        }
        if (parameters.Count > 0) m["parameters"] = parameters;
        return Canonicalize(m);
    }

    // ---------- company scope (MODEL.md section 7) ----------
    // The regions of one SELECT's FROM: region 0 is the query's own (WHERE and the ON of joins reached only through inner
    // joins); each outer join's null side starts a region whose conditions are that join's ON. Full joins can't be scoped.
    List<(int parent, JObject join, bool full)> RegionsOf(JObject fromSource, List<(JObject table, int region)> tables, List<JObject> derivedQueries, Dictionary<int, List<JToken>> conditions) {
        var regions = new List<(int parent, JObject join, bool full)> { (-1, null, false) };
        conditions[0] = new List<JToken>();
        void Walk(JObject src, int region, int depth) {
            Deeper(depth);
            switch (S(src["kind"])) {
                case "table": tables.Add((src, region)); return;
                case "derived": derivedQueries.Add((JObject)src["query"]); return;
                case "cte": return;
            }
            var type = S(src["type"]);
            int NewRegion(bool full) { regions.Add((region, src, full)); conditions[regions.Count - 1] = new List<JToken>(); return regions.Count - 1; }
            if (type == "inner" || type == "cross") { Walk((JObject)src["left"], region, depth + 1); Walk((JObject)src["right"], region, depth + 1); conditions[region].AddRange(Conjuncts(src["on"])); return; }
            if (type == "left") { Walk((JObject)src["left"], region, depth + 1); var r = NewRegion(false); Walk((JObject)src["right"], r, depth + 1); conditions[r].AddRange(Conjuncts(src["on"])); return; }
            if (type == "right") { var r = NewRegion(false); Walk((JObject)src["left"], r, depth + 1); Walk((JObject)src["right"], region, depth + 1); conditions[r].AddRange(Conjuncts(src["on"])); return; }
            var a = NewRegion(true); var b = NewRegion(true);
            Walk((JObject)src["left"], a, depth + 1); Walk((JObject)src["right"], b, depth + 1);
            conditions[a].AddRange(Conjuncts(src["on"])); conditions[b].AddRange(Conjuncts(src["on"]));
        }
        if (fromSource != null) Walk(fromSource, 0, 1);
        return regions;
    }
    Func<JObject, Func<string, JObject, JToken>, Func<JObject, bool>> keyedTest = (m, lookup) => {
        var cache = new Dictionary<string, bool>(ci);
        return table => {
            var key = S(table["schema"]) + "." + S(table["name"]); bool keyed;
            if (cache.TryGetValue(key, out keyed)) return keyed;
            var row = ((lookup("tables", new JObject { ["schema"] = S(table["schema"]), ["name"] = S(table["name"]) }) as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault();
            if (row == null) keyed = false;
            else if (row["companyKeyed"] != null && row["companyKeyed"].Type == JTokenType.Boolean) keyed = (bool)row["companyKeyed"];
            else keyed = ((lookup("columns", new JObject { ["schema"] = S(row["schema"]), ["table"] = S(row["table"]) }) as JArray) ?? new JArray()).OfType<JObject>().Any(c => Same(S(c["name"]), "Company"));
            return cache[key] = keyed;
        };
    };
    // Every SELECT in the model, outermost first, in document order.
    List<JObject> Selects(JObject m) {
        var list = new List<JObject>();
        void Walk(JToken t, int depth) {
            Deeper(depth);
            if (t is JArray a) { foreach (var x in a) Walk(x, depth + 1); return; }
            var o = t as JObject; if (o == null) return;
            if (KindOf(o) == "select") list.Add(o);
            foreach (var p in o.Properties()) Walk(p.Value, depth + 1);
        }
        if (m["with"] != null) Walk(m["with"], 1);
        Walk(m["query"], 1);
        return list;
    }
    JObject LiftScope(JObject model, Func<string, JObject, JToken> lookup, List<JObject> warnings) {
        var m = (JObject)Validate(model).DeepClone();
        if (S(m["scope"]["company"]) == "current") return m;
        var context = lookup("context", new JObject()) as JObject;
        var company = context == null ? null : S(context["company"]);
        var keyed = keyedTest(m, lookup);
        var removals = new List<JToken>();
        bool anyKeyed = false, all = true, literal = false;
        // Is this expression the current company? (the context node, or a literal equal to the caller's company)
        bool Current(JToken e, out bool isLiteral) {
            isLiteral = false;
            if (KindOf(e) == "context" && S(e["name"]) == "company") return true;
            if (KindOf(e) == "literal" && S(e["type"]) == "string" && company != null && Same(S(e["value"]), company)) { isLiteral = true; return true; }
            return false;
        }
        // One SELECT: outer = table instances of enclosing queries already known to be the current company.
        void Select(JObject q, List<Dictionary<string, JObject>> chain, HashSet<JObject> outer, int depth) {
            Deeper(depth);
            var tables = new List<(JObject table, int region)>();
            var derived = new List<JObject>();
            var conditions = new Dictionary<int, List<JToken>>();
            var regions = RegionsOf(q["from"] as JObject, tables, derived, conditions);
            conditions[0].AddRange(Conjuncts(q["where"]));
            var scope = new Dictionary<string, JObject>(ci);
            foreach (var t in tables) scope[S(t.table["alias"]) ?? S(t.table["name"])] = t.table;
            var inner = new List<Dictionary<string, JObject>>(chain) { scope };
            JObject Instance(JToken e) {
                if (KindOf(e) != "column" || !Same(S(e["name"]), "Company")) return null;
                var src = S(e["source"]);
                if (src == null) return tables.Count == 1 && derived.Count == 0 ? tables[0].table : null;
                for (int i = inner.Count - 1; i >= 0; i--) { JObject hit; if (inner[i].TryGetValue(src, out hit)) return hit; }
                return null;
            }
            // Instances known to be the current company within a region: what its parent region knows, plus what the
            // region's own conditions say about the region's own tables. A condition never scopes a table of another
            // region: WHERE on the null side of an outer join filters rows out, and ON never filters the preserved side.
            var regionOf = new Dictionary<JObject, int>();
            foreach (var t in tables) regionOf[t.table] = t.region;
            var knownCache = new Dictionary<int, HashSet<JObject>>();
            HashSet<JObject> Known(int region) {
                HashSet<JObject> cached;
                if (knownCache.TryGetValue(region, out cached)) return cached;
                var known = regions[region].full ? new HashSet<JObject>() : region == 0 ? new HashSet<JObject>(outer) : new HashSet<JObject>(Known(regions[region].parent));
                knownCache[region] = known;
                if (regions[region].full) return known;
                bool Here(JObject instance) { int r; return instance != null && regionOf.TryGetValue(instance, out r) && r == region; }
                var links = new List<(JObject a, JObject b)>();
                foreach (var c in conditions[region]) {
                    if (KindOf(c) != "compare" || S(c["op"]) != "eq") continue;
                    var li = Instance(c["left"]); var ri = Instance(c["right"]); bool lit;
                    if (li != null && Current(c["right"], out lit)) { if (Here(li)) { known.Add(li); if (keyed(li)) { removals.Add(c); literal |= lit; } } }
                    else if (ri != null && Current(c["left"], out lit)) { if (Here(ri)) { known.Add(ri); if (keyed(ri)) { removals.Add(c); literal |= lit; } } }
                    else if (li != null && ri != null) links.Add((li, ri));
                }
                for (bool grew = true; grew;) {
                    grew = false;
                    foreach (var l in links) { if (known.Contains(l.a) && Here(l.b) && known.Add(l.b)) grew = true; if (known.Contains(l.b) && Here(l.a) && known.Add(l.a)) grew = true; }
                }
                return known;
            }
            var rootKnown = Known(0);
            foreach (var t in tables) {
                if (!keyed(t.table)) continue;
                anyKeyed = true;
                if (!Known(t.region).Contains(t.table)) all = false;
            }
            foreach (var d in derived) Query(d, chain, outer, depth + 1);
            // Subqueries in expressions see the known instances of the region they sit in.
            void Sub(JToken t, HashSet<JObject> known, int d) {
                Deeper(d);
                if (t is JArray a) { foreach (var x in a) Sub(x, known, d + 1); return; }
                var o = t as JObject; if (o == null) return;
                var kind = KindOf(o);
                if ((kind == "exists" || kind == "in" || kind == "subquery" || kind == "quantified") && o["query"] != null) Query((JObject)o["query"], inner, known, d + 1);
                foreach (var p in o.Properties()) if (p.Name != "query") Sub(p.Value, known, d + 1);
            }
            foreach (var f in new[] { "items", "where", "groupBy", "having", "orderBy", "top", "offset", "fetch" }) if (q[f] != null) Sub(q[f], rootKnown, depth + 1);
            // Outer joins' ON see their own region; inner joins' ON conditions belong to region 0 (WHERE is scanned above).
            for (int r = 1; r < regions.Count; r++) if (regions[r].join["on"] != null) Sub(regions[r].join["on"], Known(r), depth + 1);
            var whereConditions = Conjuncts(q["where"]).ToList();
            foreach (var c in conditions[0]) if (!whereConditions.Contains(c)) Sub(c, rootKnown, depth + 1);
        }
        void Query(JObject q, List<Dictionary<string, JObject>> chain, HashSet<JObject> outer, int depth) {
            Deeper(depth);
            if (S(q["kind"]) == "setop") { Query((JObject)q["left"], chain, outer, depth + 1); Query((JObject)q["right"], chain, outer, depth + 1); return; }
            Select(q, chain, outer, depth);
        }
        if (m["with"] is JArray with) foreach (var cte in with.OfType<JObject>()) Query((JObject)cte["query"], new List<Dictionary<string, JObject>>(), new HashSet<JObject>(), 2);
        Query((JObject)m["query"], new List<Dictionary<string, JObject>>(), new HashSet<JObject>(), 1);
        if (!anyKeyed || !all || removals.Count == 0) return m;
        // Provably equivalent: drop the company comparisons and say it with scope instead. A condition that was a whole
        // WHERE goes; a whole ON of an inner join makes it a cross join; a whole ON of an outer join becomes 1 = 1.
        void Drop(JToken node) {
            var prop = (JProperty)node.Parent;
            var owner = (JObject)prop.Parent;
            if (prop.Name != "on") { prop.Remove(); return; }
            if (S(owner["type"]) == "inner") { owner["type"] = "cross"; prop.Remove(); return; }
            prop.Value = new JObject { ["kind"] = "compare", ["op"] = "eq",
                ["left"] = new JObject { ["kind"] = "literal", ["type"] = "int", ["value"] = "1" }, ["right"] = new JObject { ["kind"] = "literal", ["type"] = "int", ["value"] = "1" } };
        }
        foreach (var group in removals.Distinct().GroupBy(c => c.Parent).ToList()) {
            if (group.Key is JArray args) {
                var and = (JObject)args.Parent.Parent;
                foreach (var c in group) c.Remove();
                if (args.Count == 0) Drop(and);
                else if (args.Count == 1) { var only = args[0]; only.Remove(); and.Replace(only); } // detached first, so it moves rather than copies
            }
            else foreach (var c in group) Drop(c);
        }
        m["scope"]["company"] = "current";
        if (literal) Warn(warnings, "W-COMPANYLITERAL", "The query compares Company with '" + company + "' as text; it now follows the caller's company instead.", null);
        return m;
    }
    JObject LowerScope(JObject model, Func<string, JObject, JToken> lookup) {
        var m = (JObject)Validate(model).DeepClone();
        if (S(m["scope"]["company"]) != "current") return m;
        var keyed = keyedTest(m, lookup);
        JObject Predicate(JObject table) {
            return new JObject { ["kind"] = "compare", ["op"] = "eq", ["left"] = new JObject { ["kind"] = "column", ["source"] = S(table["alias"]) ?? S(table["name"]), ["name"] = "Company" }, ["right"] = new JObject { ["kind"] = "context", ["name"] = "company" } };
        }
        // Innermost first: rebuilding an outer WHERE copies what it holds, so nested queries must already be done.
        foreach (var q in Enumerable.Reverse(Selects(m))) {
            var tables = new List<(JObject table, int region)>();
            var regions = RegionsOf(q["from"] as JObject, tables, new List<JObject>(), new Dictionary<int, List<JToken>>());
            var where = new List<JToken>();
            var ons = new Dictionary<JObject, List<JToken>>();
            foreach (var t in tables) {
                if (!keyed(t.table)) continue;
                var region = t.region; bool full = false;
                for (int r = region; r >= 0; r = regions[r].parent) if (regions[r].full) full = true;
                if (full) {
                    // A full join can't carry the filter in ON or WHERE: filter the table itself.
                    var alias = S(t.table["alias"]) ?? S(t.table["name"]);
                    var inside = new JObject { ["kind"] = "table" };
                    if (t.table["schema"] != null) inside["schema"] = S(t.table["schema"]);
                    inside["name"] = S(t.table["name"]); inside["alias"] = alias;
                    t.table.Replace(new JObject { ["kind"] = "derived", ["alias"] = alias,
                        ["query"] = new JObject { ["kind"] = "select", ["items"] = new JArray(new JObject { ["star"] = true }), ["from"] = inside, ["where"] = Predicate(inside) } });
                    continue;
                }
                if (region == 0) where.Add(Predicate(t.table));
                else { var join = regions[region].join; List<JToken> list; if (!ons.TryGetValue(join, out list)) ons[join] = list = new List<JToken>(); list.Add(Predicate(t.table)); }
            }
            if (where.Count > 0) q["where"] = Junction(new[] { q["where"] }.Concat(where), "and");
            foreach (var kv in ons) kv.Key["on"] = Junction(new[] { kv.Key["on"] }.Concat(kv.Value), "and");
        }
        m["scope"]["company"] = "any";
        return m;
    }

    return (modelVersion, limits, Refuse, Warn, Run, Deeper, CheckText, ParseJson, Validate, Canonicalize, Canonical, Equal, Bind, LiftLiterals, LiftScope, LowerScope, RenameAliases, Junction, LogicalType, functions, baqConstants, SqlTypeOf);
})();
