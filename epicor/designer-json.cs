// Designer JSON fields (epicor/designer-json.cs): how the BAQ edges read BAQ Designer's tables in JSON (Convert's
// to: "baq-designer" output) back into typed rows, one field at a time. Shared by the designer edge
// (epicor/baq-designer-edge.cs) and the run edge (epicor/baq-run-edge.cs). Their row copies stay separate: BAQDesigner's
// and DynamicQuery's row types share no interface, and Epicor code here copies by name, without reflection.
// Transpose's tests check that the two copy the same fields.
// Exposes tpDesignerJson: text, integer, number, flag, id (a new GUID when absent), rows(tables, name), rowMod ("A" when absent).
var tpDesignerJson = new Func<(Func<JToken, string> text, Func<JToken, int> integer, Func<JToken, decimal> number, Func<JToken, bool> flag, Func<JToken, Guid> id,
    Func<JObject, string, IEnumerable<JObject>> rows, Func<JObject, string> rowMod)>(() => {
    string S(JToken v) { return v != null && v.Type == JTokenType.String ? (string)v : (v == null || v.Type == JTokenType.Null ? "" : v.ToString(Newtonsoft.Json.Formatting.None)); }
    int I(JToken v) { return v != null && (v.Type == JTokenType.Integer || v.Type == JTokenType.Float) ? (int)(decimal)v : 0; }
    decimal D(JToken v) { return v != null && (v.Type == JTokenType.Integer || v.Type == JTokenType.Float) ? (decimal)v : 0m; }
    bool B(JToken v) { return v != null && v.Type == JTokenType.Boolean && (bool)v; }
    Guid G(JToken v) { Guid g; return Guid.TryParse(S(v), out g) ? g : Guid.NewGuid(); }
    IEnumerable<JObject> Rows(JObject tables, string name) { return tables[name] is JArray a ? a.OfType<JObject>() : Enumerable.Empty<JObject>(); }
    string Mod(JObject r) { var m = S(r["RowMod"]); return m.Length == 0 ? "A" : m; }
    return (S, I, D, B, G, Rows, Mod);
})();
