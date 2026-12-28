// Transpose API (epicor/api.cs): one JSON request in, one JSON result out. The library's service functions (through
// epicor/service.cs), its carrier (GetTranspose) and any local host all call this, so every entry point behaves the same.
// Needs: src/core/core.cs (tpCore), src/sql/read.cs (tpSqlRead), src/sql/write.cs (tpSqlWrite), src/linq/write.cs (tpLinqWrite), src/linq/read.cs (tpLinqRead), src/baq/write.cs (tpBaqWrite). Exposes tpApi: contract (the carrier contract version), call(request, lookup).
// A request is { "op": "...", ... }; lookup is the catalog (docs/CATALOG.md), or null where none is available, in which
// case the operations that need one refuse with R-CATALOG. Readers and writers add their operations here as they land.
// hosted(request, lookup, host) is the same with a host: what only Epicor has, asked for by kind (docs/USING.md):
//   host("context", {})       -> { company, user }      the caller's session
//   host("templates", {})     -> { header, parameter, control, setting }   BAQ Designer's GetNew* rows
//   host("baq", { id })       -> BAQ Designer's tables of that BAQ (its security applies)
// Without a host those operations refuse with R-HOST.
var tpApi = new Func<(string contract, Func<string, Func<string, JObject, JToken>, string> call, Func<string, Func<string, JObject, JToken>, Func<string, JObject, JToken>, string> hosted)>(() => {
    var contract = "transpose/carrier/0";
    // The Transpose release, kept equal to package.json "version".
    const string release = "1.0.0";
    // Which build this is: { commit, dirty, efxjSha256 } as JSON, filled in when the library package is built; empty outside a build.
    var buildStamp = "";
    // The API's service contract: the Notes of the library's Request function.
    const string api = "transpose.convert.v1";
    string Call(string requestText, Func<string, JObject, JToken> lookup) { return Hosted(requestText, lookup, null); }
    string Hosted(string requestText, Func<string, JObject, JToken> lookup, Func<string, JObject, JToken> host) {
        var result = tpCore.run(warnings => {
            var request = tpCore.parseJson(requestText) as JObject;
            if (request == null) throw tpCore.refuse("R-JSON", "A request is a JSON object with an \"op\".", null);
            var op = request["op"] != null && request["op"].Type == JTokenType.String ? (string)request["op"] : "";
            JObject ModelArg(string name) {
                var model = request[name] as JObject;
                if (model == null) throw tpCore.refuse("R-MODEL", "The request needs a model in \"" + name + "\".", null);
                return model;
            }
            Func<string, JObject, JToken> Catalog() {
                if (lookup == null) throw tpCore.refuse("R-CATALOG", "The " + op + " operation needs a catalog, and none is available here.", null);
                return lookup;
            }
            JToken Host(string kind, JObject args) {
                if (host == null) throw tpCore.refuse("R-HOST", "The " + op + " operation needs Epicor (" + kind + "), and it isn't available here.", null);
                return host(kind, args ?? new JObject());
            }
            string Text(string name) { return request[name] != null && request[name].Type == JTokenType.String ? (string)request[name] : null; }
            // A BAQ given as the model or BAQ Designer's tables, or by its ID (loaded through BAQ Designer).
            JObject BaqArg(string name) {
                if (request[name] is JObject given) return given;
                var id = Text("id") ?? Text(name);
                if (id != null) return (JObject)Host("baq", new JObject { ["id"] = id });
                throw tpCore.refuse("R-EMPTY", "The request needs the BAQ in \"" + name + "\" (the neutral BAQ model, or BAQ Designer's tables), or its ID in \"id\".", null);
            }
            switch (op) {
                case "version": {
                    // What this Transpose can do, as plain strings an app gates on (additive only): every convert pair, the
                    // other operations, and what the host adds (the library's savebaq, runbaq, baqdocument in Epicor).
                    var features = new JArray();
                    foreach (var f in new[] { "sql", "linq", "baq", "model" }) foreach (var t in new[] { "sql", "linq", "baq", "baq-designer", "model" }) features.Add("convert:" + f + ">" + t);
                    foreach (var o in new[] { "lookup", "validate", "canonical", "equal", "bind", "liftLiterals", "liftScope", "lowerScope", "readSql", "writeSql", "readLinq", "writeLinq", "writeBaq", "readBaq", "baqDocument", "renderBaq", "renameAliases" }) features.Add("op:" + o);
                    features.Add("error.kind");
                    // The LINQ writer writes a write in the EF6 dialect as its parts (docs/languages/LINQ.md, "EF6").
                    features.Add("linq:ef6-writes");
                    // Each linq:ef6-writes-N names a stricter set of EF6 write rules; a caller that carries out EF6 writes
                    // gates on the highest one it knows.
                    // 2: one assignment rule in both dialects, exact or refused.
                    features.Add("linq:ef6-writes-2");
                    // 3: what SQL Server stores, or refused (ROUND, dates, a float's exact value).
                    features.Add("linq:ef6-writes-3");
                    // 4: each value rounded once to its column's scale and type, or refused.
                    features.Add("linq:ef6-writes-4");
                    // 5: every conversion through one SQL-type-aware layer, checked by value against SQL Server.
                    features.Add("linq:ef6-writes-5");
                    // 6: every literal value in a write reaches the conversion layer as written, and what isn't proven
                    // against SQL Server is refused.
                    features.Add("linq:ef6-writes-6");
                    // 7: writes refuse inexact number literals, assignment between different date and time types, and
                    // VALUES rows of different decimal shapes.
                    features.Add("linq:ef6-writes-7");
                    // 8: a date or time only as a whole value or in a direct comparison, text compared with a number
                    // refused, SYSUTCDATETIME as datetime2(7).
                    features.Add("linq:ef6-writes-8");
                    // INSERT … SELECT written for EF6.
                    features.Add("linq:ef6-insert-select");
                    // A host that can't list its features is reported as a warning, not hidden (the core's features stand).
                    if (host != null) {
                        JToken more = null;
                        try { more = host("features", new JObject()); }
                        catch (Exception ex) { tpCore.warn(warnings, "W-HOSTFEATURES", "The host's own features couldn't be listed: " + ex.Message, null); }
                        if (more is JArray hostFeatures) foreach (var h in hostFeatures) features.Add(h);
                    }
                    var version = new JObject { ["version"] = release, ["contract"] = contract, ["api"] = api, ["model"] = tpCore.modelVersion, ["features"] = features };
                    if (buildStamp.Length > 0) version["build"] = JObject.Parse(buildStamp);
                    return new JObject { ["output"] = version };
                }
                // The catalog's answer to one question (docs/CATALOG.md): { "kind": "columns", "args": { "schema": "Erp", "table": "Part" } }.
                case "lookup": return new JObject { ["output"] = Catalog()(Text("kind") ?? "", request["args"] as JObject ?? new JObject()) };
                case "validate": tpCore.validate(ModelArg("model")); return new JObject { ["output"] = true };
                case "canonical": return new JObject { ["output"] = tpCore.canonical(ModelArg("model")) };
                case "equal": return new JObject { ["output"] = tpCore.equal(ModelArg("model"), ModelArg("other")) };
                case "bind": return new JObject { ["output"] = tpCore.bind(ModelArg("model"), Catalog(), warnings) };
                case "liftLiterals": return new JObject { ["output"] = tpCore.liftLiterals(ModelArg("model")) };
                case "liftScope": return new JObject { ["output"] = tpCore.liftScope(ModelArg("model"), Catalog(), warnings) };
                case "lowerScope": return new JObject { ["output"] = tpCore.lowerScope(ModelArg("model"), Catalog()) };
                case "readSql": {
                    var sql = request["sql"] != null && request["sql"].Type == JTokenType.String ? (string)request["sql"] : null;
                    if (sql == null) throw tpCore.refuse("R-EMPTY", "The request needs the SQL in \"sql\".", null);
                    return new JObject { ["output"] = tpSqlRead.read(sql, request["options"] as JObject, Catalog(), warnings) };
                }
                case "writeSql": {
                    var model = ModelArg("model");
                    var scoped = model["scope"] is JObject scope && scope["company"] != null && scope["company"].Type == JTokenType.String && (string)scope["company"] == "current";
                    return new JObject { ["output"] = tpSqlWrite.write(model, request["options"] as JObject, scoped ? Catalog() : lookup, warnings) };
                }
                case "readLinq": {
                    var linq = request["linq"] != null && request["linq"].Type == JTokenType.String ? (string)request["linq"] : null;
                    if (linq == null) throw tpCore.refuse("R-EMPTY", "The request needs the LINQ in \"linq\".", null);
                    return new JObject { ["output"] = tpLinqRead(linq, request["options"] as JObject, Catalog(), warnings) };
                }
                case "writeLinq": return new JObject { ["output"] = tpLinqWrite.write(ModelArg("model"), request["options"] as JObject, Catalog(), warnings) };
                case "writeBaq": return new JObject { ["output"] = tpBaqWrite(ModelArg("model"), request["options"] as JObject, Catalog(), warnings) };
                case "readBaq": return new JObject { ["output"] = tpBaqRead.read(BaqArg("baq"), request["options"] as JObject, Catalog(), warnings) };
                // BAQ Designer's tables of a BAQ by ID, as the BAQ reader reads them (docs/languages/BAQ.md).
                case "baqDocument": return new JObject { ["output"] = BaqArg("baq") };
                case "renderBaq": {
                    var baq = BaqArg("baq");
                    if (baq["subqueries"] == null) baq = tpBaqRead.fromDesigner(baq);
                    return new JObject { ["output"] = tpBaqRead.render(baq, warnings) };
                }
                case "convert": {
                    // convert(from, to, input) = write(to, read(from, input)); "model" on either side means the model itself.
                    var from = request["from"] != null && request["from"].Type == JTokenType.String ? (string)request["from"] : "";
                    var to = request["to"] != null && request["to"].Type == JTokenType.String ? (string)request["to"] : "";
                    var options = request["options"] as JObject;
                    JObject model;
                    if (from == "sql") {
                        var sql = request["input"] != null && request["input"].Type == JTokenType.String ? (string)request["input"] : null;
                        if (sql == null) throw tpCore.refuse("R-EMPTY", "The request needs the SQL in \"input\".", null);
                        model = tpSqlRead.read(sql, options, Catalog(), warnings);
                    }
                    else if (from == "linq") {
                        var linq = request["input"] != null && request["input"].Type == JTokenType.String ? (string)request["input"] : null;
                        if (linq == null) throw tpCore.refuse("R-EMPTY", "The request needs the LINQ in \"input\".", null);
                        model = tpLinqRead(linq, options, Catalog(), warnings);
                    }
                    else if (from == "baq") model = tpBaqRead.read(BaqArg("input"), options, Catalog(), warnings);
                    else if (from == "model") model = ModelArg("input");
                    else throw tpCore.refuse("R-UNKNOWNOPTION", "Transpose can't read \"" + from + "\" (yet).", null);
                    if (to == "model") return new JObject { ["output"] = model };
                    if (to == "sql") return new JObject { ["output"] = tpSqlWrite.write(model, options, lookup, warnings) };
                    if (to == "linq") return new JObject { ["output"] = tpLinqWrite.write(model, options, Catalog(), warnings) };
                    if (to == "baq") {
                        // The SQL as typed is the BAQ's DisplayPhrase and what the catalog's describe types.
                        var baqOptions = options == null ? new JObject() : (JObject)options.DeepClone();
                        if (from == "sql" && baqOptions["sql"] == null) baqOptions["sql"] = request["input"];
                        return new JObject { ["output"] = tpBaqWrite(model, baqOptions, Catalog(), warnings) };
                    }
                    if (to == "baq-designer") {
                        // BAQ Designer's tables, ready to open as a new, unsaved query (ReBAQ) or to save (SaveBaq): the BAQ
                        // writer's model through the one mapping (src/baq/designer.cs), with the Epicor GetNew* templates.
                        var baqOptions = options == null ? new JObject() : (JObject)options.DeepClone();
                        if (from == "sql" && baqOptions["sql"] == null) baqOptions["sql"] = request["input"];
                        // BAQ Designer caps an operation at 8 characters (Ice.QueryWhereItem.CompOp is nvarchar(8)):
                        // IS DISTINCT FROM is saved as its NULL-safe rewrite.
                        if (baqOptions["distinctFrom"] == null) baqOptions["distinctFrom"] = "rewrite";
                        var baq = tpBaqWrite(model, baqOptions, Catalog(), warnings);
                        if (baq["error"] is JObject refused) {
                            var ex = tpCore.refuse(refused["code"] != null ? (string)refused["code"] : "R-UNSUPPORTED", refused["message"] != null ? (string)refused["message"] : "This query can't be a BAQ.", refused["span"] as JObject);
                            throw ex;
                        }
                        var context = (Host("context", null) as JObject) ?? new JObject();
                        var target = new JObject { ["queryId"] = Text2(baqOptions, "queryId") ?? "NEW_QUERY", ["description"] = Text2(baqOptions, "description") ?? "",
                            ["author"] = context["user"], ["company"] = context["company"] };
                        var tables = tpBaqDesigner(baq, target, Host("templates", null) as JObject, () => Guid.NewGuid().ToString());
                        return new JObject { ["output"] = tables, ["repairs"] = baq["repairs"] ?? new JArray() };
                    }
                    throw tpCore.refuse("R-UNKNOWNOPTION", "Transpose can't write \"" + to + "\" (yet).", null);
                }
                case "renameAliases": {
                    var names = request["aliases"] as JObject;
                    Func<string, string> namer = null;
                    if (names != null) namer = old => names[old] != null && names[old].Type == JTokenType.String ? (string)names[old] : old;
                    return new JObject { ["output"] = tpCore.renameAliases(ModelArg("model"), namer) };
                }
                default: throw tpCore.refuse("R-UNKNOWNOPTION", "There's no operation called \"" + op + "\".", null);
            }
        });
        // error.kind: "service" when this Transpose can't serve the request (an app may fall back), "input" when the input
        // can't be converted faithfully (an app shows it). The codes stay as they are; kind only classifies them.
        if (result["error"] is JObject error) error["kind"] = Kind(error["code"] != null && error["code"].Type == JTokenType.String ? (string)error["code"] : "");
        return result.ToString(Newtonsoft.Json.Formatting.None);
    }
    string Kind(string code) { return code == "R-JSON" || code == "R-MODEL" || code == "R-CATALOG" || code == "R-HOST" || code == "R-UNKNOWNOPTION" || code == "INTERNAL" ? "service" : "input"; }
    string Text2(JObject o, string name) { return o?[name] != null && o[name].Type == JTokenType.String ? (string)o[name] : null; }
    return (contract, Call, Hosted);
})();
