// The UBAQ Builder (ubaq-builder/store.mjs): the JSON store's document. One document per company holds the rows; every
// row has `_id` (a GUID) and `_rev`. The value rules per BAQ type are defined here once; generate.mjs's C# mirrors them.
// With comment storage (5.6) the document is a <data> block in the query's comment, below the recipe block.
import { sha256 } from './stamp.mjs';
import { profileOf, storeFileName, documentVersion, PROFILES } from './markers.mjs';

const DATA = /<data v="(\d+)" rev="(\d+)" hash="([^"]*)">\r?\n?([\s\S]*?)\r?\n?<\/data>/;

/** The comment's data block: { doc, rev, hash, modified }, or null when there is none. `error` when it isn't JSON. */
export const readDataBlock = async (comment) => {
  const m = DATA.exec(String(comment ?? ''));
  if (!m) return null;
  const inner = m[4].trim();
  const modified = 'sha256:' + await sha256(inner) !== m[3];
  try { return { doc: JSON.parse(inner), rev: Number(m[2]), hash: m[3], modified }; }
  catch (e) { return { doc: null, rev: Number(m[2]), hash: m[3], modified: true, error: String(e && e.message || e) }; }
}

/** The comment with its data block written from `doc` (compact JSON; the C# writes it the same way), after the
 *  recipe block; everything else is kept. */
export const writeDataBlock = async (comment, doc) => {
  const inner = JSON.stringify(doc);
  const block = `<data v="${STORE_VERSION}" rev="${Number(doc && doc.rev) || 0}" hash="sha256:${await sha256(inner)}">\n${inner}\n</data>`;
  const text = String(comment ?? '');
  return DATA.test(text) ? text.replace(DATA, () => block) : text.replace(/\s*$/, '') + '\n\n' + block;
}

/** The comment with its data block taken from `live` (the comment as stored now): a designer that saves the comment it
 *  loaded must not roll the data back. No block in `live`: `comment` as it is. */
export function keepLiveData(comment, live) {
  const m = DATA.exec(String(live ?? ''));
  if (!m) return String(comment ?? '');
  const text = String(comment ?? '');
  return DATA.test(text) ? text.replace(DATA, () => m[0]) : text.replace(/\s*$/, '') + '\n\n' + m[0];
}

export const STORE_VERSION = 1;
export const DATE_FORMAT = 'yyyy-MM-dd\'T\'HH:mm:ss'; // .NET custom format of every stored date (invariant, no offset)

/** The FileStore name of a store's document, under the naming of `recipe` (a recipe or a markers.mjs profile). Without
 *  one, the name every store in the older marker format has: a store's name never changes once it has rows. */
export const storeName = (company, queryId, recipe) => storeFileName(STORE_VERSION, company, queryId, recipe);
/** Every name a store's document may have, the given recipe's first: a reader that doesn't know the recipe tries each. */
export const storeNames = (company, queryId, recipe) => {
  const own = storeName(company, queryId, recipe);
  return [own, ...PROFILES.map(p => storeFileName(STORE_VERSION, company, queryId, p)).filter(n => n !== own)];
};

/** A document with no rows, its format version under the key of `recipe`'s naming. */
export const emptyDocument = (queryId, company, recipe) => ({ [profileOf(recipe).versionKey]: STORE_VERSION, kind: 'store', queryId, company, rev: 0, rows: [] });
/** A document's format version, whichever profile's key holds it (undefined when it has neither). */
export const storeVersionOf = doc => documentVersion(doc);

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const pad = n => String(n).padStart(2, '0');

/** A date as the stored text: `yyyy-MM-ddTHH:mm:ss`. Text with an offset or a `Z` is read as written (its clock time). */
function dateText(v) {
  const m = /^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2}))?(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?$/.exec(String(v).trim());
  if (!m) return null;
  const [, y, mo, d, h = '00', mi = '00', s = '00'] = m;
  const check = new Date(Date.UTC(+y, +mo - 1, +d, +h, +mi, +s));
  if (check.getUTCFullYear() !== +y || check.getUTCMonth() !== +mo - 1 || check.getUTCDate() !== +d || +h > 23 || +mi > 59 || +s > 59) return null;
  return `${y}-${mo}-${d}T${pad(+h)}:${pad(+mi)}:${pad(+s)}`;
}

/** A value as the document stores it for a BAQ type: `{ ok, value }`. null, undefined and (for non-text types) ''
 *  are NULL. Numbers may come as text; dates as any ISO date or date-time. */
