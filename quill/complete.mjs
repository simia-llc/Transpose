// Quill completion (quill/complete.mjs): what to offer at the cursor, from the query text, the schema and the host's
// context. Pure: no DOM, no network, so it runs anywhere. LINQ: only what Transpose's LINQ reader accepts
// (docs/languages/LINQ.md, "Reading"): tables after Db., columns after a range variable, members for a column's type,
// query methods, group members, keywords. SQL: tables after FROM/JOIN, an alias's columns, keywords, functions, and
// what the host adds. C# ('csharp'): nothing (colors only).
//   complete(text, caret, schema, { lang, explicit, context, t }) -> { from, to, items: [{ label, insert, detail, kind, caret? }], needs? }
//   schema = { dbSets: ['Part', …] (LINQ's table names), tables: [{ dbSet, schema, table }] (SQL's; default: the dbSets),
//              columns: dbSet => [{ name, type, nullable?, label?, column? }] | undefined (not loaded yet) }
// When a table's columns aren't loaded yet, the result says needs: dbSet and the caller asks again once they are.
// context (SQL, the host's own query, e.g. a BAQ's calculated field; every field optional):
//   aliases: { alias: dbSet }       the query's table aliases (alias.Field offers that table's columns)
//   parameters: ['Part', …]         offered after @ (with or without the @)
//   constants: ['CurrentCompany', …] offered after Constants. (BAQ constants)
//   subqueries: ['SubQuery1', …]    offered after {
//   functions: [{ name, detail?, insert? }]  extra functions, merged with the built-in ones by name (any case; the host's
//                                    detail and insert win); a dotted name (dbo.fnX) is offered after its schema too
//   baq: true                       BAQ SQL: the @CurrentCompany-style constants of Transpose's SQL reader aren't offered
// t: (english) => text, for every description shown (default: the English). Labels are code and never translated.
'use strict';

const KEYWORDS = ['from', 'in', 'where', 'select', 'join', 'on', 'equals', 'into', 'orderby', 'ascending', 'descending', 'group', 'by', 'let', 'new', 'true', 'false', 'null'];
const STATICS = { Db: 'the database', Math: 'Abs, Round, …', Convert: 'ToString, ToInt32, …', DateTime: 'Today, Now', string: 'IsNullOrEmpty, …', Session: 'CompanyID, UserID, PlantID', EF: 'Functions.Like' };

// m(name, detail, args): a method; args true puts the caret between the brackets.
const m = (name, detail, args = true) => ({ label: name, insert: name + '()', caret: args ? name.length + 1 : name.length + 2, detail, kind: 'method' });
const p = (name, detail) => ({ label: name, insert: name, detail, kind: 'property' });

const QUERY_METHODS = [
  m('Where', 'filter rows'), m('Select', 'shape each row'), m('OrderBy', 'sort'), m('OrderByDescending', 'sort, largest first'),
  m('ThenBy', 'then sort'), m('ThenByDescending', 'then sort, largest first'), m('Take', 'the first n rows'), m('Skip', 'skip n rows'),
  m('Distinct', 'drop duplicate rows', false), m('GroupBy', 'group rows'), m('Join', 'join another table'), m('GroupJoin', 'join, keeping the matches together'),
  m('SelectMany', 'flatten'), m('Concat', 'UNION ALL'), m('Union', 'UNION'), m('Except', 'EXCEPT'), m('Intersect', 'INTERSECT'),
  m('Count', 'number of rows'), m('LongCount', 'number of rows (long)'), m('Any', 'is there a row?'), m('All', 'do all rows match?'),
  m('Sum', 'total'), m('Min', 'smallest'), m('Max', 'largest'), m('Average', 'average'), m('Contains', 'is the value there?'),
  m('FirstOrDefault', 'one row (a single column)'), m('First', 'one row (a single column)'), m('SingleOrDefault', 'one row (a single column)'), m('Single', 'one row (a single column)'),
  m('DefaultIfEmpty', 'keep rows with no match (left join)', false), m('AsNoTracking', 'ignored', false)];
