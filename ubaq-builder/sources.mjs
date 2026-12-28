// The UBAQ Builder (ubaq-builder/sources.mjs): what a UBAQ can be built from: an Epicor Function, or a JSON store. For a
// Function, describe() gives the query the host runs (unsaved) to read a Function's signature, read() turns its rows
// into a description, and invoke() is the C# call. The same query, as C# rows, is the run-time signature check; one
// model below feeds both, so they can't disagree. The query's ID and description are the naming profile's
// (markers.mjs): a built query keeps the ones it was built with.
import { UBAQ_BUILDER } from './markers.mjs';

// The signature query: Ecf.EfxLibrary l, EfxFunction f, EfxLibraryMapping m, EfxFunctionSignature s. l->m on LibraryID
// and @Company = m.Company, l->f on LibraryID, f->s on LibraryID and FunctionID; l.LibraryID = @Library and
// f.FunctionID = @Function. `Db` in directive code can't see these tables; an unsaved query can.
const SUB = '6a1f3c2e-0b7d-4e59-9a8c-1f2e3d4c5b6a';
const SIGNATURE_QUERY = {
  tables: [['l', 'EfxLibrary', 1], ['f', 'EfxFunction', 2], ['m', 'EfxLibraryMapping', 3], ['s', 'EfxFunctionSignature', 4]],
  relations: [
    ['b3c1a7d2-4e6f-4a81-9c0d-2e3f4a5b6c71', 'l', 'm', [['LibraryID', false, 'LibraryID'], ['@Company', true, 'Company']]],
    ['c4d2b8e3-5f70-4b92-8d1e-3f4a5b6c7d82', 'l', 'f', [['LibraryID', false, 'LibraryID']]],
    ['d5e3c9f4-6071-4ca3-9e2f-4a5b6c7d8e93', 'f', 's', [['LibraryID', false, 'LibraryID'], ['FunctionID', false, 'FunctionID']]],
  ],
  criteria: [['e6f4da05-7182-4db4-8f30-5b6c7d8e9fa4', 'l', 'LibraryID', '@Library'], ['f705eb16-8293-4ec5-9041-6c7d8e9fa0b5', 'f', 'FunctionID', '@Function']],
  // [table, field, type, alias]
  fields: [
    ['l', 'LibraryID', 'nvarchar', 'Library'], ['f', 'FunctionID', 'nvarchar', 'Function'],
    ['l', 'Published', 'bit', 'Published'], ['l', 'Disabled', 'bit', 'LibraryDisabled'],
    ['f', 'Private', 'bit', 'Private'], ['f', 'Disabled', 'bit', 'Disabled'], ['f', 'Kind', 'int', 'Kind'],
    ['f', 'RequireTransaction', 'bit', 'RequireTransaction'], ['f', 'Description', 'nvarchar', 'Description'], ['f', 'Notes', 'nvarchar', 'Notes'],
    ['s', 'Response', 'bit', 'Response'], ['s', 'ParameterID', 'int', 'ParameterID'], ['s', 'ArgumentName', 'nvarchar', 'Name'],
    ['s', 'Order', 'int', 'Order'], ['s', 'DataType', 'nvarchar', 'Type'], ['s', 'DataTypeInfo', 'nvarchar', 'TypeInfo'], ['s', 'Optional', 'bit', 'Optional'],
  ],
  parameters: ['Library', 'Function', 'Company'],
};
const TABLE_NAME = Object.fromEntries(SIGNATURE_QUERY.tables.map(([a, t]) => [a, t]));

/** The signature query's rows, by runtime table name (DynamicQuery, QuerySubQuery, …). `company` goes on every row;
 *  the query ID and description are `profile`'s. */
