// Request (epicor/functions/request.cs): the Transpose service for apps. One JSON request in (iRequest), one JSON result
// out (oResponse), every operation of the API (epicor/api.cs, docs/USING.md) with the live catalog and Epicor, plus
// "savebaq" (contract transpose.savebaq.v1, epicor/save-baq-op.cs) and "runbaq" (transpose.runbaq.v1,
// epicor/run-baq-op.cs); the rest is transpose.convert.v1. It runs as the caller.
// Needs: tpLink, tpHosted (epicor/service.cs), tpSaveBaq, tpRunBaq.
var tpRequest = new Func<string>(() => {
    var text = iRequest ?? "";
    // Only a request that names one of the two parses here first; every other one goes to the API as it came.
    if (text.IndexOf("savebaq", StringComparison.Ordinal) >= 0 || text.IndexOf("runbaq", StringComparison.Ordinal) >= 0) {
        JObject request = null;
        try { request = tpLink.parseJson(text) as JObject; } catch (Exception) { request = null; }
        var op = request != null && request["op"] != null && request["op"].Type == JTokenType.String ? (string)request["op"] : "";
        if (op == "savebaq") return tpSaveBaq(request).ToString(Newtonsoft.Json.Formatting.None);
        if (op == "runbaq") return tpRunBaq(request, false).result.ToString(Newtonsoft.Json.Formatting.None);
    }
    return tpHosted(text);
})();
oResponse = tpRequest;
