// BAQ Designer edge (epicor/baq-designer-edge.cs): what the designer-row mapping (src/baq/designer.cs) needs from Epicor,
// and the way back. Epicor only (BAQDesigner types and service, reference ICE:BO:BAQDesigner); needs tpDesignerJson. Every field is copied by name,
// no reflection and no serializer walking the rows. The columns are BAQ Designer's own; SysRevID, LastUpdated and LastUpdatedBy are set by Epicor.
// Exposes tpDesignerEdge: templates(svc) -> { header, parameter, control, setting } as JSON (BAQDesigner.GetNew*), and
// tableset(tables) -> Ice.Tablesets.BAQDesignerTableset (the designer tables in JSON, as rows to save, RowMod as given).
var tpDesignerEdge = new Func<(Func<Ice.Contracts.BAQDesignerSvcContract, JObject> templates, Func<JObject, Ice.Tablesets.BAQDesignerTableset> tableset)>(() => {
    var (S, I, D, B, G, Rows, Mod) = tpDesignerJson;

    JObject Templates(Ice.Contracts.BAQDesignerSvcContract svc) {
        const string scratch = "TRANSPOSE_TPL";
        var ds = new Ice.Tablesets.BAQDesignerTableset();
        svc.GetNewDynamicQueryDesigner(ref ds);
        var h = ds.DynamicQueryDesigner[0];
        h.QueryID = scratch;
        var output = new JObject { ["header"] = new JObject { ["Company"] = h.Company, ["QueryID"] = "", ["AuthorID"] = h.AuthorID ?? "", ["Description"] = h.Description ?? "",
            ["DisplayPhrase"] = "", ["IsShared"] = h.IsShared, ["Version"] = h.Version ?? "", ["CGCCode"] = h.CGCCode ?? "", ["XCompany"] = h.XCompany, ["GlbCompany"] = h.GlbCompany ?? "",
            ["Updatable"] = h.Updatable, ["ExtQuery"] = h.ExtQuery, ["ExtDatasourceName"] = h.ExtDatasourceName ?? "", ["SystemFlag"] = h.SystemFlag, ["Extension"] = h.Extension ?? "",
            ["SecCode"] = h.SecCode ?? "", ["UseLiveDB"] = h.UseLiveDB, ["Comment"] = h.Comment ?? "", ["IsProtected"] = h.IsProtected, ["BPMUpdateOnly"] = h.BPMUpdateOnly,
            ["AllCompanies"] = h.AllCompanies, ["BitFlag"] = h.BitFlag } };
        svc.GetNewQueryParameterDesigner(ref ds, scratch);
        var p = ds.QueryParameterDesigner[ds.QueryParameterDesigner.Count - 1];
        output["parameter"] = new JObject { ["ParameterID"] = p.ParameterID ?? "", ["ParameterType"] = p.ParameterType ?? "", ["ParameterLabel"] = p.ParameterLabel ?? "", ["SkipIfEmpty"] = p.SkipIfEmpty, ["BitFlag"] = p.BitFlag };
        svc.GetNewQueryCtrlDesigner(ref ds, scratch);
        var c = ds.QueryCtrlDesigner[ds.QueryCtrlDesigner.Count - 1];
        output["control"] = new JObject { ["ControlID"] = c.ControlID ?? "", ["DataSource"] = c.DataSource ?? "", ["DataType"] = c.DataType ?? "", ["FieldFormat"] = c.FieldFormat ?? "",
            ["IsMandatory"] = c.IsMandatory, ["DefaultValue"] = c.DefaultValue ?? "", ["ControlType"] = string.IsNullOrEmpty(c.ControlType) ? "Standard" : c.ControlType,
            ["SourceType"] = c.SourceType == 0 ? 1 : c.SourceType, ["ListSource"] = c.ListSource ?? "", ["DisplayColumn"] = c.DisplayColumn ?? "", ["ValueColumn"] = c.ValueColumn ?? "",
            ["Seq"] = c.Seq, ["BitFlag"] = c.BitFlag };
        svc.GetNewQueryExecuteSettingDesigner(ref ds, scratch);
        var e = ds.QueryExecuteSettingDesigner[ds.QueryExecuteSettingDesigner.Count - 1];
        output["setting"] = new JObject { ["SettingID"] = e.SettingID ?? "", ["SettingValue"] = e.SettingValue ?? "", ["BitFlag"] = e.BitFlag };
        return output;
    }

    Ice.Tablesets.BAQDesignerTableset Tableset(JObject t) {
        var ds = new Ice.Tablesets.BAQDesignerTableset();
        foreach (var r in Rows(t, "DynamicQueryDesigner"))
            ds.DynamicQueryDesigner.Add(new Ice.Tablesets.DynamicQueryDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), AuthorID = S(r["AuthorID"]), Description = S(r["Description"]),
                DisplayPhrase = S(r["DisplayPhrase"]), IsShared = B(r["IsShared"]), Version = S(r["Version"]), CGCCode = S(r["CGCCode"]), XCompany = B(r["XCompany"]), GlbCompany = S(r["GlbCompany"]),
                Updatable = B(r["Updatable"]), ExtQuery = B(r["ExtQuery"]), ExtDatasourceName = S(r["ExtDatasourceName"]), SystemFlag = B(r["SystemFlag"]), Extension = S(r["Extension"]),
                SecCode = S(r["SecCode"]), UseLiveDB = B(r["UseLiveDB"]), Comment = S(r["Comment"]), IsProtected = B(r["IsProtected"]), BPMUpdateOnly = B(r["BPMUpdateOnly"]),
                AllCompanies = B(r["AllCompanies"]), BitFlag = I(r["BitFlag"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QuerySubQueryDesigner"))
            ds.QuerySubQueryDesigner.Add(new Ice.Tablesets.QuerySubQueryDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), Name = S(r["Name"]),
                Type = S(r["Type"]), Seq = I(r["Seq"]), IsUnion = B(r["IsUnion"]), LeftP = S(r["LeftP"]), RightP = S(r["RightP"]), SelectListClause = S(r["SelectListClause"]),
                TopRowExpr = D(r["TopRowExpr"]), TopInPercent = B(r["TopInPercent"]), TopWithTies = B(r["TopWithTies"]), OrderByOffSet = S(r["OrderByOffSet"]), OrderByFetch = S(r["OrderByFetch"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryTableDesigner"))
            ds.QueryTableDesigner.Add(new Ice.Tablesets.QueryTableDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), TableID = S(r["TableID"]),
                Seq = I(r["Seq"]), DBSchemaName = S(r["DBSchemaName"]), DBTableName = S(r["DBTableName"]), TableType = S(r["TableType"]), IsVisibleInDesigner = B(r["IsVisibleInDesigner"]),
                Options = S(r["Options"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryRelationDesigner"))
            ds.QueryRelationDesigner.Add(new Ice.Tablesets.QueryRelationDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), RelationID = G(r["RelationID"]),
                ParentTableID = S(r["ParentTableID"]), ChildTableID = S(r["ChildTableID"]), JoinType = S(r["JoinType"]), OuterJoin = B(r["OuterJoin"]), IsFK = B(r["IsFK"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryRelationFieldDesigner"))
            ds.QueryRelationFieldDesigner.Add(new Ice.Tablesets.QueryRelationFieldDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), RelationID = G(r["RelationID"]),
                Seq = I(r["Seq"]), ParentFieldName = S(r["ParentFieldName"]), ParentFieldIsExpr = B(r["ParentFieldIsExpr"]), ChildFieldName = S(r["ChildFieldName"]), ChildFieldIsExpr = B(r["ChildFieldIsExpr"]),
                CompOp = S(r["CompOp"]), AndOr = S(r["AndOr"]), Neg = B(r["Neg"]), LeftP = S(r["LeftP"]), RightP = S(r["RightP"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryFieldDesigner"))
            ds.QueryFieldDesigner.Add(new Ice.Tablesets.QueryFieldDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), TableID = S(r["TableID"]),
                FieldName = S(r["FieldName"]), Seq = I(r["Seq"]), Alias = S(r["Alias"]), IsCalculated = B(r["IsCalculated"]), Formula = S(r["Formula"]), DataType = S(r["DataType"]),
                FieldFormat = S(r["FieldFormat"]), FieldLabel = S(r["FieldLabel"]), Description = S(r["Description"]), DBSchemaName = S(r["DBSchemaName"]), DBTableName = S(r["DBTableName"]),
                DBFieldName = S(r["DBFieldName"]), LikeDataFieldTableID = S(r["LikeDataFieldTableID"]), LikeDataFieldName = S(r["LikeDataFieldName"]), IsGroupBy = B(r["IsGroupBy"]),
                UseLike = B(r["UseLike"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryWhereItemDesigner"))
            ds.QueryWhereItemDesigner.Add(new Ice.Tablesets.QueryWhereItemDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), CriteriaID = G(r["CriteriaID"]),
                CriteriaType = I(r["CriteriaType"]), UseHaving = B(r["UseHaving"]), Seq = I(r["Seq"]), TableID = S(r["TableID"]), FieldName = S(r["FieldName"]), CompOp = S(r["CompOp"]),
                AndOr = S(r["AndOr"]), Neg = B(r["Neg"]), LeftP = S(r["LeftP"]), RightP = S(r["RightP"]), IsConst = B(r["IsConst"]), DataType = S(r["DataType"]), RValue = S(r["RValue"]),
                ToTableID = S(r["ToTableID"]), ToFieldName = S(r["ToFieldName"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryGroupByDesigner"))
            ds.QueryGroupByDesigner.Add(new Ice.Tablesets.QueryGroupByDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), GroupByID = G(r["GroupByID"]),
                Seq = I(r["Seq"]), Expression = S(r["Expression"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QuerySortByDesigner"))
            ds.QuerySortByDesigner.Add(new Ice.Tablesets.QuerySortByDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), TableID = S(r["TableID"]),
                FieldName = S(r["FieldName"]), Seq = I(r["Seq"]), IsAsc = B(r["IsAsc"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryValueSetItemsDesigner"))
            ds.QueryValueSetItemsDesigner.Add(new Ice.Tablesets.QueryValueSetItemsDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), ValueSetID = S(r["ValueSetID"]), ItemValue = S(r["ItemValue"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryParameterDesigner"))
            ds.QueryParameterDesigner.Add(new Ice.Tablesets.QueryParameterDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), ParameterID = S(r["ParameterID"]), ParameterType = S(r["ParameterType"]),
                ParameterLabel = S(r["ParameterLabel"]), SkipIfEmpty = B(r["SkipIfEmpty"]), BitFlag = I(r["BitFlag"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryCtrlDesigner"))
            ds.QueryCtrlDesigner.Add(new Ice.Tablesets.QueryCtrlDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), ControlID = S(r["ControlID"]), DataSource = S(r["DataSource"]),
                DataType = S(r["DataType"]), FieldFormat = S(r["FieldFormat"]), IsMandatory = B(r["IsMandatory"]), DefaultValue = S(r["DefaultValue"]), ControlType = S(r["ControlType"]),
                SourceType = I(r["SourceType"]), ListSource = S(r["ListSource"]), DisplayColumn = S(r["DisplayColumn"]), ValueColumn = S(r["ValueColumn"]), Seq = I(r["Seq"]), BitFlag = I(r["BitFlag"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryExecuteSettingDesigner"))
            ds.QueryExecuteSettingDesigner.Add(new Ice.Tablesets.QueryExecuteSettingDesignerRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SettingID = S(r["SettingID"]), SettingValue = S(r["SettingValue"]),
                BitFlag = I(r["BitFlag"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        return ds;
    }
    return (Templates, Tableset);
})();
