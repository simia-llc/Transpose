// The UBAQ Builder (ubaq-builder/builder.mjs): the builder's screens, shipped like Quill's editor. It owns the steps and
// the generate sequence and asks the host (ubaq-builder/host.d.mts) for every Epicor call. Hand-built DOM,
// `--ubaq-builder-*` CSS variables (ubaq-builder/ubaq-builder.css), every string through `t`.
import { SOURCES, builtQueriesQuery, readBuiltQueries } from './sources.mjs';
import { defaultRecipe, defaultStoreRecipe, stampStore, validate, CONSTANTS, EXECUTION_INFO, reservedFor } from './recipe.mjs';
import { derive, typeOf, representations, BAQ_TYPES, baqFormat, nameFrom, filterKind } from './derive.mjs';
import { generate, directiveBody } from './generate.mjs';
import { readBlock, writeBlock, drift, driftWords, signatureHash, signatureLines } from './stamp.mjs';
import { storeName, storeNames, emptyDocument, checkRows, documentFromRows, documentStatus, readDataBlock, toStored, NUMBER_TYPES, DATE_TYPES } from './store.mjs';
import { UBAQ_BUILDER, NAMING, profileOf, withNaming, directiveName, directiveMethod, isBuilderDirective, builtWithBuilder } from './markers.mjs';

const columnHasRules = c => !!(c.min || c.max || c.maxLength || c.list || c.filter);
/** A store recipe whose columns all have a permanent id; an old column's id is its name. */
/** Every parameter of a store's query, blank (all rows): the builder's own reads. */
const blankFor = r => (r && r.source && r.source.kind === 'store' ? derive(r, null).ubaqs[0].parameters.map(p => ({ id: p.id, type: p.type, value: '' })) : []);
const withIds = r => (r && r.columns ? { ...r, columns: r.columns.map(c => (c.id ? c : { ...c, id: c.name })) } : r);
import { highlight } from '../quill/highlight.mjs';

export const STEPS = ['Source', 'Inputs', 'Outputs', 'Identity', 'Preview', 'Generate'];
export const STORE_STEPS = ['Source', 'Columns', 'Rules', 'Identity', 'Preview', 'Generate'];
/** Codes that mean the Function's signature changed under the recipe: fixed on the Source step by "Use the new
 *  signature", never on Inputs or Outputs (a new parameter isn't listed there until the signature is adopted). */
const SIGNATURE_CODES = ['J-MISSING', 'J-EXTRA'];

/** The step where a problem is fixed: a problem ({ code, at } from recipe.mjs validate), or its `at` alone, to a step
 *  name of `steps`, or '' when no step edits it (a recipe from a newer builder, an unknown naming). Every problem
 *  shown gets a button to its step, so nobody has to search the steps for the field a problem names. */
export function stepOfProblem(problem, steps) {
  const p = typeof problem === 'object' && problem ? problem : { at: problem };
  const a = String(p.at || '');
  const name = SIGNATURE_CODES.includes(p.code) ? 'Source'
    : /^(identity|extras|drift)\b/.test(a) ? 'Identity'
    : /^inputs?\b/.test(a) ? 'Inputs'
      : /^outputs?\b/.test(a) ? 'Outputs'
        : /^columns\b/.test(a) ? 'Columns'
          : /^(rules|actions|source\.storage)\b/.test(a) ? 'Rules'
            : /^(source|granularity|updates|customActions)\b/.test(a) ? 'Source' : '';
  return steps.includes(name) ? name : '';
}

/** Where a problem's Fix button puts the focus: the `data-at` of the field to focus (the builder marks its fields so),
 *  and for a column's rule the column whose Rules card opens. */
export function focusOfProblem(problem) {
  const p = typeof problem === 'object' && problem ? problem : { at: problem };
  if (SIGNATURE_CODES.includes(p.code)) return { at: 'signature' };
  const at = String(p.at || ''), col = /^columns\[(\d+)\]$/.exec(at);
  if (col && (p.code === 'J-RULE' || p.code === 'J-DEFAULT')) return { at: `columns[${col[1]}].rules`, rule: Number(col[1]) };
  return { at };
}

/** The element to focus for a `data-at` target inside `root`: that field, else the first field whose `data-at` starts
 *  with the target's base (`inputs` for `inputs[2]`, `rules.sort` for `rules.sort[0]`), else null. */
export function fieldFor(root, at) {
  if (!root || !at) return null;
  const all = [...root.querySelectorAll('[data-at]')];
  const exact = all.find(e => e.getAttribute('data-at') === at);
  if (exact) return exact;
  const base = at.replace(/\[.*$/, '');
  return all.find(e => e.getAttribute('data-at').startsWith(base)) || null;
}

/** The GetList directive's name in a query the builder makes now (markers.mjs directiveName for either naming). */
export const DIRECTIVE_NAME = directiveName('GetList', UBAQ_BUILDER);
/** A BAQ parameter's type in words, for the value fields of the first run. */
const BAQ_WORDS = { nvarchar: 'text', int: 'whole number', bigint: 'whole number', decimal: 'number', bit: 'true or false', date: 'date', datetime: 'date and time', uniqueidentifier: 'GUID' };
/** What a damaged recipe block means, and how to recover (the parser's message isn't shown). */
export const BROKEN_BLOCK = 'The UBAQ Builder recipe saved in this query\'s comment is damaged, so the builder can\'t open it. Restore the comment from a .baq export or a backup of the query, then open it again.';

/** Fills `{name}` placeholders after translation. */
export const fill = (text, values) => String(text).replace(/\{(\w+)\}/g, (m, k) => (values && k in values ? String(values[k]) : m));

function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v == null || v === false) continue;
    if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
    else if (k === 'class') el.className = v;
    else if (k === 'html') el.innerHTML = v;
    else if (k === 'value') el.value = v;
    else if (k === 'checked') el.checked = !!v;
    else el.setAttribute(k, v === true ? '' : String(v));
  }
  for (const c of children.flat(Infinity)) if (c != null && c !== false) el.append(c instanceof Node ? c : String(c));
  return el;
}

/** Redraws that wait for a press to end. A box commits on change, which fires as the mouse goes down on another
 *  control; redrawing then would replace that control before the mouse comes up, and its click would be lost.
 *  press() starts a press; request() redraws now, or once the press ends; release() ends it after the click has run
 *  (a task later), then redraws once if any was asked for meanwhile. A press that starts before an earlier release's
 *  turn keeps the gate closed: only the latest press's release opens it. */
export class RedrawGate {
  constructor(render, later = fn => setTimeout(fn, 0)) { this.render = render; this.later = later; this.pressing = false; this.pending = false; this.presses = 0; }
  press() { this.pressing = true; this.presses++; }
  request() { if (this.pressing) this.pending = true; else this.render(); }
  release() {
    if (!this.pressing) return;
    const press = this.presses;
    this.later(() => {
      if (press !== this.presses) return;
      this.pressing = false;
      if (this.pending) { this.pending = false; this.render(); }
    });
  }
}

/** Connects a gate to the builder's root and the window: a press starts on pointerdown inside the root, and ends on
 *  pointerup or pointercancel anywhere, or when the window itself loses focus (a press released outside the window
 *  sends no pointerup). A field losing focus is not the window losing focus: blur reaches the window's capture
 *  listener from every element, so only a blur whose target is the window ends the press. Returns the undo. */
export function wireRedrawGate(gate, root, win = globalThis) {
  const down = () => gate.press();
  const up = () => gate.release();
  const blur = e => { if (e && e.target === win) gate.release(); };
  root.addEventListener('pointerdown', down, true);
  win.addEventListener?.('pointerup', up, true);
  win.addEventListener?.('pointercancel', up, true);
  win.addEventListener?.('blur', blur, true);
  return () => {
    root.removeEventListener('pointerdown', down, true);
    win.removeEventListener?.('pointerup', up, true);
    win.removeEventListener?.('pointercancel', up, true);
    win.removeEventListener?.('blur', blur, true);
  };
}

/** A method's row (GetList, Update, GetNew…) of a BpMethod tableset. */
export function methodRow(ts, name) {
  return ((ts && ts.BpMethod) || []).find(m => m.Name === name || String(m.BpMethodCode || '').endsWith('.' + name)) || null;
}
/** The GetList method row of a BpMethod tableset. */
export const getListMethod = ts => methodRow(ts, 'GetList');

/** Whether a directive row runs (a row without IsEnabled is taken as running). */
const isActive = x => x.IsEnabled !== false;
/** The method a directive row is on: the last part of its BpMethodCode ("Ice.BO.….GetList"). */
const methodOfRow = x => String(x.BpMethodCode || '').split('.').pop();
/** The builder's active directives that share a method with another of them, under either naming: their names, one
 *  entry per method. */
function ambiguousDirectives(ts) {
  const by = new Map();
  for (const x of ((ts && ts.BpDirective) || []).filter(r => isBuilderDirective(r.Name) && isActive(r))) by.set(x.BpMethodCode, [...(by.get(x.BpMethodCode) || []), x.Name]);
  return [...by.values()].filter(names => names.length > 1).map(names => names.join(', '));
}
/** The builder's active directives, under either naming, on a method that isn't one of `methods` (what the recipe
 *  generates now). */
const obsoleteDirectives = (ts, methods) => ((ts && ts.BpDirective) || []).filter(x => isBuilderDirective(x.Name) && isActive(x) && !methods.includes(methodOfRow(x)));

/** The directive tableset to send for one directive: the method's own rows (method, arguments) and the given
 *  directive rows only; other methods' rows and extension tables are left out. */
export function directiveSet(ts, code, directives) {
  const out = {};
  for (const [k, v] of Object.entries(ts || {})) out[k] = Array.isArray(v) ? v.filter(r => r && typeof r === 'object' && r.BpMethodCode === code) : v;
  out.BpDirective = directives;
  return out;
}

export class Builder {
  constructor(element, options) {
    this.element = element;
    this.host = options.host;
    this.t = options.t || (s => s);
    this.onDone = options.onDone || (() => {});
    this.onCancel = options.onCancel || (() => {});
    this.state = { step: 0, libraries: [], functions: [], library: '', fn: '', description: null, recipe: null, comment: '', block: null, commentOf: '',
      drift: null, existing: null, busy: '', error: '', log: [], validation: null, run: null, built: null, view: 'steps', testValues: {},
      kind: 'function', rowsText: '', rowsOf: '', importing: null, dataNote: '', ruleOpen: -1 };
    this.root = h('div', { class: 'ubaq-builder' });
    // While a press inside the builder is in progress, a redraw waits until it ends and its click has run (RedrawGate).
    this.gate = new RedrawGate(() => { if (!this.destroyed) this.render(); });
    this.unwireGate = wireRedrawGate(this.gate, this.root);
    element.append(this.root);
    this.render();
    if (options.comment || options.recipe) this.reopen(options.comment || '', options.recipe || null);
    else if (options.view === 'built') this.showBuilt();
    else this.loadLibraries();
  }

