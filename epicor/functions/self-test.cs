// SelfTest (epicor/functions/self-test.cs): Transpose's health check. Runs conversion cases inside Epicor and reports
// what passed. Needs: tpLink (the core, from GetTranspose). Output oResult: { passed, failed, failures: [ { name, expected,
// actual } ] }. With iCases empty it runs the built-in health check, which the library package carries (from
// epicor/health-check.json); otherwise it runs the cases in iCases. Both have the shape { catalogs: { name: catalog },
// cases: [ { name, request, catalog?, expect } ] }, where expect is the exact output, or { "error": code } for a
// refusal. A case naming a catalog runs with that catalog as its lookup, so the readers run here without the live catalog.
var tpSelfTest = new Func<string>(() => {
    var suite = (JObject)tpLink.parseJson(string.IsNullOrWhiteSpace(iCases) ? @"__CASES__" : iCases);
    var lookups = new Dictionary<string, Func<string, JObject, JToken>>(StringComparer.Ordinal);
    foreach (var p in ((JObject)suite["catalogs"]).Properties()) lookups[p.Name] = tpLink.jsonCatalog((JObject)p.Value);
    int passed = 0;
    var failures = new JArray();
    foreach (var c in ((JArray)suite["cases"]).OfType<JObject>()) {
        var catalogName = c["catalog"] != null ? (string)c["catalog"] : null;
        var result = (JObject)tpLink.parseJson(tpLink.call(c["request"].ToString(Newtonsoft.Json.Formatting.None), catalogName == null ? null : lookups[catalogName]));
        var expect = c["expect"];
        var error = expect is JObject e && e["error"] != null ? (string)e["error"] : null;
        bool ok = error != null
            ? result["error"] != null && (string)result["error"]["code"] == error
            : result["error"] == null && JToken.DeepEquals(result["output"], expect);
        if (ok) passed++;
        else failures.Add(new JObject { ["name"] = c["name"], ["expected"] = expect, ["actual"] = result });
    }
    return new JObject { ["passed"] = passed, ["failed"] = failures.Count, ["failures"] = failures }.ToString(Newtonsoft.Json.Formatting.None);
})();
oResult = tpSelfTest;