const ROWS_METHODS = QUERY_METHODS.filter(x => ['Where', 'Select', 'OrderBy', 'OrderByDescending', 'Count', 'LongCount', 'Any', 'All', 'Sum', 'Min', 'Max', 'Average', 'DefaultIfEmpty', 'Take', 'FirstOrDefault'].includes(x.label));
const GROUP_MEMBERS = [p('Key', 'the group key'), m('Count', 'rows in the group'), m('LongCount', 'rows in the group (long)'), m('Sum', 'total over the group'),
  m('Min', 'smallest in the group'), m('Max', 'largest in the group'), m('Average', 'average over the group'), m('Select', 'then Distinct().Count(), …'), m('Any', 'is there a row?'), m('All', 'do all rows match?')];
const STRING_MEMBERS = [m('StartsWith', 'bool'), m('EndsWith', 'bool'), m('Contains', 'bool'), m('ToUpper', 'string', false), m('ToLower', 'string', false), m('Trim', 'string', false),
  m('TrimStart', 'string', false), m('TrimEnd', 'string', false), m('Substring', 'string'), m('Replace', 'string'), m('IndexOf', 'int'), m('CompareTo', 'int'), m('Equals', 'bool'), p('Length', 'int'), m('ToString', 'string', false)];
const DATE_MEMBERS = [p('Year', 'int'), p('Month', 'int'), p('Day', 'int'), p('Hour', 'int'), p('Minute', 'int'), p('Second', 'int'), p('Date', 'DateTime'),
  m('AddDays', 'DateTime'), m('AddMonths', 'DateTime'), m('AddYears', 'DateTime'), m('AddHours', 'DateTime'), m('AddMinutes', 'DateTime'), m('AddSeconds', 'DateTime'), m('ToString', 'string', false)];
const NULLABLE_MEMBERS = [p('Value', 'the value (when there is one)'), p('HasValue', 'bool'), m('GetValueOrDefault', 'the value, or a default', false), m('ToString', 'string', false)];
const STATIC_MEMBERS = {
  Math: [m('Abs', ''), m('Round', ''), m('Floor', ''), m('Ceiling', ''), m('Pow', ''), m('Sqrt', ''), m('Sign', '')],
  Convert: [m('ToString', ''), m('ToInt32', ''), m('ToInt64', ''), m('ToDecimal', ''), m('ToDouble', ''), m('ToBoolean', ''), m('ToDateTime', '')],
  string: [m('IsNullOrEmpty', 'bool'), m('IsNullOrWhiteSpace', 'bool'), m('Compare', 'int'), m('Concat', 'string'), p('Empty', '""')],
  DateTime: [p('Today', 'DateTime'), p('Now', 'DateTime'), p('UtcNow', 'DateTime')],
  Session: [p('CompanyID', 'string'), p('UserID', 'string'), p('PlantID', 'string')],
  EF: [p('Functions', 'Like')], 'EF.Functions': [m('Like', 'bool')] };
STATIC_MEMBERS.String = STATIC_MEMBERS.string;

// SQL type -> the C# value type a column has in LINQ.
export function valueType(sqlType) {
  const t = String(sqlType || '').toLowerCase().split('(')[0];
  if (/char|text|xml|sysname/.test(t)) return 'string';
  if (t === 'int') return 'int'; if (t === 'bigint') return 'long'; if (t === 'smallint') return 'short'; if (t === 'tinyint') return 'byte';
  if (t === 'decimal' || t === 'numeric' || t === 'money' || t === 'smallmoney') return 'decimal';
  if (t === 'float') return 'double'; if (t === 'real') return 'float'; if (t === 'bit') return 'bool';
  if (t === 'date' || t.startsWith('datetime') || t === 'smalldatetime') return 'DateTime';
  if (t === 'uniqueidentifier') return 'Guid'; if (t === 'time') return 'TimeSpan';
  if (t === 'varbinary' || t === 'binary' || t === 'image' || t === 'timestamp' || t === 'rowversion') return 'byte[]';
  return 'object';
}
const isIdent = c => /[A-Za-z0-9_@]/.test(c);
const sameName = (a, b) => String(a).toLowerCase() === String(b).toLowerCase();

// The text with string literals and comments blanked (same length), so scans don't trip on their contents.
function blank(text) {
  return text.replace(/@"(?:[^"]|"")*"?|"(?:[^"\\\n]|\\.)*"?|\/\/[^\n]*|\/\*[\s\S]*?(?:\*\/|$)/g, s => s[0] === '/' ? s.replace(/[^\n]/g, ' ') : s[0] + s.slice(1, -1).replace(/[^\n]/g, ' ') + (s.length > 1 ? s.slice(-1) : ''));
}