function signatureRows(company, profile = UBAQ_BUILDER) {
  const q = SIGNATURE_QUERY, base = { Company: company, QueryID: profile.signatureQuery };
  return {
    DynamicQuery: [{ ...base, Description: profile.signatureDescription, IsShared: false, XCompany: false, Updatable: false, ExtQuery: false, ExtDatasourceName: '', SystemFlag: false, AllCompanies: false, UseLiveDB: false }],
    QuerySubQuery: [{ ...base, SubQueryID: SUB, Name: 'Main', Type: 'TopLevel', Seq: 1, IsUnion: false, LeftP: '', RightP: '', SelectListClause: '', TopRowExpr: 0, TopInPercent: false, TopWithTies: false, OrderByOffSet: '', OrderByFetch: '' }],
    QueryTable: q.tables.map(([id, table, seq]) => ({ ...base, SubQueryID: SUB, TableID: id, Seq: seq, DBSchemaName: 'Ecf', DBTableName: table, TableType: 'DB', IsSummaryTable: false, IsVisibleInDesigner: true, Modifiers: '', SystemFlag: false })),
    QueryRelation: q.relations.map(([id, parent, child]) => ({ ...base, SubQueryID: SUB, RelationID: id, IsFK: false, ParentTableID: parent, ChildTableID: child, JoinType: 'LeftOuter', OuterJoin: false })),
    QueryRelationField: q.relations.flatMap(([id, , , pairs]) => pairs.map(([p, expr, c], i) => ({ ...base, SubQueryID: SUB, RelationID: id, Seq: i + 1,
      ParentFieldName: p, ParentFieldDataType: 'nvarchar', ParentFieldIsExpr: expr, ChildFieldName: c, ChildFieldDataType: 'nvarchar', ChildFieldIsExpr: false,
      AndOr: i ? 'And' : '', Neg: false, LeftP: '', RightP: '', CompOp: '=' }))),
    QueryWhereItem: q.criteria.map(([id, table, field, value], i) => ({ ...base, SubQueryID: SUB, TableID: table, CriteriaID: id, Seq: i + 1, FieldName: field, DataType: 'nvarchar',
      CompOp: '=', AndOr: i ? 'And' : '', Neg: false, LeftP: '', RightP: '', IsConst: true, CriteriaType: 0, ToTableID: '', ToFieldName: '', ToDataType: '', RValue: value, ExtSecurity: false })),
    QueryField: q.fields.map(([table, field, type, alias], i) => ({ ...base, SubQueryID: SUB, TableID: table, FieldName: field, Seq: i + 1, DBSchemaName: 'Ecf', DBTableName: TABLE_NAME[table],
      DBFieldName: field, DataType: type, External: false, IsCalculated: false, Formula: '', Aggregation: '', IsGroupBy: false, UseLike: false, Updatable: false, RaiseEvent: false, DropDown: false, Alias: alias })),
    QueryParameter: q.parameters.map(p => ({ ...base, ParameterID: p, ParameterType: 'nvarchar', ParameterLabel: p, SkipIfEmpty: false })),
    // A parameter needs its control row; without one Epicor writes bad SQL.
    QueryCtrl: q.parameters.map((p, i) => control(base, CONTROLS[i], p, i)),
  };
}
const GUID_FIELDS = new Set(['SubQueryID', 'RelationID', 'CriteriaID']); // ControlID is a string (CS0029)
const CONTROLS = ['0a7e6c5d-4b3a-4291-8f0e-1d2c3b4a5968', '1b8f7d6e-5c4b-43a2-9f1e-2e3d4c5b6a79', '2c907e7f-6d5c-44b3-8a2f-3f4e5d6c7b8a'];
const control = (base, id, p, i) => ({ ...base, ControlID: id, DataSource: p, DataType: 'nvarchar', FieldFormat: 'x(100)', IsMandatory: true, DefaultValue: '', ControlType: 'Standard', SourceType: 1, ListSource: '', DisplayColumn: '', ValueColumn: '', Seq: i + 1 });

/** A runtime tableset as BAQ Designer's tables (DynamicQuery -> DynamicQueryDesigner, QueryTable -> QueryTableDesigner). */
const toDesigner = rows => Object.fromEntries(Object.entries(rows).map(([k, v]) => [k === 'DynamicQuery' ? 'DynamicQueryDesigner' : k + 'Designer', v]));

const execParam = (id, value) => ({ ParameterID: id, ParameterValue: value, ValueType: 'nvarchar', IsEmpty: false });

/** A result column's value whatever prefix the engine gave it (Library, l_LibraryID, Calculated_X). */
const col = (row, alias, field) => {
  if (alias in row) return row[alias];
  const k = Object.keys(row).find(x => x.endsWith('_' + alias) || (field && x.endsWith('_' + field)));
  return k ? row[k] : undefined;
};
const bool = v => v === true || v === 1 || v === 'true' || v === 'True' || v === '1';