export function toStored(type, v) {
  if (v === null || v === undefined) return { ok: true, value: null };
  if (v === '' && type !== 'nvarchar') return { ok: true, value: null };
  switch (type) {
    case 'nvarchar': return typeof v === 'string' ? { ok: true, value: v } : typeof v === 'number' || typeof v === 'boolean' ? { ok: true, value: String(v) } : { ok: false };
    case 'int': case 'bigint': {
      const n = typeof v === 'number' ? v : /^\s*-?\d+\s*$/.test(String(v)) ? Number(v) : NaN;
      // int: SQL's int range. bigint: what a JavaScript number holds exactly (2^53 - 1), not SQL's bigint range; a
      // larger value would be stored rounded, so it's refused (a platform limit of the browser side).
      const limit = type === 'int' ? 2147483647 : Number.MAX_SAFE_INTEGER;
      return Number.isInteger(n) && Math.abs(n) <= limit ? { ok: true, value: n } : { ok: false };
    }
    case 'decimal': {
      const n = typeof v === 'number' ? v : /^\s*-?(\d+(\.\d*)?|\.\d+)\s*$/.test(String(v)) ? Number(v) : NaN;
      return Number.isFinite(n) ? { ok: true, value: n } : { ok: false };
    }
    case 'bit':
      if (v === true || v === false) return { ok: true, value: v };
      if (v === 1 || v === 0) return { ok: true, value: v === 1 };
      if (/^(true|false|1|0)$/i.test(String(v))) return { ok: true, value: /^(true|1)$/i.test(String(v)) };
      return { ok: false };
    case 'date': case 'datetime': {
      const t = typeof v === 'string' ? dateText(v) : null;
      return t ? { ok: true, value: type === 'date' ? t.slice(0, 10) + 'T00:00:00' : t } : { ok: false };
    }
    case 'uniqueidentifier': return typeof v === 'string' && GUID.test(v) ? { ok: true, value: v.toLowerCase() } : { ok: false };
    default: return { ok: false };
  }
}

// ---- column rules ------------------------------------------------------------------------------

export const NUMBER_TYPES = ['int', 'bigint', 'decimal'];
export const DATE_TYPES = ['date', 'datetime'];
const RELATIVE = /^today\s*(?:([+-])\s*(\d+))?$/i;

/** A date bound: `yyyy-mm-dd`, or `today`, `today+30`, `today-7`. { ok, days } for relative ones, { ok, value } (the
 *  stored text) for absolute ones. */
export function dateBound(text) {
  const t = String(text ?? '').trim();
  const m = RELATIVE.exec(t);
  if (m) return { ok: true, days: m[1] ? (m[1] === '-' ? -1 : 1) * Number(m[2]) : 0 };
  const v = toStored('datetime', t);
  return v.ok && v.value ? { ok: true, value: v.value } : { ok: false };
}

/** A list's values, for a fixed list: [{ value, label }] with each value as stored. */
export const listValues = (column) => ((column.list && column.list.values) || []).map(v => ({ value: toStored(column.type, v.value).value, label: v.label || String(v.value) }));

/** Why a value (as stored, not null) breaks the column's rules: '' when it doesn't. `today` is `yyyy-mm-dd` (the
 *  directive uses the server's date). Only fixed lists are checked here; user codes and BAQ lists are checked on save. */
export function ruleProblem(column, value, today = new Date().toISOString().slice(0, 10)) {
  if (value === null || value === undefined || value === '') return '';
  const name = column.label || column.name;
  if (NUMBER_TYPES.includes(column.type)) {
    if (column.min != null && column.min !== '' && value < Number(column.min)) return `${name} must be at least ${column.min}.`;
    if (column.max != null && column.max !== '' && value > Number(column.max)) return `${name} must be at most ${column.max}.`;
  }
  if (DATE_TYPES.includes(column.type)) {
    const bound = b => { const d = dateBound(b); if (!d.ok) return null; if (d.value) return d.value; const x = new Date(today + 'T00:00:00Z'); x.setUTCDate(x.getUTCDate() + d.days); return x.toISOString().slice(0, 10) + 'T00:00:00'; };
    const v = column.type === 'date' ? String(value).slice(0, 10) + 'T00:00:00' : String(value);
    const lo = column.min ? bound(column.min) : null, hi = column.max ? bound(column.max) : null;
    if (lo && v < lo) return `${name} must be on or after ${column.min}.`;
    if (hi && v > (column.type === 'datetime' && dateBound(column.max).days !== undefined ? hi.slice(0, 10) + 'T23:59:59' : hi)) return `${name} must be on or before ${column.max}.`;
  }
  if (column.type === 'nvarchar' && column.maxLength && String(value).length > Number(column.maxLength)) return `${name} can be at most ${column.maxLength} characters.`;
  if (column.list && column.list.source === 'values') {
    const ok = listValues(column).some(v => (NUMBER_TYPES.includes(column.type) ? Number(v.value) === Number(value) : v.value === value));
    if (!ok) return `${name} must be one of: ${listValues(column).map(v => v.label).join(', ')}.`;
  }
  return '';
}

