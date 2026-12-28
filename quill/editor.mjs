// Quill editor (quill/editor.mjs; quill/README.md). A native textarea keeps undo, IME, selection, the clipboard and
// accessibility. Its text is transparent and it lies over the highlighted code (highlight.mjs), with a line-number
// gutter, a layer for error marks, and the autocomplete popup (complete.mjs). Lines never wrap, so line N sits at
// (N - 1) x line height. Styles: quill/quill.css.
// The text helpers come first and are pure (no DOM), so they also run in node. The Editor class is the only part
// that needs a page. Languages: 'sql', 'linq', 'csharp' (colors only, no completion).
'use strict';
import { tokens, highlight } from './highlight.mjs';
import { complete } from './complete.mjs';

export const INDENT = '    ';

/** An event's real target, through shadow roots: a document listener sees e.target retargeted to the shadow host. */
export const eventTargetOf = e => (e && typeof e.composedPath === 'function' && e.composedPath()[0]) || (e && e.target) || null;
/** The element with focus where node lives: its shadow root's, else the document's. */
export const focusedIn = (node, doc) => {
  const root = node && typeof node.getRootNode === 'function' ? node.getRootNode() : null;
  return (root && 'activeElement' in root ? root.activeElement : null) ?? (doc ? doc.activeElement : null);
};

// ---------- positions ----------

// 1-based line and column of a text offset (a column counts characters; a tab is one).
export function lineCol(text, offset) {
  const at = Math.max(0, Math.min(offset, text.length));
  let line = 1, start = 0;
  for (let i = text.indexOf('\n'); i >= 0 && i < at; i = text.indexOf('\n', i + 1)) { line++; start = i + 1; }
  return { line, col: at - start + 1 };
}

// The offset of a 1-based line and column, clamped to the text and to the end of that line.
export function offsetAt(text, line, col) {
  let at = 0;
  for (let l = 1; l < line; l++) { const nl = text.indexOf('\n', at); if (nl < 0) return text.length; at = nl + 1; }
  const nl = text.indexOf('\n', at);
  return Math.min(at + Math.max(0, (col || 1) - 1), nl < 0 ? text.length : nl);
}

export function lineCount(text) {
  let n = 1;
  for (let i = text.indexOf('\n'); i >= 0; i = text.indexOf('\n', i + 1)) n++;
  return n;
}

// The whole lines a selection touches: { from, to }, without the final newline. A selection that ends just after a
// newline does not take in the next line.
export function lineRange(text, start, end = start) {
  const from = start > 0 ? text.lastIndexOf('\n', start - 1) + 1 : 0;
  const last = end > start && text[end - 1] === '\n' ? end - 1 : end;
  const nl = text.indexOf('\n', last);
  return { from, to: nl < 0 ? text.length : nl };
}

// ---------- editing ----------
// Each helper returns the edit to make, { from, to, text } (replace text[from, to) with text), and the selection to
// leave afterwards, { start, end }; or null when nothing would change.

export function commentMarker(lang) { return lang === 'sql' ? '--' : '//'; }

// Toggle line comments: when every non-blank line is commented, uncomment them all (the marker and one space);
// otherwise comment each non-blank line after its indent. Blank lines stay as they are.
export function commentLines(text, start, end, lang) {
  const mark = commentMarker(lang);
  const { from, to } = lineRange(text, start, end);
  const old = text.slice(from, to), lines = old.split('\n');
  const blank = l => /^[ \t]*$/.test(l);
  const indentOf = l => /^[ \t]*/.exec(l)[0].length;
  if (lines.every(blank)) return null;
  const remove = lines.every(l => blank(l) || l.slice(indentOf(l)).startsWith(mark));
  const cut = l => mark.length + (l[indentOf(l) + mark.length] === ' ' ? 1 : 0);
  const out = lines.map(l => {
    if (blank(l)) return l;
    const w = indentOf(l);
    return remove ? l.slice(0, w) + l.slice(w + cut(l)) : l.slice(0, w) + mark + ' ' + l.slice(w);
  }).join('\n');
  if (out === old) return null;
  if (start !== end) return { from, to, text: out, start: from, end: from + out.length };
  // A bare caret stays on the same character.
  const line = lines[0], at = from + indentOf(line);
  let caret = start;
  if (!blank(line)) {
    if (!remove && start >= at) caret = start + mark.length + 1;
    if (remove && start > at) caret = Math.max(at, start - cut(line));
  }
  return { from, to, text: out, start: caret, end: caret };
}

// Tab and Shift+Tab. Tab with no selection inserts 4 spaces; with a selection it indents every touched line (empty
// lines stay empty). Shift+Tab removes up to 4 spaces or one tab from each touched line. With no selection the caret
// stays on its character; with one, the changed lines are selected.
export function indentLines(text, start, end, outdent = false) {
  if (!outdent && start === end) return { from: start, to: end, text: INDENT, start: start + INDENT.length, end: start + INDENT.length };
  const { from, to } = lineRange(text, start, end);
  const old = text.slice(from, to), lines = old.split('\n');
  let first = 0;
  const out = lines.map((l, k) => {
    if (!outdent) return l ? INDENT + l : l;
    const m = /^( {1,4}|\t)/.exec(l);
    if (k === 0) first = m ? m[0].length : 0;
    return m ? l.slice(m[0].length) : l;
  }).join('\n');
  if (out === old) return null;
  if (outdent && start === end) { const caret = Math.max(from, start - first); return { from, to, text: out, start: caret, end: caret }; }
  return { from, to, text: out, start: from, end: from + out.length };
}

