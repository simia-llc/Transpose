// Convert (epicor/functions/convert.cs): a query converted, with plain inputs and outputs (docs/USING.md, "The typed
// Functions"). iFrom and iTo: sql, linq, baq or model (iTo also baq-designer); iQuery the query; iOptions Convert's
// options as JSON, or empty. oQuery the converted query, oWarnings one line each, and on a refusal oErrorCode and
// oErrorMessage instead. It runs as the caller, with the live catalog, and saves nothing.
// Needs: tpHosted (epicor/service.cs), the tpTyped helpers (epicor/typed.cs).
var tpConvert = new Func<(string query, string warnings, string code, string message)>(() => {
    var built = tpTyped.request("convert", iFrom, iQuery, iOptions);
    if (built.request == null) return ("", "", "R-JSON", built.error);
    built.request["to"] = (iTo ?? "").Trim();
    var result = JObject.Parse(tpHosted(built.request.ToString(Newtonsoft.Json.Formatting.None)));
    var error = tpTyped.error(result);
    return (error.code.Length > 0 ? "" : tpTyped.query(result["output"]), tpTyped.warnings(result), error.code, error.message);
})();
oQuery = tpConvert.query;
oWarnings = tpConvert.warnings;
oErrorCode = tpConvert.code;
oErrorMessage = tpConvert.message;
