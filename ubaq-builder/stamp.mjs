// The UBAQ Builder (ubaq-builder/stamp.mjs): the recipe block in the BAQ comment, the signature lines and hash, and
// drift (5.7). Hashes are SHA-256, lower-case hex, computed in JS only; the generated C# compares lines, never hashes.
import { UBAQ_BUILDER, RECIPE_BLOCK, profileOf, stripHeaders } from './markers.mjs';

/** The header above the recipe block of a query the builder makes now (markers.mjs HEADERS has every one). */
export const HEADER = UBAQ_BUILDER.header;
const BLOCK = RECIPE_BLOCK;

const TYPE_WORDS = {
  'System.String': 'text', 'System.Char': 'text', 'System.Byte': 'whole number', 'System.Int16': 'whole number', 'System.Int32': 'whole number',
  'System.Int64': 'whole number', 'System.Decimal': 'number', 'System.Double': 'number', 'System.Single': 'number', 'System.Boolean': 'true or false',
  'System.DateTime': 'date and time', 'System.Guid': 'GUID', 'System.Data.DataSet': 'data set', 'System.Data.DataTable': 'data table',
};
/** A Function parameter's type in words ("text", "whole number"…): an English phrase for a host's t(). A type without
 *  a phrase (a tableset, say) is its own short name. A nullable type reads as its base type. */
