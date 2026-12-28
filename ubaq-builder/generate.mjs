// The UBAQ Builder (ubaq-builder/generate.mjs): a recipe and a description become BAQ Designer's tables
// and the GetList directive (5.5): its workflow JSON body and the same C# as text. The same inputs give byte-identical
// output; `newId` is the only source of GUIDs.
// Names come from the recipe's naming profile (markers.mjs): the directive names and group, the "Built by" lines, the
// store's document name and key, and the C# identifiers. Every local and helper the generated C# declares starts with
// the profile's `id` (`ub` now; the legacy profile's for a query in the older marker format), written here as `${ub}…`: the
// templates are the same for both profiles, so a legacy query regenerates byte for byte as it was built, and nothing
// rewrites the code afterwards. Text that comes from the user (names, labels, values) is never touched.
import { derive, typeOf, baqCs } from './derive.mjs';
import { SOURCES, csString, signatureCheckCs } from './sources.mjs';
import { signatureLines, writeBlock } from './stamp.mjs';
import { RECIPE_VERSION, stampStore } from './recipe.mjs';
import { toStored, DATE_FORMAT, STORE_VERSION, dateBound, listValues, NUMBER_TYPES, DATE_TYPES } from './store.mjs';
import { profileOf, directiveName } from './markers.mjs';

const MESSAGE_LIMIT = 2048; // the outcome message is cut here
const SESSION = { CurrentCompany: 'Session.CompanyID', CurrentUserID: 'Session.UserID', CurrentPlant: 'Session.PlantID' };
// Text written into a // comment stays on that line: a line break in a label or value would end the comment and make
// the rest code. C# ends a line at CR, LF, NEL, U+2028 and U+2029.
const oneLine = s => String(s ?? '').replace(/[\r\n\u0085\u2028\u2029]+/g, ' ');

const row = (template, values) => { const r = { ...(template || {}), ...values }; delete r.RowMod; return r; };
const clean = r => { for (const k of Object.keys(r)) if (r[k] === null) r[k] = ''; return r; };

/** BAQ Designer's tables for one UBAQ: a calculated-only shell, parameters with their
 *  controls, and Advanced BPM update settings. */
function designer(u, recipe, comment, templates, newId) {
  const t = templates || {}, q = { QueryID: u.identity.queryId }, store = u.mode === 'store';
  const sub = newId();
  // A store column with a list gets a dropdown editor: a control row (SourceType 0, DataSource = the
  // column) and its values, in the shapes BAQ Designer writes.
  const listed = store ? u.columns.filter(c => c.list) : [];
  const controls = listed.map((c, i) => {
    const l = c.list, id = newId();
    const type = l.source === 'values' ? 'DropDown' : l.source === 'userCodes' ? 'DropDownUserCodes' : 'DropDownBAQ';
    const values = l.source === 'values' ? listValues(c).map(x => [String(x.value), x.label])
      : l.source === 'userCodes' ? [['UserCodeTypeID', l.codeType]] : [['BAQID', l.queryId], ['BAQDisplayColumn', l.displayColumn || l.valueColumn], ['BAQValueColumn', l.valueColumn]];
    return {
      control: clean(row(t.control, { ...q, ControlID: id, DataSource: c.name, DataType: c.type, FieldFormat: c.format, IsMandatory: !!c.required, DefaultValue: c.default || '',
        ControlType: type, SourceType: 0, ListSource: l.source === 'baq' ? l.queryId : l.source === 'userCodes' ? l.codeType : '', DisplayColumn: l.source === 'baq' ? (l.displayColumn || l.valueColumn) : '',
        ValueColumn: l.source === 'baq' ? l.valueColumn : '', Seq: u.parameters.length + i + 1 })),
      values: values.map(([ID, Val], k) => clean(row(t.controlValue, { ...q, ControlID: id, ID, Val, Seq: k + 1 }))),
    };
  });
  return {
    DynamicQueryDesigner: [row(t.header, { ...q, Description: u.identity.description || '', SecCode: u.identity.securityCode || '', IsShared: u.identity.shared !== false,
      Updatable: true, UseLiveDB: true, ExtQuery: false, Extension: '', Comment: comment })],
    QuerySubQueryDesigner: [clean(row(t.subquery, { ...q, SubQueryID: sub, Name: 'SubQuery1', Type: 'TopLevel', Seq: 1, IsUnion: false, LeftP: '', RightP: '', SelectListClause: 'All',
      TopRowExpr: 0, TopInPercent: false, TopWithTies: false, OrderByOffSet: '', OrderByFetch: '' }))],
    QueryTableDesigner: [clean(row(t.table, { ...q, SubQueryID: sub, TableID: 'Calculated', Seq: -1, DBSchemaName: '', DBTableName: '', TableType: 'TT', IsSummaryTable: false,
      IsVisibleInDesigner: false, Modifiers: '', SystemFlag: false, PivotFunction: '', PivotDataType: '', PivotFieldFormat: '' }))],
    QueryFieldDesigner: u.columns.map((c, i) => clean(row(t.field, { ...q, SubQueryID: sub, TableID: 'Calculated', FieldName: c.name, Seq: i + 1, DBSchemaName: '', DBTableName: '', DBFieldName: '',
      DataType: c.type, Description: '', IsCalculated: true, Formula: 'null', FieldFormat: c.format, FieldLabel: c.label, Alias: c.name, Updatable: store ? c.updatable : false, UseLike: false, DefaultValue: '' }))),
    QueryParameterDesigner: u.parameters.map(p => clean(row(t.parameter, { ...q, ParameterID: p.id, ParameterType: p.type, ParameterLabel: p.label, SkipIfEmpty: false }))),
    QueryCtrlDesigner: u.parameters.map((p, i) => clean(row(t.control, { ...q, ControlID: newId(), DataSource: p.id, DataType: p.type, FieldFormat: p.format, IsMandatory: p.mandatory,
      DefaultValue: p.default, ControlType: 'Standard', SourceType: 1, ListSource: '', DisplayColumn: '', ValueColumn: '', Seq: i + 1 }))).concat(controls.map(x => x.control)),
    ...(store ? { QueryCtrlValuesDesigner: controls.flatMap(x => x.values),
      // A store's custom actions: the consumer lists these; the RunCustomAction directive runs them.
      QueryCustomActionDesigner: (recipe.actions || []).map(a => clean(row(t.customAction, { ...q, ActionID: a.id, ActionLabel: a.label || a.id }))) } : {}),
    // A store takes edits: updatable columns, new rows when the rules allow them, one Update per batch.
    QueryUpdateSettingsDesigner: [clean(row(t.updateSettings, { ...q, AllowAddNew: store ? !!(recipe.rules && recipe.rules.allowNew) : false, AddNewLabel: '', SupportMDR: store,
      UpdatableType: 'A', UpdatableBO: '', BOSystemCode: '', UpdateMethod: '' }))],
  };
}

/** A C# literal of a fixed input's text, typed by the signature (validate() has checked it). `ub` is the identifier
 *  prefix of the recipe's profile (markers.mjs), as in every helper below that writes C#. */
function literal(value, netType, ub) {
  const ty = typeOf(netType), v = String(value ?? '');
  if (v === '') return ty.cs === 'string' && !ty.nullable ? '""' : `(${ty.cs}${ty.nullable ? '?' : ''})null`;
  switch (ty.cs) {
    case 'string': return csString(v);
    case 'int': return v; case 'short': return `(short)${v}`; case 'long': return `${v}L`;
    case 'decimal': return `${v}m`; case 'double': return `${v}d`; case 'float': return `${v}f`;
    case 'bool': return /^(true|1)$/i.test(v) ? 'true' : 'false';
    default: return ty.parse(csString(v), ub);
  }
}

/** The C# that writes output `o` (a local of the signature's type, boxed) to a column of BAQ type `type`. */
function columnValue(o, ty, type, ub) {
  if (type === 'nvarchar' && ty.cs !== 'string') return ty.cs === 'byte[]' ? `System.Convert.ToBase64String((byte[])${o})` : `${ub}ValueText(${o})`;
  if (ty.cs === 'short' || ty.cs === 'float') return `(${baqCs(type)})(${ty.cs})${o}`;
  if (ty.cs === 'double') return `(decimal)(double)${o}`;
  return `(${ty.cs})${o}`;
}

