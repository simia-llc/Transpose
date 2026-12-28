// GetTranspose (epicor/functions/get-transpose.cs): the carrier, and the one function that compiles Transpose's core. A
// consumer acquires it once per request through a library reference; the library's other functions take the core from it
// (epicor/link.cs) instead of compiling it again. One table, Api, one row: the carrier contract version, the model version,
// and delegates: Call (a request in, a result out, no catalog: epicor/api.cs), Hosted (the same with a catalog lookup and a
// host), Refuse and ParseJson (the core's), JsonCatalog (a lookup over a JSON catalog). Needs: tpCore, tpJsonCatalog,
// tpApi. Output oCarrier.
var tpCarrier = new Func<System.Data.DataSet>(() => {
    var carrier = new System.Data.DataSet("Transpose");
    var api = carrier.Tables.Add("Api");
    api.Columns.Add("Contract", typeof(string));
    api.Columns.Add("Model", typeof(string));
    api.Columns.Add("Call", typeof(Func<string, string>));
    api.Columns.Add("Hosted", typeof(Func<string, Func<string, JObject, JToken>, Func<string, JObject, JToken>, string>));
    api.Columns.Add("Refuse", typeof(Func<string, string, JObject, Exception>));
    api.Columns.Add("ParseJson", typeof(Func<string, JToken>));
    api.Columns.Add("JsonCatalog", typeof(Func<JObject, Func<string, JObject, JToken>>));
    Func<string, string> call = request => tpApi.call(request, null);
    api.Rows.Add(tpApi.contract, tpCore.modelVersion, call, tpApi.hosted, tpCore.refuse, tpCore.parseJson, tpJsonCatalog);
    return carrier;
})();
oCarrier = tpCarrier;