  destroy() {
    this.root.remove(); this.destroyed = true;
    this.unwireGate();
  }

  tr(english, values) { return fill(this.t(english), values); }

  /** The query the recipe's ID names, when it is known to exist: what the last ID check, reopen or Generate found, and
   *  only while the recipe still has that ID (query IDs ignore case). After another Function, kind or ID it is null. */
  existingNow() {
    const e = this.state.existing, id = this.state.recipe && this.state.recipe.identity && this.state.recipe.identity.queryId;
    return e && id && String(e.queryId).toLowerCase() === String(id).toLowerCase() ? e : null;
  }

  /** The comment (and its parsed blocks) of the query the recipe's ID names: what reopen or the last Generate read,
   *  and only while the recipe still has that ID. A new query starts from an empty comment: another query's comment
   *  would carry its text, and a store's rows, into it. */
  commentNow() { return this.ownsComment() ? this.state.comment : ''; }
  blockNow() { return this.ownsComment() ? this.state.block : null; }
  ownsComment() { return this.isThisId(this.state.commentOf); }

  /** The initial rows typed in the Generate step, only while the recipe has the Query ID they were typed for: text
   *  typed for another query (before the ID, Function or kind changed) is neither shown nor written. */
  rowsNow() { return this.isThisId(this.state.rowsOf) ? this.state.rowsText : ''; }

  /** Whether `queryId` is the recipe's Query ID (query IDs ignore case). */
  isThisId(queryId) {
    const id = this.state.recipe && this.state.recipe.identity && this.state.recipe.identity.queryId;
    return !!(queryId && id && String(queryId).toLowerCase() === String(id).toLowerCase());
  }

  /** 'store' for a JSON store, 'function' otherwise. */
  kind() { const r = this.state.recipe; return r && r.source ? r.source.kind : this.state.kind; }
  steps() { return this.kind() === 'store' ? STORE_STEPS : STEPS; }

  /** Source step: switch between calling a Function and a JSON store (a new query only). */
  async pickKind(kind) {
    if (kind === 'store') {
      const r = withIds(await defaultStoreRecipe({}));
      this.set({ ...Builder.fresh(), kind, recipe: r, description: SOURCES.store.describe(r), library: '', fn: '', drift: null, existing: null, comment: '', block: null, commentOf: '', rowsText: '', rowsOf: '' });
    } else {
      this.set({ ...Builder.fresh(), kind, recipe: null, description: null, drift: null, existing: null, comment: '', block: null, commentOf: '', rowsText: '', rowsOf: '' });
      if (!this.state.libraries.length) this.loadLibraries();
    }
  }

  set(patch) {
    Object.assign(this.state, patch);
    if (!this.destroyed) this.gate.request();
  }

  /** What a Generate left on screen (its progress list, the compile check, the first run, the data notes): cleared
   *  whenever the builder turns to another query or the recipe changes, so a list never belongs to an earlier run. */
  static fresh() { return { log: [], validation: null, run: null, importing: null, dataNote: '', error: '' }; }

  async busy(label, work) {
    this.set({ busy: label, error: '' });
    try { return await work(); }
    catch (e) { this.set({ error: String(e && e.message || e) }); return undefined; }
    finally { if (this.state.busy === label) this.set({ busy: '' }); }
  }

  // ---- data ---------------------------------------------------------------------------------------------------

  async loadLibraries() {
    await this.busy(this.tr('Loading libraries…'), async () => {
      const libraries = await this.host.libraries();
      this.set({ libraries: [...libraries].sort((a, b) => a.id.localeCompare(b.id)) });
    });
  }

  async pickLibrary(library) {
    this.set({ ...Builder.fresh(), library, fn: '', functions: [], description: null, recipe: null, drift: null, existing: null, comment: '', block: null, commentOf: '', rowsText: '', rowsOf: '' });
    if (!library) return;
    await this.busy(this.tr('Loading functions…'), async () => {
      const functions = await this.host.functions(library);
      this.set({ functions: [...functions].sort((a, b) => a.id.localeCompare(b.id)) });
    });
  }

  /** Runs the signature query and reads it; table outputs get their tables from the host. */
  async describe(library, fn) {
    const q = SOURCES.function.describe({ library, function: fn, company: await this.host.company() });
    const rows = await this.host.memoryQuery(q.rows, q.parameters);
    const d = SOURCES.function.read(rows, { library, function: fn });
    if (this.host.tableset) for (const o of d.outputs) {
      const ts = SOURCES.function.tablesetOf(o);
      if (ts && typeOf(o.type).kind === 'tableset') { try { Object.assign(o, await this.host.tableset(ts.boName)); } catch { /* shown as no tables */ } }
    }
    return d;
  }

  async pickFunction(fn) {
    this.set({ ...Builder.fresh(), fn, description: null, recipe: null, drift: null, existing: null, comment: '', block: null, commentOf: '', rowsText: '', rowsOf: '' });
    if (!fn) return;
    await this.busy(this.tr('Reading the signature…'), async () => {
      const d = await this.describe(this.state.library, fn);
      this.set({ description: d, recipe: d.found ? await defaultRecipe(d) : null, testValues: {} });
    });
  }

  /** Opens a built query's recipe: the description is read again and drift reported. */
  async reopen(comment, recipe) {
    this.set(Builder.fresh());
    await this.busy(this.tr('Reading the recipe…'), async () => {
      const block = await readBlock(comment);
      const r = recipe || block.recipe;
      // A block that is there but can't be parsed says what that means and how to recover; only a comment without one
      // "has no recipe". The parser's own message helps nobody here.
      if (!r && block.error) throw new Error(this.tr(BROKEN_BLOCK));
      if (!r) throw new Error(this.tr('This comment has no UBAQ Builder recipe.'));
      // The recipe is opened as it is: a query built under the legacy names keeps them (markers.mjs).
      if (r.source && r.source.kind === 'store') {
        this.set({ view: 'steps', step: 0, kind: 'store', comment, block, commentOf: r.identity.queryId, recipe: withIds(r), description: SOURCES.store.describe(r), library: '', fn: '', drift: null,
          existing: { queryId: r.identity.queryId, builder: true } });
        return;
      }
      const d = await this.describe(r.source.library, r.source.function);
      this.set({ view: 'steps', step: 0, comment, block, commentOf: r.identity.queryId, recipe: r, description: d, library: r.source.library, fn: r.source.function,
        drift: d.found ? drift(r, d) : null, existing: { queryId: r.identity.queryId, builder: true } });
      if (!this.state.libraries.length) this.loadLibraries();
    });
  }

  /** Regenerate after drift: the recipe is kept where it still fits, new parameters get defaults. */
  async adoptSignature() {
    const { recipe, description } = this.state;
    const fresh = await defaultRecipe(description, recipe.identity);
    const keep = (list, defaults) => defaults.map(x => (list || []).find(y => y.name === x.name) || x);
    const r = { ...recipe, signature: await signatureHash(description), signatureLines: signatureLines(description),
      inputs: keep(recipe.inputs, fresh.inputs), outputs: keep(recipe.outputs, fresh.outputs) };
    this.set({ ...Builder.fresh(), recipe: r, drift: drift(r, description) });
  }

  async showBuilt() {
    this.set({ view: 'built', built: null });
    await this.busy(this.tr('Listing built queries…'), async () => {
      const company = await this.host.company();
      const q = builtQueriesQuery(company);
      const list = readBuiltQueries(await this.host.memoryQuery(q.rows, q.parameters));
      const built = [];
      for (const b of list) {
        const block = await readBlock(b.comment);
        let status = 'ok', detail = '';
        if (!block.recipe) { status = 'broken'; detail = ''; }
        else if (block.recipe.source && block.recipe.source.kind === 'store') {
          // A store can't drift; its document is what there is to show.
          let doc = '';
          if (block.recipe.source.storage === 'comment') {
            const data = await readDataBlock(b.comment);
            doc = !data ? this.tr('no rows yet') : data.error ? data.error
              : this.tr('in the comment: rev {rev}, {rows} rows', { rev: data.doc.rev, rows: (data.doc.rows || []).length }) + (data.modified ? ' ' + this.tr('(edited by hand)') : '');
          } else if (this.host.storeRead) {
            try {
              const text = await this.host.storeRead(storeName(company, b.queryId, block.recipe));
              if (text == null) doc = this.tr('no document yet');
              else {
                const d = JSON.parse(text);
                doc = documentStatus(d, b.queryId, company) ? this.tr('document for another query') : this.tr('rev {rev}, {rows} rows, {bytes} bytes', { rev: d.rev, rows: d.rows.length, bytes: new TextEncoder().encode(text).length });
              }
            } catch (e) { doc = String(e && e.message || e); }
          }
          if (block.modified) status = 'modified';
          built.push({ ...b, status, detail: doc, source: this.tr('JSON store') + (doc ? ' · ' + doc : '') });
          this.set({ built: [...built] });
          continue;
        } else {
          try {
            const d = await this.describe(block.recipe.source.library, block.recipe.source.function);
            if (!d.found) status = 'missing';
            else { const x = drift(block.recipe, d); if (!x.same) { status = 'drifted'; detail = this.driftText(x); } }
          } catch (e) { status = 'error'; detail = String(e && e.message || e); }
          if (status === 'ok' && block.modified) status = 'modified';
        }
        built.push({ ...b, status, detail, source: block.recipe ? `${block.recipe.source.library}/${block.recipe.source.function}` : '' });
        this.set({ built: [...built] });
      }
      this.set({ built });
    });
  }

  /** The host's company, asked once per builder (the preview needs it on every new recipe; a failed ask is asked
   *  again next time). */
  company() {
    if (!this.companyAsk) this.companyAsk = Promise.resolve(this.host.company()).catch(e => { this.companyAsk = null; throw e; });
    return this.companyAsk;
  }

  /** A problem's Fix button: opens its step (and a column's Rules card for a rule), then the next render focuses the
   *  field and scrolls it into view (render, focusPending). */
  fix(problem, step) {
    const f = focusOfProblem(problem);
    this.focusAt = f.at;
    this.set({ step, ...(f.rule != null ? { ruleOpen: f.rule } : {}) });
  }

  /** After a render: the field a Fix button asked for gets the focus and is scrolled into view. */
  focusPending() {
    if (!this.focusAt) return;
    const el = fieldFor(this.root, this.focusAt);
    this.focusAt = null;
    if (!el) return;
    el.scrollIntoView?.({ block: 'center' });
    el.focus?.({ preventScroll: true });
  }

