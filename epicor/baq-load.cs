// BAQ load (epicor/baq-load.cs): a saved BAQ's tableset through BAQ Designer (so its security applies), or why there's
// none. The one not-found rule for the host's "baq" (epicor/host.cs) and the BaqDocument function. Inlined in a
// Function's body, so CallService runs as the caller; service reference ICE:BO:BAQDesigner.
// Exposes tpBaqLoad(id) -> (tableset, missing): the tableset and null, or null and the message for R-BAQ-NOTFOUND.
// An exception that is already a Transpose refusal (Data["transpose.code"]) passes through.
var tpBaqLoad = new Func<string, (Ice.Tablesets.BAQDesignerTableset tableset, string missing)>(id => {
    Ice.Tablesets.BAQDesignerTableset ts = null;
    try { this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => { ts = svc.GetByID(id ?? ""); }); }
    catch (Exception ex) when (!ex.Data.Contains("transpose.code")) { return (null, "There's no BAQ " + id + " you can open: " + ex.Message); }
    if (ts == null || ts.DynamicQueryDesigner.Count == 0) return (null, "There's no BAQ " + id + " you can open.");
    return (ts, null);
});
