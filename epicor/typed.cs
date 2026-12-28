// Typed Functions (epicor/typed.cs): what Convert, SaveBaq and RunBaq share to turn their plain inputs into an API request
// and its JSON result into plain outputs (docs/USING.md, "The typed Functions"). Exposes tpTyped:
//   request(op, from, query, options) -> (request, error): the request, or the error when Options isn't a JSON object.
//     From "model" takes the query as the neutral model's JSON; from "baq" takes BAQ Designer's tables or the neutral BAQ
//     model as JSON when the query is a JSON object, and a BAQ ID otherwise; anything else takes it as text.
//   warnings(result) -> one line per warning ("code: message"), repair ("Repaired: …") and LINQ note ("Note: …").
//   query(output) -> the query as text: text as it is, LINQ's code after its prelude, anything else as indented JSON.
//   error(result) -> (code, message), both empty when it succeeded.
var tpTyped = new Func<(Func<string, string, string, string, (JObject request, string error)> request, Func<JObject, string> warnings,
    Func<JToken, string> query, Func<JObject, (string code, string message)> error)>(() => {
    (JObject request, string error) Request(string op, string from, string query, string optionsText) {
        JObject options;
        if (string.IsNullOrWhiteSpace(optionsText)) options = new JObject();
        else {
            try { options = tpLink.parseJson(optionsText) as JObject; } catch (Exception) { options = null; }
            if (options == null) return (null, "Options is a JSON object, such as {\"paramTypes\": {\"n\": \"int\"}}, or empty.");
        }
        from = (from ?? "").Trim();
        JToken input = query ?? "";
        if (from == "model" || (from == "baq" && (query ?? "").TrimStart().StartsWith("{", StringComparison.Ordinal))) {
            try { input = tpLink.parseJson(query ?? ""); } catch (Exception) { input = query ?? ""; }
        }
        return (new JObject { ["op"] = op, ["from"] = from, ["input"] = input, ["options"] = options }, null);
    }
    string Str(JToken v) { return v != null && v.Type == JTokenType.String ? (string)v : v?.ToString(Newtonsoft.Json.Formatting.None) ?? ""; }
    string Warnings(JObject result) {
        var lines = new List<string>();
        foreach (var w in ((result["warnings"] as JArray) ?? new JArray()))
            lines.Add(w is JObject wo ? (Str(wo["code"]).Length > 0 ? Str(wo["code"]) + ": " : "") + Str(wo["message"]) : Str(w));
        foreach (var r in ((result["repairs"] as JArray) ?? new JArray())) lines.Add("Repaired: " + Str(r));
        if (result["output"] is JObject output && output["notes"] is JArray notes) foreach (var n in notes) lines.Add("Note: " + Str(n));
        return string.Join("\n", lines);
    }
    string Query(JToken output) {
        if (output == null || output.Type == JTokenType.Null) return "";
        if (output.Type == JTokenType.String) return (string)output;
        if (output is JObject o && o["code"] != null && o["code"].Type == JTokenType.String) {
            var prelude = o["prelude"] != null && o["prelude"].Type == JTokenType.String ? (string)o["prelude"] : "";
            return prelude.Length > 0 ? prelude + "\n" + (string)o["code"] : (string)o["code"];
        }
        return output.ToString(Newtonsoft.Json.Formatting.Indented);
    }
    (string code, string message) Error(JObject result) {
        if (!(result["error"] is JObject e)) return ("", "");
        return (Str(e["code"]), Str(e["message"]));
    }
    return (Request, Warnings, Query, Error);
})();