  /** A drift in words, one difference per line (stamp.mjs driftWords, through t). */
  driftText(d) { return driftWords(d).map(w => this.tr(w.template, w.values)).join('\n'); }

  edit(mutate) {
    const r = structuredClone(this.state.recipe);
    mutate(r);
    const store = r.source && r.source.kind === 'store';
    this.set({ ...Builder.fresh(), recipe: r, description: store ? SOURCES.store.describe(r) : this.state.description });
    // Initial rows typed for another Query ID are dropped once the ID changes: going back to that ID doesn't bring
    // back text the user may have forgotten.
    if (this.state.rowsOf && !this.isThisId(this.state.rowsOf)) this.set({ rowsText: '', rowsOf: '' });
  }

  /** A store's document as it is now: its FileStore document, or the data block of `comment` (comment storage);
   *  null when there is none. Throws when the document can't be read. */
  async documentOf(queryId, company, comment) {
    if (this.state.recipe && this.state.recipe.source.storage === 'comment') {
      const live = this.host.checkQueryId ? await this.host.checkQueryId(queryId) : null;
      const block = await readDataBlock(live && live.comment != null ? live.comment : comment);
      return block ? block.doc : null;
    }
    if (!this.host.storeRead) return null;
    const text = await this.host.storeRead(storeName(company, queryId, this.state.recipe));
    return text == null ? null : JSON.parse(text);
  }

  /** Export data: the store's rows (the recipe's columns only) as a JSON file. */
  async exportRows() {
    const { recipe } = this.state, id = recipe.identity.queryId;
    await this.busy(this.tr('Reading the rows…'), async () => {
      const run = await this.host.run(id, blankFor(recipe));
      const rows = (run.Results || []).map(r => Object.fromEntries(recipe.columns.map(c => [c.name, r[c.name] ?? null])));
      this.host.download(`${id}.rows.json`, JSON.stringify(rows, null, 2));
      this.set({ dataNote: this.tr('Exported {n} rows to {file}.', { n: rows.length, file: `${id}.rows.json` }) });
    });
  }

  /** Import data, step 1: a file of rows (an array, or a store document with `rows`), checked against the columns. */
  async pickImport() {
    const { recipe } = this.state;
    const text = await this.host.pickFile('.json,application/json');
    if (text == null) return;
    let rows;
    try { const v = JSON.parse(text); rows = Array.isArray(v) ? v : v && Array.isArray(v.rows) ? v.rows : null; }
    catch (e) { this.set({ error: this.tr('The file isn\'t JSON: {error}', { error: String(e && e.message || e) }) }); return; }
    if (!rows) { this.set({ error: this.tr('The file has no rows: it should be a JSON array of rows, or a store document.') }); return; }
    rows = rows.map(r => Object.fromEntries(Object.entries(r || {}).filter(([k]) => k !== '_id' && k !== '_rev')));
    const problems = checkRows(rows, recipe.columns);
    if (problems.length) { this.set({ error: this.tr('The file\'s rows don\'t fit the columns: {problems}', { problems: problems.slice(0, 10).map(p => this.tr(p.message)).join(' ') }) }); return; }
    const run = await this.busy(this.tr('Reading the rows…'), () => this.host.run(recipe.identity.queryId, blankFor(recipe)));
    if (!run) return;
    this.set({ importing: { rows, existing: run.Results || [] }, dataNote: '' });
  }

  /** Import data, step 2 (after the user confirmed the counts): one Update that deletes every row and adds the file's. */
  async confirmImport() {
    const { recipe, importing } = this.state, id = recipe.identity.queryId;
    if (!importing) return;
    await this.busy(this.tr('Importing…'), async () => {
      const company = await this.host.company();
      const doc = documentFromRows(importing.rows, recipe.columns, () => crypto.randomUUID(), { queryId: id, company, recipe });
      const add = doc.rows.map(({ _id, _rev, ...values }) => ({ ...Object.fromEntries(Object.entries(values).filter(([, v]) => v !== null)), RowMod: 'A', RowIdent: '' }));
      const del = importing.existing.map(r => ({ ...r, RowMod: 'D' }));
      const back = await this.host.updateRows(id, [...del, ...add]);
      const errors = (back && back.Errors) || [];
      this.set({ importing: null, dataNote: errors.length ? '' : this.tr('Imported {n} rows (replaced {m}).', { n: add.length, m: del.length }),
        error: errors.length ? errors.map(e => e.ErrorText || JSON.stringify(e)).join(' ') : '' });
    });
  }

  /** The pasted initial rows of a store: { rows, problems }; empty text is no rows. */
  initialRows() {
    const text = String(this.rowsNow() || '').trim();
    if (!text) return { rows: [], problems: [] };
    let rows;
    try { rows = JSON.parse(text); } catch (e) { return { rows: [], problems: [{ row: -1, column: '', message: this.tr('The rows aren\'t JSON: {error}', { error: String(e && e.message || e) }) }] }; }
    return { rows, problems: checkRows(rows, this.state.recipe.columns) };
  }

  problems() {
    const { recipe, description } = this.state;
    return recipe && description ? validate(recipe, description) : [];
  }

  // ---- generate ------------------------------------------------------------------------------

  /** The recipe under the naming its query was built with. An existing query (`found`, the host's checkQueryId()
   *  answer) takes the naming of the recipe stored in its comment; when that can't be read, this throws, and nothing
   *  is written: picking a naming for it would be a guess, and a wrong one disconnects its directives and its rows. A
   *  query that doesn't exist yet keeps the recipe's naming, unless a store document for its ID is already there under
   *  another naming's name, which would be left behind: that throws too. */
  async namingFor(recipe, id, found) {
    let stored = null;
    if (found) {
      const block = found.comment == null ? null : await readBlock(found.comment);
      const reason = !block ? this.tr('the host didn\'t return its comment')
        : block.error ? this.tr('its saved recipe is damaged')
          : !block.recipe ? this.tr('its comment has no recipe block')
            : block.recipe.naming != null && block.recipe.naming !== NAMING ? this.tr('its recipe has the naming "{naming}", which this builder doesn\'t know', { naming: block.recipe.naming })
              : '';
      if (reason) throw new Error(this.tr('{id} already exists, but its stored recipe can\'t be read ({reason}). Nothing was written: the recipe says which names the query was built with. Restore the recipe block in its comment, then generate again.', { id, reason }));
      stored = block.recipe;
    } else if (recipe.source && recipe.source.kind === 'store' && (recipe.source.storage || 'fileStore') === 'fileStore' && this.host.storeRead) {
      const company = await this.host.company();
      for (const name of storeNames(company, id, recipe).slice(1)) {
        if (await this.host.storeRead(name) != null) throw new Error(this.tr('{id} doesn\'t exist, but a store document for it does: {name}. Nothing was written: a new query would store its rows under another name and leave these behind. Delete the document, or choose another ID.', { id, name }));
      }
    }
    if (stored && profileOf(stored) !== profileOf(recipe)) { recipe = withNaming(recipe, stored); this.set({ recipe }); }
    return recipe;
  }

