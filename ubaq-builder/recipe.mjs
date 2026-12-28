// The UBAQ Builder (ubaq-builder/recipe.mjs): the recipe: its defaults and the checks that refuse what can't be built.
// Options a later version adds are refused with J-UNSUPPORTED ("comes in a later version"), so recipes written now stay
// valid. Messages are shown to people: they say what is wrong and what to do, in words, without Epicor's internal names.
// A recipe made here carries `naming` (markers.mjs): the names its query is built under. A recipe without it is a query
// in the older marker format and keeps the names it was built with.
import { typeOf, representations, isName, nameFrom, baqFormat, BAQ_TYPES, NAME_VALUE_COLUMNS, storeFilters } from './derive.mjs';
import { signatureHash, signatureLines, typeWords } from './stamp.mjs';
import { toStored, ruleProblem, dateBound, NUMBER_TYPES, DATE_TYPES } from './store.mjs';
import { SOURCES } from './sources.mjs';
import { NAMING, profileOf } from './markers.mjs';

export const RECIPE_VERSION = 1;

// A refusal whose words name the product: its English template and values travel with it, so the builder shows it
// through its t() hook (builder.mjs tr), which a host rewrites; message is the template filled in, for other callers.
const fillIn = (text, values) => String(text).replace(/\{(\w+)\}/g, (m, k) => (values && k in values ? String(values[k]) : m));
const versionProblem = recipe => {
  const template = 'This recipe was written by the UBAQ Builder {was}; this is the UBAQ Builder {now}.', values = { was: recipe.builder, now: RECIPE_VERSION };
  return { code: 'J-VERSION', message: fillIn(template, values), at: 'builder', template, values };
};
// A naming this builder doesn't know would be built under the legacy names: refused instead.
const namingProblem = recipe => (recipe.naming != null && recipe.naming !== NAMING
  ? [{ code: 'J-NAMING', message: `Naming "${recipe.naming}" isn't one this builder knows.`, at: 'naming' }] : []);
export const CONSTANTS = ['CurrentCompany', 'CurrentUserID', 'CurrentPlant'];
export const EXECUTION_INFO = ['status', 'elapsed', 'outputsJson'];
// Members every UBAQ result row has, or that a typed row may have; a column can't take these names under any naming.
// `_id` and `_rev` are a store row's own fields.
export const RESERVED = ['RowMod', 'RowIdent', 'SysRowID', 'SysRevID', 'Table', 'RowState', 'Item', 'ItemArray', 'HasErrors', 'SpecifiedProperties', 'UserDefinedColumns', '_id', '_rev'];
/** The names a column of `recipe` can't take: RESERVED and the Row column of the recipe's own naming profile
 *  (markers.mjs). Only its own: a query in the older marker format reserves the legacy Row column's name and may have a column
 *  called BuilderRow, which was legal when it was built and stays legal. */
export const reservedFor = recipe => [...RESERVED, profileOf(recipe).rowColumn];
export const STORAGES = ['fileStore', 'comment'];

const baqOfField = t => { const s = String(t || '').toLowerCase(); return BAQ_TYPES.includes(s) ? s : s === 'logical' ? 'bit' : s === 'character' ? 'nvarchar' : s === 'integer' ? 'int' : 'nvarchar'; };

/** The default recipe for a description: inputs as parameters, scalars as columns, a typed tableset's main table as
 *  rows, datasets and anything else as name/value rows. `identity` overrides the defaults ({ queryId, … }). */
