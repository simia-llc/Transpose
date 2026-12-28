// The UBAQ Builder (ubaq-builder/derive.mjs): the type map and derive(), which turns a recipe and a description into
// what the built UBAQ will have: its parameters, its columns and how its rows are made (or, for a store, how it stores
// them). The builder's live preview shows this, and generate() builds from it.
import { profileOf, UBAQ_BUILDER } from './markers.mjs';

// Formats are Transpose's BAQ writer's (src/baq/write.cs BaqType), so the builder invents no numbers.
const BAQ = {
  nvarchar: { format: 'x(1000)', cs: 'string' },
  int: { format: '->>,>>>,>>9', cs: 'int' },
  bigint: { format: '->,>>>,>>>,>>>,>>>,>>>,>>9', cs: 'long' },
  decimal: { format: '->>>,>>>,>>9.99999', cs: 'decimal' },
  bit: { format: 'yes/no', cs: 'bool' },
  date: { format: '{date}', cs: 'System.DateTime' },
  datetime: { format: '{datetime}', cs: 'System.DateTime' },
  uniqueidentifier: { format: 'x(36)', cs: 'System.Guid' },
};
export const BAQ_TYPES = Object.keys(BAQ);
export const baqFormat = type => (BAQ[type] || BAQ.nvarchar).format;
export const baqCs = type => (BAQ[type] || BAQ.nvarchar).cs;

// .NET signature type -> scalar facts. `cs` is the C# type, `baq` the column and parameter type, `parse` the C# that
// reads the parameter text `t` (invariant culture: the generated code's `<ub>Invariant`, where `ub` is the identifier
// prefix of the recipe's naming profile, markers.mjs; the current profile's when it isn't given).
const SCALARS = {
  'System.String': { cs: 'string', baq: 'nvarchar', ref: true, parse: t => t },
  'System.Int32': { cs: 'int', baq: 'int', parse: (t, ub = UBAQ_BUILDER.id) => `int.Parse(${t}, ${ub}Invariant)` },
  'System.Int16': { cs: 'short', baq: 'int', parse: (t, ub = UBAQ_BUILDER.id) => `short.Parse(${t}, ${ub}Invariant)` },
  'System.Int64': { cs: 'long', baq: 'bigint', parse: (t, ub = UBAQ_BUILDER.id) => `long.Parse(${t}, ${ub}Invariant)` },
  'System.Decimal': { cs: 'decimal', baq: 'decimal', parse: (t, ub = UBAQ_BUILDER.id) => `decimal.Parse(${t}, System.Globalization.NumberStyles.Number, ${ub}Invariant)` },
  'System.Double': { cs: 'double', baq: 'decimal', parse: (t, ub = UBAQ_BUILDER.id) => `double.Parse(${t}, System.Globalization.NumberStyles.Float, ${ub}Invariant)` },
  'System.Single': { cs: 'float', baq: 'decimal', parse: (t, ub = UBAQ_BUILDER.id) => `float.Parse(${t}, System.Globalization.NumberStyles.Float, ${ub}Invariant)` },
  'System.Boolean': { cs: 'bool', baq: 'bit', parse: t => `(string.Equals(${t}, "true", StringComparison.OrdinalIgnoreCase) || ${t} == "1")` },
  'System.DateTime': { cs: 'System.DateTime', baq: 'datetime', parse: (t, ub = UBAQ_BUILDER.id) => `System.DateTime.Parse(${t}, ${ub}Invariant, System.Globalization.DateTimeStyles.RoundtripKind)` },
  'System.Guid': { cs: 'System.Guid', baq: 'uniqueidentifier', parse: t => `System.Guid.Parse(${t})` },
  'System.Byte[]': { cs: 'byte[]', baq: 'nvarchar', ref: true, noInput: true },
};

/** What the builder knows about a signature type: `kind` is scalar, tableset (a typed Epicor tableset), dataset, datatable or
 *  object (anything else, written as text). */
