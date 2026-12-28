// Quill highlighter (quill/highlight.mjs): SQL, LINQ and C# text as [kind, text] tokens, and as HTML spans with
// tk-<kind> classes. Pure: no DOM, so it runs in node; the editor lays the HTML under its textarea.
//   tokens(text, lang, options) -> [[kind, text], …]; joined, the texts are the input exactly.
//   highlight(text, lang, options) -> HTML (escaped), a span per colored token.
// lang: 'sql', 'linq' (C# query expressions, what Transpose's LINQ reader reads) or 'csharp' (any C# expression: all of
// C#'s keywords). Kinds: keyword, function, string, number, comment, quoted ([name] or "name"), parameter (@P), type,
// constant, subquery, alias, field, plus ident, ws and op (not colored).
// SQL options (a host's query, e.g. a BAQ's calculated field):
//   baq: true      Constants.Name is one constant token, {SubQuery} one subquery token.
//   aliases: […]   the host's table aliases: alias.Field is an alias token, '.', and a field token. [Alias].[Field] too
//                  (a bracketed or double-quoted name whose text is an alias).
//   declared: false  don't also take the aliases the text declares itself (FROM Erp.Part p, JOIN Erp.PartWhse AS w; a
//                  table without an alias is its own); by default they're colored the same way.
// A name followed by ( after a '.' is a function in SQL (schema.fn( ), whatever the host.
// highlight options: prefix (the class prefix, default 'tk-'), and the tokens options.
'use strict';
const SQL_KW = new Set(('SELECT DISTINCT TOP PERCENT WITH TIES FROM WHERE AND OR NOT IN EXISTS BETWEEN LIKE ESCAPE IS NULL JOIN INNER LEFT RIGHT FULL OUTER CROSS APPLY ON AS ' +
  'GROUP BY HAVING ORDER ASC DESC OFFSET ROWS ROW FETCH NEXT FIRST ONLY UNION ALL EXCEPT INTERSECT CASE WHEN THEN ELSE END OVER PARTITION ANY SOME INTO VALUES ' +
  'INSERT UPDATE DELETE SET CREATE ALTER DROP TABLE VIEW DECLARE EXEC EXECUTE TRUNCATE MERGE USING OPTION COLLATE NOLOCK').split(' '));
const SQL_FN = new Set(('COUNT SUM AVG MIN MAX COUNT_BIG STRING_AGG CAST CONVERT TRY_CAST TRY_CONVERT ISNULL COALESCE NULLIF IIF LEN LEFT RIGHT SUBSTRING UPPER LOWER LTRIM RTRIM TRIM ' +
  'REPLACE CHARINDEX CONCAT CONCAT_WS REPLICATE REVERSE STUFF SPACE FORMAT GETDATE SYSDATETIME GETUTCDATE YEAR MONTH DAY DATEPART DATENAME DATEADD DATEDIFF EOMONTH DATEFROMPARTS ' +
  'ABS ROUND FLOOR CEILING POWER SQRT SIGN ROW_NUMBER RANK DENSE_RANK NTILE LAG LEAD FIRST_VALUE LAST_VALUE').split(' '));
const LINQ_KW = ('from in join on equals into where group by orderby ascending descending select let new var true false null is as ' +
  'string int long short byte decimal double float bool object').split(' ');
const LINQ_KWS = new Set(LINQ_KW);
// All of C#'s keywords and contextual keywords, for the csharp mode.
const CS_KWS = new Set([...LINQ_KW, ...('abstract async await base break case catch char checked class const continue default delegate do dynamic else enum event explicit ' +
  'extern finally fixed for foreach goto if implicit interface internal lock nameof namespace operator out override params private protected public readonly ref return ' +
  'sbyte sealed sizeof stackalloc static struct switch this throw try typeof uint ulong unchecked unsafe ushort using virtual void volatile when while yield').split(' ')]);
const CS_TYPES = new Set(['DateTime', 'Math', 'Convert', 'Guid', 'EF', 'Session', 'Db', 'String', 'Decimal', 'Int32', 'Int64', 'Boolean', 'TimeSpan', 'Enumerable', 'List', 'Dictionary']);
const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