export const defaultRecipe = async (description, identity = {}) => {
  const used = new Set(), reserved = reservedFor({ naming: NAMING });
  const unique = n => { let s = n, i = 2; while (used.has(s.toLowerCase()) || reserved.includes(s)) s = n + i++; used.add(s.toLowerCase()); return s; };
  const inputs = description.inputs.map(p => {
    const ty = typeOf(p.type);
    if (ty.kind !== 'scalar' || !ty.input) return { name: p.name, as: 'fixed', value: '' };
    const id = unique(nameFrom(p.name, 'i'));
    return { name: p.name, as: 'parameter', parameter: id, label: id, required: !p.optional && !ty.nullable, default: '' };
  });
  used.clear();
  let hasRows = false;
  const outputs = description.outputs.map(p => {
    const ty = typeOf(p.type);
    if (ty.kind === 'scalar') return { name: p.name, as: 'columns', columns: [(n => ({ name: n, type: ty.baq, format: baqFormat(ty.baq), label: n }))(unique(nameFrom(p.name, 'o')))] };
    if (ty.kind === 'tableset') {
      const table = p.tables && (p.tables.find(t => t.name === p.top) || p.tables[0]);
      if (!table || hasRows) return { name: p.name, as: 'ignore' };
      hasRows = true;
      return { name: p.name, as: 'rows', table: table.name, shape: 'signature',
        columns: table.columns.filter(c => !reserved.includes(c.name)).map(c => { const n = unique(c.name); const type = baqOfField(c.type); return { from: c.name, name: n, type, format: c.format || baqFormat(type), label: c.label || c.name }; }) };
    }
    return { name: p.name, as: 'nameValue' };
  });
  // Name/value rows and table rows can't share one result; when both are present the table wins.
  if (hasRows) for (const o of outputs) if (o.as === 'nameValue') o.as = 'ignore';
  return {
    builder: RECIPE_VERSION,
    naming: NAMING,
    source: { kind: 'function', library: description.library, function: description.function },
    signature: await signatureHash(description),
    signatureLines: signatureLines(description),
    // A query ID is at most 30 characters (Ice.QueryHdr.QueryID is nvarchar(30)): UB_ and 27.
    identity: { queryId: identity.queryId || 'UB_' + nameFrom(description.function).slice(0, 27), description: identity.description || `${description.library}/${description.function} as a BAQ`, securityCode: identity.securityCode || '', shared: identity.shared !== false },
    granularity: 'single',
    inputs, outputs,
    updates: { mode: 'none' },
    customActions: [],
    extras: { executionInfo: ['status', 'elapsed'] },
    drift: { runtime: 'types' },
  };
}

/** A store column with the defaults filled in. */
export const storeColumn = (c) => ({ ...(c.id ? { id: c.id } : {}), name: c.name, type: c.type || 'nvarchar', format: c.format || baqFormat(c.type || 'nvarchar'), label: c.label || c.name,
  ...(c.key ? { key: true } : {}), ...(c.required || c.key ? { required: true } : {}), ...(c.default != null && c.default !== '' ? { default: String(c.default) } : {}), updatable: c.updatable !== false,
  ...(c.min != null && c.min !== '' ? { min: String(c.min) } : {}), ...(c.max != null && c.max !== '' ? { max: String(c.max) } : {}),
  ...(c.maxLength ? { maxLength: Number(c.maxLength) } : {}), ...(c.list ? { list: c.list } : {}), ...(c.filter ? { filter: true } : {}),
  ...(c.was && c.was.length ? { was: [...c.was] } : {}) });