export function typeOf(netType) {
  let t = String(netType || '').trim(), nullable = false;
  const m = /^System\.Nullable`1\[\[?([^,\]]+).*\]$/.exec(t);
  if (m) { t = m[1]; nullable = true; } else if (t.endsWith('?')) { t = t.slice(0, -1); nullable = true; }
  const s = SCALARS[t];
  if (s) return { kind: 'scalar', net: t, nullable, cs: s.cs, baq: s.baq, ref: !!s.ref, input: !s.noInput, parse: s.parse || null };
  if (t === 'System.Data.DataSet') return { kind: 'dataset', net: t, cs: 'System.Data.DataSet', ref: true, input: false };
  if (t === 'System.Data.DataTable') return { kind: 'datatable', net: t, cs: 'System.Data.DataTable', ref: true, input: false };
  if (/^(Erp|Ice)\.Tablesets\.\w+Tableset$/.test(t)) return { kind: 'tableset', net: t, cs: t, ref: true, input: false };
  return { kind: 'object', net: t, cs: 'object', ref: true, input: false };
}

/** The representations an output of this type may have in phase 1, the default first. */
export function representations(netType) {
  const k = typeOf(netType).kind;
  if (k === 'scalar') return ['columns', 'json', 'nameValue', 'ignore'];
  if (k === 'tableset') return ['rows', 'ignore'];
  if (k === 'dataset' || k === 'datatable') return ['nameValue', 'json', 'ignore'];
  return ['nameValue', 'ignore'];
}

// The columns a nameValue output adds (one row per scalar, or per cell of a table). Names avoid the row's own members.
export const NAME_VALUE_COLUMNS = [
  { name: 'Seq', type: 'int', label: 'Seq' },
  { name: 'OutputName', type: 'nvarchar', label: 'Output' },
  { name: 'ValueType', type: 'nvarchar', label: 'Type' },
  { name: 'Value', type: 'nvarchar', label: 'Value' },
  { name: 'TableName', type: 'nvarchar', label: 'Table' },
  { name: 'RowNumber', type: 'int', label: 'Row' },
  { name: 'ColumnName', type: 'nvarchar', label: 'Column' },
];

/** BAQ parameter IDs and column names: a letter, then letters, digits and underscores. */
export const isName = s => /^[A-Za-z][A-Za-z0-9_]*$/.test(String(s || ''));
/** A default name from a signature name: iRequest -> Request, oTotal -> Total, anything else cleaned. */
export function nameFrom(argument, prefix) {
  let s = String(argument || '');
  if (prefix && s.length > 1 && s[0] === prefix && /[A-Z]/.test(s[1])) s = s.slice(1);
  s = s.replace(/[^A-Za-z0-9_]/g, '_');
  if (!/^[A-Za-z]/.test(s)) s = 'X' + s;
  return s;
}

const byName = list => new Map((list || []).map(x => [x.name, x]));

/** How a store column filters: equals for keys, lists, bits and GUIDs; contains for other text; a
 *  from/to pair for other numbers and dates. */
export const filterKind = c => (c.key || c.list || c.type === 'bit' || c.type === 'uniqueidentifier' ? 'eq' : c.type === 'nvarchar' ? 'contains'
  : ['int', 'bigint', 'decimal', 'date', 'datetime'].includes(c.type) ? 'range' : 'eq');

/** A store's filter parameters: optional, blank = everything. `op` is eq, contains, from or to; `column` the column. */
export function storeFilters(columns) {
  const out = [];
  const param = (c, id, op, label) => out.push({ id, type: c.type === 'datetime' ? 'date' : c.type, format: baqFormat(c.type === 'datetime' ? 'date' : c.type), label,
    mandatory: false, default: '', from: c.name, column: c.name, op });
  for (const c of columns.filter(x => x.filter)) {
    const label = c.label || c.name, kind = filterKind(c);
    // A parameter never takes a column's own name: a parameter and a column editor with one DataSource make BAQ
    // Designer's save fail.
    if (kind === 'range') { param(c, c.name + 'From', 'from', `${label} from`); param(c, c.name + 'To', 'to', `${label} to`); }
    else if (kind === 'contains') param(c, c.name + 'Has', 'contains', `${label} contains`);
    else param(c, c.name + 'Is', 'eq', `${label} is`);
  }
  return out;
}

/** The built UBAQ(s): parameters, columns, how rows are made, and the side tables every UBAQ result has. Inputs and
 *  outputs the recipe doesn't cover are skipped here; validate() reports them. */
export function derive(recipe, description) {
  if (recipe.source && recipe.source.kind === 'store') {
    // A store: no parameters; the recipe's columns; Rev, Rows and Bytes always in ExecutionInfo.
    const extras = (recipe.extras && recipe.extras.executionInfo) || [];
    return { ubaqs: [{
      identity: recipe.identity, mode: 'store', rowsFrom: null, parameters: storeFilters(recipe.columns || []),
      columns: (recipe.columns || []).map(c => ({ name: c.name, type: c.type || 'nvarchar', format: c.format || baqFormat(c.type), label: c.label || c.name,
        key: !!c.key, required: !!(c.required || c.key), updatable: c.updatable !== false, default: c.default == null ? '' : String(c.default), from: null, field: null,
        id: c.id || c.name, min: c.min == null ? '' : String(c.min), max: c.max == null ? '' : String(c.max), maxLength: Number(c.maxLength) || 0, list: c.list || null, filter: !!c.filter,
        was: c.was || [] })).concat(recipe.rules && recipe.rules.showRowId
        // The Row column: the row's "<id>:<rev>", read-only, for consumers that don't pass RowIdent back. Its name is the
        // recipe's naming profile's.
        ? [{ name: profileOf(recipe).rowColumn, type: 'nvarchar', format: 'x(50)', label: 'Row', key: false, required: false, updatable: false, default: '', from: null, field: null,
          id: profileOf(recipe).rowColumn, min: '', max: '', maxLength: 0, list: null, filter: false, was: [], system: true }] : []),
      sideTables: {
        ExecutionInfo: [...extras.includes('status') ? ['Status', 'ErrorCode', 'Message'] : [], ...extras.includes('elapsed') ? ['Elapsed'] : [], 'Rev', 'Rows', 'Bytes'],
        Errors: ['ErrorType', 'ErrorText', 'TableName', 'FieldName', 'ErrorRowIdent'],
      },
    }] };
  }
  const ins = byName(description && description.inputs);
  const parameters = [], columns = [];
  for (const i of recipe.inputs || []) {
    if (i.as !== 'parameter') continue;
    const sig = ins.get(i.name); const ty = typeOf(sig && sig.type);
    const type = ty.kind === 'scalar' ? (ty.baq === 'datetime' ? 'date' : ty.baq) : 'nvarchar';
    parameters.push({ id: i.parameter, type, format: baqFormat(type), label: i.label || i.parameter, mandatory: !!i.required, default: i.default == null ? '' : String(i.default), from: i.name });
  }
  let mode = 'single', rowsFrom = null;
  for (const o of recipe.outputs || []) {
    if (o.as === 'rows') { mode = 'rows'; rowsFrom = rowsFrom || o.name; }
    else if (o.as === 'nameValue' && mode === 'single') mode = 'nameValue';
  }
  for (const o of recipe.outputs || []) {
    if (o.as === 'rows' && o.name === rowsFrom || o.as === 'columns' || o.as === 'json')
      for (const c of o.as === 'json' ? [{ name: (o.column || nameFrom(o.name, 'o')), type: 'nvarchar', label: o.label || o.name }] : (o.columns || []))
        columns.push({ name: c.name, type: c.type || 'nvarchar', format: c.format || baqFormat(c.type), label: c.label || c.name, from: o.name, field: c.from || null });
  }
  if (mode === 'nameValue') for (const c of NAME_VALUE_COLUMNS) columns.push({ ...c, format: baqFormat(c.type), from: null, field: null });
  return {
    ubaqs: [{
      identity: recipe.identity,
      mode, rowsFrom,
      parameters, columns,
      sideTables: {
        ExecutionInfo: [...((recipe.extras && recipe.extras.executionInfo) || []).includes('status') ? ['Status', 'ErrorCode', 'Message'] : [],
          ...((recipe.extras && recipe.extras.executionInfo) || []).includes('elapsed') ? ['Elapsed'] : [],
          ...((recipe.extras && recipe.extras.executionInfo) || []).includes('outputsJson') ? ['Outputs'] : []],
        Errors: ['ErrorType', 'ErrorText', 'TableName', 'FieldName', 'ErrorRowIdent'],
      },
    }],
  };
}