export function tokens(text, lang, options = {}) {
  const out = [];
  text = String(text ?? '');
  if (lang === 'sql') {
    const baq = !!options.baq;
    const aliases = new Set((options.aliases || []).map(a => String(a).toLowerCase()));
    if (options.declared !== false) for (const a of declaredAliases(text)) aliases.add(a);
    const unquote = q => q[0] === '[' ? q.slice(1, q[q.length - 1] === ']' ? -1 : undefined).replace(/\]\]/g, ']') : q.slice(1, q[q.length - 1] === '"' ? -1 : undefined).replace(/""/g, '"');
    const re = baq
      ? /(--[^\n]*|\/\*[\s\S]*?(?:\*\/|$))|(N?'(?:[^']|'')*'?)|(\[(?:[^\]]|\]\])*\]?|"(?:[^"]|"")*"?)|(\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b|\b0x[0-9a-fA-F]+\b)|(@@?[A-Za-z_]\w*|##?[A-Za-z_]\w*)|(\bConstants\s*\.\s*[A-Za-z_]\w*)|(\{[A-Za-z_][\w-]*\})|([A-Za-z_]\w*)|(\s+)|([\s\S])/gi
      : /(--[^\n]*|\/\*[\s\S]*?(?:\*\/|$))|(N?'(?:[^']|'')*'?)|(\[(?:[^\]]|\]\])*\]?|"(?:[^"]|"")*"?)|(\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b|\b0x[0-9a-fA-F]+\b)|(@@?[A-Za-z_]\w*|##?[A-Za-z_]\w*)|((?!))|((?!))|([A-Za-z_]\w*)|(\s+)|([\s\S])/g;
    let m;
    while ((m = re.exec(text))) {
      if (m[1]) out.push(['comment', m[1]]); else if (m[2]) out.push(['string', m[2]]);
      else if (m[3]) {
        const q = m[3], rest = text.slice(re.lastIndex), dotted = /\.\s*$/.test(text.slice(0, m.index));
        if (aliases.has(unquote(q).toLowerCase()) && /^\s*\./.test(rest) && !dotted) out.push(['alias', q]);
        else if (aliasBefore(out)) out.push(['field', q]);
        else out.push(['quoted', q]);
      }
      else if (m[4]) out.push(['number', m[4]]); else if (m[5]) out.push(['parameter', m[5]]);
      else if (m[6]) out.push(['constant', m[6]]); else if (m[7]) out.push(['subquery', m[7]]);
      else if (m[8]) {
        const w = m[8], u = w.toUpperCase(), rest = text.slice(re.lastIndex);
        const call = /^\s*\(/.test(rest), dotted = /\.\s*$/.test(text.slice(0, m.index));
        const prev = out.length ? out[out.length - 1] : null;
        if (aliases.has(w.toLowerCase()) && /^\s*\./.test(rest) && !dotted) out.push(['alias', w]);
        else if (prev && aliasBefore(out)) out.push([call ? 'function' : 'field', w]);
        else if (dotted && call) out.push(['function', w]);
        else out.push([SQL_FN.has(u) && call ? 'function' : SQL_KW.has(u) && !dotted ? 'keyword' : 'ident', w]);
      }
      else out.push([m[9] ? 'ws' : 'op', m[0]]);
    }
    return out;
  }
  const kws = lang === 'csharp' ? CS_KWS : LINQ_KWS;
  const re = /(\/\/[^\n]*|\/\*[\s\S]*?(?:\*\/|$))|(\$?@"(?:[^"]|"")*"?|\$?"(?:[^"\\\n]|\\.)*"?|'(?:[^'\\\n]|\\.)*'?)|(\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?[mMdDfFlL]?\b)|(@?[A-Za-z_]\w*)|(\s+)|([\s\S])/g;
  let m;
  while ((m = re.exec(text))) {
    if (m[1]) out.push(['comment', m[1]]); else if (m[2]) out.push(['string', m[2]]); else if (m[3]) out.push(['number', m[3]]);
    else if (m[4]) { const w = m[4]; const next = /^\s*\(/.test(text.slice(re.lastIndex)); out.push([kws.has(w) ? 'keyword' : CS_TYPES.has(w) ? 'type' : next ? 'function' : 'ident', w]); }
    else out.push([m[5] ? 'ws' : 'op', m[0]]);
  }
  return out;
}
// The aliases a query declares: FROM/JOIN/APPLY [schema.]table [AS] alias, or the table's own name when it has none.
const STOP = new Set(['ON', 'WHERE', 'JOIN', 'INNER', 'LEFT', 'RIGHT', 'FULL', 'OUTER', 'CROSS', 'GROUP', 'ORDER', 'HAVING', 'UNION', 'EXCEPT', 'INTERSECT', 'WITH', 'AS', 'SELECT', 'OPTION', 'FOR', 'APPLY', 'OFFSET', 'PIVOT', 'UNPIVOT']);
function declaredAliases(text) {
  const out = [];
  for (const r of text.matchAll(/\b(?:FROM|JOIN|APPLY)\s+(?:\[?\w+\]?\s*\.\s*)?\[?(\w+)\]?(?:\s+(?:AS\s+)?\[?(\w+)\]?)?/gi))
    out.push((r[2] && !STOP.has(r[2].toUpperCase()) ? r[2] : r[1]).toLowerCase());
  return out;
}
// Whether the tokens so far end in an alias and a '.' (spaces allowed), so the next name is that alias's field.
function aliasBefore(out) {
  let i = out.length - 1;
  while (i >= 0 && out[i][0] === 'ws') i--;
  if (i < 0 || out[i][0] !== 'op' || out[i][1] !== '.') return false;
  i--; while (i >= 0 && out[i][0] === 'ws') i--;
  return i >= 0 && out[i][0] === 'alias';
}

export function highlight(text, lang, options = {}) {
  // The host's prefix goes into class="…": escaped like the text, quotes too.
  const prefix = esc(String(options.prefix ?? 'tk-')).replace(/"/g, '&quot;');
  text = String(text ?? '');
  let html = '';
  for (const [t, s] of tokens(text, lang, options)) html += t === 'ws' || t === 'op' || t === 'ident' ? esc(s) : `<span class="${prefix}${t}">${esc(s)}</span>`;
  // A trailing newline needs something after it, or the overlay is a line short of the textarea.
  return html + (text.endsWith('\n') || text === '' ? ' ' : '');
}
