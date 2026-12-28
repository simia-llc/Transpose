// BAQ Designer rows (src/baq/designer.cs): the neutral BAQ model (tpBaqWrite's output) as BAQ Designer's tables in
// JSON, the rows a new, unsaved query opens with. The one mapping for every app (ReBAQ opens the tables, Fetch and
// SaveBaq save them). Pure: the Epicor new-row templates (BAQDesigner.GetNew*: the header,
// a parameter, a control, an execute setting) come in as JSON, and newId makes the row GUIDs.
// Needs: tpCore. Exposes tpBaqDesigner(baq, target, templates, newId) -> { "DynamicQueryDesigner": [ … ], … }.
//   target: { queryId, description, author, company }; templates: { header, parameter?, control?, setting? }.
var tpBaqDesigner = new Func<Func<JObject, JObject, JObject, Func<string>, JObject>>(() => {
    string S(JToken v, string d = "") { return v != null && v.Type == JTokenType.String ? (string)v : d; }
    int N(JToken v, int d = 0) { return v != null && (v.Type == JTokenType.Integer || v.Type == JTokenType.Float) ? (int)(decimal)v : d; }
    decimal D(JToken v) { return v != null && (v.Type == JTokenType.Integer || v.Type == JTokenType.Float) ? (decimal)v : 0m; }
    bool B(JToken v) { return v != null && v.Type == JTokenType.Boolean && (bool)v; }
    IEnumerable<JObject> List(JToken v) { return v is JArray a ? a.OfType<JObject>() : Enumerable.Empty<JObject>(); }
    JObject Rows(JObject baq, JObject target, JObject templates, Func<string> newId) {
        if (baq == null) throw tpCore.refuse("R-MODEL", "BAQ Designer's rows need a BAQ model.", null);
        templates = templates ?? new JObject();
        string company = S(target?["company"]), queryId = S(target?["queryId"]);
        var tables = new[] { "DynamicQueryDesigner", "QuerySubQueryDesigner", "QueryTableDesigner", "QueryRelationDesigner", "QueryRelationFieldDesigner", "QueryFieldDesigner",
            "QueryWhereItemDesigner", "QueryGroupByDesigner", "QuerySortByDesigner", "QueryValueSetItemsDesigner", "QueryParameterDesigner", "QueryCtrlDesigner", "QueryExecuteSettingDesigner" };
        var output = new JObject();
        foreach (var t in tables) output[t] = new JArray();
        // A row: the template's fields (when there is one), then Company and QueryID, then the row's own, then a new SysRowID.
        void Push(string table, JObject template, JObject row) {
            var r = template != null ? (JObject)template.DeepClone() : new JObject();
            r["Company"] = company; r["QueryID"] = queryId;
            foreach (var p in row.Properties()) r[p.Name] = p.Value;
            r["SysRowID"] = newId(); r["RowMod"] = "A";
            ((JArray)output[table]).Add(r);
        }
        var header = templates["header"] is JObject h ? (JObject)h.DeepClone() : new JObject();
        header["Company"] = company; header["QueryID"] = queryId; header["Description"] = S(target?["description"]); header["AuthorID"] = S(target?["author"]);
        header["DisplayPhrase"] = S(baq["displayPhrase"]); header["RowMod"] = "A";
        ((JArray)output["DynamicQueryDesigner"]).Add(header);
        foreach (var q in List(baq["subqueries"])) {
            var sq = S(q["id"]); if (sq.Length == 0) sq = newId();
            var type = S(q["type"], "TopLevel");
            Push("QuerySubQueryDesigner", null, new JObject { ["SubQueryID"] = sq, ["Name"] = S(q["name"]), ["Type"] = type, ["Seq"] = N(q["seq"]), ["IsUnion"] = type.Contains("Union"),
                ["LeftP"] = S(q["leftP"]), ["RightP"] = S(q["rightP"]), ["SelectListClause"] = S(q["clause"], "All"), ["TopRowExpr"] = D(q["top"]), ["TopInPercent"] = B(q["topPercent"]),
                ["TopWithTies"] = B(q["topTies"]), ["OrderByOffSet"] = S(q["offset"]), ["OrderByFetch"] = S(q["fetch"]) });
            foreach (var tb in List(q["tables"]))
                Push("QueryTableDesigner", null, new JObject { ["SubQueryID"] = sq, ["TableID"] = S(tb["tableId"]), ["Seq"] = N(tb["seq"]), ["DBSchemaName"] = S(tb["schema"]),
                    ["DBTableName"] = S(tb["table"]), ["TableType"] = S(tb["type"], "DB"), ["IsVisibleInDesigner"] = true, ["Options"] = S(tb["options"]) });
            var fields = List(q["fields"]).ToList();
            // Calculated fields hang off a hidden "Calculated" table (TT, Seq -1), as BAQ Designer stores them.
            if (fields.Any(f => B(f["calculated"])))
                Push("QueryTableDesigner", null, new JObject { ["SubQueryID"] = sq, ["TableID"] = "Calculated", ["Seq"] = -1, ["DBSchemaName"] = "", ["DBTableName"] = "", ["TableType"] = "TT",
                    ["IsVisibleInDesigner"] = false, ["Options"] = "" });
            foreach (var rel in List(q["relations"])) {
                var relId = newId(); var jt = S(rel["joinType"], "Inner");
                Push("QueryRelationDesigner", null, new JObject { ["SubQueryID"] = sq, ["RelationID"] = relId, ["ParentTableID"] = S(rel["parent"]), ["ChildTableID"] = S(rel["child"]),
                    ["JoinType"] = jt, ["OuterJoin"] = jt != "Inner", ["IsFK"] = false });
                foreach (var rf in List(rel["fields"]))
                    Push("QueryRelationFieldDesigner", null, new JObject { ["SubQueryID"] = sq, ["RelationID"] = relId, ["Seq"] = N(rf["seq"]), ["ParentFieldName"] = S(rf["parentField"]),
                        ["ParentFieldIsExpr"] = B(rf["parentIsExpr"]), ["ChildFieldName"] = S(rf["childField"]), ["ChildFieldIsExpr"] = B(rf["childIsExpr"]), ["CompOp"] = S(rf["compOp"], "="),
                        ["AndOr"] = S(rf["andOr"]), ["Neg"] = B(rf["neg"]), ["LeftP"] = S(rf["leftP"]), ["RightP"] = S(rf["rightP"]) });
            }
            // UseLike false, as BAQ Designer saves its own fields.
            foreach (var f in fields)
                Push("QueryFieldDesigner", null, new JObject { ["SubQueryID"] = sq, ["TableID"] = S(f["tableId"]), ["FieldName"] = S(f["fieldName"]), ["Seq"] = N(f["seq"]), ["Alias"] = S(f["alias"]),
                    ["IsCalculated"] = B(f["calculated"]), ["Formula"] = S(f["formula"]), ["DataType"] = S(f["dataType"]), ["FieldFormat"] = S(f["format"]), ["FieldLabel"] = S(f["label"]),
                    ["Description"] = S(f["description"]), ["DBSchemaName"] = S(f["schema"]), ["DBTableName"] = S(f["table"]), ["DBFieldName"] = S(f["dbField"]),
                    ["LikeDataFieldTableID"] = S(f["likeTable"]), ["LikeDataFieldName"] = S(f["likeField"]), ["IsGroupBy"] = B(f["groupBy"]), ["UseLike"] = false });
            foreach (var c in List(q["criteria"]))
                Push("QueryWhereItemDesigner", null, new JObject { ["SubQueryID"] = sq, ["CriteriaID"] = newId(), ["CriteriaType"] = N(c["criteriaType"]), ["UseHaving"] = N(c["criteriaType"]) == 1,
                    ["Seq"] = N(c["seq"]), ["TableID"] = S(c["tableId"]), ["FieldName"] = S(c["fieldName"]), ["CompOp"] = S(c["compOp"]), ["AndOr"] = S(c["andOr"]), ["Neg"] = B(c["neg"]),
                    ["LeftP"] = S(c["leftP"]), ["RightP"] = S(c["rightP"]), ["IsConst"] = B(c["isConst"]), ["DataType"] = S(c["dataType"]), ["RValue"] = S(c["rValue"]),
                    ["ToTableID"] = S(c["toTableId"]), ["ToFieldName"] = S(c["toFieldName"]) });
            foreach (var g in List(q["groupBy"]))
                Push("QueryGroupByDesigner", null, new JObject { ["SubQueryID"] = sq, ["GroupByID"] = newId(), ["Seq"] = N(g["seq"]), ["Expression"] = S(g["expression"]) });
            foreach (var so in List(q["sortBy"]))
                Push("QuerySortByDesigner", null, new JObject { ["SubQueryID"] = sq, ["TableID"] = S(so["tableId"]), ["FieldName"] = S(so["fieldName"]), ["Seq"] = N(so["seq"]),
                    ["IsAsc"] = !(so["asc"] != null && so["asc"].Type == JTokenType.Boolean && !(bool)so["asc"]) });
        }
        foreach (var vs in List(baq["valueSets"]))
            foreach (var item in (vs["items"] as JArray) ?? new JArray())
                Push("QueryValueSetItemsDesigner", null, new JObject { ["ValueSetID"] = S(vs["id"]), ["ItemValue"] = item.Type == JTokenType.String ? (string)item : item.ToString(Newtonsoft.Json.Formatting.None) });
        var i = 0;
        foreach (var p in List(baq["parameters"])) {
            i++;
            var id = S(p["id"]); var type = S(p["type"], "nvarchar");
            Push("QueryParameterDesigner", templates["parameter"] as JObject, new JObject { ["ParameterID"] = id, ["ParameterType"] = type, ["ParameterLabel"] = S(p["label"], id), ["SkipIfEmpty"] = false });
            Push("QueryCtrlDesigner", templates["control"] as JObject, new JObject { ["ControlID"] = newId(), ["DataSource"] = id, ["DataType"] = type, ["FieldFormat"] = S(p["format"]), ["Seq"] = N(p["seq"], i) });
        }
        foreach (var e in List(baq["executeSettings"]))
            Push("QueryExecuteSettingDesigner", templates["setting"] as JObject, new JObject { ["SettingID"] = S(e["id"]), ["SettingValue"] = S(e["value"]) });
        foreach (var t in tables) if (((JArray)output[t]).Count == 0) output.Remove(t);
        return output;
    }
    return Rows;
})();