// The dotted chain that ends at text[end] (inclusive): [{ name, call?, args? } | { paren: inner }], first to last.
function chainBefore(code, end) {
  const segs = []; let i = end;
  while (i >= 0) {
    while (i >= 0 && /\s/.test(code[i])) i--;
    if (i < 0) break;
    if (code[i] === ')') {
      let depth = 0, j = i;
      for (; j >= 0; j--) { if (code[j] === ')') depth++; else if (code[j] === '(') { depth--; if (depth === 0) break; } }
      if (j < 0) return null;
      const inner = code.slice(j + 1, i);
      let k = j - 1; while (k >= 0 && /\s/.test(code[k])) k--;
      let s = k; while (s >= 0 && isIdent(code[s])) s--;
      if (s < k) { segs.unshift({ name: code.slice(s + 1, k + 1), call: true, args: inner }); i = s; }
      else { segs.unshift({ paren: inner }); i = j - 1; break; }
    } else if (isIdent(code[i])) {
      let s = i; while (s >= 0 && isIdent(code[s])) s--;
      segs.unshift({ name: code.slice(s + 1, i + 1) }); i = s;
    } else return segs.length ? segs : null;
    let k = i; while (k >= 0 && /\s/.test(code[k])) k--;
    if (k >= 0 && code[k] === '.') { i = k - 1; continue; }
    break;
  }
  return segs.length ? segs : null;
}

// Types: { k: 'db' } · { k: 'query', of } · { k: 'row', of } (of = a DbSet, or { anon: { name: type } }) ·
// { k: 'rows', of } (join … into) · { k: 'group', of } (group … into: Key) · { k: 'value', t, nullable } · { k: 'static', name }.
function dbSetName(schema, name) { return (schema.dbSets || []).find(d => sameName(d, name)) ?? null; }

function resolve(segs, ctx) {
  if (!segs || !segs.length) return null;
  let type = null;
  const first = segs[0];
  if (first.paren !== undefined) type = /\bfrom\b|\bDb\s*\./.test(first.paren) ? { k: 'query', of: null } : null;
  else if (first.name === 'Db') type = { k: 'db' };
  else if (STATIC_MEMBERS[first.name] && !ctx.vars[first.name]) type = { k: 'static', name: first.name };
  else type = ctx.vars[first.name.replace(/^@/, '')] ?? null;
  for (const seg of segs.slice(1)) { type = step(type, seg, ctx); if (!type) return null; }
  return type;
}
function step(type, seg, ctx) {
  if (!type) return null;
  const n = seg.name;
  switch (type.k) {
    case 'db': { const d = dbSetName(ctx.schema, n); return d ? { k: 'query', of: d } : null; }
    case 'static': return type.name === 'EF' && n === 'Functions' ? { k: 'static', name: 'EF.Functions' } : { k: 'value', t: type.name === 'DateTime' ? 'DateTime' : 'object' };
    case 'query': case 'rows': {
      if (['Where', 'OrderBy', 'OrderByDescending', 'ThenBy', 'ThenByDescending', 'Take', 'Skip', 'Distinct', 'AsNoTracking', 'AsQueryable', 'Concat', 'Union', 'Except', 'Intersect', 'DefaultIfEmpty'].includes(n)) return { k: 'query', of: type.of };
      if (['First', 'FirstOrDefault', 'Single', 'SingleOrDefault'].includes(n)) return type.of ? { k: 'row', of: type.of } : null;
      if (n === 'Count') return { k: 'value', t: 'int' }; if (n === 'LongCount') return { k: 'value', t: 'long' };
      if (['Any', 'All', 'Contains'].includes(n)) return { k: 'value', t: 'bool' };
      if (['Sum', 'Min', 'Max', 'Average'].includes(n)) return { k: 'value', t: 'object' };
      return { k: 'query', of: null }; // Select, GroupBy, Join, …: rows of a new shape
    }
    case 'group':
      if (n === 'Key') return type.key ?? null;
      if (n === 'Count') return { k: 'value', t: 'int' }; if (n === 'LongCount') return { k: 'value', t: 'long' };
      if (n === 'Select') return { k: 'query', of: null };
      if (['Any', 'All'].includes(n)) return { k: 'value', t: 'bool' };
      return { k: 'value', t: 'object' };
    case 'row': {
      if (type.of && typeof type.of === 'object') return type.of.anon[n] ?? null;
      const cols = ctx.schema.columns?.(type.of);
      if (!cols) { ctx.needs = type.of; return null; }
      const c = cols.find(x => sameName(x.name, n));
      return c ? { k: 'value', t: valueType(c.type), nullable: !!c.nullable && valueType(c.type) !== 'string' } : null;
    }
    case 'value': {
      if (type.nullable) {
        if (n === 'Value' || n === 'GetValueOrDefault') return { k: 'value', t: type.t };
        if (n === 'HasValue') return { k: 'value', t: 'bool' };
        if (n === 'ToString') return { k: 'value', t: 'string' };
        return null;
      }
      if (type.t === 'string') {
        if (['ToUpper', 'ToLower', 'Trim', 'TrimStart', 'TrimEnd', 'Substring', 'Replace', 'ToString'].includes(n)) return { k: 'value', t: 'string' };
        if (['Length', 'IndexOf', 'CompareTo'].includes(n)) return { k: 'value', t: 'int' };
        if (['StartsWith', 'EndsWith', 'Contains', 'Equals'].includes(n)) return { k: 'value', t: 'bool' };
        return null;
      }
      if (type.t === 'DateTime') {
        if (['Year', 'Month', 'Day', 'Hour', 'Minute', 'Second'].includes(n)) return { k: 'value', t: 'int' };
        if (n === 'Date' || n.startsWith('Add')) return { k: 'value', t: 'DateTime' };
      }
      if (n === 'ToString') return { k: 'value', t: 'string' };
      return null;
    }
  }
  return null;
}