const LIST_SOURCES = ['values', 'userCodes', 'baq'];
/** A column's rules: every reason they can't be built, as [code, message]. */
function columnRuleProblems(c) {
  const out = [], name = c.name;
  const numeric = NUMBER_TYPES.includes(c.type), dated = DATE_TYPES.includes(c.type);
  for (const k of ['min', 'max']) {
    if (c[k] == null || c[k] === '') continue;
    // Digits after a point, if there is one ("5." and ".5" aren't C# literals; the generated check writes them as is).
    if (numeric && !/^-?\d+(\.\d+)?$/.test(String(c[k]).trim())) out.push(['J-RULE', `${k === 'min' ? 'Minimum' : 'Maximum'} "${c[k]}" of "${name}" isn't a number (digits, with digits after a point: 5, 5.5, -0.5).`]);
    else if (dated && !dateBound(c[k]).ok) out.push(['J-RULE', `${k === 'min' ? 'Minimum' : 'Maximum'} "${c[k]}" of "${name}" isn't a date (yyyy-mm-dd) or today, today+N, today-N.`]);
    else if (!numeric && !dated) out.push(['J-RULE', `"${name}" is ${c.type}: only numbers and dates have a minimum and maximum.`]);
  }
  if (numeric && c.min && c.max && Number(c.min) > Number(c.max)) out.push(['J-RULE', `The minimum of "${name}" is above its maximum.`]);
  if (dated && c.min && c.max && dateBound(c.min).value && dateBound(c.max).value && dateBound(c.min).value > dateBound(c.max).value) out.push(['J-RULE', `The earliest date of "${name}" is after its latest.`]);
  if (c.maxLength != null && c.maxLength !== '') {
    if (c.type !== 'nvarchar') out.push(['J-RULE', `"${name}" is ${c.type}: only text has a maximum length.`]);
    else if (!(Number.isInteger(Number(c.maxLength)) && Number(c.maxLength) > 0)) out.push(['J-RULE', `The maximum length of "${name}" must be a whole number above 0.`]);
  }
  if (c.list) {
    const l = c.list;
    if (c.type === 'bit') out.push(['J-RULE', `"${name}" is a checkbox: it can't have a list.`]);
    else if (!LIST_SOURCES.includes(l.source)) out.push(['J-RULE', `The list of "${name}" must come from values, user codes or a BAQ.`]);
    else if (l.source === 'values') {
      const vals = l.values || [];
      if (!vals.length) out.push(['J-RULE', `The list of "${name}" has no values.`]);
      const seen = new Set();
      for (const v of vals) {
        const s = toStored(c.type, v.value);
        if (!s.ok || s.value === null || s.value === '') out.push(['J-RULE', `"${v.value}" in the list of "${name}" isn't a valid ${c.type}.`]);
        else if (seen.has(String(s.value))) out.push(['J-RULE', `"${v.value}" is in the list of "${name}" twice.`]);
        else seen.add(String(s.value));
      }
    } else if (l.source === 'userCodes' && !String(l.codeType || '').trim()) out.push(['J-RULE', `The list of "${name}" needs a user code type.`]);
    else if (l.source === 'baq' && (!isName(l.queryId) || !String(l.valueColumn || '').trim())) out.push(['J-RULE', `The list of "${name}" needs a BAQ ID and its value column.`]);
  }
  if (!out.length && c.default != null && c.default !== '') {
    const broken = ruleProblem(c, toStored(c.type, c.default).value);
    if (broken) out.push(['J-DEFAULT', `The default of "${name}" breaks its rules: ${broken}`]);
  }
  return out;
}

/** The recipe with its signature and lines computed from its columns (a store's "signature" is its column list). */
export const stampStore = async (recipe) => {
  const d = SOURCES.store.describe(recipe);
  return { ...recipe, signature: await signatureHash(d), signatureLines: signatureLines(d) };
}

/** The default recipe for a JSON store: one text key column unless `columns` are given. */
export const defaultStoreRecipe = async (identity = {}, columns) => {
  const queryId = identity.queryId || 'UB_Store';
  return stampStore({
    builder: RECIPE_VERSION,
    naming: NAMING,
    source: { kind: 'store', storage: 'fileStore', scope: 'company' },
    signature: '', signatureLines: [],
    identity: { queryId, description: identity.description || `${queryId} (a JSON store)`, securityCode: identity.securityCode || '', shared: identity.shared !== false },
    columns: (columns && columns.length ? columns : [{ name: 'Name', type: 'nvarchar', format: 'x(64)', label: 'Name', key: true }]).map(storeColumn),
    rules: { allowNew: true, allowDelete: true, deleteColumn: '', sort: [] },
    extras: { executionInfo: ['status', 'elapsed'] },
  });
}

