// SaveBaq (epicor/functions/save-baq.cs): a query saved as a BAQ, with plain inputs and outputs (docs/USING.md, "The typed
// Functions"). iFrom and iQuery as Convert's; iBaqId the BAQ ID; iDescription, iOwnerMark and iOverwrite as the savebaq
// operation's description, ownerMark and overwrite (epicor/save-baq-op.cs, which does the work); iOptions any other
// options as JSON, or empty. oReplaced says whether an existing BAQ was replaced; oWarnings one line each; on a refusal
// oErrorCode and oErrorMessage. It runs as the caller.
// Needs: tpSaveBaq (epicor/save-baq-op.cs), the tpTyped helpers (epicor/typed.cs).
var tpSaveBaqTyped = new Func<(bool replaced, string warnings, string code, string message)>(() => {
    var built = tpTyped.request("savebaq", iFrom, iQuery, iOptions);
    if (built.request == null) return (false, "", "R-JSON", built.error);
    var options = (JObject)built.request["options"];
    options["queryId"] = iBaqId ?? "";
    if (!string.IsNullOrEmpty(iDescription)) options["description"] = iDescription;
    if (!string.IsNullOrEmpty(iOwnerMark)) options["ownerMark"] = iOwnerMark;
    options["overwrite"] = iOverwrite;
    var result = tpSaveBaq(built.request);
    var error = tpTyped.error(result);
    var replaced = result["output"] is JObject output && output["replaced"] != null && output["replaced"].Type == JTokenType.Boolean && (bool)output["replaced"];
    return (replaced, tpTyped.warnings(result), error.code, error.message);
})();
oReplaced = tpSaveBaqTyped.replaced;
oWarnings = tpSaveBaqTyped.warnings;
oErrorCode = tpSaveBaqTyped.code;
oErrorMessage = tpSaveBaqTyped.message;