  async generateAll(saveDisabled = false) {
    let { recipe } = this.state;
    const { description } = this.state, comment = this.commentNow();
    const log = [];
    const step = text => { log.push({ text, ok: null }); this.set({ log: [...log] }); return log.length - 1; };
    const done = (i, ok, note) => { log[i] = { ...log[i], ok, note }; this.set({ log: [...log] }); };
    this.set({ log: [], validation: null, run: null });
    await this.busy(this.tr('Generating…'), async () => {
      const id = recipe.identity.queryId;
      let i = step(this.tr('Check the query ID'));
      const found = await this.host.checkQueryId(id);
      if (found && !builtWithBuilder(found)) { done(i, false); throw new Error(this.tr('{id} already exists and wasn\'t built with the UBAQ Builder. Choose another ID.', { id })); }
      done(i, true, found ? this.tr('regenerating') : this.tr('new'));
      // A query keeps the names it was built with: regenerating one built under the legacy names (or with a recipe
      // made fresh for an existing ID) writes its directives, document and columns under those names again. The names
      // come from the recipe stored in the query's own comment, as the host reads it now, and from nothing else: an
      // existing query whose recipe can't be read stops here, before anything is written.
      recipe = await this.namingFor(recipe, id, found);
      // The recipe the query was last built with, from its comment as the host reads it now (namingFor stopped if it
      // can't be read): renames and broken columns are counted against it, never against another query's.
      const built = found ? await readBlock(found.comment) : null;

      const store = this.kind() === 'store';
      const initial = store ? this.initialRows() : { rows: [], problems: [] };
      if (initial.problems.length) throw new Error(this.tr('Fix the initial rows first: {problems}', { problems: initial.problems.map(p => this.tr(p.message)).join(' ') }));
      if (store && (recipe.actions || []).some(a => a.kind === 'function')) {
        i = step(this.tr('Check the actions\' Functions'));
        await this.checkActionFunctions();
        done(i, true);
      }

      // Renamed columns: the column remembers its old name, and the directives read a value stored
      // under it as the new name (and store it under the new name on the next save).
      const moves = store && found ? this.renames(built) : [];
      if (moves.length) {
        recipe = { ...recipe, columns: recipe.columns.map(c => {
          const m = moves.find(x => (x.column.id || x.column.name) === (c.id || c.name));
          return m ? { ...c, was: [...new Set([...(c.was || []), m.from])].filter(w => w !== c.name) } : c;
        }) };
        this.set({ recipe });
      }

      i = step(store ? this.tr('Generate the query and its directives') : this.tr('Generate the query and its directive'));
      const out = await generate(recipe, description, await this.host.templates(), () => crypto.randomUUID(), found ? found.comment : comment);
      const u = out.ubaqs[0];
      done(i, true);

      if (found) {
        // The builder's directives as they are now. Two active ones on one method can't be told apart: which one the
        // new code replaces would be a guess, so Generate stops before writing anything.
        i = step(this.tr('Read the existing directives'));
        let before = await this.host.methods(id);
        const twice = ambiguousDirectives(before);
        if (twice.length) {
          done(i, false);
          throw new Error(this.tr('{id} has more than one active UBAQ Builder directive on one method ({names}). Disable or delete all but one of them, then generate again.', { id, names: twice.join('; ') }));
        }
        done(i, true);

        // Saving an updatable query recompiles its directives against the new columns, and fails if one doesn't
        // compile. When a column the old directives use is gone or has another type, they are
        // emptied first; the steps below write the new ones.
        if (this.columnsBroken(u, built)) {
          i = step(this.tr('Empty the old directives (their columns changed)'));
          let n = 0;
          // Every builder directive of the query, under either naming, including one the new recipe no longer has (a
          // GetNew without defaults): emptied, it stays harmless.
          for (const old of (before.BpDirective || []).filter(x => isBuilderDirective(x.Name))) {
            const emptied = { ...old, Body: directiveBody(profileOf(recipe).regenerating, crypto.randomUUID(), []), RowMod: 'U' };
            await this.host.saveDirectives(directiveSet(before, old.BpMethodCode, [{ ...old }, emptied]));
            n++;
          }
          done(i, true, this.tr('{n} directives', { n }));
          before = await this.host.methods(id);
        }

        // A builder directive on a method the new recipe no longer generates (a GetNew whose last default was removed,
        // a RunCustomAction whose last action was) would keep running its old code: it is disabled and emptied. The
        // host contract has no delete, and a disabled directive keeps its name and group, so a later recipe that needs
        // the method again takes it back.
        const obsolete = obsoleteDirectives(before, u.directives.map(d => d.method));
        if (obsolete.length) {
          i = step(this.tr('Retire the directives the query no longer has'));
          for (const old of obsolete) {
            const retired = { ...old, IsEnabled: false, Body: directiveBody(profileOf(recipe).retired, crypto.randomUUID(), []), RowMod: 'U' };
            await this.host.saveDirectives(directiveSet(before, old.BpMethodCode, [{ ...old }, retired]));
          }
          done(i, true, obsolete.map(x => x.Name).join(', '));
        }
      }

      i = step(this.tr('Save the query'));
      await this.host.saveQuery(u.designer, { existing: !!found });
      done(i, true);

      i = step(this.tr('Read its BPM methods'));
      let ts = await this.host.methods(id);
      const absent = () => u.directives.filter(d => !methodRow(ts, d.method)).map(d => d.method);
      if (absent().length) { await this.host.regenerateBpm(id); ts = await this.host.methods(id); }
      if (absent().length) { done(i, false); throw new Error(this.tr('Epicor has no {method} method for {id}.', { method: absent().join(', '), id })); }
      done(i, true, u.directives.map(d => methodRow(ts, d.method).BpMethodCode).join(', '));

      for (const d of u.directives) {
        i = step(this.tr('Write the {method} directive', { method: d.method }));
        const code = methodRow(ts, d.method).BpMethodCode;
        // The directive this one replaces: the builder's directive on this method under either naming, whose name and
        // group are kept (a query keeps the names it has). The active one when there is one (more than one stopped
        // Generate before it wrote anything); else a disabled one, the same name first, which is enabled again.
        const own = (ts.BpDirective || []).filter(x => x.BpMethodCode === code && isBuilderDirective(x.Name));
        const active = own.filter(isActive);
        if (active.length > 1) { done(i, false); throw new Error(this.tr('{id} has more than one active UBAQ Builder directive on one method ({names}). Disable or delete all but one of them, then generate again.', { id, names: active.map(x => x.Name).join(', ') })); }
        const existing = active[0] || own.find(x => x.Name === d.name) || own.find(x => directiveMethod(x.Name) === d.method) || own[0];
        const fields = { Name: existing ? existing.Name : d.name, Description: d.description, DirectiveGroup: existing ? existing.DirectiveGroup : d.group, IsEnabled: !saveDisabled, Body: d.body };
        // A stored directive's body comes back as XAML, and the check parses every row it gets as JSON:
        // the check sees only the changed row; the save sends the original beside it.
        let send, check;
        if (existing) {
          const changed = { ...existing, ...fields, RowMod: 'U' };
          send = directiveSet(ts, code, [{ ...existing }, changed]);
          check = directiveSet(ts, code, [changed]);
        } else {
          const fresh = await this.host.newDirective(directiveSet(ts, code, []), code, d.type);
          const row = (fresh.BpDirective || []).find(x => x.RowMod === 'A') || (fresh.BpDirective || [])[fresh.BpDirective.length - 1];
          if (!row) { done(i, false); throw new Error(this.tr('Epicor didn\'t return a new directive row.')); }
          send = check = directiveSet(fresh, code, [{ ...row, ...fields }]);
        }
        const checks = await this.host.validateDirective(check);
        const errors = (checks || []).filter(c => Number(c.Severity) >= 4);
        if (errors.length && !saveDisabled) { done(i, false, this.tr('the code doesn\'t compile')); this.set({ validation: checks }); return; }
        await this.host.saveDirectives(send);
        done(i, true, saveDisabled ? this.tr('saved disabled') : '');
      }
      if (saveDisabled) return;

      if (store && initial.rows.length) {
        // Initial rows go into a new document only; an existing document is never overwritten.
        i = step(this.tr('Write the initial rows'));
        const company = await this.host.company();
        // They go in through the query's own Update directive, as new rows, so the first write tests it too.
        if (!this.host.addRows) done(i, null, this.tr('skipped: this host can\'t add rows'));
        else if (await this.documentOf(id, company, u.designer.DynamicQueryDesigner[0].Comment) != null) done(i, null, this.tr('skipped: {id} already has rows', { id }));
        else {
          const doc = documentFromRows(initial.rows, recipe.columns, () => crypto.randomUUID(), { queryId: id, company, recipe });
          // NULLs are left out: a typed column can't take null over REST, and a missing column is NULL to the store.
          const rows = doc.rows.map(({ _id, _rev, ...values }) => Object.fromEntries(Object.entries(values).filter(([, v]) => v !== null)));
          const back = await this.host.addRows(id, rows);
          const errors = (back && back.Errors) || [];
          if (errors.length) { done(i, false, errors.map(e => e.ErrorText || JSON.stringify(e)).join(' ')); }
          else done(i, true, this.tr('{n} rows', { n: rows.length }));
        }
      }

      i = step(this.tr('Run it once'));
      const { parameters } = derive(recipe, description).ubaqs[0];
      const values = parameters.map(p => ({ id: p.id, type: p.type, value: this.state.testValues[p.id] ?? p.default }));
      const missing = parameters.filter((p, k) => p.mandatory && !values[k].value);
      if (missing.length) { done(i, null, this.tr('skipped: fill in {names} to run it', { names: missing.map(p => p.id).join(', ') })); }
      else {
        try { this.set({ run: await this.host.run(id, values) }); done(i, true); }
        catch (e) { done(i, false, String(e && e.message || e)); }
      }
      // The stored recipe is now this one: renames are counted from here.
      this.set({ existing: { queryId: id, builder: true }, commentOf: id, comment: u.designer.DynamicQueryDesigner[0].Comment, block: await readBlock(u.designer.DynamicQueryDesigner[0].Comment) });
    });
  }

  // ---- rendering ----------------------------------------------------------------------------------------------

  render() {
    const s = this.state, t = (x, v) => this.tr(x, v);
    const body = s.view === 'built' ? this.renderBuilt() : [this.renderSteps(), h('div', { class: 'ubaq-builder-panel' }, this.renderStep())];
    // Every step shows the recipe's problems, the first one too, once there is a recipe.
    const problems = s.view === 'steps' && s.recipe ? this.problems() : [];
    // replaceChildren writes null as the text "null": leave the empty slots out.
    this.root.replaceChildren(...[
      ...[body].flat(),
      // A problem is said in words; its code stays out of sight (data-code, for support and hosts that match on it).
      problems.length ? h('ul', { class: 'ubaq-builder-problems' }, problems.map(p => {
        const where = stepOfProblem(p, this.steps()), k = this.steps().indexOf(where);
        return h('li', { 'data-code': p.code }, p.template ? this.tr(p.template, p.values) : this.tr(p.message),
          where ? [' ', h('button', { type: 'button', class: 'ubaq-builder-link', onclick: () => this.fix(p, k) },
            k === s.step ? t('Show me') : t('Fix it in {step}', { step: `${k + 1}. ${t(where)}` }))] : null);
      })) : null,
      s.error ? h('div', { class: 'ubaq-builder-error', role: 'alert' }, s.error) : null,
      h('div', { class: 'ubaq-builder-foot' },
        h('span', { class: 'ubaq-builder-busy' }, s.busy),
        h('span', { class: 'ubaq-builder-grow' }),
        s.view === 'built'
          ? h('button', { type: 'button', onclick: () => this.set({ view: 'steps' }) }, t('Back to the builder'))
          : h('button', { type: 'button', onclick: () => this.showBuilt() }, t('Built queries')),
        s.view === 'steps' && s.step > 0 ? h('button', { type: 'button', onclick: () => this.set({ step: s.step - 1 }) }, t('Back')) : null,
        s.view === 'steps' && s.step < this.steps().length - 1 ? h('button', { type: 'button', class: 'ubaq-builder-primary', disabled: !s.recipe || !!s.busy, onclick: () => this.set({ step: s.step + 1 }) }, t('Next')) : null,
        h('button', { type: 'button', onclick: () => this.onCancel() }, t('Close')))].filter(x => x != null));
    this.focusPending();
  }

  renderSteps() {
    const s = this.state;
    return h('ol', { class: 'ubaq-builder-steps' }, this.steps().map((name, i) => h('li', { class: i === s.step ? 'ubaq-builder-current' : '' },
      h('button', { type: 'button', disabled: !s.recipe && i > 0, onclick: () => this.set({ step: i }) }, `${i + 1}. ${this.tr(name)}`))));
  }

  renderStep() {
    const store = this.kind() === 'store';
    switch (this.state.step) {
      case 0: return this.renderSource();
      case 1: return store ? this.renderColumns() : this.renderInputs();
      case 2: return store ? this.renderRules() : this.renderOutputs();
      case 3: return this.renderIdentity();
      case 4: return this.renderPreview();
      default: return this.renderGenerate();
    }
  }

  renderKind() {
    const t = (x, v) => this.tr(x, v), kind = this.kind(), fixed = !!(this.existingNow() && this.existingNow().builder);
    const option = (k, label) => h('label', { class: 'ubaq-builder-inline' },
      h('input', { type: 'radio', name: 'ubaq-builder-kind', checked: kind === k, disabled: fixed || !!this.state.busy, onchange: () => this.pickKind(k) }), label);
    return h('div', { class: 'ubaq-builder-kind' }, option('function', t('Call a Function')), option('store', t('JSON store')));
  }