/** A store recipe's refusals. */
function validateStore(recipe) {
  const out = [], add = (code, message, at = '') => out.push({ code, message, at });
  if (recipe.builder !== RECIPE_VERSION) out.push(versionProblem(recipe));
  out.push(...namingProblem(recipe));
  const src = recipe.source || {};
  if (!STORAGES.includes(src.storage || 'fileStore')) add('J-STORAGE', `Storage "${src.storage}" isn't one of ${STORAGES.join(', ')}.`, 'source.storage');
  if ((src.scope || 'company') !== 'company') add('J-UNSUPPORTED', `Scope "${src.scope}": data shared across companies isn't supported yet.`, 'source.scope');
  const id = recipe.identity && recipe.identity.queryId;
  if (!isName(id)) add('J-QUERYID', `Query ID "${id ?? ''}" must start with a letter and use only letters, digits and underscores.`, 'identity.queryId');
  else if (id.length > 30) add('J-QUERYID', `Query ID "${id}" has ${id.length} characters; Epicor allows at most 30.`, 'identity.queryId');
  for (const x of (recipe.extras && recipe.extras.executionInfo) || []) if (!['status', 'elapsed'].includes(x)) add('J-EXTRAS', `ExecutionInfo "${x}" isn't one of status, elapsed for a store.`, 'extras');
  const cols = recipe.columns || [], seen = new Map(), reserved = reservedFor(recipe);
  if (!cols.length) add('J-COLUMNS', 'A store needs at least one column.', 'columns');
  const rules = recipe.rules || {};
  for (const [i, c] of cols.entries()) {
    const at = `columns[${i}]`;
    if (!isName(c.name)) { add('J-NAME', `Column "${c.name ?? ''}" must start with a letter and use only letters, digits and underscores.`, at); continue; }
    if (reserved.includes(c.name)) add('J-RESERVED', `Column "${c.name}" is a name every result row already has.`, at);
    if (seen.has(c.name.toLowerCase())) add('J-CLASH', `Column "${c.name}" is used twice.`, at);
    seen.set(c.name.toLowerCase(), c);
    if (!BAQ_TYPES.includes(c.type)) { add('J-TYPE', `Column "${c.name}" type "${c.type}" isn't one of ${BAQ_TYPES.join(', ')}.`, at); continue; }
    if (c.key && !c.required) add('J-KEY', `Key column "${c.name}" must be required.`, at);
    if (c.key && c.updatable === false && rules.allowNew) add('J-KEY', `Key column "${c.name}" must be updatable, or new rows can't set it.`, at);
    if (c.default != null && c.default !== '' && !toStored(c.type, c.default).ok) add('J-DEFAULT', `Default "${c.default}" isn't a valid ${c.type} for column "${c.name}".`, at);
    else for (const [code, message] of columnRuleProblems(c)) add(code, message, at);
  }
  // Filter parameters need distinct names: a column "WidthFrom" and a filtered "Width" would clash.
  // Custom actions.
  const actionIds = new Set();
  for (const [i, a] of (recipe.actions || []).entries()) {
    const at = `actions[${i}]`, what = `Action "${a.id || ''}"`;
    if (!/^[A-Za-z][A-Za-z0-9]*$/.test(String(a.id || ''))) { add('J-ACTION', `${what}: the ID must start with a letter and use only letters and digits.`, at); continue; }
    if (actionIds.has(a.id.toLowerCase())) add('J-ACTION', `${what} is used twice.`, at);
    actionIds.add(a.id.toLowerCase());
    if (a.kind === 'set') {
      if (!(a.set || []).length) add('J-ACTION', `${what} sets no columns.`, at);
      for (const s of a.set || []) {
        const c = cols.find(x => x.name === s.column);
        if (!c) { add('J-ACTION', `${what} sets "${s.column}", which isn't a column.`, at); continue; }
        if (s.value === '' || s.value == null) { if (c.required || c.key) add('J-ACTION', `${what} empties "${c.name}", which is required.`, at); continue; }
        const v = toStored(c.type, s.value);
        if (!v.ok) add('J-ACTION', `${what}: "${s.value}" isn't a valid ${c.type} for "${c.name}".`, at);
        else if (ruleProblem(c, v.value)) add('J-ACTION', `${what}: ${ruleProblem(c, v.value)}`, at);
      }
    } else if (a.kind === 'duplicate') {
      if (!cols.some(c => c.key && c.type === 'nvarchar')) add('J-ACTION', `${what} duplicates rows, which needs a text key column (the copy's key gets " (copy)").`, at);
      if (!rules.allowNew) add('J-ACTION', `${what} duplicates rows, which needs new rows allowed.`, at);
    } else if (a.kind === 'delete') {
      if (rules.allowDelete === false) add('J-ACTION', `${what} deletes rows, which needs deletes allowed.`, at);
    } else if (a.kind === 'function') {
      if (!/^[A-Za-z_][\w-]*$/.test(String(a.library || '')) || !/^[A-Za-z_][\w-]*$/.test(String(a.function || ''))) add('J-ACTION', `${what} needs a library and a Function.`, at);
    } else add('J-ACTION', `${what}: the kind must be set, duplicate, delete or function.`, at);
  }
  // A column's old names (`was`) are read as it: they can't be another column's name.
  for (const [i, c] of cols.entries()) for (const w of c.was || []) {
    if (!isName(w)) add('J-NAME', `Old name "${w}" of column "${c.name}" isn't a valid name.`, `columns[${i}]`);
    else if (cols.some(x => x !== c && String(x.name).toLowerCase() === String(w).toLowerCase())) add('J-CLASH', `"${w}" is column "${c.name}"'s old name and another column's name; rename one of them.`, `columns[${i}]`);
  }
  const ids = new Set(cols.map(c => String(c.name).toLowerCase()));
  for (const p of storeFilters(cols.filter(c => isName(c.name)))) {
    if (ids.has(p.id.toLowerCase())) add('J-CLASH', `Filter parameter "${p.id}" is also a column's or another parameter's name; rename a column.`, 'columns');
    ids.add(p.id.toLowerCase());
  }
  if (cols.length && !cols.some(c => c.key)) add('J-KEY', 'A store needs at least one key column: it names a row to the people who use it.', 'columns');
  for (const [i, s] of (rules.sort || []).entries()) if (!seen.has(String(s).toLowerCase())) add('J-SORT', `Sort column "${s}" isn't a column.`, `rules.sort[${i}]`);
  if (rules.deleteColumn) {
    const c = seen.get(String(rules.deleteColumn).toLowerCase());
    if (!c) add('J-DELETECOL', `Delete column "${rules.deleteColumn}" isn't a column.`, 'rules.deleteColumn');
    else if (c.type !== 'bit') add('J-DELETECOL', `Delete column "${c.name}" must be a bit column.`, 'rules.deleteColumn');
    else if (c.key) add('J-DELETECOL', `Delete column "${c.name}" can't be a key.`, 'rules.deleteColumn');
    if (rules.allowDelete === false) add('J-DELETECOL', 'A delete column needs deletes allowed.', 'rules.deleteColumn');
  }
  return out;
}