export const SOURCES = {
  function: {
    kind: 'function',
    /** The unsaved query that reads a Function's signature: BAQ Designer rows and the ExecutionParameter rows. */
    describe({ library, function: fn, company }) {
      return { rows: toDesigner(signatureRows(company || '')), parameters: [execParam('Library', library), execParam('Function', fn), execParam('Company', company || '')] };
    },
    /** The description from the query's Results rows. `found` is false when no row came back. */
    read(resultRows, { library, function: fn }) {
      const rows = resultRows || [];
      const first = rows[0];
      const d = { kind: 'function', library, function: fn, found: !!first, published: false, disabled: false, private: false, functionKind: 0, requireTransaction: false, description: '', notes: '', inputs: [], outputs: [] };
      if (!first) return d;
      d.library = String(col(first, 'Library', 'LibraryID') ?? library);
      d.function = String(col(first, 'Function', 'FunctionID') ?? fn);
      d.published = bool(col(first, 'Published'));
      d.disabled = bool(col(first, 'LibraryDisabled')) || bool(col(first, 'Disabled'));
      d.private = bool(col(first, 'Private'));
      d.functionKind = Number(col(first, 'Kind') ?? 0);
      d.requireTransaction = bool(col(first, 'RequireTransaction'));
      d.description = String(col(first, 'Description') ?? '');
      d.notes = String(col(first, 'Notes') ?? '');
      for (const r of rows) {
        if (col(r, 'ParameterID') == null) continue; // a Function with no parameters still has its outer-join row
        let typeInfo = null;
        const ti = col(r, 'TypeInfo', 'DataTypeInfo');
        if (ti) { try { typeInfo = JSON.parse(String(ti)); } catch { typeInfo = null; } }
        const p = { order: Number(col(r, 'Order')), name: String(col(r, 'Name', 'ArgumentName')), type: String(col(r, 'Type', 'DataType')), typeInfo, optional: bool(col(r, 'Optional')) };
        (bool(col(r, 'Response')) ? d.outputs : d.inputs).push(p);
      }
      d.inputs.sort((a, b) => a.order - b.order);
      d.outputs.sort((a, b) => a.order - b.order);
      return d;
    },
    /** For a typed tableset parameter: the business object whose tables the host reads ("Ice.UD01" from
     *  Ice.Contracts.BO.UD01), or null. */
    tablesetOf(parameter) {
      const a = parameter && parameter.typeInfo && parameter.typeInfo.assembly;
      const m = /^(Erp|Ice)\.Contracts\.BO\.(\w+)$/.exec(String(a || ''));
      if (m) return { boName: m[1] + '.' + m[2], typeName: parameter.type };
      const t = /^(Erp|Ice)\.Tablesets\.(\w+)Tableset$/.exec(String(parameter && parameter.type || ''));
      return t ? { boName: t[1] + '.' + t[2], typeName: parameter.type } : null;
    },
    /** The C# call: arguments are the locals generate() declared, in signature order. */
    invoke(description, args) {
      return `InvokeFunction(${csString(description.library)}, ${csString(description.function)}, new object[] { ${args.join(', ')} })`;
    },
  },
  // A JSON store: the BAQ is its own source. It describes itself from the recipe; there is no query
  // for the host to run and nothing to invoke.
  store: {
    kind: 'store',
    describe(recipe) {
      return { kind: 'store', found: true, queryId: recipe && recipe.identity ? recipe.identity.queryId : '', columns: ((recipe && recipe.columns) || []).map(c => ({ ...c })), inputs: [], outputs: [] };
    },
  },
};

/** The unsaved query that lists built queries: Ice.QueryHdr rows whose comment has a recipe block. */
export function builtQueriesQuery(company) {
  const base = { Company: company || '', QueryID: 'UbaqBuilderBuilt' }, sub = '0b8c7d6e-5f4a-4321-8a9b-0c1d2e3f4a5b';
  const fields = [['QueryID', 'nvarchar'], ['Description', 'nvarchar'], ['Comment', 'nvarchar'], ['Updatable', 'bit']];
  return {
    rows: toDesigner({
      DynamicQuery: [{ ...base, Description: 'UBAQ Builder built queries (not saved)', IsShared: false, XCompany: false, Updatable: false, ExtQuery: false, ExtDatasourceName: '', SystemFlag: false, AllCompanies: false, UseLiveDB: false }],
      QuerySubQuery: [{ ...base, SubQueryID: sub, Name: 'Main', Type: 'TopLevel', Seq: 1, IsUnion: false, LeftP: '', RightP: '', SelectListClause: '', TopRowExpr: 0, TopInPercent: false, TopWithTies: false, OrderByOffSet: '', OrderByFetch: '' }],
      QueryTable: [{ ...base, SubQueryID: sub, TableID: 'q', Seq: 1, DBSchemaName: 'Ice', DBTableName: 'QueryHdr', TableType: 'DB', IsSummaryTable: false, IsVisibleInDesigner: true, Modifiers: '', SystemFlag: false }],
      QueryWhereItem: [
        { ...base, SubQueryID: sub, TableID: 'q', CriteriaID: '1c2d3e4f-5a6b-4c7d-8e9f-0a1b2c3d4e5f', Seq: 1, FieldName: 'Company', DataType: 'nvarchar', CompOp: '=', AndOr: '', Neg: false, LeftP: '', RightP: '', IsConst: true, CriteriaType: 0, ToTableID: '', ToFieldName: '', ToDataType: '', RValue: '@Company', ExtSecurity: false },
        { ...base, SubQueryID: sub, TableID: 'q', CriteriaID: '2d3e4f5a-6b7c-4d8e-9f0a-1b2c3d4e5f60', Seq: 2, FieldName: 'Comment', DataType: 'nvarchar', CompOp: 'LIKE', AndOr: 'And', Neg: false, LeftP: '', RightP: '', IsConst: true, CriteriaType: 0, ToTableID: '', ToFieldName: '', ToDataType: '', RValue: "'%<recipe v=%'", ExtSecurity: false },
      ],
      QueryField: fields.map(([f, type], i) => ({ ...base, SubQueryID: sub, TableID: 'q', FieldName: f, Seq: i + 1, DBSchemaName: 'Ice', DBTableName: 'QueryHdr', DBFieldName: f, DataType: type,
        External: false, IsCalculated: false, Formula: '', Aggregation: '', IsGroupBy: false, UseLike: false, Updatable: false, RaiseEvent: false, DropDown: false, Alias: f })),
      QueryParameter: [{ ...base, ParameterID: 'Company', ParameterType: 'nvarchar', ParameterLabel: 'Company', SkipIfEmpty: false }],
      QueryCtrl: [control(base, CONTROLS[0], 'Company', 0)],
    }),
    parameters: [execParam('Company', company || '')],
  };
}
/** Reads builtQueriesQuery()'s rows. */
export const readBuiltQueries = rows => (rows || []).map(r => ({ queryId: String(col(r, 'QueryID') ?? ''), description: String(col(r, 'Description') ?? ''), comment: String(col(r, 'Comment') ?? '') }));

