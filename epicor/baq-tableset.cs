// BAQ tableset edge (epicor/baq-tableset.cs): BAQ Designer's typed tableset (Ice.Tablesets.BAQDesignerTableset, from
// BAQDesigner.GetByID) as the Designer-table JSON tpBaqRead.fromDesigner reads, for readers running inside an Epicor
// Function. Each row is copied field by field, only the fields the reader uses: no reflection and no serializer walking
// the rows. The table names drop BAQ Designer's "Designer" suffix, as fromDesigner allows; IDs are GUIDs
// written as text. Needs the service reference ICE:BO:BAQDesigner. An app that reads BAQs adds this fragment after the
// shared ones (Fetch does). Exposes tpBaqTableset(tableset) -> JObject.
var tpBaqTableset = new Func<Ice.Tablesets.BAQDesignerTableset, JObject>(ts => {
    if (ts == null) return new JObject();
    JArray Rows<TRow>(IEnumerable<TRow> rows, Func<TRow, JObject> copy) { return new JArray((rows ?? Enumerable.Empty<TRow>()).Select(copy)); }
    string G(Guid g) { return g.ToString(); }
    return new JObject {
        ["DynamicQuery"] = Rows(ts.DynamicQueryDesigner, r => new JObject { ["QueryID"] = r.QueryID, ["Description"] = r.Description, ["DisplayPhrase"] = r.DisplayPhrase,
            ["XCompany"] = r.XCompany, ["Updatable"] = r.Updatable, ["ExtQuery"] = r.ExtQuery }),
        ["QuerySubQuery"] = Rows(ts.QuerySubQueryDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["Seq"] = r.Seq, ["Name"] = r.Name, ["Type"] = r.Type,
            ["LeftP"] = r.LeftP, ["RightP"] = r.RightP, ["SelectListClause"] = r.SelectListClause, ["TopRowExpr"] = r.TopRowExpr, ["TopInPercent"] = r.TopInPercent,
            ["TopWithTies"] = r.TopWithTies, ["OrderByOffSet"] = r.OrderByOffSet, ["OrderByFetch"] = r.OrderByFetch }),
        ["QueryTable"] = Rows(ts.QueryTableDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["TableID"] = r.TableID, ["Seq"] = r.Seq, ["DBSchemaName"] = r.DBSchemaName,
            ["DBTableName"] = r.DBTableName, ["TableType"] = r.TableType, ["Options"] = r.Options }),
        ["QueryRelation"] = Rows(ts.QueryRelationDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["RelationID"] = G(r.RelationID), ["ParentTableID"] = r.ParentTableID,
            ["ChildTableID"] = r.ChildTableID, ["JoinType"] = r.JoinType }),
        ["QueryRelationField"] = Rows(ts.QueryRelationFieldDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["RelationID"] = G(r.RelationID), ["Seq"] = r.Seq,
            ["ParentFieldName"] = r.ParentFieldName, ["ParentFieldIsExpr"] = r.ParentFieldIsExpr, ["ChildFieldName"] = r.ChildFieldName, ["ChildFieldIsExpr"] = r.ChildFieldIsExpr,
            ["CompOp"] = r.CompOp, ["AndOr"] = r.AndOr, ["Neg"] = r.Neg, ["LeftP"] = r.LeftP, ["RightP"] = r.RightP }),
        ["QueryField"] = Rows(ts.QueryFieldDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["Seq"] = r.Seq, ["TableID"] = r.TableID, ["FieldName"] = r.FieldName,
            ["Alias"] = r.Alias, ["IsCalculated"] = r.IsCalculated, ["Formula"] = r.Formula, ["DataType"] = r.DataType, ["FieldFormat"] = r.FieldFormat, ["FieldLabel"] = r.FieldLabel,
            ["Description"] = r.Description, ["DBSchemaName"] = r.DBSchemaName, ["DBTableName"] = r.DBTableName, ["DBFieldName"] = r.DBFieldName, ["IsGroupBy"] = r.IsGroupBy,
            ["LikeDataFieldTableID"] = r.LikeDataFieldTableID, ["LikeDataFieldName"] = r.LikeDataFieldName }),
        ["QueryWhereItem"] = Rows(ts.QueryWhereItemDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["CriteriaType"] = r.CriteriaType, ["Seq"] = r.Seq, ["TableID"] = r.TableID,
            ["FieldName"] = r.FieldName, ["CompOp"] = r.CompOp, ["AndOr"] = r.AndOr, ["Neg"] = r.Neg, ["LeftP"] = r.LeftP, ["RightP"] = r.RightP, ["IsConst"] = r.IsConst,
            ["DataType"] = r.DataType, ["RValue"] = r.RValue, ["ToTableID"] = r.ToTableID, ["ToFieldName"] = r.ToFieldName }),
        ["QueryGroupBy"] = Rows(ts.QueryGroupByDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["Seq"] = r.Seq, ["Expression"] = r.Expression }),
        ["QuerySortBy"] = Rows(ts.QuerySortByDesigner, r => new JObject { ["SubQueryID"] = G(r.SubQueryID), ["Seq"] = r.Seq, ["TableID"] = r.TableID, ["FieldName"] = r.FieldName, ["IsAsc"] = r.IsAsc }),
        ["QueryValueSetItems"] = Rows(ts.QueryValueSetItemsDesigner, r => new JObject { ["ValueSetID"] = r.ValueSetID, ["ItemValue"] = r.ItemValue }),
        ["QueryCtrl"] = Rows(ts.QueryCtrlDesigner, r => new JObject { ["DataSource"] = r.DataSource, ["DataType"] = r.DataType, ["FieldFormat"] = r.FieldFormat, ["Seq"] = r.Seq }),
        ["QueryParameter"] = Rows(ts.QueryParameterDesigner, r => new JObject { ["ParameterID"] = r.ParameterID, ["ParameterType"] = r.ParameterType, ["ParameterLabel"] = r.ParameterLabel,
            ["SkipIfEmpty"] = r.SkipIfEmpty }),
        ["QueryExecuteSetting"] = Rows(ts.QueryExecuteSettingDesigner, r => new JObject { ["SettingID"] = r.SettingID, ["SettingValue"] = r.SettingValue })
    };
});