/** A fixed value's text is valid for the input's type. */
export function fixedOk(value, netType) {
  const ty = typeOf(netType), v = String(value ?? '');
  if (v === '') return ty.ref || ty.nullable || ty.kind !== 'scalar' || ty.cs === 'string';
  if (ty.kind !== 'scalar') return false;
  switch (ty.cs) {
    case 'string': return true;
    case 'int': case 'short': case 'long': return /^-?\d+$/.test(v);
    case 'decimal': case 'double': case 'float': return /^-?\d+(\.\d+)?$/.test(v);
    case 'bool': return /^(true|false|1|0)$/i.test(v);
    case 'System.DateTime': return !Number.isNaN(Date.parse(v));
    case 'System.Guid': return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);
    default: return false;
  }
}

const P2 = 'a later version of the UBAQ Builder', P3 = 'a later version of the UBAQ Builder';

/** Every reason the recipe can't be built against this description: [{ code, message, at }]. Empty: buildable. */
export function validate(recipe, description) {
  if (recipe && recipe.source && recipe.source.kind === 'store') return validateStore(recipe);
  const out = [], add = (code, message, at = '') => out.push({ code, message, at });
  if (!description || description.found === false) { add('J-NOTFOUND', `The Function ${recipe?.source?.library}/${recipe?.source?.function} wasn't found, or you can't see it. Pick another Function, or ask for access to its library.`, 'source'); return out; }
  if (description.private) add('J-PRIVATE', `The Function ${description.library}/${description.function} is private, so a query can't call it. Make it public in its library, or pick another Function.`, 'source');
  if (description.disabled) add('J-DISABLED', `The Function ${description.library}/${description.function} is disabled, so the query can't call it. Enable it in Epicor Functions Maintenance, or pick another Function.`, 'source');
  if (recipe.builder !== RECIPE_VERSION) out.push(versionProblem(recipe));
  out.push(...namingProblem(recipe));
  if (!recipe.source || recipe.source.kind !== 'function') add('J-UNSUPPORTED', `Source "${recipe.source && recipe.source.kind}" comes in phase 4.`, 'source');
  else if (recipe.source.library !== description.library || recipe.source.function !== description.function) add('J-SOURCE', 'The recipe names a different Function than the description.', 'source');
  if ((recipe.granularity || 'single') !== 'single') add('J-UNSUPPORTED', `Granularity "${recipe.granularity}" comes in ${P2}.`, 'granularity');
  if (recipe.updates && recipe.updates.mode && recipe.updates.mode !== 'none') add('J-UNSUPPORTED', `Updates "${recipe.updates.mode}" come in ${P2}.`, 'updates');
  if ((recipe.customActions || []).length) add('J-UNSUPPORTED', `Custom actions come in ${P2}.`, 'customActions');
  const runtime = recipe.drift && recipe.drift.runtime || 'types';
  if (!['types', 'signature'].includes(runtime)) add('J-DRIFT', `Run-time drift check "${runtime}" isn't one of types, signature.`, 'drift');
  for (const x of (recipe.extras && recipe.extras.executionInfo) || []) if (!EXECUTION_INFO.includes(x)) add('J-EXTRAS', `ExecutionInfo "${x}" isn't one of ${EXECUTION_INFO.join(', ')}.`, 'extras');
  const id = recipe.identity && recipe.identity.queryId;
  if (!isName(id)) add('J-QUERYID', `Query ID "${id ?? ''}" must start with a letter and use only letters, digits and underscores.`, 'identity.queryId');
  else if (id.length > 30) add('J-QUERYID', `Query ID "${id}" has ${id.length} characters; Epicor allows at most 30.`, 'identity.queryId');

  const coverage = (list, sigs, what) => {
    const seen = new Map();
    for (const [i, x] of (list || []).entries()) {
      if (!sigs.some(s => s.name === x.name)) add('J-EXTRA', `The Function no longer has the ${what} ${x.name}. Use the new signature on the Source step.`, `${what}s[${i}]`);
      if (seen.has(x.name)) add('J-DUPLICATE', `${what} "${x.name}" appears twice.`, `${what}s[${i}]`);
      seen.set(x.name, x);
    }
    for (const s of sigs) if (!seen.has(s.name)) add('J-MISSING', `The Function has a new ${what}, ${s.name} (${typeWords(s.type)}), that this query doesn't have yet. Use the new signature on the Source step.`, `${what}s`);
  };
  coverage(recipe.inputs, description.inputs, 'input');
  coverage(recipe.outputs, description.outputs, 'output');

  const params = new Set();
  for (const [i, x] of (recipe.inputs || []).entries()) {
    const sig = description.inputs.find(s => s.name === x.name); if (!sig) continue;
    const ty = typeOf(sig.type), at = `inputs[${i}]`;
    if (x.as === 'rows' || x.as === 'column') { add('J-UNSUPPORTED', `Input "${x.name}" as ${x.as} comes in ${P2}.`, at); continue; }
    if (x.as === 'parameter') {
      if (ty.kind !== 'scalar' || !ty.input) add('J-TYPE', `Input "${x.name}" (${sig.type}) can't be a BAQ parameter; give it a fixed empty value.`, at);
      if (!isName(x.parameter)) add('J-NAME', `Parameter "${x.parameter ?? ''}" must start with a letter and use only letters, digits and underscores.`, at);
      else if (params.has(x.parameter.toLowerCase())) add('J-CLASH', `Parameter "${x.parameter}" is used twice.`, at);
      else params.add(x.parameter.toLowerCase());
    } else if (x.as === 'constant') {
      if (!CONSTANTS.includes(x.constant)) add('J-CONSTANT', `Constant "${x.constant ?? ''}" isn't one of ${CONSTANTS.join(', ')}.`, at);
      if (ty.cs !== 'string') add('J-TYPE', `Input "${x.name}" (${sig.type}) can't take a constant; constants are text.`, at);
    } else if (x.as === 'fixed') {
      if (!fixedOk(x.value, sig.type)) add('J-FIXED', `"${x.value ?? ''}" isn't a valid ${sig.type} for input "${x.name}".`, at);
    } else add('J-AS', `Input "${x.name}" as "${x.as}" isn't one of parameter, constant, fixed.`, at);
  }

  const columns = new Map(), reserved = reservedFor(recipe);
  const column = (c, at) => {
    if (!isName(c.name)) { add('J-NAME', `Column "${c.name ?? ''}" must start with a letter and use only letters, digits and underscores.`, at); return; }
    if (reserved.includes(c.name)) add('J-RESERVED', `Column "${c.name}" is a name every result row already has.`, at);
    if (columns.has(c.name.toLowerCase())) add('J-CLASH', `Column "${c.name}" is used twice.`, at);
    columns.set(c.name.toLowerCase(), c);
    if (c.type && !BAQ_TYPES.includes(c.type)) add('J-TYPE', `Column "${c.name}" type "${c.type}" isn't one of ${BAQ_TYPES.join(', ')}.`, at);
  };
  let rowsOutputs = 0, nameValue = 0;
  for (const [i, x] of (recipe.outputs || []).entries()) {
    const sig = description.outputs.find(s => s.name === x.name); if (!sig) continue;
    const ty = typeOf(sig.type), at = `outputs[${i}]`, allowed = representations(sig.type);
    if (x.as === 'separate' || x.as === 'join' || x.as === 'union') { add('J-UNSUPPORTED', `Output "${x.name}" as ${x.as} comes in ${P3}.`, at); continue; }
    if (x.shareInvocation) add('J-UNSUPPORTED', 'Sharing one call between built queries is off.', at);
    if (x.as === 'rows' && (ty.kind === 'dataset' || ty.kind === 'datatable')) { add('J-UNSUPPORTED', `Output "${x.name}" (${sig.type}) as rows comes in ${P3}; use nameValue or json now.`, at); continue; }
    if (x.as === 'json' && ty.kind === 'object') { add('J-TYPE', `Output "${x.name}" (${sig.type}) has no typed way to write JSON; use nameValue.`, at); continue; }
    if (!allowed.includes(x.as)) { add('J-TYPE', `Output "${x.name}" (${sig.type}) can't be "${x.as}" yet; it can be ${allowed.join(', ')}.`, at); continue; }
    if (x.as === 'columns') {
      if ((x.columns || []).length !== 1) { add('J-COLUMNS', `Output "${x.name}" as columns needs exactly one column.`, at); continue; }
      const c = x.columns[0]; column(c, at);
      const ok = c.type === ty.baq || c.type === 'nvarchar' || (ty.baq === 'datetime' && c.type === 'date');
      if (BAQ_TYPES.includes(c.type) && !ok) add('J-TYPE', `Output "${x.name}" (${sig.type}) can't be written to a ${c.type} column.`, at);
    } else if (x.as === 'rows') {
      rowsOutputs++;
      if (rowsOutputs > 1) add('J-UNSUPPORTED', `A second table output as rows (join or union) comes in ${P3}.`, at);
      if ((x.shape || 'signature') !== 'signature') add('J-UNSUPPORTED', `Shape "${x.shape}" comes in ${P3}.`, at);
      if (!x.table) add('J-TABLE', `Output "${x.name}" as rows needs a table.`, at);
      // The table and field names go into the C# as member names: always names, whether or not the host lists the tables.
      else if (!isName(x.table)) add('J-TABLE', `Table "${x.table}" must start with a letter and use only letters, digits and underscores.`, at);
      const table = sig.tables && sig.tables.find(t => t.name === x.table);
      if (sig.tables && x.table && !table) add('J-TABLE', `${sig.type} has no table "${x.table}".`, at);
      if (!(x.columns || []).length) add('J-COLUMNS', `Output "${x.name}" as rows needs at least one column.`, at);
      for (const c of x.columns || []) {
        column(c, at);
        if (!isName(c.from)) add('J-FIELD', `Field "${c.from ?? ''}" must start with a letter and use only letters, digits and underscores.`, at);
        else if (table && !table.columns.some(f => f.name === c.from)) add('J-FIELD', `${x.table} has no field "${c.from}".`, at);
      }
    } else if (x.as === 'json') column({ name: x.column || nameFrom(x.name, 'o'), type: 'nvarchar' }, at);
    else if (x.as === 'nameValue') nameValue++;
  }
  if (rowsOutputs && nameValue) add('J-SHAPE', 'Table rows and name/value rows can\'t share one result; set one of them to ignore or json.', 'outputs');
  if (nameValue) for (const c of NAME_VALUE_COLUMNS) if (columns.has(c.name.toLowerCase())) add('J-CLASH', `Column "${c.name}" is also a name/value column.`, 'outputs');
  return out;
}
