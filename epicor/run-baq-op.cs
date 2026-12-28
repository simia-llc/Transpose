// Run a BAQ (epicor/run-baq-op.cs): the runbaq operation, contract transpose.runbaq.v1, for Request (op: "runbaq") and the
// typed RunBaq. The request is Convert's ("from"/"input"/"options"), written as BAQ Designer's tables through the one
// mapping, copied into DynamicQuery's tableset (tpRunEdge) and run with DynamicQuery.Execute as the caller: BAQ security
// and the BAQ's company filter apply, and SQL's NULLs come back as NULL (EF's model can turn a NULL in a column it calls
// non-nullable into 0). Options, besides Convert's: "parameters": { "Part": "ABC" }, the values as text (a missing one is
// empty); "rowLimit": n, at most n rows, and "truncated" says whether there were more. The limit is applied as the
// top-level subquery's TOP (n + 1), unless it has a smaller one or a TOP PERCENT, or has OFFSET/FETCH or is part of a set
// operation (UNION, EXCEPT, INTERSECT): a TOP there would be refused (TOP with OFFSET) or would limit only one branch, so
// those rows are all read and trimmed here. Without "rowLimit" there is no limit: every row comes back. A caller that
// might meet a large result should send one.
// Result: { "output": { "columns": [ { name, type } ], "rows": [ [ … ] ], "truncated", "tables" }, "repairs", "warnings" }
// or { "error": { code, message, kind } }. "tables" are the BAQ Designer tables it ran (Convert's to: "baq-designer"
// output), so an app can open exactly what it previewed. error.kind: "input" for a refusal or the BAQ engine refusing the
// query (Ice.BLException), "service" for a server failure.
// Values: NULL as null, a date as yyyy-MM-dd (or with its time), a GUID as text, bytes as base64.
// asTable (the typed RunBaq): the rows come back as the engine's own table, named Results, instead of in the JSON
// ("columns" and "rows" are then empty).
// Needs: tpLink, tpHosted (epicor/service.cs), tpRunEdge; service ICE:BO:DynamicQuery. Exposes tpRunBaq(request, asTable).
var tpRunBaq = new Func<JObject, bool, (JObject result, System.Data.DataTable table)>((request, asTable) => {
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    var options = (request["options"] as JObject) ?? new JObject();
    var given = (options["parameters"] as JObject) ?? new JObject();
    int rowLimit = options["rowLimit"] != null && options["rowLimit"].Type == JTokenType.Integer && (long)options["rowLimit"] > 0 ? (int)Math.Min((long)options["rowLimit"], int.MaxValue - 1) : 0;
    var convert = (JObject)request.DeepClone();
    convert["op"] = "convert"; convert["to"] = "baq-designer";
    var convertOptions = (JObject)options.DeepClone(); convertOptions.Remove("parameters"); convertOptions.Remove("rowLimit");
    if (convertOptions["queryId"] == null) convertOptions["queryId"] = "TP_RUN";
    convert["options"] = convertOptions;
    var converted = JObject.Parse(tpHosted(convert.ToString(Newtonsoft.Json.Formatting.None)));
    if (converted["error"] != null) return (converted, null);
    var tables = (JObject)converted["output"];
    // The row limit as the top-level subquery's TOP (one more, to know there were more).
    var run = (JObject)tables.DeepClone();
    var subqueries = ((run["QuerySubQueryDesigner"] as JArray) ?? new JArray()).OfType<JObject>().ToList();
    string Text(JToken v) { return v != null && v.Type == JTokenType.String ? (string)v : ""; }
    bool Flag(JToken v) { return v != null && v.Type == JTokenType.Boolean && (bool)v; }
    bool setOperation = subqueries.Any(sq => Flag(sq["IsUnion"]) || Text(sq["Type"]).Contains("Union") || Text(sq["Type"]) == "Except" || Text(sq["Type"]) == "Intersect");
    if (rowLimit > 0 && !setOperation)
        foreach (var sq in subqueries) {
            if (Text(sq["Type"]) != "TopLevel" || Flag(sq["TopInPercent"])) continue;
            if (Text(sq["OrderByOffSet"]).Length > 0 || Text(sq["OrderByFetch"]).Length > 0) continue;
            var top = sq["TopRowExpr"] != null && (sq["TopRowExpr"].Type == JTokenType.Integer || sq["TopRowExpr"].Type == JTokenType.Float) ? (decimal)sq["TopRowExpr"] : 0m;
            if (top <= 0 || top > rowLimit + 1) sq["TopRowExpr"] = rowLimit + 1;
        }
    JToken Value(object v) {
        if (v == null || v is DBNull) return JValue.CreateNull();
        if (v is DateTime dt) return dt.ToString(dt.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", inv);
        if (v is DateTimeOffset dto) return dto.ToString("o", inv);
        if (v is byte[] bytes) return System.Convert.ToBase64String(bytes);
        if (v is Guid g) return g.ToString("D");
        if (v is TimeSpan ts) return ts.ToString("c", inv);
        if (v is string || v is bool || v is int || v is long || v is short || v is byte || v is decimal || v is double || v is float) return new JValue(v);
        return System.Convert.ToString(v, inv);
    }
    var columns = new JArray(); var rows = new JArray();
    System.Data.DataTable rowsTable = null;
    bool truncated = false;
    try {
        var ds = tpRunEdge(run);
        this.CallService<Ice.Contracts.DynamicQuerySvcContract>(svc => {
            var exec = svc.GetQueryExecutionParameters(ds);
            foreach (var p in exec.ExecutionParameter) {
                var v = given[p.ParameterID];
                var text = v == null || v.Type == JTokenType.Null ? null : v.Type == JTokenType.String ? (string)v : v.ToString(Newtonsoft.Json.Formatting.None);
                p.ParameterValue = text ?? ""; p.IsEmpty = text == null;
            }
            var result = svc.Execute(ds, exec);
            var table = result.Tables.Contains("Results") ? result.Tables["Results"] : result.Tables.Count > 0 ? result.Tables[0] : null;
            if (table == null) throw tpLink.refuse("R-BAQ-RUN", "The BAQ engine returned no rows table.", null);
            truncated = rowLimit > 0 && table.Rows.Count > rowLimit;
            if (asTable) {
                rowsTable = table.Copy();
                rowsTable.TableName = "Results";
                while (rowLimit > 0 && rowsTable.Rows.Count > rowLimit) rowsTable.Rows.RemoveAt(rowsTable.Rows.Count - 1);
                rowsTable.AcceptChanges();
                return;
            }
            foreach (System.Data.DataColumn c in table.Columns) columns.Add(new JObject { ["name"] = c.ColumnName, ["type"] = c.DataType.Name });
            foreach (System.Data.DataRow r in table.Rows) {
                if (rowLimit > 0 && rows.Count == rowLimit) break;
                var a = new JArray(); for (int i = 0; i < table.Columns.Count; i++) a.Add(Value(r[i])); rows.Add(a);
            }
        });
    }
    catch (Exception ex) {
        var refusal = ex.Data.Contains("transpose.code");
        var code = refusal ? System.Convert.ToString(ex.Data["transpose.code"]) : "R-BAQ-RUN";
        var inner = ex; while (inner.InnerException != null) inner = inner.InnerException;
        // The BAQ engine refusing the query (a business-layer exception) is about the input; anything else is the server.
        bool business = false; for (var e = ex; e != null; e = e.InnerException) if (e is Ice.BLException) business = true;
        return (new JObject { ["error"] = new JObject { ["code"] = code, ["message"] = refusal ? ex.Message : "The BAQ engine didn't run it: " + inner.Message, ["kind"] = refusal || business ? "input" : "service" }, ["warnings"] = converted["warnings"] ?? new JArray() }, null);
    }
    return (new JObject { ["output"] = new JObject { ["columns"] = columns, ["rows"] = rows, ["truncated"] = truncated, ["tables"] = tables }, ["repairs"] = converted["repairs"] ?? new JArray(), ["warnings"] = converted["warnings"] ?? new JArray() }, rowsTable);
});
