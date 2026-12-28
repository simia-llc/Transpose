// Epicor host (epicor/host.cs): what the API asks Epicor for (epicor/api.cs, hosted), for the library's functions. Inlined
// in a Function's body, so CallService runs as the caller. Needs: tpLink, tpBaqTableset, tpBaqLoad, tpDesignerEdge; service
// ICE:BO:BAQDesigner. Exposes tpEpicorHost(context) -> host(kind, args): "context", "templates" (once per call), "baq", "features" (what the
// installed library adds to version's features: its other service Functions).
var tpEpicorHost = new Func<JObject, Func<string, JObject, JToken>>(context => {
    JObject templates = null;
    return (kind, args) => {
        switch (kind) {
            case "context": return context;
            case "features": return new JArray("savebaq", "runbaq", "runbaq:rowLimit", "runbaq:tables", "baqdocument");
            case "templates":
                if (templates == null) this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => { templates = tpDesignerEdge.templates(svc); });
                return templates;
            case "baq": {
                var id = args?["id"] != null && args["id"].Type == JTokenType.String ? (string)args["id"] : "";
                var loaded = tpBaqLoad(id);
                if (loaded.missing != null) throw tpLink.refuse("R-BAQ-NOTFOUND", loaded.missing, null);
                return tpBaqTableset(loaded.tableset);
            }
            default: throw tpLink.refuse("R-HOST", "Epicor has no " + kind + " for Transpose.", null);
        }
    };
});
