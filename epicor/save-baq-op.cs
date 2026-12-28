// Save a BAQ (epicor/save-baq-op.cs): the savebaq operation, contract transpose.savebaq.v1, for Request (op: "savebaq")
// and the typed SaveBaq. The request is Convert's, read from "from"/"input" and written as BAQ Designer's tables through
// the one mapping, then saved with BAQDesigner.Update as the caller (BAQ security applies; the BAQ only reads):
//   { "op": "savebaq", "from": "sql" | "linq" | "baq" | "model", "input": …, "options": { "queryId": "…",
//     "description": "…", "overwrite": false, "ownerMark": "Created by Fetch", "comment": "Created by Fetch for …",
//     "shared": true, …Convert's } }
// An existing BAQ ID is refused (R-BAQ-EXISTS) unless its Comment starts with ownerMark; then it needs "overwrite": true
// (R-BAQ-OWNED asks). A system or global BAQ is never replaced (R-BAQ-SYSTEM). ownerMark is a courtesy check that keeps an
// app from replacing BAQs it didn't make; it is not security: the caller chooses the mark, and BAQ Designer's own
// security (run as the caller) is the only real gate.
// A replacement is saved under a scratch ID first and the scratch deleted again (in a finally; a scratch BAQ that won't
// delete is reported in warnings as W-BAQ-SCRATCH), so a version BAQ Designer refuses leaves the old BAQ untouched. Then
// the old BAQ is deleted and the new one saved. There is no transaction around BAQ Designer, so the old BAQ's tables are
// kept in memory: if the new one doesn't save, the old one is saved back, and the error says whether that worked. The
// replacement keeps the old BAQ's security code when the new tables have none.
// Result: { "output": { "queryId", "replaced" }, "repairs": [ … ], "warnings": [ … ] } or { "error": { code, message, span?, kind } }.
// error.kind: "input" for a refusal (the ID rules, an existing BAQ, BAQ Designer refusing the query: Ice.BLException),
// "service" for a failure of the server (any other exception).
// Needs: tpLink, tpHosted (epicor/service.cs), tpDesignerEdge; service ICE:BO:BAQDesigner. Exposes tpSaveBaq(request).
var tpSaveBaq = new Func<JObject, JObject>(request => {
    var warnings = new JArray();
    JObject Err(string code, string message, string kind) { return new JObject { ["error"] = new JObject { ["code"] = code, ["message"] = message, ["kind"] = kind }, ["warnings"] = warnings }; }
    string Str(JToken v) { return v != null && v.Type == JTokenType.String ? (string)v : null; }
    var options = (request["options"] as JObject) ?? new JObject();
    var queryId = (Str(options["queryId"]) ?? "").Trim();
    // The ID rule. Length: Ice.QueryHdr.QueryID is nvarchar(30). Characters: the real BAQ IDs checked use only letters,
    // digits, _ and - and fit this pattern; whether BAQ Designer itself refuses other characters hasn't been tried. Widen
    // it if a real ID needs more.
    if (!System.Text.RegularExpressions.Regex.IsMatch(queryId, "^[A-Za-z]([A-Za-z0-9_-]{0,28}[A-Za-z0-9])?$"))
        return Err("R-BAQ-ID", "A BAQ ID starts with a letter, has letters, digits, _ or -, doesn't end in _ or -, and is at most 30 characters.", "input");
    var ownerMark = Str(options["ownerMark"]) ?? "";
    bool overwrite = options["overwrite"] != null && options["overwrite"].Type == JTokenType.Boolean && (bool)options["overwrite"];
    var comment = Str(options["comment"]) ?? ((ownerMark.Length > 0 ? ownerMark : "Saved through Transpose") + " for " + Session.UserID + " on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ".");
    bool shared = !(options["shared"] != null && options["shared"].Type == JTokenType.Boolean && !(bool)options["shared"]);
    // The tables, as Convert writes them (to: baq-designer).
    var convert = (JObject)request.DeepClone();
    convert["op"] = "convert"; convert["to"] = "baq-designer";
    var converted = JObject.Parse(tpHosted(convert.ToString(Newtonsoft.Json.Formatting.None)));
    if (converted["error"] != null) return converted;
    if (converted["warnings"] is JArray cw) foreach (var w in cw) warnings.Add(w.DeepClone());
    var tables = (JObject)converted["output"];
    foreach (var h in ((tables["DynamicQueryDesigner"] as JArray) ?? new JArray()).OfType<JObject>()) { h["Comment"] = comment; h["IsShared"] = shared; }
    // The same tables under another query ID (the scratch copy).
    JObject As(string id) {
        var copy = (JObject)tables.DeepClone();
        foreach (var p in copy.Properties()) foreach (var r in ((p.Value as JArray) ?? new JArray()).OfType<JObject>()) if (r["QueryID"] != null) r["QueryID"] = id;
        return copy;
    }
    string Innermost(Exception ex) { var inner = ex; while (inner.InnerException != null) inner = inner.InnerException; return inner.Message; }
    // BAQ Designer refusing the query (a business-layer exception) is about the input; anything else is the server.
    bool Business(Exception ex) { for (var e = ex; e != null; e = e.InnerException) if (e is Ice.BLException) return true; return false; }
    bool replaced = false;
    try {
        this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => {
            string foundId, foundCompany, author, secCode; bool isShared, isExternal, isSystem, isGlobal;
            svc.ValidateQueryID(queryId, Session.CompanyID, out foundId, out foundCompany, out author, out isShared, out isExternal, out isSystem, out isGlobal, out secCode);
            Ice.Tablesets.BAQDesignerTableset old = null;
            if (!string.IsNullOrEmpty(foundId)) {
                if (isSystem || isGlobal) throw tpLink.refuse("R-BAQ-SYSTEM", "BAQ " + queryId + " is a " + (isSystem ? "system" : "global") + " BAQ, which Transpose never replaces. Pick another ID.", null);
                old = svc.GetByID(queryId);
                var oldComment = old.DynamicQueryDesigner.Count > 0 ? old.DynamicQueryDesigner[0].Comment ?? "" : "";
                if (ownerMark.Length == 0 || !oldComment.StartsWith(ownerMark, StringComparison.Ordinal))
                    throw tpLink.refuse("R-BAQ-EXISTS", "BAQ " + queryId + " already exists" + (ownerMark.Length > 0 ? " and wasn't made by this app" : "") + ". Pick another ID.", null);
                if (!overwrite) throw tpLink.refuse("R-BAQ-OWNED", "BAQ " + queryId + " was made by this app. Replace it?", null);
                // Keep the old BAQ's security code unless the new tables set one.
                var oldSec = old.DynamicQueryDesigner.Count > 0 ? old.DynamicQueryDesigner[0].SecCode ?? "" : "";
                foreach (var h in ((tables["DynamicQueryDesigner"] as JArray) ?? new JArray()).OfType<JObject>())
                    if (string.IsNullOrEmpty(Str(h["SecCode"])) && oldSec.Length > 0) h["SecCode"] = oldSec;
                // A trial save under a scratch ID: BAQ Designer refusing the new version leaves the old BAQ untouched.
                var scratch = "TP_TMP_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                bool trialSaved = false;
                try {
                    var trial = tpDesignerEdge.tableset(As(scratch));
                    svc.Update(ref trial);
                    trialSaved = true;
                }
                finally {
                    try { svc.DeleteByID(scratch); }
                    catch (Exception ex) {
                        // Nothing to delete when the trial didn't save; otherwise say the scratch BAQ is left behind.
                        if (trialSaved) warnings.Add(new JObject { ["code"] = "W-BAQ-SCRATCH", ["message"] = "The trial copy " + scratch + " couldn't be deleted (" + Innermost(ex) + "); delete it in BAQ Designer." });
                    }
                }
                svc.DeleteByID(queryId);
                replaced = true;
            }
            bool updated = false;
            try {
                var ts = tpDesignerEdge.tableset(tables);
                svc.Update(ref ts);
                updated = true;
                var saved = svc.GetByID(queryId);
                if (saved.DynamicQueryDesigner.Count == 0) throw tpLink.refuse("R-BAQ-SAVE", "BAQ " + queryId + " didn't save.", null);
            }
            catch (Exception ex) when (old != null) {
                // Update returned, so the new version may be saved and only the read-back failed: look again before
                // restoring over it. Saved: done.
                if (updated) {
                    bool present;
                    try { present = svc.GetByID(queryId).DynamicQueryDesigner.Count > 0; } catch (Exception) { present = false; }
                    if (present) return;
                }
                // The old BAQ is already gone: save its tables back, every row as new.
                string restored;
                try {
                    foreach (var table in old.Tables) foreach (var row in table.OfType<Ice.IceRow>()) row.RowMod = "A";
                    svc.Update(ref old);
                    restored = "The old BAQ " + queryId + " was restored.";
                }
                catch (Exception rex) { restored = "Restoring the old BAQ " + queryId + " also failed (" + Innermost(rex) + "); it is gone."; }
                replaced = false;
                var failure = tpLink.refuse("R-BAQ-SAVE", "BAQ Designer didn't save the new version: " + (ex.Data.Contains("transpose.code") ? ex.Message : Innermost(ex)) + " " + restored, null);
                failure.Data["transpose.kind"] = ex.Data.Contains("transpose.code") || Business(ex) ? "input" : "service";
                throw failure;
            }
        });
    }
    catch (Exception ex) {
        var refusal = ex.Data.Contains("transpose.code");
        var code = refusal ? System.Convert.ToString(ex.Data["transpose.code"]) : "R-BAQ-SAVE";
        // A refusal, or BAQ Designer refusing the query, is about the request (kind input); anything else is the server
        // failing (kind service).
        var kind = ex.Data.Contains("transpose.kind") ? System.Convert.ToString(ex.Data["transpose.kind"]) : refusal || Business(ex) ? "input" : "service";
        return Err(code, refusal ? ex.Message : "BAQ Designer didn't save it: " + Innermost(ex), kind);
    }
    return new JObject { ["output"] = new JObject { ["queryId"] = queryId, ["replaced"] = replaced }, ["repairs"] = converted["repairs"] ?? new JArray(), ["warnings"] = warnings };
});