export function typeWords(type) {
  const s = String(type || '').trim();
  const base = (/^System\.Nullable`1\[\[?([^\],]+)/.exec(s) || [])[1] || s.replace(/\?$/, '');
  return TYPE_WORDS[base] || base.split('.').pop() || s;
}

/** A drift in words: one { template, values } per difference, English templates for a host's t() (`{name}`
 *  placeholders filled after translation). Inputs and outputs are named as such; a type is in words (typeWords). */
export function driftWords(d) {
  const parse = l => { const [dir, order, name, type, optional] = String(l).split('|'); return { dir, order, name, type, optional }; };
  const out = [], add = (template, values) => out.push({ template, values });
  const kind = p => (p.dir === 'out' ? 'output' : p.dir === 'in' ? 'input' : '');
  const raw = l => add('Changed: {line}', { line: l });
  for (const l of d.added || []) { const p = parse(l); if (kind(p)) add(`New ${kind(p)} {name} ({type})`, { name: p.name, type: typeWords(p.type) }); else raw(l); }
  for (const l of d.removed || []) { const p = parse(l); if (kind(p)) add(`The ${kind(p)} {name} ({type}) is gone`, { name: p.name, type: typeWords(p.type) }); else raw(l); }
  for (const c of d.changed || []) {
    const a = parse(c.was), b = parse(c.now), k = kind(b);
    if (!k) { raw(c.now); continue; }
    const Name = k === 'input' ? 'Input' : 'Output';
    if (a.type !== b.type) add(`${Name} {name} changed from {was} to {now}`, { name: b.name, was: typeWords(a.type), now: typeWords(b.type) });
    if (a.optional !== b.optional) add(b.optional === 'true' ? `${Name} {name} is now optional` : `${Name} {name} is now required`, { name: b.name });
    if (a.order !== b.order) add(`${Name} {name} moved from position {was} to {now}`, { name: b.name, was: a.order, now: b.order });
  }
  return out;
}

/** One line per parameter: `<in|out>|<order>|<name>|<type>|<optional>`. A store: one line per column,
 *  `col|<name>|<type>|<key>|<required>`. One format each, defined once. */
export function signatureLines(description) {
  if (description && description.kind === 'store') return (description.columns || []).map(c => `col|${c.name}|${c.type}|${c.key ? 'key' : ''}|${c.required || c.key ? 'required' : ''}`);
  const line = (dir, p) => `${dir}|${p.order}|${p.name}|${p.type}|${p.optional ? 'true' : 'false'}`;
  return [...(description.inputs || []).map(p => line('in', p)), ...(description.outputs || []).map(p => line('out', p))];
}
const sortedLines = lines => [...lines].sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));

export const sha256 = async (text) => {
  const bytes = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(text));
  return [...new Uint8Array(bytes)].map(b => b.toString(16).padStart(2, '0')).join('');
}

/** `sha256:` of `library|function` (a store: `store|<queryId>`), a newline, then the signature lines sorted and
 *  newline-joined. */
export const signatureHash = async (description) => {
  const head = description.kind === 'store' ? `store|${description.queryId}` : `${description.library}|${description.function}`;
  return 'sha256:' + await sha256(head + '\n' + sortedLines(signatureLines(description)).join('\n'));
}

// The recipe's keys in schema order, so the block reads the same however the recipe was made.
const ORDER = ['builder', 'naming', 'source', 'signature', 'signatureLines', 'identity', 'columns', 'rules', 'actions', 'granularity', 'inputs', 'outputs', 'updates', 'customActions', 'extras', 'drift'];
export function canonical(recipe) {
  const out = {};
  for (const k of ORDER) if (k in recipe) out[k] = recipe[k];
  for (const k of Object.keys(recipe)) if (!(k in out)) out[k] = recipe[k];
  return out;
}

/** Reads a comment: the user's notes (text above the block, without the builder's header, whichever profile wrote it),
 *  the recipe, and whether the block was edited by hand (`modified`). No block: `recipe` null. A block that isn't JSON:
 *  `error`. */
export const readBlock = async (comment) => {
  const text = String(comment ?? '');
  const m = BLOCK.exec(text);
  if (!m) return { notes: text.trim(), recipe: null, hash: '', modified: false, version: 0 };
  const notes = stripHeaders(text.slice(0, m.index));
  const inner = m[3].trim();
  const modified = 'sha256:' + await sha256(inner) !== m[2];
  try { return { notes: notes.trim(), recipe: JSON.parse(inner), hash: m[2], modified, version: Number(m[1]) }; }
  catch (e) { return { notes: notes.trim(), recipe: null, hash: m[2], modified: true, version: Number(m[1]), error: String(e && e.message || e) }; }
}

/** The comment with its block rewritten from `recipe`, under the header of the recipe's profile; the notes above it and
 *  everything after it (a store's data block) are kept. */
export const writeBlock = async (comment, recipe) => {
  const text = String(comment ?? '');
  const { notes } = await readBlock(text);
  const m = BLOCK.exec(text);
  const after = m ? text.slice(m.index + m[0].length).trim() : '';
  const inner = JSON.stringify(canonical(recipe), null, 2);
  return (notes ? notes + '\n\n' : '') + profileOf(recipe).header + '\n\n' + `<recipe v="${recipe.builder || 1}" hash="sha256:${await sha256(inner)}">\n${inner}\n</recipe>`
    + (after ? '\n\n' + after : '');
}

/** What changed in the Function since the recipe was built, from its signature lines. `same` is true when nothing did. */
export function drift(recipe, description) {
  // Nothing external can change under a store.
  if ((recipe && recipe.source && recipe.source.kind) === 'store') return { same: true, added: [], removed: [], changed: [], shapes: [] };
  const key = l => l.split('|')[0] + '|' + l.split('|')[2];
  const was = new Map((recipe.signatureLines || []).map(l => [key(l), l]));
  const now = new Map(signatureLines(description).map(l => [key(l), l]));
  const added = [...now.keys()].filter(k => !was.has(k)).map(k => now.get(k));
  const removed = [...was.keys()].filter(k => !now.has(k)).map(k => was.get(k));
  const changed = [...now.keys()].filter(k => was.has(k) && was.get(k) !== now.get(k)).map(k => ({ was: was.get(k), now: now.get(k) }));
  return { same: !added.length && !removed.length && !changed.length, added, removed, changed, shapes: [] };
}