// What Enter inserts: a newline plus the current line's indent (up to the caret). In LINQ, a line that ends in an
// opening { or ( indents the next one 4 more.
export function newlineIndent(text, caret, lang) {
  const before = text.slice(caret > 0 ? text.lastIndexOf('\n', caret - 1) + 1 : 0, caret);
  let indent = /^[ \t]*/.exec(before)[0];
  if (lang !== 'sql' && /[({][ \t]*$/.test(before)) indent += INDENT;
  return '\n' + indent;
}

// ---------- statements: what Run runs ----------

// The statements in a text, in order: [{ start, end, stop }]. start and end bound the statement's trimmed text
// (without its ;); stop is just after its ; when it has one, otherwise end. Strings and comments never split, and a
// stretch holding only comments is not a statement.
// SQL: a top-level ; or a blank line ends a statement. LINQ: only a top-level ; does (C# queries span blank lines).
// Run sends one of them (targetOf), in both languages.
export function statements(text, lang) {
  const sql = lang === 'sql', out = [];
  let pos = 0, from = 0, depth = 0, code = false;
  const close = (end, stop) => {
    if (code) {
      const seg = text.slice(from, end);
      const s = from + seg.length - seg.trimStart().length, e = from + seg.trimEnd().length;
      out.push({ start: s, end: e, stop: stop ?? e });
    }
    code = false; depth = 0;
  };
  for (const [type, t] of tokens(text, lang)) {
    if (type === 'op' && t === ';' && depth === 0) { close(pos, pos + 1); from = pos + 1; }
    else if (type === 'ws') {
      const m = sql ? /\n[ \t]*\n/.exec(t) : null;
      if (m) { const cut = pos + m.index + 1; close(cut); from = cut; }
    } else if (type !== 'comment') {
      code = true;
      if (type === 'op') { if ('([{'.includes(t)) depth++; else if (')]}'.includes(t) && depth > 0) depth--; }
    }
    pos += t.length;
  }
  close(text.length);
  return out;
}

// The statement under the caret: { text, start, end }. A caret inside a statement, or right after its ;, picks that
// statement. A caret between statements (on a blank line, or in the spaces after a ;) picks the one above it, or the
// first one when it is above them all. No statement at all gives empty text at the caret.
export function statementAt(text, caret, lang) {
  const list = statements(text, lang);
  const hit = list.find(s => caret >= s.start && caret <= s.stop) ?? list.filter(s => s.stop < caret).pop() ?? list[0];
  return hit ? { text: text.slice(hit.start, hit.end), start: hit.start, end: hit.end } : { text: '', start: caret, end: caret };
}

// What Run runs: the selection (trimmed) when it holds more than spaces, otherwise the statement under the caret.
export function targetOf(text, start, end, lang) {
  if (end > start) {
    const sel = text.slice(start, end);
    if (/\S/.test(sel)) {
      const lead = sel.length - sel.trimStart().length, body = sel.trim();
      return { text: body, start: start + lead, end: start + lead + body.length };
    }
  }
  return statementAt(text, start, lang);
}

// ---------- SQL formatter ----------
// Clauses start a line at the current depth; the select list goes one column per line, 4 deeper (TOP and DISTINCT
// stay on the SELECT line); a ( that opens a subquery goes one level deeper and its ) gets its own line. Keywords and
// functions are upper-cased, names keep their case. -- comments keep their line, /* */ comments stay inline. A blank
// line or a ; between statements is kept as one blank line, so the statements stay apart.

const CLAUSES = ['LEFT OUTER JOIN', 'RIGHT OUTER JOIN', 'FULL OUTER JOIN', 'UNION ALL', 'GROUP BY', 'ORDER BY', 'LEFT JOIN', 'RIGHT JOIN', 'FULL JOIN',
  'INNER JOIN', 'CROSS JOIN', 'CROSS APPLY', 'OUTER APPLY', 'SELECT', 'FROM', 'WHERE', 'HAVING', 'UNION', 'EXCEPT', 'INTERSECT', 'JOIN', 'OFFSET', 'WITH']
  .map(c => c.split(' '));
const PAIRS = new Set(['<=', '>=', '<>', '!=', '!<', '!>']);

export function formatSql(sql) {
  // Significant tokens. `blank` marks a token that came after a blank line.
  const raw = tokens(String(sql ?? ''), 'sql'), toks = [];
  let blankBefore = false;
  for (let i = 0; i < raw.length; i++) {
    let [type, text] = raw[i];
    if (type === 'ws') { if (/\n[ \t]*\n/.test(text)) blankBefore = true; continue; }
    if (type === 'op' && raw[i + 1] && raw[i + 1][0] === 'op' && PAIRS.has(text + raw[i + 1][1])) text += raw[++i][1];
    const last = toks[toks.length - 1];
    if ((type === 'keyword' || type === 'function') && last && last.text === '.') type = 'ident'; // p.Order is a name
    toks.push({ type, text: type === 'keyword' || type === 'function' ? text.toUpperCase() : text, blank: blankBefore });
    blankBefore = false;
  }

  const lines = [], stack = [];
  let cur = '', depth = 0, inSelect = false, head = null, pending = null, prev = null;
  const ind = d => INDENT.repeat(d);
  const blankCur = () => !/\S/.test(cur);
  const newline = indent => { lines.push(cur.replace(/[ \t]+$/, '')); cur = indent; };
  const fresh = indent => { pending = null; if (blankCur()) cur = indent; else newline(indent); }; // start a line now
  const plainOpen = () => { let n = 0; for (let k = stack.length - 1; k >= 0 && !stack[k].sub; k--) n++; return n; };
  const put = (text, space) => {
    if (pending !== null) { if (blankCur()) cur = pending; else newline(pending); pending = null; space = false; }
    if (blankCur()) space = false;
    cur += (space ? ' ' : '') + text;
  };
  const spaced = t => {
    if (!prev) return false;
    const p = prev.text;
    if (t.text === ',' || t.text === ';' || t.text === ')') return false;
    if (p === '(' || p === '.' || prev.unary) return false;
    if (t.text === '.') return !(prev.type === 'ident' || prev.type === 'quoted' || prev.type === 'parameter' || prev.type === 'alias' || prev.type === 'subquery' || p === ')');
    if (t.text === '(') return !(prev.type === 'function' || prev.type === 'ident' || prev.type === 'quoted' || prev.type === 'field');
    return true;
  };
  const endStatement = () => {
    if (!blankCur()) lines.push(cur.replace(/[ \t]+$/, ''));
    if (lines.length && lines[lines.length - 1] !== '') lines.push('');
    cur = ''; depth = 0; inSelect = false; head = null; pending = null; prev = null; stack.length = 0;
  };

  for (let i = 0; i < toks.length; i++) {
    const t = toks[i];
    if (t.blank && prev && !stack.length) endStatement();
    if (t.type === 'comment') {
      if (t.text.startsWith('--')) {
        const next = pending ?? ind(depth) + (prev ? INDENT : '');
        pending = null; if (head) head = null;
        cur += (blankCur() ? '' : ' ') + t.text;
        newline(next);
      } else { put(t.text, !!prev); prev = t; }
      continue;
    }
    if (t.type === 'op' && t.text === ';') {
      put(';', false); prev = t;
      if (!stack.length && i < toks.length - 1) endStatement();
      continue;
    }
    // Just after SELECT: DISTINCT, ALL and TOP (n) [PERCENT] [WITH TIES] stay on its line, then the columns start.
    if (head) {
      const w = t.type === 'keyword' ? t.text : '';
      if (head === 'start' && (w === 'DISTINCT' || w === 'ALL')) { put(t.text, true); prev = t; continue; }
      if (head === 'start' && w === 'TOP') { put(t.text, true); head = 'top'; prev = t; continue; }
      if (head === 'top' && (t.type === 'number' || t.type === 'parameter')) { put(t.text, true); head = 'count'; prev = t; continue; }
      if (head === 'count' && (w === 'PERCENT' || (w === 'WITH' && toks[i + 1] && toks[i + 1].text === 'TIES') || (w === 'TIES' && prev.text === 'WITH'))) { put(t.text, true); prev = t; continue; }
      if (head !== 'inTop' && !(head === 'top' && t.text === '(')) { head = null; pending = ind(depth) + INDENT; }
    }
    if (t.type === 'keyword' && !plainOpen()) {
      const c = CLAUSES.find(c => c.every((w, k) => toks[i + k] && toks[i + k].type === 'keyword' && toks[i + k].text === w));
      const cte = c && c[0] === 'WITH' ? toks[i + 1] && (toks[i + 1].type === 'ident' || toks[i + 1].type === 'quoted') : true;
      if (c && cte) {
        fresh(ind(depth)); cur += c.join(' ');
        i += c.length - 1; prev = toks[i];
        inSelect = c[0] === 'SELECT'; head = inSelect ? 'start' : null;
        continue;
      }
    }
    if (t.type === 'op' && t.text === ',') {
      put(',', false); prev = t;
      if (inSelect && !head && !plainOpen()) pending = ind(depth) + INDENT;
      continue;
    }
    if (t.type === 'op' && t.text === '(') {
      const sub = !!toks[i + 1] && toks[i + 1].type === 'keyword' && toks[i + 1].text === 'SELECT';
      put('(', spaced(t)); prev = t;
      stack.push({ sub, depth, inSelect, head });
      if (sub) { depth++; inSelect = false; head = null; } else if (head === 'top') head = 'inTop';
      continue;
    }
    if (t.type === 'op' && t.text === ')') {
      const open = stack.pop();
      if (open && open.sub) { depth = open.depth; inSelect = open.inSelect; head = null; fresh(ind(depth)); cur += ')'; }
      else { put(')', false); if (open && open.head === 'top' && head === 'inTop') head = 'count'; }
      prev = t; continue;
    }
    t.unary = t.type === 'op' && (t.text === '-' || t.text === '+') &&
      (!prev || (prev.type === 'op' && prev.text !== ')') || (prev.type === 'keyword' && prev.text !== 'END'));
    put(t.text, spaced(t)); prev = t;
  }
  if (!blankCur()) lines.push(cur.replace(/[ \t]+$/, ''));
  while (lines.length && lines[lines.length - 1] === '') lines.pop();
  return lines.length ? lines.join('\n') + '\n' : '';
}

// ---------- autocomplete helpers ----------

// Whether a typed character opens (or re-queries) the popup: null to close it, or the options for complete().
// It opens straight after ".", after two characters of a name (one is enough after a "."), and in SQL straight
// after "FROM ", "JOIN " or "APPLY " (a table comes next). Deletions and pastes (typed is null) close it.
export function completeTrigger(text, caret, typed, lang) {
  if (typed === '.') return { explicit: false };
  if (typed === ' ' && lang === 'sql' && /\b(?:FROM|JOIN|APPLY)[ \t]$/i.test(text.slice(Math.max(0, caret - 24), caret))) return { explicit: true };
  if (typeof typed === 'string' && /^[\w@$#]$/.test(typed)) {
    let s = caret; while (s > 0 && /[\w@$#]/.test(text[s - 1])) s--;
    let k = s - 1; while (k >= 0 && (text[k] === ' ' || text[k] === '\t')) k--;
    if (caret - s >= 2 || text[k] === '.') return { explicit: false };
  }
  return null;
}

// The tile a suggestion shows: its kind (for the color class) and letter. SQL's functions come from complete() as
// methods; they show as functions.
const TILES = { column: 'C', table: 'T', keyword: 'K', function: 'F', variable: 'V', property: 'P', method: 'M', static: 'S' };
export function kindTile(kind, lang) {
  const k = lang === 'sql' && kind === 'method' ? 'function' : TILES[kind] ? kind : 'other';
  return { kind: k, letter: TILES[k] ?? (String(kind || '?')[0] || '?').toUpperCase() };
}

// Where the popup goes, in viewport pixels. x, y: the top-left of the word being completed; w, h: the popup's size.
// It sits just under the caret line, left edge on the word, kept inside the view. When it doesn't fit below it flips
// above; when it fits neither way it takes the roomier side and gets a maxHeight.
export function placePopup({ x, y, lineH, w, h, viewW, viewH, margin = 4 }) {
  const left = Math.max(margin, Math.min(x, viewW - w - margin));
  const below = y + lineH + 2, roomBelow = viewH - margin - below, roomAbove = y - 2 - margin;
  if (h <= roomBelow) return { left, top: below, above: false, maxHeight: null };
  if (h <= roomAbove) return { left, top: y - 2 - h, above: true, maxHeight: null };
  if (roomAbove > roomBelow) return { left, top: margin, above: true, maxHeight: Math.max(0, roomAbove) };
  return { left, top: below, above: false, maxHeight: Math.max(0, roomBelow) };
}

// ---------- the editor ----------

const NO_SCHEMA = { dbSets: [], tables: [], columns: () => [] };
const CHUNK = 100; // popup rows are added this many at a time as the list scrolls, so a long list opens fast
let editors = 0;

const LANGS = ['sql', 'linq', 'csharp'];
const normLang = v => LANGS.includes(v) ? v : 'linq';

// new Editor(host, options):
//   lang       'sql' | 'linq' | 'csharp'
//   schema     the schema provider: { forComplete() -> complete()'s schema, columns(dbSet) -> Promise (load that table's
//              columns; complete() is asked again when it resolves) }
//   context    the host's SQL context (complete.mjs), or a function returning it (asked at each keystroke); its baq flag
//              and alias names also color BAQ syntax (highlight.mjs)
//   t          (english) => text, for every string the editor shows (labels, descriptions); default: the English
//   popupParent where the completion list goes: an element, or a function returning one (asked each time it opens);
//              default: the editor's own <dialog> when it sits in one (a modal dialog is in the top layer), else <body>.
//              The list is position: fixed at viewport coordinates, so the parent and its ancestors must not have a
//              transform, filter or contain (they would make it fixed to them instead, and the list would sit elsewhere).
// destroy() removes the list and the document and window listeners, for a host that discards the editor.
//   onRun, onCheck (Ctrl+Enter, Ctrl+Shift+Enter), onFormat (Shift+Alt+F; default format()), onChange(text), onCursor(pos)
export class Editor {
  constructor(host, { lang = 'linq', schema = null, context = null, t = null, popupParent = null, onRun, onCheck, onFormat, onChange, onCursor } = {}) {
    const doc = this._doc = host.ownerDocument || document;
    this.host = host; this.schema = schema; this.context = context; this.t = typeof t === 'function' ? t : s => s; this.popupParent = popupParent;
    this.onRun = onRun; this.onCheck = onCheck; this.onFormat = onFormat; this.onChange = onChange; this.onCursor = onCursor;
    this._lang = normLang(lang);
    this._id = 'quill-editor-' + (++editors);
    this._lines = 0; this._items = []; this._range = null; this._active = -1; this._rendered = 0; this._request = 0; this._mark = null;
    this._applying = false; this._silent = false; this._cursorQueued = false; this._tabOut = false;

    const make = (tag, cls, attrs = {}) => { const e = doc.createElement(tag); if (cls) e.className = cls; for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); return e; };
    const gutter = make('div', 'ed-gutter', { 'aria-hidden': 'true' });
    this._numbers = make('div'); gutter.append(this._numbers);
    this._code = make('pre', 'ed-code', { 'aria-hidden': 'true' });
    this._marks = make('div', 'ed-marks', { 'aria-hidden': 'true' });
    this._measure = make('span', 'ed-measure', { 'aria-hidden': 'true' });
    const input = this.input = make('textarea', 'ed-input', {
      spellcheck: 'false', autocapitalize: 'off', autocomplete: 'off', autocorrect: 'off', wrap: 'off',
      'aria-autocomplete': 'list', 'aria-haspopup': 'listbox', 'aria-expanded': 'false', 'aria-controls': this._id + '-list' });
    this._area = make('div', 'ed-area');
    this._area.append(this._code, this._marks, input, this._measure);
    host.classList.add('editor');
    host.dataset.lang = this._lang;
    host.replaceChildren(gutter, this._area);
    this._label();

    // The popup lives on <body> with fixed position, so a short editor never clips it.
    const pop = this._pop = make('ul', 'ed-complete', { id: this._id + '-list', role: 'listbox', 'aria-label': this.t('Suggestions') });
    pop.hidden = true;
    pop.addEventListener('mousedown', e => { e.preventDefault(); const li = e.target.closest && e.target.closest('li'); if (li) this._accept(+li.dataset.index); });
    pop.addEventListener('scroll', () => { if (pop.scrollTop + pop.clientHeight > pop.scrollHeight - 60) this._renderMore(); });
    doc.body.append(pop);

    input.addEventListener('input', e => this._onInput(e));
    input.addEventListener('keydown', e => this._onKey(e));
    input.addEventListener('scroll', () => { this._sync(); this._place(); });
    input.addEventListener('click', () => this._close());
    // On blur the list closes a moment later, unless focus came back (a host button that refocuses the editor, or the
    // browser passing focus through the list). 120 ms is a feel default, not a measured bound; it only delays closing.
    // Focus and event targets are read through shadow roots: inside one (an app host can mount the editor there), the
    // document's activeElement and a document listener's e.target are the shadow host, never the editor or its list.
    const focused = () => focusedIn(input, doc);
    // A destroyed editor schedules nothing: its text area can still blur as the host removes it, and an app host may have
    // closed the scope's timers by then (Inlay does, after the app's close handlers run).
    input.addEventListener('blur', () => { if (this._destroyed) return; setTimeout(() => { if (!this._destroyed && focused() !== input) this._close(); }, 120); });
    for (const name of ['keyup', 'click', 'focus', 'select']) input.addEventListener(name, () => this._cursor());
    // Listeners outside the host, kept so destroy() can remove them.
    this._onSelection = () => { if (focused() === input) this._cursor(); };
    // The list is fixed to the viewport, so a real change of the window's size closes it; a resize event that leaves the
    // size as it was (a zoomed browser can send one) doesn't.
    const view = doc.defaultView;
    this._size = view ? [view.innerWidth, view.innerHeight] : null;
    this._onResize = () => {
      const now = view ? [view.innerWidth, view.innerHeight] : null;
      if (this._size && now && now[0] === this._size[0] && now[1] === this._size[1]) return;
      this._size = now; this._close();
    };
    // The list is fixed to the viewport: any scroll outside it and the editor's own text (the page, a panel holding the
    // editor) would leave it behind, so it closes. Capture phase: scroll events don't bubble.
    this._onScroll = e => { const t = eventTargetOf(e); if (t !== this.input && t !== pop && !(pop.contains && t && pop.contains(t))) this._close(); };
    doc.addEventListener('selectionchange', this._onSelection);
    doc.addEventListener('scroll', this._onScroll, true);
    if (typeof ResizeObserver === 'function') { this._resizer = new ResizeObserver(() => { this._sync(); this._place(); }); this._resizer.observe(this._area); }
    if (doc.defaultView) doc.defaultView.addEventListener('resize', this._onResize);
    this._render();
  }

  // ----- public API (quill/README.md) -----
  get value() { return this.input.value; }
  // Setting the text while the editor has focus goes through the browser's editing path, so Ctrl+Z still works and
  // brings the old text back. Otherwise (or when that path is refused) the text is assigned directly. onChange is not
  // called: whoever sets the text already knows it.
  set value(text) {
    text = text == null ? '' : String(text);
    const input = this.input;
    this._close(); this._clearMark();
    if (text === input.value) return;
    if (focusedIn(input, this._doc) === input && !input.readOnly) {
      input.setSelectionRange(0, input.value.length);
      this._silent = true;
      try { this._doc.execCommand(text ? 'insertText' : 'delete', false, text); } catch { /* not supported: assign below */ }
      finally { this._silent = false; }
      if (input.value === text) return;
    }
    input.value = text;
    this._render(); this._cursor();
  }
  get lang() { return this._lang; }
  set lang(v) {
    v = normLang(v);
    if (v === this._lang) return;
    this._lang = v; this.host.dataset.lang = v;
    this._label(); this._close(); this._clearMark(); this._render();
  }
  get readOnly() { return this.input.readOnly; }
  set readOnly(v) { this.input.readOnly = !!v; this.host.classList.toggle('is-readonly', !!v); if (v) this._close(); }
  // Scroll position, so a caller can keep it per query tab: { top, left }.
  get scroll() { return { top: this.input.scrollTop, left: this.input.scrollLeft }; }
  set scroll(v) { this.input.scrollTop = (v && v.top) || 0; this.input.scrollLeft = (v && v.left) || 0; this._sync(); }

  focus() { this.input.focus(); }
  selection() { return { start: this.input.selectionStart, end: this.input.selectionEnd }; }
  // { line, col } of the caret, 1-based.
  position() { const i = this.input; return lineCol(i.value, i.selectionDirection === 'backward' ? i.selectionStart : i.selectionEnd); }
  setCursor(pos) { this._caret(Math.max(0, Math.min(Number(pos) || 0, this.input.value.length))); }
  insert(text) { const { start, end } = this.selection(); this._replace(start, end, String(text ?? '')); }
  target() { const { start, end } = this.selection(); return targetOf(this.input.value, start, end, this._lang); }

  toggleComment() {
    if (this.input.readOnly) return false;
    const { start, end } = this.selection();
    return this._apply(commentLines(this.input.value, start, end, this._lang));
  }
  // Empties the editor through the editing path, so Ctrl+Z brings the text back. Returns false when it was empty.
  clear() {
    if (!this.input.value || this.input.readOnly) return false;
    this._replace(0, this.input.value.length, '');
    return true;
  }
  // Formats the selection, or the statement under the caret, and selects the result. SQL only: false in LINQ.
  format() {
    if (this._lang !== 'sql') return false;
    if (this.input.readOnly) return true;
    const t = this.target();
    if (!t.text) return true;
    const out = formatSql(t.text).trimEnd();
    if (out !== t.text) this._replace(t.start, t.end, out, true);
    else { this.input.focus(); this.input.setSelectionRange(t.start, t.end); }
    return true;
  }
  // Marks a server error: span = { line, col, length }, 1-based, in the text that was sent; base = where that text
  // starts in the editor (target().start), 0 when the whole editor was sent. Selects the span and underlines it until
  // the text changes. null clears the mark.
  markError(span, base = 0) {
    this._clearMark();
    if (!span) return;
    const v = this.input.value, at = Math.max(0, Math.min(Number(base) || 0, v.length));
    const start = at + offsetAt(v.slice(at), span.line || 1, span.col || 1);
    const end = Math.min(v.length, start + Math.max(1, span.length || 1));
    this._mark = { start, end };
    this._drawMark();
    this.input.focus();
    this.input.setSelectionRange(start, end);
    this._reveal(start); this._cursor();
  }

  // ----- drawing -----
  _label() { this.input.setAttribute('aria-label', this.t(this._lang === 'sql' ? 'SQL editor' : this._lang === 'csharp' ? 'C# editor' : 'LINQ editor')); }
  // The host's context now (an object, or what its function gives).
  _ctx() { try { const c = typeof this.context === 'function' ? this.context() : this.context; return c || {}; } catch { return {}; } }
  // Re-colors (after the host's context changed: new aliases, say).
  refresh() { this._render(); }
  _render() {
    const v = this.input.value;
    const ctx = this._lang === 'sql' ? this._ctx() : {};
    this._code.innerHTML = highlight(v, this._lang, { baq: !!ctx.baq, aliases: Object.keys(ctx.aliases || {}) }); // highlight.mjs escapes the text
    const n = lineCount(v);
    if (n !== this._lines) { this._lines = n; this._numbers.textContent = Array.from({ length: n }, (_, k) => k + 1).join('\n'); }
    if (this._mark) this._drawMark();
    this._sync();
  }
  _sync() {
    const x = -this.input.scrollLeft, y = -this.input.scrollTop;
    this._code.style.transform = this._marks.style.transform = `translate(${x}px, ${y}px)`;
    this._numbers.style.transform = `translateY(${y}px)`;
  }
  _drawMark() {
    const v = this.input.value, { start, end } = this._mark, d = this._doc;
    const mark = d.createElement('mark');
    const shown = v.slice(start, end);
    mark.textContent = !shown || shown[0] === '\n' ? ' ' : shown; // an error at a line's end still shows
    this._marks.replaceChildren(d.createTextNode(v.slice(0, start)), mark);
  }
  _clearMark() { if (this._mark) { this._mark = null; this._marks.replaceChildren(); } }
  // Width in pixels of a line's text up to an offset (tabs and wide characters measured as drawn).
  _widthTo(pos) {
    const v = this.input.value;
    this._measure.textContent = v.slice(pos > 0 ? v.lastIndexOf('\n', pos - 1) + 1 : 0, pos);
    return this._measure.getBoundingClientRect().width;
  }
  _metrics() {
    const cs = getComputedStyle(this.input);
    return { lineH: parseFloat(cs.lineHeight) || 20, padT: parseFloat(cs.paddingTop) || 0, padL: parseFloat(cs.paddingLeft) || 0 };
  }
  // Scrolls so the given offset is in view.
  _reveal(pos) {
    const input = this.input, { lineH, padT, padL } = this._metrics();
    const top = padT + (lineCol(input.value, pos).line - 1) * lineH;
    if (top - padT < input.scrollTop) input.scrollTop = Math.max(0, top - padT);
    else if (top + lineH + padT > input.scrollTop + input.clientHeight) input.scrollTop = top + lineH + padT - input.clientHeight;
    const x = padL + this._widthTo(pos);
    if (x - padL < input.scrollLeft) input.scrollLeft = Math.max(0, x - padL - 40);
    else if (x + padL > input.scrollLeft + input.clientWidth) input.scrollLeft = x + padL + 40 - input.clientWidth;
    this._sync();
  }

  // ----- editing -----
  // Every programmatic edit goes through here: the browser's insertText keeps it on the undo stack. When the browser
  // refuses, the text is set directly (not undoable) and the change is reported the same way.
  _replace(from, to, text, select = false) {
    const input = this.input;
    if (input.readOnly) return false;
    const before = input.value, expected = before.slice(0, from) + text + before.slice(to);
    input.focus();
    input.setSelectionRange(from, to);
    if (from !== to || text) {
      this._applying = true;
      try { this._doc.execCommand(text ? 'insertText' : 'delete', false, text); } catch { /* fall back below */ }
      finally { this._applying = false; }
      if (input.value !== expected) {
        input.value = expected;
        input.setSelectionRange(from + text.length, from + text.length);
        this._clearMark(); this._render(); this.onChange?.(input.value);
      }
    }
    if (select) input.setSelectionRange(from, from + text.length);
    this._reveal(select ? from : input.selectionEnd);
    this._cursor();
    return true;
  }
  _apply(edit) {
    if (!edit) return false;
    this._replace(edit.from, edit.to, edit.text);
    this.input.setSelectionRange(edit.start, edit.end);
    this._cursor();
    return true;
  }
  _caret(pos) { this.input.setSelectionRange(pos, pos); this._reveal(pos); this._cursor(); }
  _cursor() {
    if (this._destroyed || this._cursorQueued || !this.onCursor) return;
    this._cursorQueued = true;
    const view = this._doc.defaultView;
    const later = view && view.requestAnimationFrame ? f => view.requestAnimationFrame(f) : f => setTimeout(f, 16);
    later(() => { this._cursorQueued = false; if (this._destroyed) return; const { start, end } = this.selection(); this.onCursor?.({ ...this.position(), start, end }); });
  }

  _onInput(e) {
    this._clearMark();
    this._render();
    if (!this._silent) this.onChange?.(this.input.value);
    if (this._silent || this._applying || e.isComposing) this._close();
    else this._complete(e.data, false);
    this._cursor();
  }

  _onKey(e) {
    if (e.isComposing || e.keyCode === 229) return;
    const mod = e.ctrlKey || e.metaKey, key = e.key;
    if (key === 'Shift' || key === 'Control' || key === 'Alt' || key === 'Meta') return;
    const tabOut = this._tabOut; this._tabOut = false;
    if (!this._pop.hidden && !mod && !e.altKey) {
      if (key === 'ArrowDown' || key === 'ArrowUp') { e.preventDefault(); this._select(this._active + (key === 'ArrowDown' ? 1 : -1)); return; }
      if ((key === 'Enter' || key === 'Tab') && !e.shiftKey) { e.preventDefault(); this._accept(this._active); return; }
      if (key === 'Escape') { e.preventDefault(); e.stopPropagation(); this._close(); return; } // not also "stop the run"
      if (/^(ArrowLeft|ArrowRight|Home|End|PageUp|PageDown)$/.test(key)) this._close(); // the caret leaves the word
    }
    if (mod && key === 'Enter') { e.preventDefault(); this._close(); (e.shiftKey ? this.onCheck : this.onRun)?.(); return; }
    if (mod && !e.altKey && (e.code === 'Slash' || key === '/')) { e.preventDefault(); this.toggleComment(); return; }
    if (mod && (e.code === 'Space' || key === ' ')) { e.preventDefault(); this._complete(null, true); return; }
    // code, not key: Option changes key on a Mac. In LINQ, onFormat says Format is for SQL tabs.
    if (e.shiftKey && e.altKey && !mod && e.code === 'KeyF') { e.preventDefault(); this._close(); if (this.onFormat) this.onFormat(); else this.format(); return; }
    if (key === 'Escape') { this._tabOut = true; return; } // Esc, then Tab, leaves the editor
    if (key === 'Tab' && !mod && !e.altKey) {
      if (tabOut || this.input.readOnly) return;
      e.preventDefault();
      const { start, end } = this.selection();
      this._apply(indentLines(this.input.value, start, end, e.shiftKey));
      return;
    }
    if (key === 'Enter' && !mod && !e.altKey && !this.input.readOnly) {
      e.preventDefault();
      this.insert(newlineIndent(this.input.value, this.input.selectionStart, this._lang));
    }
  }

  // ----- autocomplete -----
  _ask(text, caret, explicit) {
    const schema = this.schema && typeof this.schema.forComplete === 'function' ? this.schema.forComplete() : NO_SCHEMA;
    try { return complete(text, caret, schema, { lang: this._lang, explicit, context: this._ctx(), t: this.t }); } catch { return { from: caret, to: caret, items: [] }; }
  }
  async _complete(typed, explicit) {
    const input = this.input;
    if (input.readOnly || input.selectionStart !== input.selectionEnd || this._lang === 'csharp') return this._close();
    const caret = input.selectionStart, text = input.value, lang = this._lang;
    const opts = explicit ? { explicit: true } : completeTrigger(text, caret, typed, lang);
    if (!opts) return this._close();
    const request = ++this._request;
    let result = this._ask(text, caret, opts.explicit);
    if (result.needs && this.schema && typeof this.schema.columns === 'function') {
      try { await this.schema.columns(result.needs); } catch { /* no columns: offer what there is */ }
      if (request !== this._request || input.value !== text || input.selectionStart !== caret || lang !== this._lang) return;
      result = this._ask(text, caret, opts.explicit);
    }
    if (request !== this._request) return;
    this._show(result);
  }
  // Where the list goes when it opens: the host's popupParent, else the editor's <dialog>, else <body>.
  _popupHome() {
    let home = null;
    try { home = typeof this.popupParent === 'function' ? this.popupParent() : this.popupParent; } catch { home = null; }
    return home || (this.host.closest && this.host.closest('dialog')) || this._doc.body;
  }
  // Removes the completion list and the listeners outside the host. The editor isn't usable afterwards.
  destroy() {
    if (this._destroyed) return;
    this._destroyed = true;
    this._close();
    this._pop.remove();
    this._doc.removeEventListener('selectionchange', this._onSelection);
    this._doc.removeEventListener('scroll', this._onScroll, true);
    if (this._doc.defaultView) this._doc.defaultView.removeEventListener('resize', this._onResize);
    if (this._resizer) this._resizer.disconnect();
  }
  _show(result) {
    if (this._destroyed) return;
    const items = (result && result.items) || [];
    if (!items.length) return this._close();
    const pop = this._pop;
    this._items = items; this._range = { from: result.from, to: result.to }; this._active = -1; this._rendered = 0;
    pop.replaceChildren(); pop.scrollTop = 0;
    this._renderMore();
    const home = this._popupHome();
    if (pop.parentNode !== home) home.append(pop);
    pop.hidden = false;
    this.input.setAttribute('aria-expanded', 'true');
    this._place();
    if (!pop.hidden) this._select(0);
  }
  _renderMore(upTo = -1) {
    const end = Math.min(this._items.length, Math.max(this._rendered + CHUNK, upTo + 1));
    if (end <= this._rendered) return;
    const d = this._doc, frag = d.createDocumentFragment();
    for (let i = this._rendered; i < end; i++) {
      const item = this._items[i], tile = kindTile(item.kind, this._lang);
      const li = d.createElement('li');
      li.id = this._id + '-' + i; li.dataset.index = String(i);
      li.setAttribute('role', 'option'); li.setAttribute('aria-selected', 'false');
      const k = d.createElement('i');
      k.className = 'k-' + tile.kind; k.textContent = tile.letter; k.title = this.t(tile.kind === 'other' ? String(item.kind || '') : tile.kind);
      k.setAttribute('aria-hidden', 'true');
      const label = d.createElement('span'); label.textContent = item.label;
      li.append(k, label);
      if (item.detail) { const small = d.createElement('small'); small.textContent = item.detail; li.append(small); }
      frag.append(li);
    }
    this._pop.append(frag);
    this._rendered = end;
  }
  _select(index) {
    const n = this._items.length;
    if (!n) return;
    const i = ((index % n) + n) % n;
    if (i >= this._rendered) this._renderMore(i);
    const pop = this._pop, old = pop.children[this._active];
    if (old) old.setAttribute('aria-selected', 'false');
    this._active = i;
    const li = pop.children[i];
    li.setAttribute('aria-selected', 'true');
    this.input.setAttribute('aria-activedescendant', li.id);
    if (li.offsetTop < pop.scrollTop) pop.scrollTop = li.offsetTop - 4;
    else if (li.offsetTop + li.offsetHeight > pop.scrollTop + pop.clientHeight) pop.scrollTop = li.offsetTop + li.offsetHeight - pop.clientHeight + 4;
  }
  _accept(index) {
    const item = this._items[index];
    if (!item || !this._range) return;
    let { from, to } = this._range;
    const v = this.input.value;
    // SQL: a bracketed partial name ([Par) is replaced whole, brackets included, by the plain name.
    if (this._lang === 'sql' && v[from - 1] === '[') { from--; if (v[to] === ']') to++; }
    const text = item.insert ?? item.label;
    this._close();
    this._replace(from, to, text);
    if (Number.isInteger(item.caret)) this._caret(from + item.caret);
  }
  _place() {
    const pop = this._pop;
    if (pop.hidden || !this._range) return;
    const input = this.input, { lineH, padT, padL } = this._metrics();
    const box = input.getBoundingClientRect();
    const x = box.left + padL + this._widthTo(this._range.from) - input.scrollLeft;
    const y = box.top + padT + (lineCol(input.value, this._range.from).line - 1) * lineH - input.scrollTop;
    if (y + lineH <= box.top || y >= box.bottom) return this._close(); // the line scrolled out of view
    pop.style.maxHeight = '';
    const view = this._doc.defaultView;
    const p = placePopup({ x, y, lineH, w: pop.offsetWidth, h: pop.offsetHeight, viewW: view.innerWidth, viewH: view.innerHeight });
    pop.style.left = p.left + 'px'; pop.style.top = p.top + 'px';
    if (p.maxHeight != null) pop.style.maxHeight = p.maxHeight + 'px';
  }
  _close() {
    this._request++;
    this._items = []; this._range = null; this._active = -1; this._rendered = 0;
    if (this._pop.hidden) return;
    this._pop.hidden = true; this._pop.replaceChildren();
    this.input.setAttribute('aria-expanded', 'false');
    this.input.removeAttribute('aria-activedescendant');
  }
}
