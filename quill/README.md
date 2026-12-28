# Quill

Quill is the query editor that Fetch and ReBAQ share. It colors SQL, LINQ and C#, offers completions from a schema the host
supplies, and runs a textarea over the highlighted code. It ships from the
Transpose repo because its LINQ and SQL completion offers exactly what Transpose's readers accept. It is original code,
not the Quill.js rich-text editor, and uses no third-party libraries.

## Files

| File | What it is | Needs a page? |
|---|---|---|
| `quill/highlight.mjs` | `tokens(text, lang, options)` and `highlight(text, lang, options)` | No |
| `quill/complete.mjs` | `complete(text, caret, schema, options)`, `valueType`, `rank` | No |
| `quill/editor.mjs` | Text helpers (positions, comments, indent, statements, `formatSql`) and the `Editor` class | Only `Editor` |
| `quill/quill.css` | Token colors and the editor's layout | |
| `quill/*.d.mts` | Types | |

The modules are ES modules with only `import { … } from` and `export function / const / class`, so Inlay's bundler can
bundle them. They contain no network access and no app names.

## Using it

Add Transpose as a git dependency pinned to a commit, as Fetch pins Inlay:

```json
"devDependencies": { "transpose": "github:simia-llc/Transpose#<tag or commit>" }
```

Then:

```js
import { Editor } from 'transpose/quill/editor.mjs';
import { tokens } from 'transpose/quill/highlight.mjs';
```

Load `node_modules/transpose/quill/quill.css` with the page's own CSS, and set the variables (below).

## Languages

`lang` is `'sql'`, `'linq'` (C# query expressions, as Transpose's LINQ reader reads them) or `'csharp'` (any C#: all of
C#'s keywords; colors only, no completion).

## Tokens

`tokens()` returns `[kind, text]` pairs, and joined they're the text exactly. The kinds are `keyword`, `function`, `string`,
`number`, `comment`, `quoted`, `parameter`, `type`, `constant`, `subquery`, `alias` and `field`, plus `ident`, `ws` and
`op`, which aren't colored. `highlight()` wraps each colored token in `<span class="tk-<kind>">` (options `prefix`) and
escapes everything.

SQL options, for a host's own query (a BAQ's calculated field or criteria):
- `baq: true`: `Constants.Name` is one `constant` token and `{SubQuery}` one `subquery` token.
- `aliases: ['p', …]`: the query's table aliases, so `p.PartNum` is an `alias`, a `.` and a `field`.
- A bracketed or quoted name counts too: `[Part].[PartNum]` is an `alias` and a `field` when `Part` is an alias.
- The aliases the text declares (`FROM Erp.Part p`, `JOIN … AS w`, or a table's own name when it has none) count as well,
  unless `declared: false`.
- In any SQL, a name followed by `(` after a `.` is a `function` (`dbo.fnX(`).

## Completion

```js
complete(text, caret, schema, { lang, explicit, context, t })
  -> { from, to, items: [{ label, insert, detail, kind, caret? }], needs? }
```

**The schema** comes from the host:
- `dbSets`: LINQ's table names (after `Db.`).
- `tables`: SQL's tables, `[{ dbSet, schema, table }]`. Defaults to the `dbSets`.
- `columns(dbSet)`: `[{ name, type, nullable?, label?, column? }]`, or `undefined` when that table's columns aren't loaded
  yet. The result then says `needs: dbSet`, and the host asks again once they're loaded.

Fetch's schema comes from EF's model. ReBAQ's comes from BAQ Designer: `GetTableList` gives the tables, and each table's
fields give its columns.

**The context** is the host's SQL. Every field is optional:
- `aliases: { alias: dbSet }`: `alias.` offers that table's columns, even when the text doesn't name the table.
- `parameters`: offered after `@`.
- `constants`: offered after `Constants.`.
- `subqueries`: offered after `{`, with the closing `}`.
- `functions: [{ name, detail?, insert? } | name]`: added to the offers, merged with the built-in functions by name (any case;
  the host's `detail` and `insert` win). A dotted name (`dbo.fnX`) is also offered after its schema.
- `baq: true`: Transpose's `@CurrentCompany`-style constants aren't offered.

**`t(english)`** translates each description shown. Labels are code and never translated.

## Editor

```js
const ed = new Editor(host, { lang, schema, context, t, onRun, onCheck, onFormat, onChange, onCursor });
```

- `schema` is a provider: `{ forComplete() -> the schema above, columns(dbSet) -> Promise }`. When a completion needs a
  table, the editor calls `columns(dbSet)` and asks `complete()` again when it resolves.
- `context` is the SQL context, or a function that returns it. The editor asks for it at each keystroke. Its `baq` flag and
  alias names also color the text. Call `refresh()` after it changes.
- `t` translates every string the editor shows: its labels ("Suggestions", "SQL editor", …) and the descriptions.
- `popupParent`: where the completion list goes, an element or a function returning one. The default is the editor's own
  `<dialog>` when it sits in one (a modal dialog is in the top layer, above `<body>`), else `<body>`.
- `destroy()` removes the completion list and the document and window listeners, for a host that discards the editor.
- Keys:
  - Ctrl+Enter calls `onRun`; Ctrl+Shift+Enter calls `onCheck`.
  - Shift+Alt+F calls `onFormat` (default: `format()`, SQL only).
  - Ctrl+/ toggles comments; Ctrl+Space completes; Tab and Shift+Tab indent.
  - Esc, then Tab, leaves the editor.
- API:
  - properties: `value`, `lang`, `readOnly`, `scroll`;
  - methods: `focus()`, `selection()`, `position()`, `setCursor()`, `insert()`, `target()` (the selection, or the statement
    under the caret), `toggleComment()`, `clear()`, `format()`, `markError(span, base)` and `refresh()`.

## Theming

Set these CSS variables for light and dark. Each one has a plain default.
- **Tokens:** `--tk-keyword`, `--tk-function`, `--tk-string`, `--tk-number`, `--tk-comment`, `--tk-quoted`, `--tk-parameter`,
  `--tk-type`, `--tk-constant`, `--tk-subquery`, `--tk-alias`, `--tk-field`.
- **Editor:** `--quill-bg`, `--quill-text`, `--quill-gutter-bg`, `--quill-gutter-text`, `--quill-line`, `--quill-error`,
  `--quill-select`, `--quill-popup-bg`, `--quill-popup-line`, `--quill-hover`, `--quill-active`, `--quill-faint`,
  `--quill-shadow`, `--quill-mono`, `--quill-sans`, `--quill-font-size`, `--quill-line-height`.

The frame around the editor (its height and border) is the host's.

## A BAQ layer

BAQ-specific checks belong to the host, on top of `tokens()`: balanced brackets, the tables a field refers to, and BAQ
Designer's own messages. Quill only colors and completes BAQ syntax. The `alias` and `field` tokens tell a host which of
its tables an expression refers to.