// Range variables and lambda parameters, from the whole query (names in a short query are unique enough).
function bindings(code, schema) {
  const ctx = { schema, vars: {} };
  const row = d => { const s = dbSetName(schema, d); return s ? { k: 'row', of: s } : null; };
  // from x in Db.T …, join x in Db.T …
  for (const r of code.matchAll(/\b(?:from|join)\s+@?(\w+)\s+in\s+Db\s*\.\s*(\w+)/g)) { const t = row(r[2]); if (t) ctx.vars[r[1]] = t; }
  // join x in Db.T on … equals … into g: g is the matching rows
  for (const r of code.matchAll(/\bjoin\s+@?\w+\s+in\s+Db\s*\.\s*(\w+)[\s\S]*?\bequals\b((?:(?!\b(?:from|join|where|select|group|orderby|let)\b)[\s\S])*?)\binto\s+@?(\w+)/g)) {
    const s = dbSetName(schema, r[1]); if (s) ctx.vars[r[3]] = { k: 'rows', of: s };
  }
  for (let pass = 0; pass < 3; pass++) {
    // from z in g …, where g is rows or a query variable
    for (const r of code.matchAll(/\bfrom\s+@?(\w+)\s+in\s+@?(\w+)\b/g)) {
      const src = ctx.vars[r[2]]; if (src && (src.k === 'rows' || src.k === 'query') && src.of) ctx.vars[r[1]] = { k: 'row', of: src.of };
    }
    // group e by k into g
    for (const r of code.matchAll(/\bgroup\s+([\s\S]+?)\s+by\s+([\s\S]+?)\s+into\s+@?(\w+)/g)) {
      const e = r[1].trim(); let of = null;
      if (/^@?\w+$/.test(e) && ctx.vars[e.replace(/^@/, '')]?.k === 'row') of = ctx.vars[e.replace(/^@/, '')].of;
      else { const a = /^new\s*\{([^{}]*)\}$/.exec(e); if (a) { const anon = {}; for (const part of a[1].split(',')) { const nm = part.trim().replace(/^@/, ''); if (ctx.vars[nm]) anon[nm] = ctx.vars[nm]; } of = { anon }; } }
      const keyText = r[2].trim(); const keyType = resolve(chainBefore(keyText, keyText.length - 1), ctx);
      ctx.vars[r[3]] = { k: 'group', of, key: keyType && keyType.k === 'value' ? keyType : null };
    }
    // receiver.Method(x => …): x is a row of the receiver (or an element of the group)
    for (const r of code.matchAll(/\.\s*(\w+)\s*\(\s*@?(\w+)\s*=>/g)) {
      const dot = r.index; const recv = resolve(chainBefore(code, dot - 1), ctx);
      if (!recv) continue;
      if ((recv.k === 'query' || recv.k === 'rows') && recv.of) ctx.vars[r[2]] = { k: 'row', of: recv.of };
      else if (recv.k === 'group' && recv.of) ctx.vars[r[2]] = { k: 'row', of: recv.of };
    }
    // a.Join(Db.B, o => …, i => …, (o, i) => …) and GroupJoin
    for (const r of code.matchAll(/\.\s*(Join|GroupJoin)\s*\(\s*Db\s*\.\s*(\w+)\s*,\s*@?(\w+)\s*=>[^,]*,\s*@?(\w+)\s*=>[^,]*,\s*\(\s*@?(\w+)\s*,\s*@?(\w+)\s*\)\s*=>/g)) {
      const recv = resolve(chainBefore(code, r.index - 1), ctx); const inner = dbSetName(schema, r[2]);
      if (recv && recv.of && (recv.k === 'query' || recv.k === 'rows')) { ctx.vars[r[3]] = { k: 'row', of: recv.of }; ctx.vars[r[5]] = { k: 'row', of: recv.of }; }
      if (inner) { ctx.vars[r[4]] = { k: 'row', of: inner }; ctx.vars[r[6]] = r[1] === 'Join' ? { k: 'row', of: inner } : { k: 'rows', of: inner }; }
    }
  }
  return ctx;
}

function membersFor(type, ctx) {
  switch (type.k) {
    case 'db': return (ctx.schema.dbSets || []).map(d => ({ label: d, insert: d, detail: 'table', kind: 'table' }));
    case 'query': return QUERY_METHODS;
    case 'rows': return ROWS_METHODS;
    case 'group': return GROUP_MEMBERS;
    case 'static': return STATIC_MEMBERS[type.name] ?? [];
    case 'row': {
      if (type.of && typeof type.of === 'object') return Object.keys(type.of.anon).map(k => ({ label: k, insert: k, detail: 'row', kind: 'property' }));
      const cols = ctx.schema.columns?.(type.of);
      if (!cols) { ctx.needs = type.of; return []; }
      return cols.map(c => { const t = valueType(c.type); return { label: c.name, insert: c.name, detail: t + (c.nullable && t !== 'string' ? '?' : '') + '  ' + c.type, kind: 'column' }; });
    }
    case 'value':
      if (type.nullable) return NULLABLE_MEMBERS;
      if (type.t === 'string') return STRING_MEMBERS;
      if (type.t === 'DateTime') return DATE_MEMBERS;
      return [m('ToString', 'string', false)];
  }
  return [];
}

// Ranking: names that start with the typed text first (exact case before any case), then names that contain it.
export function rank(items, word) {
  if (!word) return items.slice();
  const w = word.toLowerCase();
  const scored = [];
  for (const it of items) {
    const l = it.label.toLowerCase();
    const s = it.label.startsWith(word) ? 0 : l.startsWith(w) ? 1 : l.includes(w) ? 2 : -1;
    if (s >= 0) scored.push([s, it]);
  }
  return scored.sort((a, b) => a[0] - b[0] || a[1].label.length - b[1].label.length || a[1].label.localeCompare(b[1].label)).map(x => x[1]);
}

// ---------- SQL ----------
// SQL as Transpose's SQL reader reads it, so the offers are its vocabulary:
// tables after FROM/JOIN (and after a schema), an alias's database columns after "alias.", keywords and functions.
const SQL_KEYWORDS = ['SELECT', 'DISTINCT', 'TOP', 'PERCENT', 'WITH', 'TIES', 'FROM', 'WHERE', 'AND', 'OR', 'NOT', 'IN', 'EXISTS', 'BETWEEN', 'LIKE', 'ESCAPE', 'IS', 'NULL',
  'JOIN', 'INNER', 'LEFT', 'RIGHT', 'FULL', 'OUTER', 'CROSS', 'APPLY', 'ON', 'AS', 'GROUP', 'BY', 'HAVING', 'ORDER', 'ASC', 'DESC', 'OFFSET', 'ROWS', 'FETCH', 'NEXT', 'ONLY',
  'UNION', 'ALL', 'EXCEPT', 'INTERSECT', 'CASE', 'WHEN', 'THEN', 'ELSE', 'END', 'OVER', 'PARTITION', 'ANY', 'SOME'];
const SQL_FUNCTIONS = ['COUNT', 'SUM', 'AVG', 'MIN', 'MAX', 'COUNT_BIG', 'STRING_AGG', 'CAST', 'CONVERT', 'TRY_CAST', 'TRY_CONVERT', 'ISNULL', 'COALESCE', 'NULLIF', 'IIF',
  'LEN', 'LEFT', 'RIGHT', 'SUBSTRING', 'UPPER', 'LOWER', 'LTRIM', 'RTRIM', 'TRIM', 'REPLACE', 'CHARINDEX', 'CONCAT', 'REPLICATE', 'REVERSE', 'STUFF', 'SPACE', 'FORMAT',
  'GETDATE', 'SYSDATETIME', 'GETUTCDATE', 'YEAR', 'MONTH', 'DAY', 'DATEPART', 'DATEADD', 'DATEDIFF', 'EOMONTH', 'DATEFROMPARTS',
  'ABS', 'ROUND', 'FLOOR', 'CEILING', 'POWER', 'SQRT', 'SIGN', 'ROW_NUMBER', 'RANK', 'DENSE_RANK', 'NTILE', 'LAG', 'LEAD'];
const SQL_CONSTANTS = ['@CurrentCompany', '@CurrentUserID', '@CurrentPlant', '@Today'];
const SQL_STOP = new Set(['ON', 'WHERE', 'JOIN', 'INNER', 'LEFT', 'RIGHT', 'FULL', 'OUTER', 'CROSS', 'GROUP', 'ORDER', 'HAVING', 'UNION', 'EXCEPT', 'INTERSECT', 'WITH', 'AS', 'SELECT', 'OPTION', 'FOR', 'APPLY', 'OFFSET']);
// The tables a query names, by alias (or by name when it has none): alias -> { dbSet, schema, table }.
function sqlAliases(code, schema, context = {}) {
  const out = {};
  const tables = schema.tables || (schema.dbSets || []).map(d => ({ dbSet: d, schema: '', table: d }));
  // The host's aliases first (a BAQ's own tables); the query text's FROM and JOIN add to them.
  for (const [alias, dbSet] of Object.entries(context.aliases || {})) {
    const t = tables.find(x => sameName(x.dbSet, dbSet) || sameName(x.table, dbSet)) ?? { dbSet, schema: '', table: dbSet };
    out[alias.toLowerCase()] = { ...t, alias };
  }
  const find = (sch, name) => tables.find(t => sameName(t.table, name) && (!sch || sameName(t.schema, sch))) ?? tables.find(t => sameName(t.dbSet, name));
  for (const r of code.matchAll(/\b(?:FROM|JOIN|APPLY)\s+(?:\[?(\w+)\]?\s*\.\s*)?\[?(\w+)\]?(?:\s+(?:AS\s+)?\[?(\w+)\]?)?/gi)) {
    const t = find(r[1], r[2]); if (!t) continue;
    const alias = r[3] && !SQL_STOP.has(r[3].toUpperCase()) ? r[3] : null;
    out[(alias ?? t.table).toLowerCase()] = { ...t, alias: alias ?? t.table };
    if (!alias) out[t.table.toLowerCase()] = { ...t, alias: t.table };
  }
  return out;
}
function completeSql(text, caret, schema, explicit, context) {
  const code = blank(text.replace(/'(?:[^']|'')*'?/g, s => s.replace(/[^\n]/g, '"').replace(/^"/, '"').replace(/"$/, '"')).replace(/--[^\n]*/g, s => s.replace(/[^\n]/g, ' ')));
  if (insideSqlLiteral(text, caret)) return { from: caret, to: caret, items: [] };
  let s = caret; while (s > 0 && /[\w@]/.test(code[s - 1])) s--;
  let e = caret; while (e < code.length && /\w/.test(code[e])) e++;
  const word = text.slice(s, caret);
  let k = s - 1; while (k >= 0 && (code[k] === ' ' || code[k] === '\t')) k--;
  const tables = schema.tables || (schema.dbSets || []).map(d => ({ dbSet: d, schema: '', table: d }));
  const tableItem = t => ({ label: t.table, insert: (t.schema ? t.schema + '.' : '') + t.table, detail: t.schema || 'table', kind: 'table' });
  const known = sqlAliases(code, schema, context);
  const functions = (context.functions || []).map(f => typeof f === 'string' ? { name: f } : f).filter(f => f && f.name);
  const fnItem = (f, name) => ({ label: name, insert: (f.insert ?? name + '()'), caret: f.insert ? undefined : name.length + 1, detail: f.detail || 'function', kind: 'method' });
  const strip = p => String(p).replace(/^@/, '');
  // {SubQuery}: the host's subqueries, right after a {.
  if (s > 0 && code[s - 1] === '{') {
    const close = text[e] === '}' ? '' : '}';
    return { from: s, to: e, items: rank((context.subqueries || []).map(q => ({ label: q, insert: q + close, detail: 'subquery', kind: 'table' })), word) };
  }
  if (k >= 0 && code[k] === '.') {
    let a = k - 1; while (a >= 0 && /\s/.test(code[a])) a--;
    let b = a; while (b >= 0 && /[\w\]\[]/.test(code[b])) b--;
    const qual = code.slice(b + 1, a + 1).replace(/[\[\]]/g, '');
    if (!qual) return { from: s, to: e, items: [] };
    // Constants.  -> the host's BAQ constants
    if (sameName(qual, 'Constants') && context.constants && !known[qual.toLowerCase()])
      return { from: s, to: e, items: rank(context.constants.map(c => ({ label: c, insert: c, detail: 'BAQ constant', kind: 'static' })), word) };
    const t = known[qual.toLowerCase()];
    if (!t) {
      // schema.  -> that schema's tables, and the host's functions in that schema (dbo.fnX)
      const inSchema = functions.filter(f => f.name.includes('.') && sameName(f.name.slice(0, f.name.lastIndexOf('.')), qual)).map(f => fnItem(f, f.name.slice(f.name.lastIndexOf('.') + 1)));
      const schemaTables = tables.filter(x => sameName(x.schema, qual)).map(x => ({ ...tableItem(x), insert: x.table }));
      return { from: s, to: e, items: rank([...schemaTables, ...inSchema], word) };
    }
    const cols = schema.columns?.(t.dbSet);
    if (!cols) return { from: s, to: e, items: [], needs: t.dbSet };
    return { from: s, to: e, items: rank(cols.map(c => ({ label: c.column ?? c.name, insert: c.column ?? c.name, detail: (c.label ? c.label + '  ' : '') + (c.type || '') + (c.nullable ? ' null' : ''), kind: 'column' })), word) };
  }
  if (!word && !explicit) return { from: s, to: e, items: [] };
  if (/^\d/.test(word)) return { from: s, to: e, items: [] };
  const before = code.slice(0, s).trimEnd();
  if (/\b(?:FROM|JOIN|APPLY)$/i.test(before) || /\bFROM\s+[\w.\[\]]+(?:\s+(?:AS\s+)?\w+)?\s*,$/i.test(before)) return { from: s, to: e, items: rank(tables.map(tableItem), word) };
  if (word.startsWith('@')) {
    const params = (context.parameters || []).map(p => ({ label: '@' + strip(p), insert: '@' + strip(p), detail: 'parameter', kind: 'variable' }));
    const constants = context.baq ? [] : SQL_CONSTANTS.map(c => ({ label: c, insert: c, detail: 'BAQ constant', kind: 'static' }));
    return { from: s, to: e, items: rank([...params, ...constants], word) };
  }
  const aliases = Object.values(known);
  const pool = [...new Map(aliases.map(a => [a.alias.toLowerCase(), { label: a.alias, insert: a.alias, detail: (a.schema ? a.schema + '.' : '') + a.table, kind: 'variable' }])).values(),
    ...(context.constants ? [{ label: 'Constants', insert: 'Constants', detail: 'BAQ constants', kind: 'static' }] : []),
    ...SQL_KEYWORDS.map(kw => ({ label: kw, insert: kw, detail: 'keyword', kind: 'keyword' })),
    // The built-in functions and the host's, merged by name (any case); the host's detail and insert win.
    ...new Map([...SQL_FUNCTIONS.map(f => [f.toLowerCase(), { label: f, insert: f + '()', caret: f.length + 1, detail: 'function', kind: 'method' }]),
      ...functions.filter(f => !f.name.includes('.')).map(f => [f.name.toLowerCase(), fnItem(f, f.name)])]).values(),
    ...[...new Set(functions.filter(f => f.name.includes('.')).map(f => f.name.slice(0, f.name.lastIndexOf('.'))))].map(sch => ({ label: sch, insert: sch, detail: 'schema', kind: 'static' }))];
  return { from: s, to: e, items: rank(pool, word).filter(it => explicit || it.label.toLowerCase() !== word.toLowerCase()) };
}function insideSqlLiteral(text, caret) {
  let i = 0;
  while (i < caret) {
    if (text.startsWith('--', i)) { const nl = text.indexOf('\n', i); if (nl < 0 || nl >= caret) return true; i = nl + 1; continue; }
    if (text.startsWith('/*', i)) { const end = text.indexOf('*/', i + 2); if (end < 0 || end + 2 > caret) return true; i = end + 2; continue; }
    if (text[i] === "'") { let j = i + 1; while (j < text.length) { if (text[j] === "'") { if (text[j + 1] === "'") { j += 2; continue; } break; } j++; } if (j >= caret) return true; i = j + 1; continue; }
    i++;
  }
  return false;
}

export function complete(text, caret, schema, { explicit = false, lang = 'linq', context = null, t = null } = {}) {
  const result = lang === 'sql' ? completeSql(text, caret, schema || {}, explicit, context || {}) : lang === 'csharp' ? { from: caret, to: caret, items: [] } : completeLinq(text, caret, schema || {}, explicit);
  if (typeof t === 'function') result.items = result.items.map(it => it.detail ? { ...it, detail: t(it.detail) } : it);
  return result;
}
function completeLinq(text, caret, schema, explicit) {
  const code = blank(text);
  // Inside a string literal or a comment: nothing to offer.
  if (code.slice(0, caret) !== text.slice(0, caret) && /[^"]\s*$|"$/.test(code.slice(0, caret)) && insideLiteral(text, caret)) return { from: caret, to: caret, items: [] };
  let s = caret; while (s > 0 && isIdent(code[s - 1])) s--;
  let e = caret; while (e < code.length && isIdent(code[e])) e++;
  const word = text.slice(s, caret);
  let k = s - 1; while (k >= 0 && (code[k] === ' ' || code[k] === '\t')) k--;
  const ctx = bindings(code, schema);
  if (k >= 0 && code[k] === '.') {
    const type = resolve(chainBefore(code, k - 1), ctx);
    if (!type) return { from: s, to: e, items: [], ...(ctx.needs ? { needs: ctx.needs } : {}) };
    const items = rank(membersFor(type, ctx), word);
    return { from: s, to: e, items, ...(ctx.needs ? { needs: ctx.needs } : {}) };
  }
  if (/\d/.test(word[0] || '')) return { from: s, to: e, items: [] };
  if (!word && !explicit) return { from: s, to: e, items: [] };
  // After "in" the next thing is a source: Db, or a variable.
  const prev = code.slice(0, s).trimEnd();
  const pool = [
    ...Object.keys(ctx.vars).map(v => ({ label: v, insert: v, detail: describe(ctx.vars[v]), kind: 'variable' })),
    ...Object.entries(STATICS).map(([n, d]) => ({ label: n, insert: n, detail: d, kind: 'static' })),
    ...(/\bin$/.test(prev) ? [] : KEYWORDS.map(kw => ({ label: kw, insert: kw, detail: 'keyword', kind: 'keyword' })))];
  const items = rank(pool, word).filter(it => explicit || it.label !== word);
  return { from: s, to: e, items };
}
function describe(t) {
  if (!t) return '';
  if (t.k === 'row') return typeof t.of === 'string' ? 'row of ' + t.of : 'row';
  if (t.k === 'rows') return 'rows of ' + t.of;
  if (t.k === 'group') return 'group';
  if (t.k === 'query') return 'query';
  return t.t || '';
}
// Whether the caret sits inside a string literal or a comment (a cheap scan from the start).
function insideLiteral(text, caret) {
  let i = 0;
  while (i < caret) {
    if (text.startsWith('//', i)) { const nl = text.indexOf('\n', i); if (nl < 0 || nl >= caret) return true; i = nl + 1; continue; }
    if (text.startsWith('/*', i)) { const end = text.indexOf('*/', i + 2); if (end < 0 || end + 2 > caret) return true; i = end + 2; continue; }
    if (text.startsWith('@"', i)) { let j = i + 2; while (j < text.length) { if (text[j] === '"') { if (text[j + 1] === '"') { j += 2; continue; } break; } j++; } if (j >= caret) return true; i = j + 1; continue; }
    if (text[i] === '"') { let j = i + 1; while (j < text.length && text[j] !== '"' && text[j] !== '\n') { if (text[j] === '\\') j++; j++; } if (j >= caret) return true; i = j + 1; continue; }
    i++;
  }
  return false;
}
