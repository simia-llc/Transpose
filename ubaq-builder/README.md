# The UBAQ Builder

The UBAQ Builder turns an Epicor Function into an **updatable BAQ** that any BAQ consumer can use: Epicor Kinetic grids, dashboards, App
Studio data views, Excel, OData. The built BAQ has no tables, only calculated columns and parameters. A base-processing
directive on its `GetList` calls the Function and fills the rows. The choices behind it (the **recipe**) are kept in the
BAQ's comment, so a built query can be reopened, checked for drift and regenerated.

A Function becomes a read-only UBAQ.

The UBAQ Builder also builds a **JSON store**: an updatable BAQ whose
rows live in one FileStore document per company. You choose the columns and rules; people add, edit and delete rows from
any BAQ consumer. See [The JSON store](#the-json-store).

## Files

| File | What it is | Needs a page? |
|---|---|---|
| `ubaq-builder/sources.mjs` | `SOURCES.function`: `describe` (the signature query), `read` (its rows to a description), `tablesetOf`, `invoke`; `SOURCES.store.describe`; `builtQueriesQuery` | No |
| `ubaq-builder/recipe.mjs` | `defaultRecipe`, `defaultStoreRecipe`, `stampStore`, `validate` (the `J-…` refusals), `fixedOk` | No |
| `ubaq-builder/store.mjs` | The store's document: `storeName`, `emptyDocument`, the value rules per BAQ type (`toStored`), `checkRows`, `documentFromRows`, `rowsFromDocument`, `documentProblem` | No |
| `ubaq-builder/derive.mjs` | The type map (`typeOf`, `representations`) and `derive`: the built query's parameters and columns | No |
| `ubaq-builder/generate.mjs` | `generate`: BAQ Designer's tables (the `baq-designer` shape) and the GetList directive (JSON body and C#) | No |
| `ubaq-builder/stamp.mjs` | The recipe block in the comment (`readBlock`, `writeBlock`), signature lines and hash, `drift` | No |
| `ubaq-builder/markers.mjs` | The names a built query carries under each naming (the header, directive names and group, "Built by" lines, the store's document name and key, the Row column) and their recognition. A host that needs to know whether something is the builder's asks this module | No |
| `ubaq-builder/builder.mjs` | The `Builder` component: the steps, the generate sequence, reopen and regenerate, the built-queries list | Yes |
| `ubaq-builder/ubaq-builder.css` | The builder's layout, themed with `--ubaq-builder-*` variables | |
| `ubaq-builder/*.d.mts` | Types; `host.d.mts` is the host interface | |
The modules are ES modules with only `import { … } from` and `export function / const / class`, so Inlay's bundler can
bundle them. They have no network access and no app names. The builder imports Quill's
`highlight` for the code preview.

## Using it

```js
import { Builder } from 'transpose/ubaq-builder/builder.mjs';

const builder = new Builder(element, { host, t, onDone: ({ queryId }) => …, onCancel: () => … });
// Open in builder:  new Builder(element, { host, t, comment: query.Comment, … })
// Built queries:    new Builder(element, { host, t, view: 'built', … })
builder.destroy();
```

Load `ubaq-builder/ubaq-builder.css` after `quill/quill.css`. The host supplies every Epicor call (`ubaq-builder/host.d.mts`): the library and
Function lists, unsaved queries, BAQ Designer templates and saves, the BPM method rows, `GetNewBpDirectiveEx`,
`ValidateKineticDirective`, `Update`, and `ExecuteByID`.

`checkQueryId(id)` answers `null` for a free ID, or `{ builder, comment }`: `builder` is true when the UBAQ Builder
built the query (its comment has a recipe block; `markers.mjs` `RECIPE_BLOCK`). A host written for the older marker format
answers under that format's field name, which still works (`host.d.mts`).

## What Generate does

1. Checks the query ID: free, or a query the UBAQ Builder built (then it's regenerated in place).
2. Saves the query: a calculated-only shell, updatable with Advanced BPM, the recipe block in its comment.
3. Reads its BPM methods (`RegenUpdatableQueryBpm` when `GetList` is missing).
4. Writes the `UBAQ Builder GetList` base directive: a new row from `GetNewBpDirectiveEx`, or the existing row updated.
   `ValidateKineticDirective` compiles the code against the real columns first; on errors the user may still save it
   disabled.
5. Runs the query once with `ExecuteByID` and shows the rows and `ExecutionInfo`.

## The JSON store

- **Where the rows are:** one FileStore document per company, named `UbaqBuilder.store.v1.<Company>.<QueryID>.json`, with no
  related table and `SecCode ""`. Every row has `_id` (a GUID) and `_rev`; the
  document has `rev`, `updatedBy`, `updatedAt`.
- **Three directives**, all calling the Epicor FileStore service (`Ice.Contracts.Lib.FileStore`) and Newtonsoft:
  `UBAQ Builder GetList` (base) reads the document and fills `Results`; `UBAQ Builder Update` (base) merges the changed rows into a fresh
  read by row id and writes it back; `UBAQ Builder GetNew` (post-processing, only when a column has a default) fills defaults.
- **RowIdent** carries `<id>:<rev>`. A row edited since the user read it is refused with an `Errors` row naming it by its
  key ("Tank "Tank A" changed since you read it"); the other rows still apply. Two Updates in the same instant: a
  FileStore Update re-reads the stored revision right before `WriteAllBytes` and refuses the save when it moved since
  the Update read the document ("The rows were saved by someone else at the same moment"). That
  narrows the window to the milliseconds between that re-read and the write; it doesn't close it. Comment storage has EF's full SysRevID check through `Db.QueryHdr`.
- **The Row column** (Rules, "Show a Row column"): a read-only `BuilderRow` column with `<id>:<rev>`. Update
  uses it when a consumer doesn't send `RowIdent` back. `BuilderRow` is a reserved column name for a query the
  builder makes now (`reservedFor(recipe)` in `recipe.mjs`: each naming reserves its own Row column only).
- **Keys** are required and unique; a key can be edited when the new key is free. `RowMod "D"` deletes, and so does a
  bit column named in the rules' delete column.
- **Column changes on Regenerate** never touch the stored rows: a new column is empty (or its default), a removed one is
  hidden and kept in the document, a rename is a remove and an add.
- **Copies:** the directives name the query they were built for, because Epicor gives `GetList` and `Update` no
  `queryDS`. A host copying a store should rewrite the recipe's `identity.queryId` (and a comment
  store's data block `queryId`), leave the directives behind, and open the builder on the copy to generate them.
- **Not for secrets:** anyone who can run the query can read and change its rows.
- **Comment storage** (Rules, Storage): the rows are a `<data v="1" rev="…" hash="sha256:…">` block below the recipe
  block in the query's own comment, one list for every company. The directives read and write it through
  `Db.QueryHdr` (EF's SysRevID check refuses a save over a comment saved in between). It travels with Copy Query and
  `.baq` export. **The hazard:** the Kinetic BAQ Designer and the classic one write back the comment they loaded, so a save
  there rolls the rows back to that moment. The builder (Regenerate rewrites only the recipe block) and hosts that call
  `keepLiveData` before saving don't.
- **Column rules** (Columns step, a column's **Rules**): minimum and maximum for numbers and dates
  (dates `yyyy-mm-dd` or `today`, `today+N`, `today-N`, against the server's date), maximum length for text, and a
  list: fixed values (`value = label`), a user code type, or another BAQ's value column. A list becomes the column's
  dropdown editor (Kinetic and ReBAQ show it). Update refuses a value that breaks a rule with an Errors row naming the
  column; empty values pass unless the column is required. User code and BAQ lists are read once per save. Over REST a
  typed number arrives as 0 rather than empty, so a number list or a minimum above 0 refuses a row that left the column
  alone: give such columns a default.
- **Filters** (a column's Rules, "Filter"): optional BAQ parameters, blank = everything. Keys, lists,
  checkboxes and GUIDs filter by equality, `<Name>Is` (text ignores case); other text by "contains", `<Name>Has`; other
  numbers and dates by a `<Name>From`/`<Name>To` pair (a "to" date on a date-and-time column includes that whole day).
  A parameter never takes a column's name: a parameter and a column editor sharing a DataSource make BAQ Designer's
  save fail with "an unexpected internal problem". GetList filters; Update
  is unchanged.
- **Renames**: every column has a permanent `id` in the recipe (an older column's id is its name).
  When a column was renamed since the last Generate, Generate records its old name in the column's `was`; the
  directives read a value stored under an old name as the new one, and the next save of the row stores it under the
  new name. Nothing is moved from the browser, so it works whatever state the query is in.
- **Regenerating after columns change**: saving an updatable query makes Epicor recompile its directives against the
  new columns, so when a column the old directives use is gone or retyped, the builder first empties every `UBAQ Builder …`
  directive (a comment-only body), then saves the query, then writes the new directives.
- **The directives as one set**: Regenerate reads the query's builder directives before it writes anything. Two active
  ones on the same method (under either naming) stop it with a message naming them: which one the new code replaces
  would be a guess. A builder directive on a method the recipe no longer generates (a `GetNew` after the last default
  is removed, a `RunCustomAction` after the last action) is retired: disabled, with a comment-only body. The host
  contract has no delete; a disabled directive keeps its name and group, and a later recipe that needs the method again
  takes it back and enables it.
- **An existing query's naming comes from its stored recipe**: Generate reads the recipe block in the comment that
  `checkQueryId()` returns, and stops before writing anything when it can't (no comment from the host, no block, a
  block that isn't JSON, or a naming it doesn't know). A query that doesn't exist yet stops too when a store document
  for its ID is already there under the other naming's name.
- **Custom actions** (Rules step, Actions): buttons a consumer runs on the selected rows, written to
  `QueryCustomActionDesigner` and run by a `UBAQ Builder RunCustomAction` base directive. Kinds: **set values** (fixed values,
  rule-checked when the recipe is validated; empty clears), **duplicate** (the copy's text key gets " (copy)",
  " (copy 2)", …), **delete**, and **call a Function** (`InvokeFunction` with the selected rows as a JSON array, each
  with `_id` and `_rev`; optionally the action's parameters as a second string). The Function returns nothing, or rows
  to save as an array or `{ "rows": [...], "message": "..." }`: a row with `_id` updates it (updatable columns only),
  one without is added (keys and required columns checked; other rules aren't). The builder checks the Function's
  signature at Generate. Only rows that are saved and unchanged since they were read are acted on; the others get an
  `Errors` row. A consumer can send `actionID` as JSON, `{ "actionID": "...", "actionParameters": {...} }`, to pass
  parameters.
- **Export data / Import data** (Generate step of an existing store): the rows as a JSON array of the recipe's columns;
  import takes such an array, or a store document, checks it against the columns, shows the counts, and replaces every
  row in one Update through the query, so keys and rules apply. It also moves rows between storages.
- **The host** adds `storeRead`, `storeDelete`, `addRows`, `updateRows`, `download` and `pickFile`
  (`ubaq-builder/host.d.mts`) for the built-queries list, deleting a store's document with its query, the initial rows, and
  export and import. The initial rows go in through the query's own Update
  directive (`UpdateByID`, as new rows), so the host never writes a document itself.

## Strings

Every string goes through the host's `t(english)`. `{name}` placeholders are filled after translation. The strings are
the English literals passed to `this.tr(…)` and `t(…)` in `builder.mjs`.

## Refusals

`J-NOTFOUND`, `J-PRIVATE`, `J-DISABLED`, `J-VERSION`, `J-SOURCE`, `J-UNSUPPORTED`,
`J-DRIFT`, `J-EXTRAS`, `J-QUERYID`, `J-MISSING`, `J-EXTRA`, `J-DUPLICATE`, `J-NAME`, `J-CLASH`, `J-RESERVED`, `J-TYPE`,
`J-CONSTANT`, `J-FIXED`, `J-AS`, `J-COLUMNS`, `J-TABLE`, `J-FIELD`, `J-SHAPE`, `J-NAMING`. A store adds `J-KEY`,
`J-DEFAULT`, `J-SORT`, `J-DELETECOL` and `J-STORAGE`. The codes keep their `J-` prefix: hosts match on them.

The builder shows each problem in words, without its code (the code is on the item's `data-code`), with a button that
opens the step that fixes it and focuses the field (`stepOfProblem`, `focusOfProblem`). A changed Function signature
(`J-MISSING`, `J-EXTRA`) is fixed on the Source step, by "Use the new signature". Drift is listed in words ("New input
iTitle (text)", `driftWords` in `stamp.mjs`). The footer with Back and Next is sticky; a host with a transparent
background sets `--ubaq-builder-foot-bg` to an opaque color.

## Naming

- A recipe made now has `"naming": "ubaq-builder"`. A query gets `Built with the UBAQ Builder. …`, `UBAQ Builder
  GetList` (and the others) in group `UBAQ Builder`, "Built by the UBAQ Builder 1", C# locals named `ub…`, the document
  `UbaqBuilder.store.v1.<Company>.<QueryID>.json` with its version under `"ubaqBuilder"`, and the Row column
  `BuilderRow`.
- A recipe without `naming` is a query in an older marker format. Everything generated for it keeps the names it was
  built with, byte for byte; `markers.mjs` holds those names as data and recognizes both formats.
- Generate on an existing query takes the naming of the recipe stored in its comment. When that recipe can't be read,
  Generate stops before writing anything: it never picks a naming for an existing query. An existing directive for the
  same method under either naming is updated in place and keeps its name and group.
- Each naming reserves only its own Row column.

## Details

- The recipe also keeps `signatureLines` (the lines it was built from), so drift lists exactly what was added, removed
  or changed.
- Representations: scalars as `columns`, `json` or `nameValue`; a typed tableset's table as `rows`; a `DataSet`
  or `DataTable` as `nameValue` or `json`. `nameValue` and `json` over a typed tableset need reflection or a serializer,
  so they aren't supported.
- Text columns default to `x(1000)`, the BAQ writer's default.
- `generate`, `defaultRecipe`, `readBlock` and `writeBlock` are async (SHA-256 is `crypto.subtle`).
- Store: the documents are parsed with `FloatParseHandling.Decimal` and `DateParseHandling.None`, so decimals stay
  exact and dates stay text. Decimals are stored without trailing zeros (12.50 is 12.5), so a decimal key compares as a
  number. A key column must be updatable while new rows are allowed.
- Store: export and import go through the query (`run` and `updateRows`), not the document, so they work the same
  for both storages and the host never writes a document. A comment store's data block carries the query's own
  company and is checked by `queryId` only.
- Store: no copy guard. `GetList` and `Update` have no `queryDS`; `GetNew`'s dataset is `result`.
- Store: Update fills defaults on new rows only for empty **text and date** values. A number or bit column
  arrives over REST as 0 or false, not NULL, so a consumer that skips GetNew gets 0 there.
- Store: the document has **no related table**. FileStore
  rows linked to a table they don't point into return 404 on read and delete; the directives can't know the query's `SysRowID` anyway. The document is found by its name.
