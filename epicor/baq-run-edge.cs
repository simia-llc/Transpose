// BAQ run edge (epicor/baq-run-edge.cs): BAQ Designer's tables (JSON, as Convert's to: "baq-designer" writes them) as
// DynamicQuery's own tableset, which DynamicQuery.Execute runs without saving. The rows are the designer's, field for field
// (DynamicQuery's rows have the same names; its header has no Comment, IsProtected or BPMUpdateOnly, its where items no UseHaving). Epicor only
// (reference ICE:BO:DynamicQuery); needs tpDesignerJson. Exposes tpRunEdge(tables) -> Ice.Tablesets.DynamicQueryTableset.
var tpRunEdge = new Func<Func<JObject, Ice.Tablesets.DynamicQueryTableset>>(() => {
    var (S, I, D, B, G, Rows, Mod) = tpDesignerJson;
    Ice.Tablesets.DynamicQueryTableset Query(JObject t) {
        var ds = new Ice.Tablesets.DynamicQueryTableset();
        foreach (var r in Rows(t, "DynamicQueryDesigner"))
            ds.DynamicQuery.Add(new Ice.Tablesets.DynamicQueryRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), AuthorID = S(r["AuthorID"]), Description = S(r["Description"]),
                DisplayPhrase = S(r["DisplayPhrase"]), IsShared = B(r["IsShared"]), Version = S(r["Version"]), CGCCode = S(r["CGCCode"]), XCompany = B(r["XCompany"]), GlbCompany = S(r["GlbCompany"]),
                Updatable = B(r["Updatable"]), ExtQuery = B(r["ExtQuery"]), ExtDatasourceName = S(r["ExtDatasourceName"]), SystemFlag = B(r["SystemFlag"]), Extension = S(r["Extension"]),
                SecCode = S(r["SecCode"]), UseLiveDB = B(r["UseLiveDB"]),
                AllCompanies = B(r["AllCompanies"]), BitFlag = I(r["BitFlag"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QuerySubQueryDesigner"))
            ds.QuerySubQuery.Add(new Ice.Tablesets.QuerySubQueryRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), Name = S(r["Name"]),
                Type = S(r["Type"]), Seq = I(r["Seq"]), IsUnion = B(r["IsUnion"]), LeftP = S(r["LeftP"]), RightP = S(r["RightP"]), SelectListClause = S(r["SelectListClause"]),
                TopRowExpr = D(r["TopRowExpr"]), TopInPercent = B(r["TopInPercent"]), TopWithTies = B(r["TopWithTies"]), OrderByOffSet = S(r["OrderByOffSet"]), OrderByFetch = S(r["OrderByFetch"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryTableDesigner"))
            ds.QueryTable.Add(new Ice.Tablesets.QueryTableRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), TableID = S(r["TableID"]),
                Seq = I(r["Seq"]), DBSchemaName = S(r["DBSchemaName"]), DBTableName = S(r["DBTableName"]), TableType = S(r["TableType"]), IsVisibleInDesigner = B(r["IsVisibleInDesigner"]),
                Options = S(r["Options"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryRelationDesigner"))
            ds.QueryRelation.Add(new Ice.Tablesets.QueryRelationRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), RelationID = G(r["RelationID"]),
                ParentTableID = S(r["ParentTableID"]), ChildTableID = S(r["ChildTableID"]), JoinType = S(r["JoinType"]), OuterJoin = B(r["OuterJoin"]), IsFK = B(r["IsFK"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryRelationFieldDesigner"))
            ds.QueryRelationField.Add(new Ice.Tablesets.QueryRelationFieldRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), RelationID = G(r["RelationID"]),
                Seq = I(r["Seq"]), ParentFieldName = S(r["ParentFieldName"]), ParentFieldIsExpr = B(r["ParentFieldIsExpr"]), ChildFieldName = S(r["ChildFieldName"]), ChildFieldIsExpr = B(r["ChildFieldIsExpr"]),
                CompOp = S(r["CompOp"]), AndOr = S(r["AndOr"]), Neg = B(r["Neg"]), LeftP = S(r["LeftP"]), RightP = S(r["RightP"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryFieldDesigner"))
            ds.QueryField.Add(new Ice.Tablesets.QueryFieldRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), TableID = S(r["TableID"]),
                FieldName = S(r["FieldName"]), Seq = I(r["Seq"]), Alias = S(r["Alias"]), IsCalculated = B(r["IsCalculated"]), Formula = S(r["Formula"]), DataType = S(r["DataType"]),
                FieldFormat = S(r["FieldFormat"]), FieldLabel = S(r["FieldLabel"]), Description = S(r["Description"]), DBSchemaName = S(r["DBSchemaName"]), DBTableName = S(r["DBTableName"]),
                DBFieldName = S(r["DBFieldName"]), LikeDataFieldTableID = S(r["LikeDataFieldTableID"]), LikeDataFieldName = S(r["LikeDataFieldName"]), IsGroupBy = B(r["IsGroupBy"]),
                UseLike = B(r["UseLike"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryWhereItemDesigner"))
            ds.QueryWhereItem.Add(new Ice.Tablesets.QueryWhereItemRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), CriteriaID = G(r["CriteriaID"]),
                CriteriaType = I(r["CriteriaType"]), Seq = I(r["Seq"]), TableID = S(r["TableID"]), FieldName = S(r["FieldName"]), CompOp = S(r["CompOp"]),
                AndOr = S(r["AndOr"]), Neg = B(r["Neg"]), LeftP = S(r["LeftP"]), RightP = S(r["RightP"]), IsConst = B(r["IsConst"]), DataType = S(r["DataType"]), RValue = S(r["RValue"]),
                ToTableID = S(r["ToTableID"]), ToFieldName = S(r["ToFieldName"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryGroupByDesigner"))
            ds.QueryGroupBy.Add(new Ice.Tablesets.QueryGroupByRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), GroupByID = G(r["GroupByID"]),
                Seq = I(r["Seq"]), Expression = S(r["Expression"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QuerySortByDesigner"))
            ds.QuerySortBy.Add(new Ice.Tablesets.QuerySortByRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SubQueryID = G(r["SubQueryID"]), TableID = S(r["TableID"]),
                FieldName = S(r["FieldName"]), Seq = I(r["Seq"]), IsAsc = B(r["IsAsc"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryValueSetItemsDesigner"))
            ds.QueryValueSetItems.Add(new Ice.Tablesets.QueryValueSetItemsRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), ValueSetID = S(r["ValueSetID"]), ItemValue = S(r["ItemValue"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryParameterDesigner"))
            ds.QueryParameter.Add(new Ice.Tablesets.QueryParameterRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), ParameterID = S(r["ParameterID"]), ParameterType = S(r["ParameterType"]),
                ParameterLabel = S(r["ParameterLabel"]), SkipIfEmpty = B(r["SkipIfEmpty"]), BitFlag = I(r["BitFlag"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryCtrlDesigner"))
            ds.QueryCtrl.Add(new Ice.Tablesets.QueryCtrlRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), ControlID = S(r["ControlID"]), DataSource = S(r["DataSource"]),
                DataType = S(r["DataType"]), FieldFormat = S(r["FieldFormat"]), IsMandatory = B(r["IsMandatory"]), DefaultValue = S(r["DefaultValue"]), ControlType = S(r["ControlType"]),
                SourceType = I(r["SourceType"]), ListSource = S(r["ListSource"]), DisplayColumn = S(r["DisplayColumn"]), ValueColumn = S(r["ValueColumn"]), Seq = I(r["Seq"]), BitFlag = I(r["BitFlag"]),
                SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        foreach (var r in Rows(t, "QueryExecuteSettingDesigner"))
            ds.QueryExecuteSetting.Add(new Ice.Tablesets.QueryExecuteSettingRow { Company = S(r["Company"]), QueryID = S(r["QueryID"]), SettingID = S(r["SettingID"]), SettingValue = S(r["SettingValue"]),
                BitFlag = I(r["BitFlag"]), SysRowID = G(r["SysRowID"]), RowMod = Mod(r) });
        return ds;
    }
    return Query;
})();