/** The GetList code. */
export function getListCode(recipe, description, u) {
  const lib = description.library, fn = description.function, who = `${lib}/${fn}`;
  const inputs = new Map((recipe.inputs || []).map(x => [x.name, x]));
  const outputs = new Map((recipe.outputs || []).map(x => [x.name, x]));
  const extras = (recipe.extras && recipe.extras.executionInfo) || [];
  const outs = description.outputs;
  const usesValueText = u.mode === 'nameValue' || u.columns.some(c => c.type === 'nvarchar' && outs.some(p => p.name === c.from && typeOf(p.type).cs !== 'string' && typeOf(p.type).kind === 'scalar'));
  const usesJson = extras.includes('outputsJson') || (recipe.outputs || []).some(x => x.as === 'json');
  const L = [], I = '    ', P = profileOf(recipe), ub = P.id;
  const put = (depth, s) => L.push(s === '' ? '' : I.repeat(depth) + s);

  put(0, `// Built by ${P.builtBy} ${RECIPE_VERSION} from ${oneLine(who)}. Regenerate it in the builder; don't edit it by hand.`);
  put(0, '// Parameters come in through executionParams; the outputs become the Results columns.');
  put(0, `var ${ub}Watch = System.Diagnostics.Stopwatch.StartNew();`);
  put(0, `var ${ub}Invariant = System.Globalization.CultureInfo.InvariantCulture;`);
  put(0, `Func<string, string> ${ub}Text = name =>`);
  put(0, '{');
  put(1, 'var p = executionParams.ExecutionParameter.FirstOrDefault(x => x.ParameterID == name);');
  put(1, 'return p == null || p.IsEmpty ? "" : (p.ParameterValue ?? "");');
  put(0, '};');
  put(0, `Action<string, string> ${ub}Info = (name, value) =>`);
  put(0, '{');
  put(1, 'var e = new ExecutionInfoUbaqRow(); e.Name = name; e.Value = value; e.SysRowID = Guid.NewGuid();');
  put(1, 'result.ExecutionInfo.Add(e);');
  put(0, '};');
  if (usesValueText || usesJson) {
    put(0, '// Values as text: invariant culture, dates round-trip, bytes as base64.');
    put(0, `Func<object, string> ${ub}ValueText = v => v == null || v is DBNull ? "" : v is DateTime ? ((DateTime)v).ToString("o", ${ub}Invariant)`);
    put(1, `: v is byte[] ? System.Convert.ToBase64String((byte[])v) : System.Convert.ToString(v, ${ub}Invariant);`);
  }
  if (usesJson) {
    put(0, '// JSON written by hand: scalars, arrays, DataSets and DataTables; anything else as its text.');
    put(0, `Func<string, string> ${ub}Quote = s =>`);
    put(0, '{');
    put(1, 'var b = new System.Text.StringBuilder("\\"");');
    put(1, 'foreach (var c in s) { if (c == \'"\' || c == \'\\\\\') b.Append(\'\\\\\').Append(c); else if (c < \' \') b.Append("\\\\u").Append(((int)c).ToString("x4")); else b.Append(c); }');
    put(1, 'return b.Append(\'"\').ToString();');
    put(0, '};');
    put(0, `Func<object, string> ${ub}Json = null;`);
    put(0, `Func<System.Data.DataTable, string> ${ub}JsonTable = table =>`);
    put(0, '{');
    put(1, 'var rows = new List<string>();');
    put(1, 'foreach (System.Data.DataRow r in table.Rows)');
    put(2, `rows.Add("{" + string.Join(",", table.Columns.Cast<System.Data.DataColumn>().Select(c => ${ub}Quote(c.ColumnName) + ":" + ${ub}Json(r[c]))) + "}");`);
    put(1, 'return "[" + string.Join(",", rows) + "]";');
    put(0, '};');
    put(0, `${ub}Json = v => v == null || v is DBNull ? "null" : v is bool ? ((bool)v ? "true" : "false")`);
    put(1, `: v is int || v is long || v is short || v is byte || v is decimal || v is double || v is float ? System.Convert.ToString(v, ${ub}Invariant)`);
    put(1, `: v is System.Data.DataSet ? "{" + string.Join(",", ((System.Data.DataSet)v).Tables.Cast<System.Data.DataTable>().Select(t => ${ub}Quote(t.TableName) + ":" + ${ub}JsonTable(t))) + "}"`);
    put(1, `: v is System.Data.DataTable ? ${ub}JsonTable((System.Data.DataTable)v)`);
    put(1, `: v is object[] ? "[" + string.Join(",", ((object[])v).Select(x => ${ub}Json(x))) + "]"`);
    put(1, `: ${ub}Quote(${ub}ValueText(v));`);
  }
  put(0, 'result.Results.Clear();');
  put(0, `var ${ub}Stage = "InvalidRequest";`);
  put(0, 'try');
  put(0, '{');
  // Inputs.
  const args = [];
  if (description.inputs.length) put(1, '// Inputs, typed by the signature.');
  for (const p of description.inputs) {
    const x = inputs.get(p.name), ty = typeOf(p.type), a = `${ub}Arg${p.order}`;
    args.push(a);
    const declared = `${ty.cs}${ty.nullable ? '?' : ''}`;
    if (x.as === 'constant') { put(1, `var ${a} = ${SESSION[x.constant]}; // ${oneLine(p.name)}`); continue; }
    if (x.as === 'fixed') { put(1, `${declared} ${a} = ${literal(x.value, p.type, ub)}; // ${oneLine(p.name)}, fixed`); continue; }
    const text = `${ub}Text${p.order}`, label = x.label || x.parameter;
    put(1, `var ${text} = ${ub}Text(${csString(x.parameter)}); // ${oneLine(p.name)} (${oneLine(p.type)})`);
    if (x.required) put(1, `if (${text} == "") throw new Ice.BLException(${csString(label + ' is required.')});`);
    if (ty.cs === 'string') put(1, `var ${a} = ${text} == "" ? ${x.required ? '""' : 'null'} : ${text};`);
    else put(1, `${declared} ${a} = ${text} == "" ? ${ty.nullable ? `(${declared})null` : `default(${ty.cs})`} : ${ty.parse(text, ub)};`);
  }
  if ((recipe.drift && recipe.drift.runtime) === 'signature') {
    put(1, '');
    put(1, '// Drift: the signature this query was built from, against the live one. Db can\'t see the Ecf tables;');
    put(1, '// an unsaved query can.');
    put(1, `var ${ub}Expected = new[] { ${signatureLines(description).map(csString).join(', ')} };`);
    L.push(signatureCheckCs(description, I, P));
    put(1, `if (!${ub}Expected.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(${ub}Found.OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal))`);
    put(2, `throw new Ice.BLException(${csString(`${who}'s signature changed since this query was built. Expected: `)} + string.Join("; ", ${ub}Expected)`);
    put(3, `+ ". Found: " + string.Join("; ", ${ub}Found) + ". Regenerate it in the builder.");`);
  }
  put(1, '');
  put(1, '// The one call. Epicor access rules apply.');
  put(1, `${ub}Stage = "TargetFailed";`);
  put(1, `var ${ub}Outputs = ${SOURCES.function.invoke(description, args)} ?? new object[0];`);
  // Drift by types.
  const expected = outs.map(p => `${p.name} ${p.type}`).join(', ');
  const checks = outs.map((p, i) => { const ty = typeOf(p.type); return ty.kind === 'object' ? null : `!(${ub}Outputs[${i}] == null || ${ub}Outputs[${i}] is ${ty.cs})`; }).filter(Boolean);
  put(1, '');
  put(1, `// Drift: built against ${outs.length} output${outs.length === 1 ? '' : 's'}${outs.length ? ` (${oneLine(expected)})` : ''}.`);
  put(1, `if (${ub}Outputs.Length != ${outs.length}${checks.map(c => ' || ' + c).join('')})`);
  put(2, `throw new Ice.BLException(${csString(`${who} no longer matches the signature this query was built from (expected ${outs.length} output${outs.length === 1 ? '' : 's'}${outs.length ? ': ' + expected : ''}). Regenerate it in the builder.`)});`);

  // Columns that repeat on every row: scalar outputs and json outputs.
  const repeated = [];
  for (const [i, p] of outs.entries()) {
    const x = outputs.get(p.name), ty = typeOf(p.type);
    if (x.as === 'columns') { const c = x.columns[0]; repeated.push(`if (${ub}Outputs[${i}] != null) ${ub}Row.${c.name} = ${columnValue(`${ub}Outputs[${i}]`, ty, c.type, ub)};`); }
    if (x.as === 'json') repeated.push(`${ub}Row.${x.column || u.columns.find(c => c.from === p.name).name} = ${ub}Json(${ub}Outputs[${i}]);`);
  }
  const finish = depth => { put(depth, `${ub}Row.RowIdent = ${ub}Index.ToString(${ub}Invariant); ${ub}Row.SysRowID = Guid.NewGuid();`); put(depth, `result.Results.Add(${ub}Row);`); };
  put(1, '');
  if (u.mode === 'rows') {
    const i = outs.findIndex(p => p.name === u.rowsFrom), p = outs[i], x = outputs.get(p.name);
    put(1, `// ${oneLine(p.name)}'s ${oneLine(x.table)} rows, one result row each${repeated.length ? '; the scalar outputs repeat on every row' : ''}.`);
    put(1, `var ${ub}Index = 0;`);
    put(1, `var ${ub}Table = ${ub}Outputs[${i}] == null ? null : ((${typeOf(p.type).cs})${ub}Outputs[${i}]).${x.table};`);
    put(1, `if (${ub}Table != null)`);
    put(2, `foreach (var ${ub}Source in ${ub}Table)`);
    put(2, '{');
    put(3, `var ${ub}Row = new ResultsUbaqRow();`);
    for (const c of x.columns) put(3, `${ub}Row.${c.name} = ${ub}Source.${c.from};`);
    for (const r of repeated) put(3, r);
    put(3, `${ub}Index++;`);
    finish(3);
    put(2, '}');
  } else if (u.mode === 'nameValue') {
    put(1, `// Name/value rows: one per scalar, one per cell of a table${repeated.length ? '; the columns outputs repeat on every row' : ''}.`);
    put(1, `var ${ub}Index = 0;`);
    put(1, `Action<string, string, string, string, int, string> ${ub}Pair = (output, type, value, table, rowNumber, column) =>`);
    put(1, '{');
    put(2, `var ${ub}Row = new ResultsUbaqRow();`);
    put(2, `${ub}Index++;`);
    put(2, `${ub}Row.Seq = ${ub}Index; ${ub}Row.OutputName = output; ${ub}Row.ValueType = type; ${ub}Row.Value = value;`);
    put(2, `${ub}Row.TableName = table; ${ub}Row.RowNumber = rowNumber; ${ub}Row.ColumnName = column;`);
    for (const r of repeated) put(2, r);
    finish(2);
    put(1, '};');
    for (const [i, p] of outs.entries()) {
      const x = outputs.get(p.name), ty = typeOf(p.type);
      if (x.as !== 'nameValue') continue;
      const name = csString(p.name);
      if (ty.kind === 'dataset' || ty.kind === 'datatable') {
        const tables = ty.kind === 'dataset' ? `((System.Data.DataSet)${ub}Outputs[${i}]).Tables.Cast<System.Data.DataTable>()` : `new[] { (System.Data.DataTable)${ub}Outputs[${i}] }`;
        put(1, `if (${ub}Outputs[${i}] != null)`);
        put(2, `foreach (var ${ub}T in ${tables})`);
        put(2, '{');
        put(3, `var ${ub}R = 0;`);
        put(3, `foreach (System.Data.DataRow ${ub}Dr in ${ub}T.Rows)`);
        put(3, '{');
        put(4, `${ub}R++;`);
        put(4, `foreach (System.Data.DataColumn ${ub}C in ${ub}T.Columns) ${ub}Pair(${name}, "", ${ub}ValueText(${ub}Dr[${ub}C]), ${ub}T.TableName, ${ub}R, ${ub}C.ColumnName);`);
        put(3, '}');
        put(2, '}');
      } else put(1, `${ub}Pair(${name}, ${csString(p.type)}, ${ub}ValueText(${ub}Outputs[${i}]), "", 0, "");`);
    }
  } else {
    put(1, '// Outputs as columns: one row.');
    put(1, `var ${ub}Index = 1;`);
    put(1, `var ${ub}Row = new ResultsUbaqRow();`);
    for (const r of repeated) put(1, r);
    finish(1);
  }
  put(1, '');
  if (extras.includes('status')) put(1, `${ub}Info("Status", "Succeeded"); ${ub}Info("ErrorCode", ""); ${ub}Info("Message", "");`);
  if (extras.includes('outputsJson')) put(1, `${ub}Info("Outputs", ${ub}Json(${ub}Outputs));`);
  put(0, '}');
  put(0, 'catch (Exception error)');
  put(0, '{');
  put(1, 'var message = error.Message ?? "";');
  put(1, `if (message.Length > ${MESSAGE_LIMIT}) message = message.Substring(0, ${MESSAGE_LIMIT});`);
  put(1, `throw new Ice.BLException(${csString(who + ' failed (')} + ${ub}Stage + "): " + message);`);
  put(0, '}');
  if (extras.includes('elapsed')) {
    put(0, 'finally');
    put(0, '{');
    put(1, `${ub}Info("Elapsed", ${ub}Watch.ElapsedMilliseconds.ToString(${ub}Invariant));`);
    put(0, '}');
  }
  return L.join('\n') + '\n';
}

// ---- the JSON store -----------------------------------------------------------------------------

const J = 'Newtonsoft.Json.Linq.';
const DATE_CS = csString(DATE_FORMAT);
/** C# that reads stored token `t` as the column's type (the value rules of store.mjs, mirrored). */
const STORE_READ = {
  nvarchar: t => `(string)${t}`, int: t => `(int)${t}`, bigint: t => `(long)${t}`, decimal: t => `(decimal)${t}`, bit: t => `(bool)${t}`,
  date: (t, ub) => `System.DateTime.ParseExact((string)${t}, ${DATE_CS}, ${ub}Invariant)`, datetime: (t, ub) => `System.DateTime.ParseExact((string)${t}, ${DATE_CS}, ${ub}Invariant)`,
  uniqueidentifier: t => `System.Guid.Parse((string)${t})`,
};
/** The writer helper per type: a row's value (object, maybe null or DBNull) to the stored token. */
const STORE_WRITE = {
  nvarchar: ub => [`${ub}WriteText`, `new ${J}JValue(System.Convert.ToString(v, ${ub}Invariant))`],
  int: ub => [`${ub}WriteInteger`, `new ${J}JValue(System.Convert.ToInt64(v, ${ub}Invariant))`],
  bigint: ub => [`${ub}WriteInteger`, `new ${J}JValue(System.Convert.ToInt64(v, ${ub}Invariant))`],
  // Through "G29" text: no trailing zeros, so 12.50 and 12.5 are one value (and one key), and 0 stays 0.
  decimal: ub => [`${ub}WriteDecimal`, `new ${J}JValue(decimal.Parse(System.Convert.ToDecimal(v, ${ub}Invariant).ToString("G29", ${ub}Invariant), System.Globalization.NumberStyles.Float, ${ub}Invariant))`],
  bit: ub => [`${ub}WriteBit`, `new ${J}JValue(System.Convert.ToBoolean(v, ${ub}Invariant))`],
  date: ub => [`${ub}WriteDate`, `new ${J}JValue(System.Convert.ToDateTime(v, ${ub}Invariant).Date.ToString(${DATE_CS}, ${ub}Invariant))`],
  datetime: ub => [`${ub}WriteDateTime`, `new ${J}JValue(System.Convert.ToDateTime(v, ${ub}Invariant).ToString(${DATE_CS}, ${ub}Invariant))`],
  uniqueidentifier: ub => [`${ub}WriteGuid`, `new ${J}JValue((v is Guid ? (Guid)v : System.Guid.Parse(System.Convert.ToString(v, ${ub}Invariant))).ToString())`],
};
/** [helper name, body] of a type's writer. */
const storeWrite = (type, ub) => (STORE_WRITE[type] || STORE_WRITE.nvarchar)(ub);
const writer = (type, ub) => storeWrite(type, ub)[0];

/** A column default as a C# value of the column's type (validate() has checked it). */
function defaultCs(type, text, ub) {
  const v = toStored(type, text).value;
  switch (type) {
    case 'nvarchar': return csString(v);
    case 'int': return String(v); case 'bigint': return `${v}L`; case 'decimal': return `${v}m`;
    case 'bit': return v ? 'true' : 'false';
    case 'date': case 'datetime': return `System.DateTime.ParseExact(${csString(v)}, ${DATE_CS}, ${ub}Invariant)`;
    case 'uniqueidentifier': return `System.Guid.Parse(${csString(v)})`;
    default: return csString(v);
  }
}
/** A column default as a stored token. */
function defaultToken(type, text) {
  const v = toStored(type, text).value;
  if (v === null) return `${J}JValue.CreateNull()`;
  if (typeof v === 'string') return `new ${J}JValue(${csString(v)})`;
  if (typeof v === 'boolean') return `new ${J}JValue(${v})`;
  return `new ${J}JValue(${type === 'decimal' ? `${v}m` : `${v}L`})`;
}

/** Renamed columns: a value saved under one of a column's old names is read (and, on the next save,
 *  stored) under the new name. Nothing for a store without renames. */
function renameLines(columns, ub) {
  const moved = columns.filter(c => (c.was || []).length);
  if (!moved.length) return [];
  const out = ['// Renamed columns: a value saved under an old name is read, and saved, under the new one.',
    `foreach (var ${ub}Old in ${ub}Rows.OfType<${J}JObject>())`, '{'];
  for (const c of moved) for (const w of c.was)
    out.push(`    if (${ub}Old[${csString(c.name)}] == null && ${ub}Old[${csString(w)}] != null) { ${ub}Old[${csString(c.name)}] = ${ub}Old[${csString(w)}]; ${ub}Old.Remove(${csString(w)}); }`);
  out.push('}');
  return out;
}

/** ubNull, ubEmpty and the writer of each column type in `columns`: a value (object) as the document stores it. */
function writerLines(columns, ub) {
  const writers = [...new Set(columns.map(c => c.type))].map(t => storeWrite(t, ub)).filter((w, i, a) => a.findIndex(x => x[0] === w[0]) === i);
  return [`Func<object, bool> ${ub}Null = v => v == null || v is DBNull;`,
    `Func<object, bool> ${ub}Empty = v => ${ub}Null(v) || (v is string && ((string)v).Length == 0);`,
    '// A row\'s value as the document stores it.',
    ...writers.map(([n, body]) => `Func<object, ${J}JToken> ${n} = v => ${ub}Null(v) ? (${J}JToken)${J}JValue.CreateNull() : ${body};`)];
}

// ---- column rules --------------------------------------------------------------------------------

const hasRules = c => !!(c.min || c.max || c.maxLength || c.list);
const csDecimal = text => `${String(text).trim()}m`;
/** C# for a date bound: an absolute date, or today plus or minus N days. */
function dateBoundCs(text, ub) {
  const b = dateBound(text);
  return b.value ? `System.DateTime.ParseExact(${csString(b.value)}, ${DATE_CS}, ${ub}Invariant)` : `DateTime.Today.AddDays(${b.days})`;
}
/** The lines that load a user code or BAQ list once per Update (the Update checks values against them). */
function listPreludeCs(u, ub) {
  const out = [];
  for (const c of u.columns.filter(x => x.list && x.list.source !== 'values')) {
    const set = `${ub}List${c.name}`;
    out.push(`// The values the list of ${oneLine(c.name)} allows.`);
    out.push(`var ${set} = new HashSet<string>(StringComparer.OrdinalIgnoreCase);`);
    if (c.list.source === 'userCodes') {
      out.push(`foreach (var ${ub}Code in Db.UDCodes.Where(${ub}U => ${ub}U.Company == Session.CompanyID && ${ub}U.CodeTypeID == ${csString(c.list.codeType)}).Select(${ub}U => ${ub}U.CodeID).ToList()) ${set}.Add(${ub}Code);`);
    } else {
      const v = csString(c.list.valueColumn);
      out.push(`CallService<Ice.Contracts.DynamicQuerySvcContract>(${ub}Dq =>`);
      out.push('{');
      out.push(`    var ${ub}Set = ${ub}Dq.ExecuteByID(${csString(c.list.queryId)}, new Ice.Tablesets.QueryExecutionTableset());`);
      out.push(`    var ${ub}T = ${ub}Set == null ? null : ${ub}Set.Tables["Results"];`);
      out.push(`    if (${ub}T == null || !${ub}T.Columns.Contains(${v})) throw new Ice.BLException(${csString(`The list of ${c.label || c.name}: BAQ ${c.list.queryId} has no column ${c.list.valueColumn}.`)});`);
      out.push(`    foreach (System.Data.DataRow ${ub}Dr in ${ub}T.Rows) ${set}.Add(System.Convert.ToString(${ub}Dr[${v}], ${ub}Invariant));`);
      out.push('});');
    }
  }
  return out;
}
/** The checks of one column's rules on `row` (in the Update loop); each failure is an Errors row and ubBad. The
 *  messages are store.mjs ruleProblem's. A column that isn't updatable is checked on new rows only. `on` checks another
 *  value instead (a row a Function action returned): { value(n), isNew, failed(n, message) }. */
function ruleChecksCs(c, ub, on = null) {
  const out = [], n = csString(c.name), name = c.label || c.name, v = on ? on.value(n) : `row[${n}]`;
  const failed = msg => on ? on.failed(n, csString(msg)) : `${ub}Error(row, ${n}, ${csString(msg)}); ${ub}Bad = true;`;
  const fail = (cond, msg) => out.push(`if (${c.updatable ? '' : (on ? on.isNew : `${ub}New`) + ' && '}!${ub}Empty(${v}) && ${cond}) { ${failed(msg)} }`);
  if (NUMBER_TYPES.includes(c.type)) {
    if (c.min) fail(`System.Convert.ToDecimal(${v}, ${ub}Invariant) < ${csDecimal(c.min)}`, `${name} must be at least ${c.min}.`);
    if (c.max) fail(`System.Convert.ToDecimal(${v}, ${ub}Invariant) > ${csDecimal(c.max)}`, `${name} must be at most ${c.max}.`);
  }
  if (DATE_TYPES.includes(c.type)) {
    const value = b => (c.type === 'date' || dateBound(b).days !== undefined ? `System.Convert.ToDateTime(${v}, ${ub}Invariant).Date` : `System.Convert.ToDateTime(${v}, ${ub}Invariant)`);
    if (c.min) fail(`${value(c.min)} < ${dateBoundCs(c.min, ub)}`, `${name} must be on or after ${c.min}.`);
    if (c.max) fail(`${value(c.max)} > ${dateBoundCs(c.max, ub)}`, `${name} must be on or before ${c.max}.`);
  }
  if (c.type === 'nvarchar' && c.maxLength) fail(`System.Convert.ToString(${v}, ${ub}Invariant).Length > ${c.maxLength}`, `${name} can be at most ${c.maxLength} characters.`);
  if (c.list) {
    const labels = c.list.source === 'values' ? listValues(c).map(x => x.label).join(', ') : '';
    if (c.list.source === 'values' && NUMBER_TYPES.includes(c.type))
      fail(`!new HashSet<decimal> { ${listValues(c).map(x => csDecimal(x.value)).join(', ')} }.Contains(System.Convert.ToDecimal(${v}, ${ub}Invariant))`, `${name} must be one of: ${labels}.`);
    else if (c.list.source === 'values')
      fail(`!new HashSet<string>(StringComparer.Ordinal) { ${listValues(c).map(x => csString(x.value)).join(', ')} }.Contains((string)${writer(c.type, ub)}(${v}))`, `${name} must be one of: ${labels}.`);
    else fail(`!${ub}List${c.name}.Contains(System.Convert.ToString(${v}, ${ub}Invariant))`, c.list.source === 'userCodes' ? `${name} must be a ${c.list.codeType} user code.` : `${name} must be one of the values of ${c.list.queryId}.`);
  }
  return out;
}

/** The lines every store directive that reads the document starts with: ExecutionInfo, the copy guard, the name,
 *  and the two helpers that are the only way to the store. */
function storeHead(put, recipe, ds) {
  const id = recipe.identity.queryId, P = profileOf(recipe), ub = P.id;
  put(0, `var ${ub}Watch = System.Diagnostics.Stopwatch.StartNew();`);
  put(0, `var ${ub}Invariant = System.Globalization.CultureInfo.InvariantCulture;`);
  put(0, `Action<string, string> ${ub}Info = (name, value) =>`);
  put(0, '{');
  put(1, `var e = new ExecutionInfoUbaqRow(); e.Name = name; e.Value = value; e.SysRowID = Guid.NewGuid();`);
  put(1, `${ds}.ExecutionInfo.Add(e);`);
  put(0, '};');
  // GetList and Update have no queryDS (CS0103), so the ID is the one the builder built this for, and a
  // copy made with Copy Query uses the original's document until it's regenerated in the builder.
  put(0, `// The query's own ID: the one ${P.builtBy} built this for (a copy uses this document until it's regenerated).`);
  put(0, `var ${ub}QueryId = ${csString(id)};`);
  put(0, `var ${ub}Bytes = 0;`);
  put(0, `Func<string, Newtonsoft.Json.Linq.JObject> ${ub}Parse = ${ub}Json =>`);
  put(0, '{');
  put(1, '// Numbers are read as decimals and dates stay text.');
  put(1, `using (var ${ub}Reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(${ub}Json))`);
  put(2, '{ FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal, DateParseHandling = Newtonsoft.Json.DateParseHandling.None })');
  put(2, `return ${J}JObject.Load(${ub}Reader);`);
  put(0, '};');
  if (recipe.source.storage === 'comment') { commentHead(put, ub); return; }
  put(0, `var ${ub}Company = Session.CompanyID;`);
  put(0, `var ${ub}StoreName = ${csString(`${P.storePrefix}${STORE_VERSION}.`)} + Session.CompanyID + "." + ${ub}QueryId + ".json";`);
  put(0, '// The document: null when there is none yet.');
  put(0, `Func<${J}JObject> ${ub}StoreRead = () =>`);
  put(0, '{');
  put(1, `${J}JObject ${ub}Loaded = null;`);
  put(1, `CallService<Ice.Contracts.FileStoreSvcContract>(${ub}Svc =>`);
  put(1, '{');
  put(2, `var ${ub}Found = ${ub}Svc.ReadAllFilesByKey(searchFieldKey: "FileName", value: ${ub}StoreName).Where(x => x.FileName == ${ub}StoreName).ToList();`);
  put(2, `if (${ub}Found.Count > 1) throw new Ice.BLException("More than one FileStore document is named " + ${ub}StoreName + ".");`);
  put(2, `if (${ub}Found.Count == 0) return;`);
  put(2, `string ${ub}FileName;`);
  put(2, `var ${ub}Data = ${ub}Svc.ReadAllBytes(${ub}Found[0].SysRowID, out ${ub}FileName);`);
  put(2, `${ub}Bytes = ${ub}Data.Length;`);
  put(2, `${ub}Loaded = ${ub}Parse(System.Text.Encoding.UTF8.GetString(${ub}Data));`);
  put(1, '});');
  put(1, `if (${ub}Loaded != null && ((string)${ub}Loaded["queryId"] != ${ub}QueryId || (string)${ub}Loaded["company"] != Session.CompanyID))`);
  put(2, `throw new Ice.BLException("The document " + ${ub}StoreName + " belongs to " + (string)${ub}Loaded["queryId"] + " in " + (string)${ub}Loaded["company"] + ".");`);
  put(1, `return ${ub}Loaded;`);
  put(0, '};');
}

/** Comment storage: the document is the <data> block of the query's own comment, read and written
 *  through Db.QueryHdr. EF's SysRevID check refuses a save over a comment someone saved in between. */
function commentHead(put, ub) {
  put(0, '// The rows are the <data> block of this query\'s comment, through Db.QueryHdr. EF\'s SysRevID');
  put(0, '// check refuses a save over a comment someone else saved in between.');
  put(0, `var ${ub}Hdr = Db.QueryHdr.Where(q => q.QueryID == ${ub}QueryId).ToList().OrderBy(q => q.Company == Session.CompanyID ? 0 : 1).FirstOrDefault();`);
  put(0, `if (${ub}Hdr == null) throw new Ice.BLException("Query " + ${ub}QueryId + " wasn't found.");`);
  put(0, `var ${ub}Company = ${ub}Hdr.Company;`);
  put(0, `Func<${J}JObject> ${ub}StoreRead = () =>`);
  put(0, '{');
  put(1, `var ${ub}Text = ${ub}Hdr.Comment ?? "";`);
  put(1, `var ${ub}Start = ${ub}Text.IndexOf("<data v=\\"", StringComparison.Ordinal);`);
  put(1, `if (${ub}Start < 0) return null;`);
  put(1, `var ${ub}Open = ${ub}Text.IndexOf('>', ${ub}Start);`);
  put(1, `var ${ub}End = ${ub}Open < 0 ? -1 : ${ub}Text.IndexOf("</data>", ${ub}Open, StringComparison.Ordinal);`);
  put(1, `if (${ub}End < 0) throw new Ice.BLException("The data block in " + ${ub}QueryId + "'s comment is broken.");`);
  put(1, `var ${ub}Inner = ${ub}Text.Substring(${ub}Open + 1, ${ub}End - ${ub}Open - 1).Trim();`);
  put(1, `${ub}Bytes = System.Text.Encoding.UTF8.GetByteCount(${ub}Inner);`);
  put(1, `var ${ub}Loaded = ${ub}Parse(${ub}Inner);`);
  put(1, `if ((string)${ub}Loaded["queryId"] != ${ub}QueryId)`);
  put(2, `throw new Ice.BLException("The data block in this query's comment belongs to " + (string)${ub}Loaded["queryId"] + ".");`);
  put(1, `return ${ub}Loaded;`);
  put(0, '};');
}

function storeWriteHelper(put, recipe) {
  const ub = profileOf(recipe).id;
  if (recipe.source.storage === 'comment') {
    put(0, '// Writes the document into the comment\'s <data> block (the rest of the comment is kept) and saves the header; EF\'s');
    put(0, '// SysRevID check on the header refuses a save over one made in between, so the read revision isn\'t needed here.');
    put(0, `Action<${J}JObject, int> ${ub}StoreWrite = (${ub}Whole, ${ub}ReadRev) =>`);
    put(0, '{');
    put(1, `var ${ub}Inner = ${ub}Whole.ToString(Newtonsoft.Json.Formatting.None);`);
    put(1, `${ub}Bytes = System.Text.Encoding.UTF8.GetByteCount(${ub}Inner);`);
    put(1, `string ${ub}Hash;`);
    put(1, `using (var ${ub}Sha = System.Security.Cryptography.SHA256.Create())`);
    put(2, `${ub}Hash = string.Concat(${ub}Sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(${ub}Inner)).Select(b => b.ToString("x2")));`);
    put(1, `var ${ub}Block = "<data v=\\"${STORE_VERSION}\\" rev=\\"" + ((int)${ub}Whole["rev"]).ToString(${ub}Invariant) + "\\" hash=\\"sha256:" + ${ub}Hash + "\\">\\n" + ${ub}Inner + "\\n</data>";`);
    put(1, `var ${ub}Text = ${ub}Hdr.Comment ?? "";`);
    put(1, `var ${ub}Start = ${ub}Text.IndexOf("<data v=\\"", StringComparison.Ordinal);`);
    put(1, `var ${ub}End = ${ub}Start < 0 ? -1 : ${ub}Text.IndexOf("</data>", ${ub}Start, StringComparison.Ordinal);`);
    put(1, `${ub}Hdr.Comment = ${ub}End >= 0 ? ${ub}Text.Substring(0, ${ub}Start) + ${ub}Block + ${ub}Text.Substring(${ub}End + 7) : ${ub}Text.TrimEnd() + "\\n\\n" + ${ub}Block;`);
    put(1, 'Db.Validate();');
    put(0, '};');
    return;
  }
  put(0, '// Writes the document: Create the first time, WriteAllBytes after. WriteAllBytes has no revision check, and a Db save');
  put(0, '// of Ice.FileStore affects no row, so right before writing, the stored revision is read');
  put(0, '// again: if someone saved since this Update read the document, the save is refused. No related');
  put(0, '// table: rows linked to a table they don\'t point into become unreadable.');
  put(0, `Action<${J}JObject, int> ${ub}StoreWrite = (${ub}Whole, ${ub}ReadRev) =>`);
  put(0, '{');
  put(1, `var ${ub}Out = System.Text.Encoding.UTF8.GetBytes(${ub}Whole.ToString(Newtonsoft.Json.Formatting.None));`);
  put(1, `${ub}Bytes = ${ub}Out.Length;`);
  put(1, '// The stored revision must still be the one this Update read (0: there was no document; one created since is refused).');
  put(1, '// Read in a service call of its own: reading and writing in one call fails (EF reports "affected 0 row(s)").');
  put(1, `var ${ub}NowDoc = ${ub}StoreRead();`);
  put(1, `var ${ub}NowRev = ${ub}NowDoc == null || ${ub}NowDoc["rev"] == null ? 0 : (int)${ub}NowDoc["rev"];`);
  put(1, `if (${ub}NowRev != ${ub}ReadRev) throw new Ice.BLException("The rows were saved by someone else at the same moment. Refresh and try again.");`);
  put(1, `CallService<Ice.Contracts.FileStoreSvcContract>(${ub}Svc =>`);
  put(1, '{');
  put(2, `var ${ub}Found = ${ub}Svc.ReadAllFilesByKey(searchFieldKey: "FileName", value: ${ub}StoreName).Where(x => x.FileName == ${ub}StoreName).ToList();`);
  put(2, `if (${ub}Found.Count > 1) throw new Ice.BLException("More than one FileStore document is named " + ${ub}StoreName + ".");`);
  put(2, `if (${ub}Found.Count == 0)`);
  put(3, `${ub}Svc.Create(bytes: ${ub}Out, companyID: Session.CompanyID, fileName: ${ub}StoreName, foreignSysRowID: Guid.Empty, relatedToSchemaName: "", relatedToTable: "", secCode: "", tenantID: Session.TenantID);`);
  put(2, `else ${ub}Svc.WriteAllBytes(${ub}Found[0].SysRowID, ${ub}Out);`);
  put(1, '});');
  put(0, '};');
}

function storeTail(put, recipe, extras) {
  const ub = profileOf(recipe).id;
  put(0, '}');
  put(0, 'catch (Exception error)');
  put(0, '{');
  put(1, 'var message = error.Message ?? "";');
  put(1, `if (message.Length > ${MESSAGE_LIMIT}) message = message.Substring(0, ${MESSAGE_LIMIT});`);
  put(1, `throw new Ice.BLException(${csString(recipe.identity.queryId + ' failed: ')} + message);`);
  put(0, '}');
  if (extras.includes('elapsed')) {
    put(0, 'finally');
    put(0, '{');
    put(1, `${ub}Info("Elapsed", ${ub}Watch.ElapsedMilliseconds.ToString(${ub}Invariant));`);
    put(0, '}');
  }
}

const shown = ub => `Func<${J}JToken, string> ${ub}Show = t => t == null || t.Type == ${J}JTokenType.Null ? "" : t.Type == ${J}JTokenType.String ? (string)t : t.ToString(Newtonsoft.Json.Formatting.None);`;

/** The store's GetList code. */
export function storeGetListCode(recipe, u) {
  const extras = (recipe.extras && recipe.extras.executionInfo) || [];
  const keys = u.columns.filter(c => c.key).map(c => c.name);
  const sort = (recipe.rules && recipe.rules.sort && recipe.rules.sort.length ? recipe.rules.sort : keys).map(s => u.columns.find(c => c.name.toLowerCase() === String(s).toLowerCase()).name);
  const L = [], I = '    ', put = (depth, s) => L.push(s === '' ? '' : I.repeat(depth) + s), P = profileOf(recipe), ub = P.id;
  put(0, `// Built by ${P.builtBy} ${RECIPE_VERSION}: a JSON store. Regenerate it in the builder; don't edit it by hand.`);
  put(0, recipe.source.storage === 'comment' ? '// The rows live in this query\'s comment; this reads them and fills Results.'
    : '// The rows live in one FileStore document per company; this reads it and fills Results.');
  storeHead(put, recipe, 'result');
  put(0, 'result.Results.Clear();');
  put(0, 'try');
  put(0, '{');
  put(1, `var ${ub}Doc = ${ub}StoreRead();`);
  put(1, `var ${ub}Rows = ${ub}Doc == null ? new ${J}JArray() : (${ub}Doc["rows"] as ${J}JArray ?? new ${J}JArray());`);
  renameLines(u.columns, ub).forEach(l => put(1, l));
  put(1, `Func<${J}JObject, string, bool> ${ub}Has = (r, name) => r[name] != null && r[name].Type != ${J}JTokenType.Null;`);
  put(1, '// Nulls first, numbers as numbers, everything else as text (dates are ISO text, so they sort as dates).');
  put(1, `Func<${J}JToken, ${J}JToken, int> ${ub}Compare = (a, b) =>`);
  put(1, '{');
  put(2, `var an = a == null || a.Type == ${J}JTokenType.Null; var bn = b == null || b.Type == ${J}JTokenType.Null;`);
  put(2, 'if (an || bn) return an == bn ? 0 : an ? -1 : 1;');
  put(2, `if ((a.Type == ${J}JTokenType.Integer || a.Type == ${J}JTokenType.Float) && (b.Type == ${J}JTokenType.Integer || b.Type == ${J}JTokenType.Float)) return ((decimal)a).CompareTo((decimal)b);`);
  put(2, 'return string.Compare((string)a, (string)b, StringComparison.OrdinalIgnoreCase);');
  put(1, '};');
  put(1, `IEnumerable<${J}JObject> ${ub}Pick = ${ub}Rows.OfType<${J}JObject>();`);
  if (u.parameters.length) {
    put(1, '');
    put(1, '// Filters: a blank parameter means everything.');
    put(1, `Func<string, string> ${ub}Param = name =>`);
    put(1, '{');
    put(2, 'var p = executionParams.ExecutionParameter.FirstOrDefault(x => x.ParameterID == name);');
    put(2, 'return p == null || p.IsEmpty ? "" : (p.ParameterValue ?? "");');
    put(1, '};');
    const cols = u.parameters.map(p => u.columns.find(c => c.name === p.column));
    writerLines(cols, ub).forEach(l => put(1, l));
    for (const p of u.parameters) {
      const c = u.columns.find(x => x.name === p.column), f = `${ub}Filter${p.id}`, n = csString(c.name);
      put(1, `var ${f} = ${ub}Param(${csString(p.id)});`);
      // A "to" date on a date-and-time column means the end of that day (the parameter is a date).
      const token = c.type === 'bit' ? `new ${J}JValue(${f} == "1" || string.Equals(${f}, "true", StringComparison.OrdinalIgnoreCase))`
        : c.type === 'datetime' && p.op === 'to' ? `${writer(c.type, ub)}(System.Convert.ToDateTime(${f}, ${ub}Invariant).Date.AddDays(1).AddSeconds(-1))` : `${writer(c.type, ub)}(${f})`;
      if (p.op === 'contains') put(1, `if (${f} != "") ${ub}Pick = ${ub}Pick.Where(r => r[${n}] != null && r[${n}].Type != ${J}JTokenType.Null && ((string)r[${n}]).IndexOf(${f}, StringComparison.OrdinalIgnoreCase) >= 0);`);
      else {
        put(1, `if (${f} != "")`);
        put(1, '{');
        put(2, `var ${f}Value = ${token};`);
        put(2, `${ub}Pick = ${ub}Pick.Where(r => ${ub}Compare(r[${n}], ${f}Value) ${p.op === 'from' ? '>= 0' : p.op === 'to' ? '<= 0' : '== 0'});`);
        put(1, '}');
      }
    }
  }
  put(1, '');
  put(1, `// Rows in the recipe's order: ${sort.join(', ')}.`);
  put(1, `var ${ub}Order = System.Collections.Generic.Comparer<${J}JObject>.Create((x, y) =>`);
  put(1, '{');
  put(2, 'var c = 0;');
  for (const s of sort) put(2, `c = ${ub}Compare(x[${csString(s)}], y[${csString(s)}]); if (c != 0) return c;`);
  put(2, 'return c;');
  put(1, '});');
  put(1, `foreach (var ${ub}R in ${ub}Pick.OrderBy(r => r, ${ub}Order))`);
  put(1, '{');
  put(2, `var ${ub}Row = new ResultsUbaqRow();`);
  put(2, '// Columns, typed by the recipe; a missing or null value leaves the column NULL.');
  for (const c of u.columns.filter(x => !x.system)) put(2, `if (${ub}Has(${ub}R, ${csString(c.name)})) ${ub}Row.${c.name} = ${STORE_READ[c.type](`${ub}R[${csString(c.name)}]`, ub)};`);
  put(2, '// The row\'s id and revision travel in RowIdent and come back on Update.');
  put(2, `${ub}Row.RowIdent = (string)${ub}R["_id"] + ":" + ((int)${ub}R["_rev"]).ToString(${ub}Invariant); ${ub}Row.SysRowID = Guid.NewGuid();`);
  if (rowColumn(u)) put(2, `${ub}Row.${rowColumn(u)} = ${ub}Row.RowIdent; // the Row column`);
  put(2, `result.Results.Add(${ub}Row);`);
  put(1, '}');
  if (extras.includes('status')) put(1, `${ub}Info("Status", "Succeeded"); ${ub}Info("ErrorCode", ""); ${ub}Info("Message", "");`);
  put(1, `${ub}Info("Rev", ${ub}Doc == null ? "0" : ((int)${ub}Doc["rev"]).ToString(${ub}Invariant)); ${ub}Info("Rows", result.Results.Count.ToString(${ub}Invariant)); ${ub}Info("Bytes", ${ub}Bytes.ToString(${ub}Invariant));`);
  storeTail(put, recipe, extras);
  return L.join('\n') + '\n';
}

/** The Row column's name (derive() names it by the recipe's naming), or '' when the store doesn't show one. */
const rowColumn = u => (u.columns.find(c => c.system) || { name: '' }).name;

/** What every directive that writes the store starts with (Update, RunCustomAction): the store's head and writer, the
 *  value writers, and the key, name and error helpers. */
function writePrelude(put, recipe, u) {
  const keyCols = u.columns.filter(c => c.key), ub = profileOf(recipe).id;
  // Messages name a row by its key values (Tank "Tank A"), never by its id.
  const name = expr => keyCols.map((c, i) => `${csString((i ? ', ' : '') + (c.label || c.name) + ' "')} + ${ub}Show(${expr}[${i}]) + "\\""`).join(' + ') || '"The row"';
  storeHead(put, recipe, 'queryResultDataset');
  storeWriteHelper(put, recipe);
  writerLines(u.columns, ub).forEach(l => put(0, l));
  put(0, shown(ub));
  put(0, `Func<${J}JToken[], string> ${ub}KeyText = ts => string.Join("\\u001f", ts.Select(t => t == null ? "null" : t.ToString(Newtonsoft.Json.Formatting.None)));`);
  put(0, `Func<${J}JObject, ${J}JToken[]> ${ub}KeyOf = r => new ${J}JToken[] { ${keyCols.map(c => `r[${csString(c.name)}]`).join(', ')} };`);
  put(0, `Func<ResultsUbaqRow, ${J}JToken[]> ${ub}KeyOfRow = r => new ${J}JToken[] { ${keyCols.map(c => `${writer(c.type, ub)}(r[${csString(c.name)}])`).join(', ')} };`);
  put(0, `Func<${J}JToken[], string> ${ub}Name = k => ${name('k')};`);
  put(0, `Action<ResultsUbaqRow, string, string> ${ub}Error = (row, column, text) =>`);
  put(0, '{');
  put(1, 'var e = new ErrorsUbaqRow(); e.ErrorType = "Error"; e.ErrorText = text; e.TableName = "Results"; e.FieldName = column; e.ErrorRowIdent = row.RowIdent; e.SysRowID = Guid.NewGuid();');
  put(1, 'queryResultDataset.Errors.Add(e);');
  put(0, '};');
}

/** Reads the document fresh (or starts an empty one), its rows by id, with renamed columns' values moved (inside try).
 *  A new document carries its format version under the key of the recipe's naming; nothing reads that key back. */
function documentLines(put, recipe, u) {
  const P = profileOf(recipe), ub = P.id;
  put(1, `var ${ub}Doc = ${ub}StoreRead();`);
  put(1, `var ${ub}ReadRev = ${ub}Doc == null || ${ub}Doc["rev"] == null ? 0 : (int)${ub}Doc["rev"];`);
  put(1, `var ${ub}Document = ${ub}Doc ?? new ${J}JObject();`);
  put(1, `if (${ub}Doc == null) { ${ub}Document[${csString(P.versionKey)}] = ${STORE_VERSION}; ${ub}Document["kind"] = "store"; ${ub}Document["queryId"] = ${ub}QueryId; ${ub}Document["company"] = ${ub}Company; ${ub}Document["rev"] = 0; ${ub}Document["rows"] = new ${J}JArray(); }`);
  put(1, `var ${ub}Rows = ${ub}Document["rows"] as ${J}JArray;`);
  put(1, `if (${ub}Rows == null) { ${ub}Rows = new ${J}JArray(); ${ub}Document["rows"] = ${ub}Rows; }`);
  renameLines(u.columns, ub).forEach(l => put(1, l));
  put(1, `var ${ub}ById = new Dictionary<string, ${J}JObject>(StringComparer.OrdinalIgnoreCase);`);
  put(1, `foreach (var ${ub}R in ${ub}Rows.OfType<${J}JObject>()) if (${ub}R["_id"] != null) ${ub}ById[(string)${ub}R["_id"]] = ${ub}R;`);
}

/** The lines that find a sent row's stored row: ubId, ubRev, ubStored (from RowIdent, or the Row column). */
function findRowLines(put, u, depth, ub) {
  put(depth, '// Existing rows carry "<id>:<rev>"; anything else is a new row.');
  put(depth, `string ${ub}Id = null; var ${ub}Rev = 0; Guid ${ub}Guid;`);
  put(depth, `var ${ub}Parts = (row.RowIdent ?? "").Split(':');`);
  put(depth, `if (${ub}Parts.Length == 2 && Guid.TryParse(${ub}Parts[0], out ${ub}Guid) && int.TryParse(${ub}Parts[1], System.Globalization.NumberStyles.Integer, ${ub}Invariant, out ${ub}Rev)) ${ub}Id = ${ub}Parts[0];`);
  if (rowColumn(u)) {
    const n = csString(rowColumn(u));
    put(depth, '// A consumer that doesn\'t pass RowIdent back sends the Row column instead.');
    put(depth, `if (${ub}Id == null && !${ub}Null(row[${n}]))`);
    put(depth, '{');
    put(depth + 1, `${ub}Parts = System.Convert.ToString(row[${n}], ${ub}Invariant).Split(':');`);
    put(depth + 1, `if (${ub}Parts.Length == 2 && Guid.TryParse(${ub}Parts[0], out ${ub}Guid) && int.TryParse(${ub}Parts[1], System.Globalization.NumberStyles.Integer, ${ub}Invariant, out ${ub}Rev)) ${ub}Id = ${ub}Parts[0];`);
    put(depth, '}');
  }
  put(depth, `${J}JObject ${ub}Stored = null;`);
  put(depth, `if (${ub}Id != null) ${ub}ById.TryGetValue(${ub}Id, out ${ub}Stored);`);
}

/** The lines that write the document after changes (inside try): rev, who and when, then the store. */
function saveLines(put, ub) {
  put(1, `if (${ub}Changed)`);
  put(1, '{');
  put(2, `${ub}Document["rev"] = (int)${ub}Document["rev"] + 1;`);
  put(2, `${ub}Document["updatedBy"] = Session.UserID;`);
  put(2, `${ub}Document["updatedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", ${ub}Invariant);`);
  put(2, `${ub}StoreWrite(${ub}Document, ${ub}ReadRev);`);
  put(1, '}');
}

/** The store's Update code. */
export function storeUpdateCode(recipe, u) {
  const extras = (recipe.extras && recipe.extras.executionInfo) || [];
  const rules = recipe.rules || {};
  const keyCols = u.columns.filter(c => c.key);
  const del = rules.deleteColumn ? u.columns.find(c => c.name.toLowerCase() === String(rules.deleteColumn).toLowerCase()) : null;
  const L = [], I = '    ', put = (depth, s) => L.push(s === '' ? '' : I.repeat(depth) + s), P = profileOf(recipe), ub = P.id;
  put(0, `// Built by ${P.builtBy} ${RECIPE_VERSION}: a JSON store. Regenerate it in the builder; don't edit it by hand.`);
  put(0, '// Merges the changed rows into a fresh read of the document by row id, checks revisions and keys, and writes it back.');
  writePrelude(put, recipe, u);
  put(0, 'try');
  put(0, '{');
  documentLines(put, recipe, u);
  listPreludeCs(u, ub).forEach(line => put(1, line));
  put(1, `var ${ub}Changed = false;`);
  put(1, `var ${ub}Applied = 0;`);
  put(1, `var ${ub}Deleted = new List<ResultsUbaqRow>();`);
  const flag = del ? ` || (!${ub}Null(r[${csString(del.name)}]) && System.Convert.ToBoolean(r[${csString(del.name)}], ${ub}Invariant))` : '';
  put(1, `foreach (var row in queryResultDataset.Results.Where(r => r.RowMod == "U" || r.RowMod == "A" || r.RowMod == "D"${flag}).ToList())`);
  put(1, '{');
  findRowLines(put, u, 2, ub);
  put(2, `var ${ub}Delete = row.RowMod == "D"${del ? ` || (!${ub}Null(row[${csString(del.name)}]) && System.Convert.ToBoolean(row[${csString(del.name)}], ${ub}Invariant))` : ''};`);
  put(2, `if (${ub}Delete)`);
  put(2, '{');
  put(3, `if (${ub}Id == null) { ${ub}Deleted.Add(row); continue; } // never saved: nothing to delete`);
  if (rules.allowDelete === false) put(3, `${ub}Error(row, "", "Rows can't be deleted from this query."); continue;`);
  else {
    put(3, `if (${ub}Stored == null) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOfRow(row)) + " was already deleted by someone else."); continue; }`);
    put(3, `if ((int)${ub}Stored["_rev"] != ${ub}Rev) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOf(${ub}Stored)) + " changed since you read it. Refresh and try again."); continue; }`);
    put(3, `${ub}Stored.Remove(); ${ub}ById.Remove(${ub}Id); ${ub}Deleted.Add(row); ${ub}Changed = true; ${ub}Applied++; continue;`);
  }
  put(2, '}');
  put(2, `var ${ub}New = ${ub}Id == null;`);
  if (!rules.allowNew) put(2, `if (${ub}New) { ${ub}Error(row, "", "New rows can't be added to this query."); continue; }`);
  put(2, `if (!${ub}New && ${ub}Stored == null) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOfRow(row)) + " was deleted by someone else."); continue; }`);
  put(2, `if (!${ub}New && (int)${ub}Stored["_rev"] != ${ub}Rev) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOf(${ub}Stored)) + " changed since you read it. Refresh and try again."); continue; }`);
  // Defaults for new rows: a column with a default and an empty value takes it.
  const defaults = u.columns.filter(c => c.default !== '');
  if (defaults.length) {
    put(2, '// Defaults for empty values on a new row (the GetNew directive did this already when the consumer called it).');
    put(2, `if (${ub}New)`);
    put(2, '{');
    for (const c of defaults) put(3, `if (${ub}Empty(row[${csString(c.name)}])) row.${c.name} = ${defaultCs(c.type, c.default, ub)};`);
    put(2, '}');
  }
  const required = u.columns.filter(c => c.required);
  const ruled = u.columns.filter(hasRules);
  if (required.length || ruled.length) {
    put(2, '// Required columns (keys are required) and the columns\' rules.');
    put(2, `var ${ub}Bad = false;`);
    for (const c of required) put(2, `if (${ub}Empty(row[${csString(c.name)}])) { ${ub}Error(row, ${csString(c.name)}, ${csString(`${c.label || c.name} is required.`)}); ${ub}Bad = true; }`);
    for (const c of ruled) for (const line of ruleChecksCs(c, ub)) put(2, line);
    put(2, `if (${ub}Bad) continue;`);
  }
  put(2, '// The key must be free: no other row may have it.');
  put(2, `var ${ub}Key = ${ub}KeyText(${ub}KeyOfRow(row));`);
  put(2, `if (${ub}Rows.OfType<${J}JObject>().Any(r => r != ${ub}Stored && ${ub}KeyText(${ub}KeyOf(r)) == ${ub}Key)) { ${ub}Error(row, ${csString(keyCols[0] ? keyCols[0].name : '')}, "There is already a row for " + ${ub}Name(${ub}KeyOfRow(row)) + "."); continue; }`);
  put(2, `if (${ub}New)`);
  put(2, '{');
  put(3, `${ub}Stored = new ${J}JObject(); ${ub}Stored["_id"] = Guid.NewGuid().ToString(); ${ub}Stored["_rev"] = 0;`);
  put(3, `${ub}Rows.Add(${ub}Stored); ${ub}ById[(string)${ub}Stored["_id"]] = ${ub}Stored;`);
  put(2, '}');
  put(2, '// The recipe\'s columns (on an existing row, the updatable ones); fields the recipe doesn\'t know stay.');
  for (const c of u.columns.filter(x => !x.system)) {
    const set = `${ub}Stored[${csString(c.name)}] = ${writer(c.type, ub)}(row[${csString(c.name)}]);`;
    put(2, c.updatable ? set : `if (${ub}New) ${set}`);
  }
  put(2, `${ub}Stored["_rev"] = (int)${ub}Stored["_rev"] + 1;`);
  put(2, `row.RowIdent = (string)${ub}Stored["_id"] + ":" + ((int)${ub}Stored["_rev"]).ToString(${ub}Invariant); row.RowMod = "";`);
  if (rowColumn(u)) put(2, `row.${rowColumn(u)} = row.RowIdent;`);
  put(2, `${ub}Changed = true; ${ub}Applied++;`);
  put(1, '}');
  put(1, `foreach (var ${ub}Gone in ${ub}Deleted) queryResultDataset.Results.Remove(${ub}Gone);`);
  saveLines(put, ub);
  if (extras.includes('status')) put(1, `${ub}Info("Status", queryResultDataset.Errors.Count == 0 ? "Succeeded" : ${ub}Applied > 0 ? "PartlyApplied" : "Refused"); ${ub}Info("ErrorCode", ""); ${ub}Info("Message", "");`);
  put(1, `${ub}Info("Rev", ((int)${ub}Document["rev"]).ToString(${ub}Invariant)); ${ub}Info("Rows", ${ub}Rows.Count.ToString(${ub}Invariant)); ${ub}Info("Bytes", ${ub}Bytes.ToString(${ub}Invariant));`);
  storeTail(put, recipe, extras);
  return L.join('\n') + '\n';
}

// ---- custom actions --------------------------------------------------------------------------

/** A stored value as the C# writer token for a fixed action value (validate() has checked it); '' clears. */
const actionToken = (c, value) => (value === '' || value == null ? `${J}JValue.CreateNull()` : defaultToken(c.type, value));

/** The store's RunCustomAction code: each action runs on the rows the consumer sent that are saved and unchanged since
 *  they were read; the same revision and key checks as Update. */
export function storeActionCode(recipe, u) {
  const extras = (recipe.extras && recipe.extras.executionInfo) || [];
  const rules = recipe.rules || {}, actions = recipe.actions || [];
  const cols = u.columns.filter(c => !c.system);
  const textKey = u.columns.find(c => c.key && c.type === 'nvarchar');
  const L = [], I = '    ', put = (depth, s) => L.push(s === '' ? '' : I.repeat(depth) + s), P = profileOf(recipe), ub = P.id;
  put(0, `// Built by ${P.builtBy} ${RECIPE_VERSION}: a JSON store. Regenerate it in the builder; don't edit it by hand.`);
  put(0, `// The store's custom actions: ${oneLine(actions.map(a => `${a.id} (${a.kind})`).join(', '))}.`);
  writePrelude(put, recipe, u);
  put(0, `Func<${J}JObject, string, bool> ${ub}Has = (r, name) => r[name] != null && r[name].Type != ${J}JTokenType.Null;`);
  put(0, '// A result row from a stored row: the columns, typed by the recipe, and its id and revision.');
  put(0, `Action<ResultsUbaqRow, ${J}JObject> ${ub}Refresh = (${ub}Target, ${ub}From) =>`);
  put(0, '{');
  // An emptied text column is emptied in the row too (other types keep their value until the next read).
  for (const c of cols) put(1, `if (${ub}Has(${ub}From, ${csString(c.name)})) ${ub}Target.${c.name} = ${STORE_READ[c.type](`${ub}From[${csString(c.name)}]`, ub)};${c.type === 'nvarchar' ? ` else ${ub}Target.${c.name} = "";` : ''}`);
  put(1, `${ub}Target.RowIdent = (string)${ub}From["_id"] + ":" + ((int)${ub}From["_rev"]).ToString(${ub}Invariant); ${ub}Target.RowMod = "";`);
  put(1, `if (${ub}Target.SysRowID == Guid.Empty) ${ub}Target.SysRowID = Guid.NewGuid();`);
  if (rowColumn(u)) put(1, `${ub}Target.${rowColumn(u)} = ${ub}Target.RowIdent;`);
  put(0, '};');
  put(0, '// The action: its ID, or JSON { "actionID": …, "actionParameters": … } (a consumer can send parameters that way).');
  put(0, `var ${ub}Action = actionID ?? ""; var ${ub}Args = "";`);
  put(0, `if (${ub}Action.TrimStart().StartsWith("{")) { var ${ub}A = ${ub}Parse(${ub}Action); ${ub}Action = ${ub}A["actionID"] == null ? "" : (string)${ub}A["actionID"]; ${ub}Args = ${ub}A["actionParameters"] == null ? "" : ${ub}A["actionParameters"].ToString(Newtonsoft.Json.Formatting.None); }`);
  put(0, `var ${ub}Message = "";`);
  put(0, 'try');
  put(0, '{');
  documentLines(put, recipe, u);
  // A Function action's returned rows meet the column rules: their values as objects, and the lists' allowed values.
  if (actions.some(a => a.kind === 'function') && u.columns.some(c => hasRules(c))) {
    // A list or an object isn't a value: null here, and reported by the check before the rules.
    put(1, `Func<${J}JToken, object> ${ub}Value = t => t is ${J}JValue && t.Type != ${J}JTokenType.Null ? ((${J}JValue)t).Value : null;`);
    listPreludeCs(u, ub).forEach(line => put(1, line));
  }
  put(1, `var ${ub}Changed = false; var ${ub}Applied = 0;`);
  put(1, `var ${ub}Deleted = new List<ResultsUbaqRow>(); var ${ub}Added = new List<ResultsUbaqRow>();`);
  put(1, '// The rows the action applies to: every sent row that is saved and unchanged since it was read.');
  put(1, `var ${ub}Picked = new List<Tuple<ResultsUbaqRow, ${J}JObject>>();`);
  put(1, 'foreach (var row in queryResultDataset.Results.ToList())');
  put(1, '{');
  findRowLines(put, u, 2, ub);
  put(2, `if (${ub}Id == null) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOfRow(row)) + " isn't saved yet: save it before running an action on it."); continue; }`);
  put(2, `if (${ub}Stored == null) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOfRow(row)) + " was deleted by someone else."); continue; }`);
  put(2, `if ((int)${ub}Stored["_rev"] != ${ub}Rev) { ${ub}Error(row, "", ${ub}Name(${ub}KeyOf(${ub}Stored)) + " changed since you read it. Refresh and try again."); continue; }`);
  put(2, `${ub}Picked.Add(Tuple.Create(row, ${ub}Stored));`);
  put(1, '}');
  put(1, `Func<${J}JObject, ${J}JObject, bool> ${ub}Taken = (${ub}Own, ${ub}Next) => ${ub}Rows.OfType<${J}JObject>().Any(r => r != ${ub}Own && ${ub}KeyText(${ub}KeyOf(r)) == ${ub}KeyText(${ub}KeyOf(${ub}Next)));`);
  actions.forEach((a, k) => {
    put(1, `${k ? 'else ' : ''}if (string.Equals(${ub}Action, ${csString(a.id)}, StringComparison.OrdinalIgnoreCase))`);
    put(1, '{');
    if (a.kind === 'set') {
      put(2, `// ${oneLine(a.label || a.id)}: ${oneLine((a.set || []).map(s => `${s.column} = ${s.value === '' ? '(empty)' : s.value}`).join(', '))}.`);
      put(2, `foreach (var ${ub}P in ${ub}Picked)`);
      put(2, '{');
      put(3, `var ${ub}Next = (${J}JObject)${ub}P.Item2.DeepClone();`);
      for (const s of a.set || []) put(3, `${ub}Next[${csString(s.column)}] = ${actionToken(u.columns.find(c => c.name === s.column), s.value)};`);
      put(3, `if (${ub}Taken(${ub}P.Item2, ${ub}Next)) { ${ub}Error(${ub}P.Item1, "", "There is already a row for " + ${ub}Name(${ub}KeyOf(${ub}Next)) + "."); continue; }`);
      put(3, `foreach (var ${ub}Prop in ${ub}Next.Properties().ToList()) ${ub}P.Item2[${ub}Prop.Name] = ${ub}Prop.Value;`);
      put(3, `${ub}P.Item2["_rev"] = (int)${ub}P.Item2["_rev"] + 1;`);
      put(3, `${ub}Refresh(${ub}P.Item1, ${ub}P.Item2); ${ub}Changed = true; ${ub}Applied++;`);
      put(2, '}');
    } else if (a.kind === 'duplicate') {
      const k2 = csString(textKey.name);
      put(2, `// ${oneLine(a.label || a.id)}: a copy of each row, its ${oneLine(textKey.name)} followed by " (copy)".`);
      put(2, `foreach (var ${ub}P in ${ub}Picked)`);
      put(2, '{');
      put(3, `var ${ub}Copy = (${J}JObject)${ub}P.Item2.DeepClone(); ${ub}Copy["_id"] = Guid.NewGuid().ToString(); ${ub}Copy["_rev"] = 1;`);
      put(3, `var ${ub}Base = ${ub}Copy[${k2}] == null ? "" : (string)${ub}Copy[${k2}]; var ${ub}N = 1;`);
      put(3, `do { ${ub}Copy[${k2}] = ${ub}Base + (${ub}N == 1 ? " (copy)" : " (copy " + ${ub}N.ToString(${ub}Invariant) + ")"); ${ub}N++; } while (${ub}Taken(null, ${ub}Copy));`);
      if (textKey.maxLength) put(3, `if (((string)${ub}Copy[${k2}]).Length > ${textKey.maxLength}) { ${ub}Error(${ub}P.Item1, ${k2}, ${csString(`The copy's ${textKey.label || textKey.name} would be longer than ${textKey.maxLength} characters.`)}); continue; }`);
      put(3, `${ub}Rows.Add(${ub}Copy); ${ub}ById[(string)${ub}Copy["_id"]] = ${ub}Copy;`);
      put(3, `var ${ub}NewRow = new ResultsUbaqRow(); ${ub}Refresh(${ub}NewRow, ${ub}Copy); ${ub}Added.Add(${ub}NewRow);`);
      put(3, `${ub}Changed = true; ${ub}Applied++;`);
      put(2, '}');
    } else if (a.kind === 'delete') {
      put(2, `// ${oneLine(a.label || a.id)}: the rows are deleted.`);
      put(2, `foreach (var ${ub}P in ${ub}Picked) { ${ub}ById.Remove((string)${ub}P.Item2["_id"]); ${ub}P.Item2.Remove(); ${ub}Deleted.Add(${ub}P.Item1); ${ub}Changed = true; ${ub}Applied++; }`);
    } else if (a.kind === 'function') {
      put(2, `// ${oneLine(a.label || a.id)}: ${oneLine(a.library)}/${oneLine(a.function)} gets the rows as JSON (with _id and _rev)${a.passArgs ? ' and the action\'s parameters' : ''}; the rows it`);
      put(2, '// returns (an array, or { "rows": [...], "message": "..." }) are saved: by _id, or as new rows without one.');
      put(2, `var ${ub}Input = new ${J}JArray(${ub}Picked.Select(p => p.Item2.DeepClone()));`);
      put(2, `var ${ub}Out = ${SOURCES.function.invoke({ library: a.library, function: a.function }, a.passArgs ? [`${ub}Input.ToString(Newtonsoft.Json.Formatting.None)`, `${ub}Args`] : [`${ub}Input.ToString(Newtonsoft.Json.Formatting.None)`])} ?? new object[0];`);
      put(2, `var ${ub}Reply = ${ub}Out.Length > 0 && ${ub}Out[0] != null ? System.Convert.ToString(${ub}Out[0], ${ub}Invariant).Trim() : "";`);
      put(2, `if (${ub}Reply != "")`);
      put(2, '{');
      put(3, `var ${ub}Back = ${ub}Parse(${ub}Reply.StartsWith("[") ? "{\\"rows\\":" + ${ub}Reply + "}" : ${ub}Reply);`);
      put(3, `if (${ub}Back["message"] != null) ${ub}Message = (string)${ub}Back["message"];`);
      put(3, `foreach (var ${ub}B in (${ub}Back["rows"] as ${J}JArray ?? new ${J}JArray()).OfType<${J}JObject>())`);
      put(3, '{');
      put(4, `var ${ub}Bid = ${ub}B["_id"] == null ? null : (string)${ub}B["_id"];`);
      put(4, `${J}JObject ${ub}S = null;`);
      put(4, `if (${ub}Bid != null && !${ub}ById.TryGetValue(${ub}Bid, out ${ub}S)) { ${ub}Error(new ResultsUbaqRow(), "", "The Function returned a row that isn't in the store (" + ${ub}Bid + ")."); continue; }`);
      put(4, `var ${ub}IsNew = ${ub}S == null;`);
      if (!rules.allowNew) put(4, `if (${ub}IsNew) { ${ub}Error(new ResultsUbaqRow(), "", "The Function returned a new row; this query doesn't take new rows."); continue; }`);
      put(4, `var ${ub}Next = ${ub}IsNew ? new ${J}JObject() : (${J}JObject)${ub}S.DeepClone();`);
      for (const c of cols) {
        const n = csString(c.name);
        const set = `if (${ub}B[${n}] != null) ${ub}Next[${n}] = ${ub}B[${n}].Type == ${J}JTokenType.Null ? ${J}JValue.CreateNull() : ${writer(c.type, ub)}(((${J}JValue)${ub}B[${n}]).Value);`;
        put(4, c.updatable ? set : `if (${ub}IsNew) ${set}`);
      }
      for (const c of u.columns.filter(x => x.required)) put(4, `if (!${ub}Has(${ub}Next, ${csString(c.name)})) { ${ub}Error(new ResultsUbaqRow(), ${csString(c.name)}, ${csString(`The Function returned a row without ${c.label || c.name}.`)}); continue; }`);
      // The column rules apply to what the Function returns, as Update applies them to what a user sends.
      const ruled = u.columns.filter(c => hasRules(c));
      if (ruled.length) {
        put(4, `var ${ub}RuleBad = false;`);
        for (const c of ruled) put(4, `if (${ub}Next[${csString(c.name)}] != null && !(${ub}Next[${csString(c.name)}] is ${J}JValue)) { ${ub}Error(new ResultsUbaqRow(), ${csString(c.name)}, ${csString(`The Function returned a list or an object for ${c.label || c.name}, not a value.`)}); ${ub}RuleBad = true; }`);
        const on = { value: n => `${ub}Value(${ub}Next[${n}])`, isNew: `${ub}IsNew`, failed: (n, msg) => `${ub}Error(new ResultsUbaqRow(), ${n}, ${msg}); ${ub}RuleBad = true;` };
        for (const c of ruled) for (const line of ruleChecksCs(c, ub, on)) put(4, line);
        put(4, `if (${ub}RuleBad) continue;`);
      }
      put(4, `if (${ub}Taken(${ub}S, ${ub}Next)) { ${ub}Error(new ResultsUbaqRow(), "", "The Function returned a second row for " + ${ub}Name(${ub}KeyOf(${ub}Next)) + "."); continue; }`);
      put(4, `if (${ub}IsNew) { ${ub}Next["_id"] = Guid.NewGuid().ToString(); ${ub}Next["_rev"] = 1; ${ub}Rows.Add(${ub}Next); ${ub}ById[(string)${ub}Next["_id"]] = ${ub}Next; ${ub}S = ${ub}Next; }`);
      put(4, `else { foreach (var ${ub}Prop in ${ub}Next.Properties().ToList()) ${ub}S[${ub}Prop.Name] = ${ub}Prop.Value; ${ub}S["_rev"] = (int)${ub}S["_rev"] + 1; }`);
      put(4, `var ${ub}Sent = ${ub}Picked.FirstOrDefault(p => p.Item2 == ${ub}S);`);
      put(4, `if (${ub}Sent != null) ${ub}Refresh(${ub}Sent.Item1, ${ub}S); else { var ${ub}NewRow = new ResultsUbaqRow(); ${ub}Refresh(${ub}NewRow, ${ub}S); ${ub}Added.Add(${ub}NewRow); }`);
      put(4, `${ub}Changed = true; ${ub}Applied++;`);
      put(3, '}');
      put(2, '}');
    }
    put(1, '}');
  });
  put(1, `else throw new Ice.BLException("This query has no action \\"" + ${ub}Action + "\\".");`);
  put(1, `foreach (var ${ub}Gone in ${ub}Deleted) queryResultDataset.Results.Remove(${ub}Gone);`);
  put(1, `foreach (var ${ub}NewRow in ${ub}Added) queryResultDataset.Results.Add(${ub}NewRow);`);
  saveLines(put, ub);
  if (extras.includes('status')) put(1, `${ub}Info("Status", queryResultDataset.Errors.Count == 0 ? "Succeeded" : ${ub}Applied > 0 ? "PartlyApplied" : "Refused"); ${ub}Info("ErrorCode", ""); ${ub}Info("Message", ${ub}Message);`);
  else put(1, `if (${ub}Message != "") ${ub}Info("Message", ${ub}Message);`);
  put(1, `${ub}Info("Rev", ((int)${ub}Document["rev"]).ToString(${ub}Invariant)); ${ub}Info("Rows", ${ub}Rows.Count.ToString(${ub}Invariant)); ${ub}Info("Bytes", ${ub}Bytes.ToString(${ub}Invariant));`);
  storeTail(put, recipe, extras);
  return L.join('\n') + '\n';
}

/** The store's GetNew code: defaults on the new row. Only generated when a column has one. */
export function storeGetNewCode(recipe, u) {
  const L = [], I = '    ', put = (depth, s) => L.push(s === '' ? '' : I.repeat(depth) + s), P = profileOf(recipe), ub = P.id;
  put(0, `// Built by ${P.builtBy} ${RECIPE_VERSION}: a JSON store. Regenerate it in the builder; don't edit it by hand.`);
  put(0, '// The recipe\'s defaults on the row GetNew just added.');
  put(0, `var ${ub}Invariant = System.Globalization.CultureInfo.InvariantCulture;`);
  put(0, '// The GetNew dataset is `result`, as in standard GetNew directives.');
  put(0, `foreach (var ${ub}Row in result.Results.Where(r => r.RowMod == "A"))`);
  put(0, '{');
  for (const c of u.columns.filter(x => x.default !== '')) put(1, `${ub}Row.${c.name} = ${defaultCs(c.type, c.default, ub)};`);
  put(0, '}');
  return L.join('\n') + '\n';
}

export const STORE_ASSEMBLIES = ['Ice.Contracts.Lib.FileStore', 'Newtonsoft.Json'];

/** The contract assemblies of the typed tablesets in the signature (DataTypeInfo "assembly"), sorted, once each. */
export function assembliesOf(description) {
  const all = [...description.inputs, ...description.outputs].filter(p => typeOf(p.type).kind === 'tableset' && p.typeInfo && p.typeInfo.assembly).map(p => String(p.typeInfo.assembly));
  return [...new Set(all)].sort();
}

const BPM = n => `Ice.Lib.Bpm.Model.${n}, Ice.Lib.Bpm.Shared`;
/** The directive's workflow JSON: one step holding one custom-code action. */
export function directiveBody(code, nodeId, assemblies = []) {
  return JSON.stringify({
    Nodes: [{ $type: BPM('DirectiveStep'), Id: nodeId, DisplayName: 'Execute Custom Code 0',
      Action: { $type: BPM('Actions.CustomCodeAction'), IsAsync: false, Code: code, RecordMode: 0, ExecutionRule: 2, Id: 0, ValidationState: 1, TerminateOnError: false },
      VisualProperties: { $type: BPM('VisualPropertiesStorage'), ElementX: 200, ElementY: 10, ExitLink: null } }],
    Links: { NextNodes: {}, TrueNodes: {}, FalseNodes: {}, StartNodeId: nodeId },
    // Typed tablesets need their contract assembly, as the UBAQ generator in Epicor adds it (an "Assemblies" group; no $type: the property's own types).
    AdditionalReferences: assemblies.length ? [{ Name: 'Assemblies', IsEditable: true, IsStandard: false,
      References: Object.fromEntries(assemblies.map(a => [a, { Name: a, FileName: a + '.dll', Version: null }])) }] : [],
    AdditionalUsings: '', Variables: [],
    VisualProperties: { $type: BPM('VisualPropertiesStorage'), ElementX: 10, ElementY: 10 },
  });
}

/** Everything one recipe builds: per UBAQ, BAQ Designer's tables and the directives. `comment` is the query's current
 *  comment (its notes are kept); `templates` are BAQ Designer's GetNew* rows ({ header, subquery, table, field,
 *  parameter, control, updateSettings }); `newId()` returns a GUID string. */
export const generate = async (recipe, description, templates, newId, comment = '') => {
  if (recipe.source && recipe.source.kind === 'store') return generateStore(await stampStore(recipe), templates, newId, comment);
  const { ubaqs } = derive(recipe, description);
  const block = await writeBlock(comment, recipe);
  const P = profileOf(recipe);
  return {
    ubaqs: ubaqs.map(u => {
      const code = getListCode(recipe, description, u);
      return {
        identity: u.identity,
        designer: designer(u, recipe, block, templates, newId),
        directives: [{ method: 'GetList', type: 2, name: directiveName('GetList', P), group: P.group,
          description: `Built by ${P.builtBy} ${RECIPE_VERSION} from ${description.library}/${description.function}. Regenerate it in the builder.`,
          body: directiveBody(code, newId(), assembliesOf(description)), code }],
      };
    }),
  };
}

/** A store's query and its directives: GetList and Update (base), and GetNew (post) when a column has a default; each
 *  named "<prefix> <method>" under the recipe's naming. */
async function generateStore(recipe, templates, newId, comment) {
  const { ubaqs } = derive(recipe, null);
  const block = await writeBlock(comment, recipe);
  const P = profileOf(recipe), name = method => directiveName(method, P);
  const id = recipe.identity.queryId, about = `Built by ${P.builtBy} ${RECIPE_VERSION}: the JSON store ${id}. Regenerate it in the builder.`;
  return {
    ubaqs: ubaqs.map(u => {
      const directives = [
        { method: 'GetList', type: 2, name: name('GetList'), group: P.group, description: about, code: storeGetListCode(recipe, u) },
        { method: 'Update', type: 2, name: name('Update'), group: P.group, description: about, code: storeUpdateCode(recipe, u) },
      ];
      if (u.columns.some(c => c.default !== '')) directives.push({ method: 'GetNew', type: 3, name: name('GetNew'), group: P.group, description: about, code: storeGetNewCode(recipe, u) });
      if ((recipe.actions || []).length) directives.push({ method: 'RunCustomAction', type: 2, name: name('RunCustomAction'), group: P.group, description: about, code: storeActionCode(recipe, u) });
      const designerRows = designer(u, recipe, block, templates, newId);
      return { identity: u.identity, designer: designerRows,
        directives: directives.map(d => ({ ...d, body: directiveBody(d.code, newId(), d.method === 'GetNew' ? [] : recipe.source.storage === 'comment' ? ['Newtonsoft.Json'] : STORE_ASSEMBLIES) })) };
    }),
  };
}