  renderSource() {
    const s = this.state, t = (x, v) => this.tr(x, v), d = s.description;
    if (this.kind() === 'store') {
      const r = s.recipe;
      return [
        this.renderKind(),
        h('p', { class: 'ubaq-builder-intro' }, t('A JSON store keeps its rows in one FileStore document per company. You choose the columns; people add, edit and delete rows from any BAQ consumer.')),
        r ? h('div', { class: 'ubaq-builder-card' },
          h('p', {}, t('{n} columns; key: {keys}.', { n: r.columns.length, keys: r.columns.filter(c => c.key).map(c => c.name).join(', ') || t('none') })),
          h('p', {}, t('Not for secrets: anyone who can run the query can read its rows.'))) : null,
        this.blockNow() && this.blockNow().modified ? h('p', { class: 'ubaq-builder-warn' }, t('The recipe in the comment was edited by hand. Generating rewrites it.')) : null,
      ];
    }
    const libs = s.libraries.length ? s.libraries : (s.library ? [{ id: s.library }] : []);
    const fns = s.functions.length ? s.functions : (s.fn ? [{ id: s.fn }] : []);
    return [
      this.renderKind(),
      h('p', { class: 'ubaq-builder-intro' }, t('Pick a Function. The UBAQ Builder builds an updatable BAQ whose rows come from calling it.')),
      h('div', { class: 'ubaq-builder-grid' },
        h('label', {}, t('Library'), h('select', { 'data-at': 'source', onchange: e => this.pickLibrary(e.target.value) }, h('option', { value: '' }, ''),
          libs.map(l => h('option', { value: l.id, selected: l.id === s.library }, l.id + (l.published === false ? ' ' + t('(not published)') : ''))))),
        h('label', {}, t('Function'), h('select', { disabled: !s.library, onchange: e => this.pickFunction(e.target.value) }, h('option', { value: '' }, ''),
          fns.map(f => h('option', { value: f.id, selected: f.id === s.fn }, f.id))))),
      d && !d.found ? h('p', { class: 'ubaq-builder-error' }, t('{f} wasn\'t found, or you can\'t see it.', { f: `${s.library}/${s.fn}` })) : null,
      d && d.found ? h('div', { class: 'ubaq-builder-card' },
        h('p', {}, d.description || h('em', {}, t('No description.'))),
        h('ul', { class: 'ubaq-builder-flags' },
          h('li', {}, d.published ? t('Published') : t('Not published (the UBAQ Builder can still call it)')),
          d.private ? h('li', { class: 'ubaq-builder-bad' }, t('Private: it can\'t be called')) : null,
          d.disabled ? h('li', { class: 'ubaq-builder-bad' }, t('Disabled')) : null,
          h('li', {}, d.requireTransaction ? t('Runs in a transaction') : t('No transaction required')),
          d.notes ? h('li', {}, h('code', {}, d.notes)) : null),
        this.table([t('Direction'), t('Order'), t('Name'), t('Type'), t('Optional')],
          [...d.inputs.map(p => [t('in'), p.order, p.name, p.type, p.optional ? t('yes') : '']), ...d.outputs.map(p => [t('out'), p.order, p.name, p.type, p.optional ? t('yes') : ''])])) : null,
      // The signature changed (drift since the last Generate, or a recipe that no longer matches the Function): the
      // way out is here, so every signature problem's Fix button comes to this card.
      (s.drift && !s.drift.same) || (d && d.found && this.problems().some(p => SIGNATURE_CODES.includes(p.code))) ? h('div', { class: 'ubaq-builder-card ubaq-builder-warn' },
        h('p', {}, t('The Function changed since this query was built.')),
        s.drift && !s.drift.same ? h('pre', { class: 'ubaq-builder-detail' }, this.driftText(s.drift)) : null,
        h('p', { class: 'ubaq-builder-note' }, t('Use the new signature to bring the query up to date. Inputs and outputs you already set up keep their settings; new ones get the defaults.')),
        h('button', { type: 'button', class: 'ubaq-builder-primary', 'data-at': 'signature', onclick: () => this.adoptSignature() }, t('Use the new signature'))) : null,
      this.blockNow() && this.blockNow().modified ? h('p', { class: 'ubaq-builder-warn' }, t('The recipe in the comment was edited by hand. Generating rewrites it.')) : null,
    ];
  }

  renderInputs() {
    const { recipe, description } = this.state, t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    if (!description.inputs.length) return h('p', {}, t('This Function takes no inputs.'));
    return this.table([t('Input'), t('Type'), t('From'), t('Settings')], recipe.inputs.map((x, i) => {
      const sig = description.inputs.find(p => p.name === x.name) || {}, ty = typeOf(sig.type);
      const set = patch => this.edit(r => { r.inputs[i] = { name: x.name, ...patch }; });
      const as = h('select', { 'data-at': `inputs[${i}]`, onchange: e => set(e.target.value === 'parameter' ? { as: 'parameter', parameter: nameFrom(x.name, 'i'), label: nameFrom(x.name, 'i'), required: !sig.optional, default: '' }
        : e.target.value === 'constant' ? { as: 'constant', constant: 'CurrentCompany' } : { as: 'fixed', value: '' }) },
        ['parameter', 'constant', 'fixed'].map(k => h('option', { value: k, selected: x.as === k, disabled: k === 'parameter' && !(ty.kind === 'scalar' && ty.input) || k === 'constant' && ty.cs !== 'string' }, t(k))));
      const field = (label, key, value, attrs = {}) => h('label', { class: 'ubaq-builder-inline' }, label, h('input', { value: value ?? '', ...attrs, onchange: e => this.edit(r => { r.inputs[i][key] = e.target.value; }) }));
      const settings = x.as === 'parameter' ? [field(t('ID'), 'parameter', x.parameter), field(t('Label'), 'label', x.label), field(t('Default'), 'default', x.default),
        h('label', { class: 'ubaq-builder-inline' }, h('input', { type: 'checkbox', checked: x.required, onchange: e => this.edit(r => { r.inputs[i].required = e.target.checked; }) }), t('Required'))]
        : x.as === 'constant' ? [h('select', { onchange: e => this.edit(r => { r.inputs[i].constant = e.target.value; }) }, CONSTANTS.map(c => h('option', { value: c, selected: x.constant === c }, c)))]
        : x.as === 'fixed' ? [field(t('Value'), 'value', x.value, { placeholder: ty.kind === 'scalar' ? sig.type : t('empty = null') })] : [h('em', {}, x.as)];
      return [x.name, sig.type, as, h('div', { class: 'ubaq-builder-settings' }, settings)];
    }));
  }

  renderOutputs() {
    const { recipe, description } = this.state, t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    if (!description.outputs.length) return h('p', {}, t('This Function returns nothing; the query has no columns.'));
    return recipe.outputs.map((x, i) => {
      const sig = description.outputs.find(p => p.name === x.name) || {}, ty = typeOf(sig.type);
      const set = as => this.edit(r => {
        const o = { name: x.name, as };
        if (as === 'columns') o.columns = [{ name: nameFrom(x.name, 'o'), type: ty.baq || 'nvarchar', format: baqFormat(ty.baq), label: nameFrom(x.name, 'o') }];
        if (as === 'json') o.column = nameFrom(x.name, 'o');
        if (as === 'rows') { const tb = sig.tables && (sig.tables.find(z => z.name === sig.top) || sig.tables[0]); o.table = tb ? tb.name : ''; o.shape = 'signature';
          o.columns = tb ? tb.columns.filter(c => !reservedFor(r).includes(c.name)).map(c => ({ from: c.name, name: c.name, type: BAQ_TYPES.includes(c.type) ? c.type : 'nvarchar', format: c.format || baqFormat(c.type), label: c.label || c.name })) : []; }
        r.outputs[i] = o;
      });
      const head = h('div', { class: 'ubaq-builder-output-head' }, h('strong', {}, x.name), ' ', h('code', {}, sig.type), ' ',
        h('select', { 'data-at': `outputs[${i}]`, onchange: e => set(e.target.value) }, representations(sig.type).map(k => h('option', { value: k, selected: x.as === k }, t(k)))));
      let body = null;
      const colEdit = (c, k, key, attrs = {}) => h('input', { value: c[key] ?? '', ...attrs, onchange: e => this.edit(r => { r.outputs[i].columns[k][key] = e.target.value; }) });
      const typeEdit = (c, k) => h('select', { onchange: e => this.edit(r => { Object.assign(r.outputs[i].columns[k], { type: e.target.value, format: baqFormat(e.target.value) }); }) },
        BAQ_TYPES.map(b => h('option', { value: b, selected: c.type === b }, b)));
      if (x.as === 'columns') body = this.table([t('Column'), t('Type'), t('Format'), t('Label')], x.columns.map((c, k) => [colEdit(c, k, 'name'), typeEdit(c, k), colEdit(c, k, 'format'), colEdit(c, k, 'label')]));
      else if (x.as === 'json') body = h('label', { class: 'ubaq-builder-inline' }, t('Column'), h('input', { value: x.column || '', onchange: e => this.edit(r => { r.outputs[i].column = e.target.value; }) }));
      else if (x.as === 'rows') {
        const tb = sig.tables && sig.tables.find(z => z.name === x.table);
        const all = tb ? tb.columns.filter(c => !reservedFor(recipe).includes(c.name)) : [];
        body = [h('p', {}, t('Table {table}: one result row per row.', { table: x.table || '?' })),
          this.table(['', t('Field'), t('Column'), t('Label')], all.map(f => {
            const k = x.columns.findIndex(c => c.from === f.name), c = x.columns[k];
            return [h('input', { type: 'checkbox', checked: k >= 0, onchange: e => this.edit(r => {
              const cols = r.outputs[i].columns;
              if (e.target.checked) cols.push({ from: f.name, name: f.name, type: BAQ_TYPES.includes(f.type) ? f.type : 'nvarchar', format: f.format || baqFormat(f.type), label: f.label || f.name });
              else r.outputs[i].columns = cols.filter(z => z.from !== f.name);
            }) }), `${f.name} (${f.type})`, c ? colEdit(c, k, 'name') : '', c ? colEdit(c, k, 'label') : ''];
          }))];
      } else if (x.as === 'nameValue') body = h('p', {}, t('One row per value: Seq, OutputName, ValueType, Value, TableName, RowNumber, ColumnName.'));
      return h('div', { class: 'ubaq-builder-card' }, head, body);
    });
  }