/** A stored row's values for the recipe's columns only (missing = null); `_id` and `_rev` kept. Fields the recipe no
 *  longer has are left out here and kept in the document. */
export function rowsFromDocument(doc, columns) {
  return ((doc && doc.rows) || []).filter(r => r && typeof r === 'object').map(r => {
    const out = { _id: r._id, _rev: r._rev };
    for (const c of columns) out[c.name] = r[c.name] === undefined ? null : r[c.name];
    return out;
  });
}

const keyText = (row, keys) => keys.map(k => JSON.stringify(row[k] ?? null)).join('\u001f');

/** Checks rows (plain objects, e.g. pasted JSON) against a store recipe's columns: every problem as
 *  { row, column, message }. Keys must be present and unique; required columns filled; values valid for their type. */
export function checkRows(rows, columns) {
  const out = [];
  if (!Array.isArray(rows)) return [{ row: -1, column: '', message: 'The rows must be a JSON array of objects.' }];
  const keys = columns.filter(c => c.key).map(c => c.name), seen = new Map();
  rows.forEach((r, i) => {
    if (!r || typeof r !== 'object' || Array.isArray(r)) { out.push({ row: i, column: '', message: `Row ${i + 1} isn't an object.` }); return; }
    const stored = {};
    for (const c of columns) {
      const v = toStored(c.type, r[c.name]);
      if (!v.ok) { out.push({ row: i, column: c.name, message: `Row ${i + 1}: "${r[c.name]}" isn't a valid ${c.type} for ${c.name}.` }); continue; }
      stored[c.name] = v.value;
      if ((c.required || c.key) && (v.value === null || v.value === '')) out.push({ row: i, column: c.name, message: `Row ${i + 1}: ${c.name} is required.` });
      const broken = ruleProblem(c, v.value);
      if (broken) out.push({ row: i, column: c.name, message: `Row ${i + 1}: ${broken}` });
    }
    for (const k of Object.keys(r)) if (!columns.some(c => c.name === k)) out.push({ row: i, column: k, message: `Row ${i + 1}: there is no column ${k}.` });
    if (keys.length) {
      const kt = keyText(stored, keys);
      if (seen.has(kt)) out.push({ row: i, column: keys[0], message: `Row ${i + 1} has the same key as row ${seen.get(kt) + 1}.` });
      else seen.set(kt, i);
    }
  });
  return out;
}

/** A document from rows checkRows() accepted: each row gets `_id` from newId() and `_rev` 1; empty values take the
 *  column's default. `recipe` picks the document's version key (emptyDocument). */
export function documentFromRows(rows, columns, newId, { queryId, company, user = '', at = '', recipe } = {}) {
  const doc = { ...emptyDocument(queryId, company, recipe), rev: 1, updatedBy: user, updatedAt: at };
  doc.rows = (rows || []).map(r => {
    const out = { _id: newId(), _rev: 1 };
    for (const c of columns) {
      let v = toStored(c.type, r[c.name]).value;
      if ((v === null || (v === '' && c.type !== 'nvarchar')) && c.default != null && c.default !== '') v = toStored(c.type, c.default).value;
      out[c.name] = v;
    }
    return out;
  });
  return doc;
}

/** Whether a document can be this query's: null when it can, else 'not-store' or 'other-query'. The yes or no; it
 *  never depends on wording. */
export function documentStatus(doc, queryId, company) {
  if (!doc || typeof doc !== 'object' || doc.kind !== 'store' || !Array.isArray(doc.rows)) return 'not-store';
  if (doc.queryId !== queryId || doc.company !== company) return 'other-query';
  return null;
}
/** Why a document can't be this query's: '' when it can. `tr(english, values)` words it (the builder passes its t()
 *  hook, which a host rewrites); by default the English template filled in. A wording that comes back empty falls back
 *  to the English, so a problem is never read as none: use documentStatus for the yes or no. */
const fillIn = (text, values) => String(text).replace(/\{(\w+)\}/g, (m, k) => (values && k in values ? String(values[k]) : m));
export function documentProblem(doc, queryId, company, tr = fillIn) {
  const status = documentStatus(doc, queryId, company);
  if (!status) return '';
  const [english, values] = status === 'not-store' ? ['This isn\'t a UBAQ Builder store document.', undefined] : ['This document belongs to {queryId} in {company}.', { queryId: doc.queryId, company: doc.company }];
  const said = typeof tr === 'function' ? tr(english, values) : '';
  return typeof said === 'string' && said.trim() ? said : fillIn(english, values);
}
