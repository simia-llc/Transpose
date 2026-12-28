// BaqDocument (epicor/functions/baq-document.cs): a BAQ as the Designer-table JSON the BAQ reader reads, loaded through
// BAQ Designer (epicor/baq-load.cs, so its security applies) and copied by the tableset edge (epicor/baq-tableset.cs). A caller passes the JSON
// to Convert ({ "op": "readBaq", "baq": … }) with its catalog. Input iQueryID; output oJson: { "output": { DynamicQuery,
// QuerySubQuery, … } }, or { "error": { "code": "R-BAQ-NOTFOUND", "message": …, "kind": "input" } }.
// Not a service contract (no Notes): it predates Convert's op "baqDocument", which is what apps use (Fetch does). It stays
// for tools that want the tables without Transpose's core; its table names are the edge's own (DynamicQuery,
// QuerySubQuery, …), not Convert's to: "baq-designer" names (DynamicQueryDesigner, …).
var tpBaqDocument = new Func<string>(() => {
    var loaded = tpBaqLoad(iQueryID);
    if (loaded.missing != null)
        return new JObject { ["error"] = new JObject { ["code"] = "R-BAQ-NOTFOUND", ["message"] = loaded.missing, ["kind"] = "input" } }.ToString(Newtonsoft.Json.Formatting.None);
    return new JObject { ["output"] = tpBaqTableset(loaded.tableset) }.ToString(Newtonsoft.Json.Formatting.None);
})();
oJson = tpBaqDocument;