  renderColumns() {
    const { recipe } = this.state, existing = this.existingNow(), t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    const cols = recipe.columns;
    const set = (i, patch) => this.edit(r => {
      const c = r.columns[i], was = c.name;
      Object.assign(c, patch);
      for (const k of Object.keys(c)) if (c[k] === undefined) delete c[k];
      // A rename follows into the rules.
      if (patch.name !== undefined && patch.name !== was) {
        r.rules.sort = (r.rules.sort || []).map(x => (x === was ? patch.name : x));
        if (r.rules.deleteColumn === was) r.rules.deleteColumn = patch.name;
      }
    });
    const move = (i, by) => this.edit(r => { const [c] = r.columns.splice(i, 1); r.columns.splice(i + by, 0, c); });
    const remove = i => this.edit(r => {
      const [c] = r.columns.splice(i, 1);
      r.rules.sort = (r.rules.sort || []).filter(x => x !== c.name);
      if (r.rules.deleteColumn === c.name) r.rules.deleteColumn = '';
    });
    const add = () => this.edit(r => {
      let n = r.columns.length + 1; while (r.columns.some(c => c.name.toLowerCase() === 'column' + n)) n++;
      r.columns.push({ id: 'c' + crypto.randomUUID().slice(0, 8), name: 'Column' + n, type: 'nvarchar', format: baqFormat('nvarchar'), label: 'Column' + n, updatable: true });
    });
    const text = (c, i, key, attrs = {}) => h('input', { value: c[key] ?? '', ...attrs, onchange: e => set(i, { [key]: e.target.value === '' && key === 'default' ? undefined : e.target.value }) });
    const check = (c, i, key, attrs = {}) => h('input', { type: 'checkbox', checked: key === 'updatable' ? c.updatable !== false : !!c[key], ...attrs,
      onchange: e => set(i, key === 'key' ? { key: e.target.checked || undefined, required: e.target.checked || c.required || undefined } : { [key]: key === 'updatable' ? e.target.checked : (e.target.checked || undefined) }) });
    return [
      h('p', { class: 'ubaq-builder-intro' }, t('The columns of the store. Key columns name a row: they are required and no two rows may share them.')),
      this.table([t('Column'), t('Type'), t('Format'), t('Label'), t('Key'), t('Required'), t('Default'), t('Updatable'), ''], cols.map((c, i) => [
        text(c, i, 'name', { 'data-at': `columns[${i}]` }),
        // A new type starts without a default or rules: they were written for the old one.
        h('select', { onchange: e => set(i, { type: e.target.value, format: baqFormat(e.target.value), default: undefined, min: undefined, max: undefined, maxLength: undefined, list: undefined }) },
          BAQ_TYPES.map(b => h('option', { value: b, selected: c.type === b }, b))),
        text(c, i, 'format'), text(c, i, 'label'),
        // A problem with the columns as a whole (no key column, say) shows the first Key box.
        check(c, i, 'key', i === 0 ? { 'data-at': 'columns' } : {}), check(c, i, 'required', { disabled: !!c.key }),
        text(c, i, 'default', { placeholder: c.type === 'bit' ? t('true / false') : c.type === 'date' || c.type === 'datetime' ? t('yyyy-mm-dd') : '' }),
        check(c, i, 'updatable'),
        h('span', { class: 'ubaq-builder-row-actions' },
          h('button', { type: 'button', class: this.state.ruleOpen === i ? 'ubaq-builder-current' : '', title: t('Rules: limits, a list, a filter'),
            onclick: () => this.set({ ruleOpen: this.state.ruleOpen === i ? -1 : i }) }, t('Rules') + (columnHasRules(c) ? ' •' : '')),
          h('button', { type: 'button', title: t('Move up'), disabled: i === 0, onclick: () => move(i, -1) }, '↑'),
          h('button', { type: 'button', title: t('Move down'), disabled: i === cols.length - 1, onclick: () => move(i, 1) }, '↓'),
          h('button', { type: 'button', title: t('Remove'), disabled: cols.length === 1, onclick: () => remove(i) }, '✕')),
      ]), 'ubaq-builder-columns'),
      h('div', { class: 'ubaq-builder-actions' }, h('button', { type: 'button', onclick: add }, t('Add a column'))),
      cols[this.state.ruleOpen] ? this.renderColumnRules(this.state.ruleOpen) : null,
      existing && existing.builder ? h('p', { class: 'ubaq-builder-note' }, t('A new column is empty (or its default) on existing rows; a removed column is hidden and its values stay in the stored rows; a renamed column keeps its values.')) : null,
      existing && existing.builder && this.renames().length ? h('div', { class: 'ubaq-builder-card' },
        h('p', {}, t('Renamed since the last Generate: {list}. Their values come along: the query reads a value stored under the old name as the new one.',
          { list: this.renames().map(x => `${x.from} → ${x.to}`).join(', ') }))) : null,
    ];
  }

  /** Custom actions: buttons a consumer runs on the selected rows. */
  renderActions() {
    const t = (x, v) => this.tr(x, v), recipe = this.state.recipe, actions = recipe.actions || [];
    const cols = recipe.columns;
    const edit = (i, mutate) => this.edit(r => { r.actions = r.actions || []; mutate(r.actions[i], r); });
    const kinds = { set: t('Set values'), duplicate: t('Duplicate the rows'), delete: t('Delete the rows'), function: t('Call a Function') };
    const add = () => this.edit(r => { r.actions = [...(r.actions || []), { id: 'Action' + ((r.actions || []).length + 1), label: t('New action'), kind: 'set', set: [] }]; });
    return h('fieldset', { class: 'ubaq-builder-actions-list' }, h('legend', {}, t('Actions (buttons that run on the selected rows)')),
      actions.length ? null : h('p', { class: 'ubaq-builder-note' }, t('None. An action sets values, duplicates or deletes the selected rows, or calls an Epicor Function with them.')),
      actions.map((a, i) => h('div', { class: 'ubaq-builder-card' },
        h('div', { class: 'ubaq-builder-grid' },
          h('label', {}, t('ID'), h('input', { value: a.id || '', 'data-at': `actions[${i}]`, onchange: e => edit(i, x => { x.id = e.target.value.trim(); }) })),
          h('label', {}, t('Label'), h('input', { value: a.label || '', onchange: e => edit(i, x => { x.label = e.target.value; }) })),
          h('label', {}, t('Does'), h('select', { onchange: e => edit(i, (x, r) => { r.actions[i] = { id: x.id, label: x.label, kind: e.target.value, ...(e.target.value === 'set' ? { set: [] } : {}) }; }) },
            Object.entries(kinds).map(([k, l]) => h('option', { value: k, selected: a.kind === k }, l)))),
          h('span', { class: 'ubaq-builder-row-actions' }, h('button', { type: 'button', title: t('Remove'), onclick: () => this.edit(r => { r.actions.splice(i, 1); }) }, '✕'))),
        a.kind === 'set' ? h('div', {},
          (a.set || []).map((s, k) => h('div', { class: 'ubaq-builder-inline' },
            h('select', { onchange: e => edit(i, x => { x.set[k].column = e.target.value; }) }, cols.map(c => h('option', { value: c.name, selected: s.column === c.name }, c.name))),
            ' = ', h('input', { value: s.value ?? '', placeholder: t('(empty)'), onchange: e => edit(i, x => { x.set[k].value = e.target.value; }) }),
            h('button', { type: 'button', title: t('Remove'), onclick: () => edit(i, x => { x.set.splice(k, 1); }) }, '✕'))),
          h('button', { type: 'button', onclick: () => edit(i, x => { x.set = [...(x.set || []), { column: (cols.find(c => !c.key) || cols[0]).name, value: '' }]; }) }, t('Set another column'))) : null,
        a.kind === 'function' ? h('div', { class: 'ubaq-builder-grid' },
          h('label', {}, t('Library'), h('input', { value: a.library || '', onchange: e => edit(i, x => { x.library = e.target.value.trim(); }) })),
          h('label', {}, t('Function'), h('input', { value: a.function || '', onchange: e => edit(i, x => { x.function = e.target.value.trim(); }) })),
          h('label', { class: 'ubaq-builder-inline' }, h('input', { type: 'checkbox', checked: !!a.passArgs, onchange: e => edit(i, x => { if (e.target.checked) x.passArgs = true; else delete x.passArgs; }) }),
            t('Also pass the action\'s parameters (a second string input)')),
          h('p', { class: 'ubaq-builder-note' }, t('The Function gets the selected rows as a JSON array (each with _id and _rev) in its first string input. It returns nothing, or rows to save as a JSON array or { "rows": [...], "message": "..." }: rows with an _id update it, rows without one are added.'))) : null)),
      h('div', { class: 'ubaq-builder-actions' }, h('button', { type: 'button', onclick: add }, t('Add an action'))));
  }

  /** A Function action's Function must take the rows (a string), and the parameters when it asks for them, and return
   *  nothing or a string. Throws with the reason. */
  async checkActionFunctions() {
    for (const a of (this.state.recipe.actions || []).filter(x => x.kind === 'function')) {
      const d = await this.describe(a.library, a.function);
      const what = `${a.library}/${a.function}`;
      if (!d.found) throw new Error(this.tr('Action {id}: {f} wasn\'t found, or you can\'t see it.', { id: a.id, f: what }));
      const ins = d.inputs.filter(p => !p.optional), want = a.passArgs ? 2 : 1;
      if (d.inputs.length < want || ins.length > want || d.inputs.slice(0, want).some(p => p.type !== 'System.String'))
        throw new Error(this.tr('Action {id}: {f} must take {n} string input(s): the rows{args}.', { id: a.id, f: what, n: want, args: a.passArgs ? this.tr(' and the parameters') : '' }));
      if (d.outputs.length > 1 || d.outputs.some(p => p.type !== 'System.String'))
        throw new Error(this.tr('Action {id}: {f} must return nothing or one string (the rows to save).', { id: a.id, f: what }));
      if (d.private) throw new Error(this.tr('Action {id}: {f} is private: a directive can\'t call it.', { id: a.id, f: what }));
    }
  }

