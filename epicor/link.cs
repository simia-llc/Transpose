// Link (epicor/link.cs): Transpose's core for the library's other functions, taken from GetTranspose's carrier, so the
// core (the shared fragments, about 650 KB) is compiled once, in GetTranspose, not again in every function. A function
// body starts with this instead of the shared fragments. Needs: GetTranspose in this library (ThisLib). Exposes tpLink:
// refuse(code, message, span), parseJson(text), call(request, lookup), hosted(request, lookup, host), jsonCatalog(source),
// the core's and the API's own (src/core/core.cs, epicor/api.cs, epicor/json-catalog.cs).
var tpLink = new Func<(Func<string, string, JObject, Exception> refuse, Func<string, JToken> parseJson, Func<string, Func<string, JObject, JToken>, string> call,
    Func<string, Func<string, JObject, JToken>, Func<string, JObject, JToken>, string> hosted, Func<JObject, Func<string, JObject, JToken>> jsonCatalog)>(() => {
    var carrier = ThisLib.GetTranspose();
    if (carrier == null || !carrier.Tables.Contains("Api") || carrier.Tables["Api"].Rows.Count != 1 || !carrier.Tables["Api"].Columns.Contains("Hosted"))
        throw new Exception("Transpose's carrier (GetTranspose) is missing or too old for this function.");
    var api = carrier.Tables["Api"].Rows[0];
    var hosted = (Func<string, Func<string, JObject, JToken>, Func<string, JObject, JToken>, string>)api["Hosted"];
    return ((Func<string, string, JObject, Exception>)api["Refuse"], (Func<string, JToken>)api["ParseJson"], (request, lookup) => hosted(request, lookup, null),
        hosted, (Func<JObject, Func<string, JObject, JToken>>)api["JsonCatalog"]);
})();
