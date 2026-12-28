// RunBaq (epicor/functions/run-baq.cs): a query run by the BAQ engine without saving it, with plain inputs and outputs
// (docs/USING.md, "The typed Functions"). iFrom and iQuery as Convert's; iMaxRows at most that many rows (0: every row);
// iOptions any other options as JSON, or empty (BAQ parameters go in its "parameters"). oRows the rows, as the table
// Results; oTruncated says whether there were more than iMaxRows; oWarnings one line each; on a refusal oErrorCode and
// oErrorMessage. It runs as the caller (epicor/run-baq-op.cs does the work).
// Needs: tpRunBaq (epicor/run-baq-op.cs), the tpTyped helpers (epicor/typed.cs).
var tpRunBaqTyped = new Func<(System.Data.DataSet rows, bool truncated, string warnings, string code, string message)>(() => {
    var rows = new System.Data.DataSet("Results");
    var built = tpTyped.request("runbaq", iFrom, iQuery, iOptions);
    if (built.request == null) return (rows, false, "", "R-JSON", built.error);
    var options = (JObject)built.request["options"];
    if (iMaxRows > 0) options["rowLimit"] = iMaxRows; else options.Remove("rowLimit");
    var run = tpRunBaq(built.request, true);
    if (run.table != null) rows.Tables.Add(run.table);
    var error = tpTyped.error(run.result);
    var truncated = run.result["output"] is JObject output && output["truncated"] != null && output["truncated"].Type == JTokenType.Boolean && (bool)output["truncated"];
    return (rows, truncated, tpTyped.warnings(run.result), error.code, error.message);
})();
oRows = tpRunBaqTyped.rows;
oTruncated = tpRunBaqTyped.truncated;
oWarnings = tpRunBaqTyped.warnings;
oErrorCode = tpRunBaqTyped.code;
oErrorMessage = tpRunBaqTyped.message;