  /** One column's rules: limits, a list, and (S4) whether it's a filter. */
  renderColumnRules(i) {
    const t = (x, v) => this.tr(x, v), c = this.state.recipe.columns[i];
    const set = patch => this.edit(r => { const x = r.columns[i]; Object.assign(x, patch); for (const k of Object.keys(x)) if (x[k] === undefined || x[k] === '') delete x[k]; });
    const numeric = NUMBER_TYPES.includes(c.type), dated = DATE_TYPES.includes(c.type), text = c.type === 'nvarchar';
    // Every field of the card is marked: a rule's Fix button focuses the first one (fieldFor takes the first in order).
    const mark = { 'data-at': `columns[${i}].rules` };
    const field = (label, key, attrs = {}) => h('label', {}, label, h('input', { value: c[key] ?? '', ...mark, ...attrs, onchange: e => set({ [key]: e.target.value.trim() || undefined }) }));
    const l = c.list || null, source = l ? l.source : '';
    const valuesText = l && l.source === 'values' ? (l.values || []).map(v => (v.label && v.label !== String(v.value) ? `${v.value} = ${v.label}` : String(v.value))).join('\n') : '';
    const parseValues = s => s.split(/\r?\n/).map(x => x.trim()).filter(Boolean).map(x => { const k = x.indexOf('='); return k > 0 ? { value: x.slice(0, k).trim(), label: x.slice(k + 1).trim() } : { value: x }; });
    const setList = patch => set({ list: patch === null ? undefined : { ...(l || {}), ...patch } });
    return h('div', { class: 'ubaq-builder-card' },
      h('h4', {}, t('Rules for {name}', { name: c.label || c.name })),
      numeric || dated ? h('div', { class: 'ubaq-builder-grid' },
        field(dated ? t('Earliest') : t('Minimum'), 'min', { placeholder: dated ? t('yyyy-mm-dd, today, today-7') : '0' }),
        field(dated ? t('Latest') : t('Maximum'), 'max', { placeholder: dated ? t('yyyy-mm-dd, today, today+30') : '100' })) : null,
      text ? h('div', { class: 'ubaq-builder-grid' }, field(t('Maximum length'), 'maxLength', { type: 'number', min: 1 })) : null,
      c.type !== 'bit' ? h('div', { class: 'ubaq-builder-grid' },
        h('label', {}, t('List (shown as a dropdown)'), h('select', { ...mark, onchange: e => setList(e.target.value ? { source: e.target.value } : null) },
          h('option', { value: '' }, t('(none: any value)')),
          h('option', { value: 'values', selected: source === 'values' }, t('These values')),
          h('option', { value: 'userCodes', selected: source === 'userCodes' }, t('A user code type')),
          h('option', { value: 'baq', selected: source === 'baq' }, t('Another BAQ\'s rows'))))) : null,
      source === 'values' ? h('label', {}, t('One value per line; "value = label" shows a label instead'),
        h('textarea', { rows: 5, spellcheck: 'false', onchange: e => setList({ values: parseValues(e.target.value) }) }, valuesText)) : null,
      source === 'userCodes' ? h('div', { class: 'ubaq-builder-grid' }, h('label', {}, t('User code type'), h('input', { value: l.codeType || '', onchange: e => setList({ codeType: e.target.value.trim() }) }))) : null,
      source === 'baq' ? h('div', { class: 'ubaq-builder-grid' },
        h('label', {}, t('BAQ ID'), h('input', { value: l.queryId || '', onchange: e => setList({ queryId: e.target.value.trim() }) })),
        h('label', {}, t('Value column (as the BAQ returns it, e.g. Part_PartNum)'), h('input', { value: l.valueColumn || '', onchange: e => setList({ valueColumn: e.target.value.trim() }) })),
        h('label', {}, t('Display column (optional)'), h('input', { value: l.displayColumn || '', onchange: e => setList({ displayColumn: e.target.value.trim() }) }))) : null,
      h('p', { class: 'ubaq-builder-note' }, t('A save with a value outside these rules is refused, with a message naming the row and the column. Empty values are allowed unless the column is required.')),
      h('label', { class: 'ubaq-builder-inline' }, h('input', { type: 'checkbox', ...mark, checked: !!c.filter, onchange: e => set({ filter: e.target.checked || undefined }) }),
        { eq: t('Filter: adds an optional parameter that picks rows equal to it'), contains: t('Filter: adds an optional parameter that picks rows containing its text'),
          range: t('Filter: adds optional From and To parameters') }[filterKind(c)]));
  }

  /** Whether the old directives use a column the new query no longer has (removed, renamed or retyped). */
  columnsBroken(u, block = this.blockNow()) {
    const old = block && block.recipe;
    if (!old) return true;
    let was;
    try { was = derive(old, this.state.description).ubaqs[0].columns; } catch { return true; }
    const now = new Map(u.designer.QueryFieldDesigner.map(f => [String(f.FieldName).toLowerCase(), String(f.DataType)]));
    return was.some(c => now.get(c.name.toLowerCase()) !== c.type);
  }

  /** Columns renamed since the query was last generated: the stored recipe's column with the same id has another name. */
  renames(block = this.blockNow()) {
    const old = (block && block.recipe && block.recipe.columns) || [];
    return (this.state.recipe.columns || []).map(c => {
      const o = old.find(x => (x.id || x.name) === (c.id || c.name));
      return o && o.name !== c.name ? { from: o.name, to: c.name, column: c } : null;
    }).filter(Boolean);
  }

  renderRules() {
    const { recipe } = this.state, t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    const rules = recipe.rules, src = recipe.source;
    const flagChoices = recipe.columns.filter(c => c.type === 'bit' && !c.key);
    const sort = rules.sort || [];
    return [
      h('div', { class: 'ubaq-builder-grid' },
        h('label', {}, t('Storage'), h('select', { 'data-at': 'source.storage', onchange: e => this.edit(r => { r.source.storage = e.target.value; }) },
          h('option', { value: 'fileStore', selected: src.storage !== 'comment' }, t('FileStore (one document per company)')),
          h('option', { value: 'comment', selected: src.storage === 'comment' }, t('The query\'s comment (small lists; travels with Copy Query and .baq export)')))),
        h('label', { class: 'ubaq-builder-inline' }, h('input', { type: 'checkbox', checked: !!rules.allowNew, onchange: e => this.edit(r => { r.rules.allowNew = e.target.checked; }) }), t('Allow new rows')),
        h('label', { class: 'ubaq-builder-inline' }, h('input', { type: 'checkbox', checked: rules.allowDelete !== false, onchange: e => this.edit(r => { r.rules.allowDelete = e.target.checked; if (!e.target.checked) r.rules.deleteColumn = ''; }) }), t('Allow deletes')),
        h('label', { class: 'ubaq-builder-inline', title: t('A read-only Row column with the row\'s id and revision. Saves use it when a tool doesn\'t send the row\'s RowIdent back.') },
          h('input', { type: 'checkbox', checked: !!rules.showRowId, onchange: e => this.edit(r => { if (e.target.checked) r.rules.showRowId = true; else delete r.rules.showRowId; }) }), t('Show a Row column (for tools that lose the row id)')),
        h('label', {}, t('Delete column (a bit column; checking it deletes the row, for consumers that can\'t delete)'),
          h('select', { 'data-at': 'rules.deleteColumn', disabled: rules.allowDelete === false, onchange: e => this.edit(r => { r.rules.deleteColumn = e.target.value; }) }, h('option', { value: '' }, t('(none)')),
            flagChoices.map(c => h('option', { value: c.name, selected: rules.deleteColumn === c.name }, c.name))))),
      h('fieldset', {}, h('legend', {}, t('Sort order (the key columns when empty)')),
        h('ol', {}, sort.map((x, k) => h('li', {}, x, ' ', h('button', { type: 'button', title: t('Remove'), onclick: () => this.edit(r => { r.rules.sort.splice(k, 1); }) }, '✕')))),
        h('select', { 'data-at': 'rules.sort', onchange: e => { const v = e.target.value; if (v) this.edit(r => { r.rules.sort = [...(r.rules.sort || []), v]; }); } }, h('option', { value: '' }, t('Add a column…')),
          recipe.columns.filter(c => !sort.includes(c.name)).map(c => h('option', { value: c.name }, c.name)))),
      this.renderActions(),
      src.storage === 'comment' ? h('p', { class: 'ubaq-builder-warn ubaq-builder-card' }, t('In the comment, the rows are one company-wide list stored in the query itself. Careful: saving this query from the Kinetic or classic BAQ Designer writes back the comment it loaded, so rows saved since it was opened are lost. This builder, and designers that know about stores, keep the live rows when they save. A store that switches storage starts empty; export its rows first and import them after.')) : null,
      h('p', { class: 'ubaq-builder-note' }, t('Anyone who can run the query can change its rows; its security code decides who that is. Two saves of the same row from stale screens: the second is refused and its row marked.')),
    ];
  }

  renderIdentity() {
    const { recipe } = this.state, existing = this.existingNow(), t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    const id = recipe.identity;
    const field = (label, key, attrs = {}) => h('label', {}, label, h('input', { value: id[key] ?? '', 'data-at': `identity.${key}`, ...attrs, onchange: e => this.edit(r => { r.identity[key] = e.target.value; }) }));
    return [
      h('div', { class: 'ubaq-builder-grid' },
        field(t('Query ID'), 'queryId', { onblur: e => this.checkId(e.target.value) }),
        field(t('Description'), 'description'),
        field(t('Security code'), 'securityCode'),
        h('label', { class: 'ubaq-builder-inline' }, h('input', { type: 'checkbox', checked: id.shared !== false, onchange: e => this.edit(r => { r.identity.shared = e.target.checked; }) }), t('Shared'))),
      existing ? h('p', { class: existing.builder ? '' : 'ubaq-builder-bad' }, existing.builder ? t('{id} exists and was built with the UBAQ Builder: Generate updates it.', { id: existing.queryId })
        : t('{id} already exists and wasn\'t built with the UBAQ Builder.', { id: existing.queryId })) : null,
      h('div', { class: 'ubaq-builder-grid' },
        this.kind() === 'store' ? null : h('label', {}, t('Run-time check'), h('select', { 'data-at': 'drift', onchange: e => this.edit(r => { r.drift = { runtime: e.target.value }; }) },
          h('option', { value: 'types', selected: recipe.drift.runtime !== 'signature' }, t('Output types (no extra cost)')),
          h('option', { value: 'signature', selected: recipe.drift.runtime === 'signature' }, t('Whole signature (one extra query per run)')))),
        h('fieldset', {}, h('legend', {}, t('ExecutionInfo')), (this.kind() === 'store' ? ['status', 'elapsed'] : EXECUTION_INFO).map(x => h('label', { class: 'ubaq-builder-inline' },
          h('input', { type: 'checkbox', 'data-at': 'extras', checked: recipe.extras.executionInfo.includes(x), onchange: e => this.edit(r => {
            const l = r.extras.executionInfo.filter(y => y !== x); if (e.target.checked) l.push(x); r.extras.executionInfo = EXECUTION_INFO.filter(y => l.includes(y)); }) }), t(x))))),
    ];
  }

  async checkId(id) {
    if (!id) return;
    const found = await this.busy(this.tr('Checking the query ID…'), () => this.host.checkQueryId(id));
    this.set({ existing: found ? { queryId: id, ...found, builder: builtWithBuilder(found) } : null });
  }