/** A C# string literal. */
export function csString(s) {
  return '"' + String(s ?? '').replace(/[\\"\u0000-\u001f\u2028\u2029]/g, c => ({ '\\': '\\\\', '"': '\\"', '\n': '\\n', '\r': '\\r', '\t': '\\t' })[c] || '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0')) + '"';
}

/** The run-time signature check's C#: builds the signature query as typed rows, runs it with
 *  DynamicQuerySvc.Execute, and fills `ubFound` with signature lines. No deserializer, no reflection. The query's ID
 *  and description are `profile`'s (the built query's naming), and so is the prefix of its locals. */
export function signatureCheckCs(description, indent, profile = UBAQ_BUILDER) {
  const rows = signatureRows('', profile), ub = profile.id;
  const val = (k, v) => k === 'Company' ? 'Session.CompanyID' : GUID_FIELDS.has(k) ? `System.Guid.Parse(${csString(v)})` : typeof v === 'boolean' ? String(v) : typeof v === 'number' ? String(v) : csString(v);
  const init = r => Object.entries(r).map(([k, v]) => `${k} = ${val(k, v)}`).join(', ');
  const out = [];
  out.push(`var ${ub}Found = new List<string>();`);
  out.push(`CallService<Ice.Contracts.DynamicQuerySvcContract>(${ub}Dq =>`);
  out.push('{');
  out.push(`    var ${ub}Query = new Ice.Tablesets.DynamicQueryTableset();`);
  for (const [table, list] of Object.entries(rows))
    for (const r of list) out.push(`    ${ub}Query.${table}.Add(new Ice.Tablesets.${table}Row { ${init(r)} });`);
  out.push(`    var ${ub}Exec = new Ice.Tablesets.QueryExecutionTableset();`);
  out.push(`    foreach (var ${ub}P in new[] { Tuple.Create("Library", ${csString(description.library)}), Tuple.Create("Function", ${csString(description.function)}), Tuple.Create("Company", Session.CompanyID) })`);
  out.push(`        ${ub}Exec.ExecutionParameter.Add(new Ice.Tablesets.ExecutionParameterRow { ParameterID = ${ub}P.Item1, ParameterValue = ${ub}P.Item2, ValueType = "nvarchar", IsEmpty = false });`);
  out.push(`    var ${ub}Data = ${ub}Dq.Execute(${ub}Query, ${ub}Exec);`);
  out.push(`    var ${ub}Rows = ${ub}Data == null ? null : ${ub}Data.Tables["Results"];`);
  out.push(`    if (${ub}Rows != null)`);
  out.push(`        foreach (System.Data.DataRow ${ub}R in ${ub}Rows.Rows)`);
  out.push('        {');
  out.push(`            if (${ub}R.IsNull("ParameterID")) continue;`);
  out.push(`            ${ub}Found.Add((System.Convert.ToBoolean(${ub}R["Response"]) ? "out|" : "in|") + System.Convert.ToString(${ub}R["Order"], ${ub}Invariant) + "|" + System.Convert.ToString(${ub}R["Name"])`);
  out.push(`                + "|" + System.Convert.ToString(${ub}R["Type"]) + "|" + (System.Convert.ToBoolean(${ub}R["Optional"]) ? "true" : "false"));`);
  out.push('        }');
  out.push('});');
  return out.map(l => indent + l).join('\n');
}