  renderPreview() {
    const { recipe, description } = this.state, t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    const problems = this.problems();
    // The preview is kept while the recipe is the same. Built afresh on every render, it went back to "Working…" and
    // grew again each time anything redrew (the Query ID check that finishes as the step opens, say), so the page
    // jumped under the pointer and a click on Next could land on nothing.
    const key = JSON.stringify([this.kind(), recipe, this.commentNow(), problems.length]);
    if (this.previewCache && this.previewCache.key === key) return this.previewCache.el;
    const preview = h('div', { class: 'ubaq-builder-preview' }, h('p', { class: 'ubaq-builder-working' }, t('Working…')));
    this.previewCache = { key, el: preview };
    if (!problems.length && this.kind() === 'store') {
      const u = derive(recipe, null).ubaqs[0];
      generate(recipe, null, {}, (() => { let n = 0; return () => `00000000-0000-4000-8000-${String(++n).padStart(12, '0')}`; })(), this.commentNow()).then(async out => {
        const company = await this.company();
        preview.replaceChildren(
          h('h4', {}, t('Columns')), this.table([t('Column'), t('Type'), t('Format'), t('Label'), t('Key'), t('Required'), t('Default'), t('Updatable')],
            u.columns.map(c => [c.name, c.type, c.format, c.label, c.key ? t('yes') : '', c.required ? t('yes') : '', c.default, c.updatable ? t('yes') : ''])),
          ...out.ubaqs[0].directives.flatMap(d => [h('h4', {}, fill(t('{name} directive ({method}, {kind})'), { name: d.name, method: d.method, kind: d.type === 2 ? t('base') : t('post-processing') })),
            h('pre', { class: 'ubaq-builder-code', html: highlight(d.code, 'csharp') })]),
          h('h4', {}, t('Comment')), h('pre', { class: 'ubaq-builder-block' }, await writeBlock(this.commentNow(), await stampStore(recipe))),
          h('h4', {}, fill(t('The document ({name}), empty'), { name: storeName(company, recipe.identity.queryId, recipe) })),
          h('pre', { class: 'ubaq-builder-block' }, JSON.stringify(emptyDocument(recipe.identity.queryId, company, recipe), null, 2)));
      }).catch(e => preview.replaceChildren(h('p', { class: 'ubaq-builder-error' }, String(e && e.message || e))));
    } else if (!problems.length) {
      const u = derive(recipe, description).ubaqs[0];
      generate(recipe, description, {}, (() => { let n = 0; return () => `00000000-0000-4000-8000-${String(++n).padStart(12, '0')}`; })(), this.commentNow()).then(async out => {
        const d = out.ubaqs[0].directives[0];
        preview.replaceChildren(
          h('h4', {}, t('Parameters')), u.parameters.length ? this.table([t('ID'), t('Type'), t('Label'), t('Required')], u.parameters.map(p => [p.id, p.type, p.label, p.mandatory ? t('yes') : ''])) : h('p', {}, t('None.')),
          h('h4', {}, t('Columns')), this.table([t('Column'), t('Type'), t('Format'), t('Label'), t('From')], u.columns.map(c => [c.name, c.type, c.format, c.label, c.from ? c.from + (c.field ? '.' + c.field : '') : ''])),
          h('h4', {}, t('GetList directive')), h('pre', { class: 'ubaq-builder-code', html: highlight(d.code, 'csharp') }),
          h('h4', {}, t('Comment')), h('pre', { class: 'ubaq-builder-block' }, await writeBlock(this.commentNow(), recipe)));
      }).catch(e => preview.replaceChildren(h('p', { class: 'ubaq-builder-error' }, String(e && e.message || e))));
    } else preview.replaceChildren(h('p', {}, t('Fix the problems below to see the preview.')));
    return preview;
  }

  renderGenerate() {
    const s = this.state, { recipe, description } = s, existing = this.existingNow(), t = (x, v) => this.tr(x, v);
    if (!recipe) return null;
    const problems = this.problems();
    const u = problems.length ? null : derive(recipe, description).ubaqs[0];
    const store = this.kind() === 'store', initial = store ? this.initialRows() : null;
    return [
      store ? h('div', { class: 'ubaq-builder-card' },
        h('label', {}, t('Initial rows (optional): a JSON array of objects, written only when the query has no document yet'),
          h('textarea', { class: 'ubaq-builder-rows', rows: 6, spellcheck: 'false', placeholder: '[{ ' + recipe.columns.slice(0, 3).map(c => `"${c.name}": …`).join(', ') + ' }]',
            onchange: e => this.set({ rowsText: e.target.value, rowsOf: recipe.identity.queryId }) }, this.rowsNow() || '')),
        initial.problems.length ? h('ul', { class: 'ubaq-builder-bad' }, initial.problems.map(p => h('li', {}, this.tr(p.message))))
          : initial.rows.length ? h('p', { class: 'ubaq-builder-ok' }, t('{n} rows ready.', { n: initial.rows.length })) : null) : null,
      u && u.parameters.length ? h('div', { class: 'ubaq-builder-grid' }, h('p', {}, t('Values for the first run:')),
        u.parameters.map(p => h('label', {}, p.label + (p.mandatory ? ' *' : ''), h('input', { value: s.testValues[p.id] ?? p.default, placeholder: t(BAQ_WORDS[p.type] || p.type),
          onchange: e => { s.testValues[p.id] = e.target.value; } })))) : null,
      h('div', { class: 'ubaq-builder-actions' },
        h('button', { type: 'button', class: 'ubaq-builder-primary', disabled: !!problems.length || !!s.busy || !!(initial && initial.problems.length), onclick: () => this.generateAll(false) },
          existing && existing.builder ? t('Regenerate {id}', { id: recipe.identity.queryId }) : t('Generate {id}', { id: recipe.identity.queryId }))),
      s.log.length ? h('ol', { class: 'ubaq-builder-log' }, s.log.map(l => h('li', { class: l.ok === true ? 'ubaq-builder-ok' : l.ok === false ? 'ubaq-builder-bad' : '' }, l.text, l.note ? h('span', { class: 'ubaq-builder-note' }, ' — ' + l.note) : null))) : null,
      s.validation ? h('div', { class: 'ubaq-builder-card ubaq-builder-warn' },
        h('p', {}, t('The Epicor check of the directive code:')),
        h('ul', {}, s.validation.map(v => h('li', {}, `[${v.Severity}] ${v.Text || ''}`))),
        h('button', { type: 'button', onclick: () => this.generateAll(true) }, t('Save it disabled anyway'))) : null,
      s.run ? this.renderRun(s.run) : null,
      store && existing && existing.builder ? h('div', { class: 'ubaq-builder-card' },
        h('h4', {}, t('Data')),
        h('p', { class: 'ubaq-builder-note' }, t('Export the rows as a JSON file, or replace them all from one. Both go through the query itself, so its rules and keys apply.')),
        h('div', { class: 'ubaq-builder-actions' },
          h('button', { type: 'button', disabled: !!s.busy || !this.host.download, onclick: () => this.exportRows() }, t('Export data')),
          h('button', { type: 'button', disabled: !!s.busy || !this.host.pickFile || !this.host.updateRows, onclick: () => this.pickImport() }, t('Import data…'))),
        s.importing ? h('div', { class: 'ubaq-builder-card ubaq-builder-warn' },
          h('p', {}, t('Replace the {m} rows of {id} with the {n} rows in the file? This can\'t be undone; export first if you may want them back.',
            { m: s.importing.existing.length, n: s.importing.rows.length, id: recipe.identity.queryId })),
          h('div', { class: 'ubaq-builder-actions' },
            h('button', { type: 'button', class: 'ubaq-builder-primary', disabled: !!s.busy, onclick: () => this.confirmImport() }, t('Replace the rows')),
            h('button', { type: 'button', onclick: () => this.set({ importing: null }) }, t('Cancel')))) : null,
        s.dataNote ? h('p', { class: 'ubaq-builder-ok' }, s.dataNote) : null) : null,
      existing && existing.builder && s.log.length && !s.busy ? h('div', { class: 'ubaq-builder-actions' },
        h('button', { type: 'button', onclick: () => { this.host.openQuery(recipe.identity.queryId); this.onDone({ queryId: recipe.identity.queryId }); } }, t('Open the query')),
        this.host.openInCaret ? h('button', { type: 'button', onclick: () => this.host.openInCaret(recipe.identity.queryId, 'GetList') }, t('Open the directive in Caret')) : null,
        store && this.host.openInCaret ? h('button', { type: 'button', onclick: () => this.host.openInCaret(recipe.identity.queryId, 'Update') }, t('Open the Update directive in Caret')) : null,
        h('button', { type: 'button', onclick: () => this.onDone({ queryId: recipe.identity.queryId }) }, t('Done'))) : null,
    ];
  }

  renderRun(run) {
    const t = (x, v) => this.tr(x, v);
    const rows = run.Results || [], info = run.ExecutionInfo || [], errors = run.Errors || [];
    const cols = rows.length ? Object.keys(rows[0]).filter(k => !['RowMod', 'RowIdent', 'SysRowID'].includes(k)) : [];
    return h('div', { class: 'ubaq-builder-card' },
      h('h4', {}, t('First run: {n} rows', { n: rows.length })),
      rows.length ? this.table(cols, rows.slice(0, 50).map(r => cols.map(c => r[c] == null ? '' : String(r[c])))) : null,
      info.length ? this.table([t('Name'), t('Value')], info.map(r => [r.Name, r.Value])) : null,
      errors.length ? h('ul', { class: 'ubaq-builder-bad' }, errors.map(e => h('li', {}, e.ErrorText || JSON.stringify(e)))) : null);
  }

  renderBuilt() {
    const s = this.state, t = (x, v) => this.tr(x, v);
    if (!s.built) return h('p', {}, t('Listing built queries…'));
    if (!s.built.length) return h('p', {}, t('No query built with the UBAQ Builder yet.'));
    const label = { ok: t('up to date'), drifted: t('drifted'), modified: t('edited by hand'), missing: t('Function missing'), broken: t('broken block'), error: t('error') };
    return this.table([t('Query'), t('Description'), t('Built from'), t('Status'), ''], s.built.map(b => [
      b.queryId, b.description, b.source,
      // What changed or went wrong is shown in the row itself, not only in a hover title.
      h('div', {}, h('span', { class: b.status === 'ok' ? 'ubaq-builder-ok' : 'ubaq-builder-bad' }, label[b.status] || b.status),
        b.status !== 'ok' && b.detail && !b.source.endsWith(b.detail) ? h('pre', { class: 'ubaq-builder-detail' }, b.detail) : null,
        b.status === 'broken' ? h('p', { class: 'ubaq-builder-note' }, t(BROKEN_BLOCK)) : null),
      b.status !== 'broken' ? h('button', { type: 'button', onclick: () => this.reopen(b.comment) }, b.status === 'drifted' ? t('Open and update') : t('Open in builder')) : '']));
  }

  /** A table in a box that scrolls sideways when it's wider than the panel. `cls` adds a class to the table. */
  table(head, rows, cls = '') {
    return h('div', { class: 'ubaq-builder-table-box' }, h('table', { class: ('ubaq-builder-table ' + cls).trim() }, h('thead', {}, h('tr', {}, head.map(c => h('th', {}, c)))),
      h('tbody', {}, rows.map(r => h('tr', {}, r.map(c => h('td', {}, c)))))));
  }
}
