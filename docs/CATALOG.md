# The catalog

Readers and writers never look anything up themselves. Every piece of metadata comes through one injected function, the **catalog**:

```csharp
Func<string, JObject, JToken> lookup   // (kind, arguments) => answer, or null when it has no answer
```

Because it's injected, the readers and writers run with any catalog: the Epicor edge passes the live one.

**Rules for every provider:**
- It never runs SQL. `describe` is the one kind that would need to, and Transpose's own providers never answer it.
- An unknown table or column is an empty answer (`[]`), not an error. Deciding what that means is the caller's job.
- Names match case-insensitively; answers use the catalog's own spelling.
- Answers are deterministic: the same question gives the same rows in the same order.
- Callers may cache answers for the length of one call. Providers must not depend on being asked twice.

## Kinds

### `tables`

**Asks:** `{ "schema": "Erp", "name": "Part" }` (`schema` optional).
**Answers:** every physical object with that name, as an array:

```jsonc
[ { "schema": "Erp", "table": "Part", "dataTableId": "Part", "registered": true, "special": false, "companyKeyed": true } ]
```

| Field | Meaning |
|---|---|
| `schema`, `table` | The object's real spelling. |
| `dataTableId` | The BAQ data table ID (`Erp.Part` → `Part`; UD tables differ). |
| `registered` | False when the object exists in the database but not in the Epicor data dictionary (`Ice.ZDataTable`), so a BAQ can't use it. |
| `special` | An object a BAQ can't use for another reason (a view Epicor hides, a system table). |
| `companyKeyed` | True when the table's rows each belong to one company: a `Company` column that's part of its key. Company scope (MODEL.md section 7) filters only these tables. **A table whose blank-`Company` rows are shared by every company (system BAQs in `Ice.QueryHdr`, for example) is not company-keyed**, so it's never filtered. Tables with no `Company` column never are. Defaults to "has a `Company` column" when a provider doesn't say; the live provider decides which tables hold shared rows when it's built. |

Used by: SQL and LINQ readers, BAQ writer.

### `dataTable`

**Asks:** `{ "id": "Part" }`. **Answers:** the same rows as `tables`, for the table behind a BAQ data table ID. Used by the BAQ reader and writer.

### `columns`

**Asks:** `{ "schema": "Erp", "table": "Part" }`.
**Answers:** the columns in dictionary order:

```jsonc
[ { "name": "PartNum", "seq": 2, "sqlType": "nvarchar(50)", "nullable": false,
    "baqType": "nvarchar", "format": "x(50)", "label": "Part", "like": "Part.PartNum" } ]
```

| Field | Required | Meaning |
|---|---|---|
| `name`, `seq`, `sqlType` | yes | Name, 1-based order, full SQL Server type. |
| `nullable` | no | Whether the database column allows NULL. This is the database's answer, not EF's: the Epicor EF model marks `NOT NULL` key columns as nullable. Unknown when absent, and writers then assume nullable. |
| `storeNullable` | no | The data model's own answer for the column (EF6's store property, EF Core's `IsColumnNullable`), where the live providers give `nullable` by the Epicor convention (below). For a caller that checks what a column takes (Fetch's preview refuses NULL where it is `false`); the writers type C# by `nullable`. EF can say nullable for a `NOT NULL` key, so `true` doesn't prove the column takes NULL. Absent from a catalog file unless written. |
| `baqType`, `format`, `label`, `like` | no | The data dictionary's BAQ type, display format, label and "like" field, for the BAQ writer. |

Used by: every reader and writer.

### `entity`

**Asks:** `{ "schema": "Erp", "table": "Part" }`.
**Answers:** the EF Core names, which can differ from the database's:

```jsonc
{ "dbSet": "Part", "clrType": "Erp.Tables.Part",
  "properties": { "PartNum": "PartNum", "Character01": "Character01" } }
```

`properties` maps each column name to its CLR property name. A column with no property can't be used in LINQ (`R-LINQ-NOPROPERTY`). Used by the LINQ reader and writer.

**UD tables (entity splitting).** The EF model of Kinetic 2026.100 and later (`TRANSPOSE_EPICOR=12.2`) maps one entity onto a table and the table's `_UD` table (`Erp.Tables.PartLot` onto `Erp.PartLot` and `Erp.PartLot_UD`): LINQ reads a UD column as the row's property (`p.MyJobNum_c`), and EF joins the two tables on the primary key itself. The catalog lists both tables with their own columns, as SQL sees them, and links them:

```jsonc
// entity of Erp.PartLot_UD (a `tables` row of type "UD", not company-keyed)
{ "dbSet": "PartLot", "properties": { "ForeignSysRowID": "SysRowID" },
  "split": { "schema": "Erp", "table": "PartLot", "on": [["SysRowID", "ForeignSysRowID"]] } }
// entity of Erp.PartLot
{ "dbSet": "PartLot", "splits": [{ "schema": "Erp", "table": "PartLot_UD" }] }
```

- `split` names the table the entity is mapped to first, and the key the two join on (`[base column, this table's column]`). Its DbSet is the entity's: `dbSet` never answers a split table.
- `splits` lists the other tables the entity is mapped to.
- The LINQ writer writes an inner join of the two on that key as one row (`p.MyJobNum_c`), and any other join to the `_UD` table as a join on the entity's DbSet. The LINQ reader reads `p.MyJobNum_c` as that inner join, next to the row ([LINQ](languages/LINQ.md), "UD columns").

### `dbSet`

**Asks:** `{ "name": "Part" }`. **Answers:** the tables behind a DbSet name, `[ { "schema": "Erp", "table": "Part" } ]`. It's `entity` backwards: the LINQ reader uses it to turn `Db.Part` into a table. More than one answer refuses `R-AMBIGTABLE`.

### `keys`

**Asks:** `{ "schema": "Erp", "table": "Part" }`.
**Answers:** the table's unique keys, each a list of column names: `[ ["Company", "PartNum"], ["SysRowID"] ]`. These come from the primary key and every other unique, unfiltered index. An empty answer means none are known.

The LINQ writer uses keys to prove an `ORDER BY` is unique. `ROW_NUMBER` and a `ROWS` frame are only faithful then, because SQL numbers tied rows arbitrarily (SEMANTICS.md). The live provider (`epicor/catalog.cs`) answers from EF's model, which runs no SQL: the primary key (in Epicor, `SysRowID`; `ForeignSysRowID` in a `_UD` table) and, for an entity's own table, its unique unfiltered indexes.

### `database`

**Asks:** `{}`. **Answers:** the current database's name, as a string. The SQL reader uses it to accept three-part names that name the current database and refuse others (`R-CROSSDB`).

The live provider must answer this without running SQL. Its source is the connection string of a factory-created context (`db.Database.GetDbConnection().Database`), which reads a property and runs nothing. The service Functions pass it (`epicor/service.cs`). With no name, a three-part name is refused (`R-CROSSDB`) with a message that says the name isn't known.

### `optionHintSetting`

**Asks:** `{}`. **Answers:** the name of the BAQ execution setting that carries `OPTION (…)` hints (normally `QueryHint`). Used by the BAQ writer.

### `context`

**Asks:** `{}`. **Answers:** the caller's session: `{ "company": "EPIC06", "user": "manager", "plant": "MfgSys" }`. Readers use `company` to recognize `Company = 'EPIC06'` as the current company (MODEL.md section 7).

### `describe` (optional)

**Asks:** `{ "sql": "…", "params": "…" }`. **Answers:** the result columns of a SQL statement, `[ { "name": "…", "sqlType": "…" } ]`, or null.

Answering would mean running SQL, so **Transpose's live catalog never answers it**. The BAQ writer then works out calculated columns' types itself.

## Providers

| Provider | Where | Answers from |
|---|---|---|
| Fake | a catalog file (below) | Hand-written tables. |
| Live | `epicor/catalog.cs` (`tpLiveCatalog`) | EF's model (`db.Model`): tables, columns and their SQL types, DbSet and property names, keys. |
| Live, EF6 | `epicor/catalog-ef6.cs` (`tpLiveCatalog`) | Entity Framework 6's model (`db.MetadataWorkspace`), for Kinetic 2024.2 and 2025.2 (`TRANSPOSE_EPICOR` `11.3` and `12.1`): the same answers, below. |

**The live provider** reads EF's model only, so it runs no SQL and reads no data. It's a fragment: the Transpose library includes it, for Convert's lookups, and an app that inlines the shared fragments adds it after them when it has a context. Where EF can't give the database's answer it says so:
- `nullable` follows the Epicor convention (date and time columns allow NULL, the rest don't), because in Epicor EF marks `NOT NULL` keys nullable; `storeNullable` carries EF's own answer beside it;
- on EF6, a `datetime2`, `time` or `datetimeoffset` column carries its places when the store model has them (`datetime2(3)`); without them it is bare;
- `companyKeyed` is "has a `Company` column", the default above; it doesn't say which tables hold shared blank-Company rows;
- `registered` is always true and `special` false;
- `keys` are EF's primary key (`SysRowID` in the Epicor model, `ForeignSysRowID` in a `_UD` table) and its unique, unfiltered indexes;
- UD tables come from EF's mapping fragments: each `_UD` table an entity is split onto is a `tables` row of type `UD`, with the entity's properties mapped to it as its columns;
- `database` is whatever the caller passes (Fetch passes none), and `describe` is never answered.

**The live EF6 provider** (`epicor/catalog-ef6.cs`) answers the same kinds from an EF6 context (`Erp.ErpContext`, an `ObjectContext`), for the Epicor versions whose data model is EF6. The library built for those versions uses it in place of `epicor/catalog.cs`, and the service Functions pass it their context whole: `tpLiveCatalog(db, context)` (`epicor/service.cs`). It too reads metadata only.
- Tables are the store tables an entity set is mapped to (the mapping's fragments); a view (a defining query) isn't one, as on EF Core. A store set's `Table` is empty when it is the set's own name, so the name is read from the set then.
- Columns are the store table's, in its order, with the store type spelled as SQL spells it (`nvarchar(50)`, `nvarchar(max)`, `decimal(17,5)`, `timestamp`) and the Epicor nullability convention, as above. `entity.properties` maps each column the entity maps to its C# property; `entity.dbSet` is the entity set's name (the context's property, `Db.Part`).
- `keys` is the primary key only (`SysRowID`): EF6's model has no index metadata, so a `ROW_NUMBER` or `ROWS` frame refuses more often than with the EF Core provider.
- UD tables as on EF Core: once Epicor regenerates the model for a UD column, the entity is split across its table and the `_UD` table (a second mapping fragment, `SysRowID = ForeignSysRowID`), and the column is a property of the entity. The `_UD` table is listed with its own columns, of type `UD`, with `entity.split`; the base table lists it in `entity.splits`. A model never regenerated for UD columns (as shipped) has no `_UD` tables, so there's nothing to list.
- `ef` answers `ef6`, so the LINQ writer writes EF6 LINQ by default (LINQ.md, "EF6"). A catalog file says so with `"ef": "ef6"`; the EF Core provider doesn't answer `ef`, which means EF Core.

### The catalog file

```jsonc
{
  "database": "Epicor",
  "optionHintSetting": "QueryHint",
  "context": { "company": "EPIC06", "user": "manager", "plant": "MfgSys" },
  "tables": [
    { "schema": "Erp", "table": "Part",
      "columns": [ ["Company", "nvarchar(8)"], ["PartNum", "nvarchar(50)"], ["UnitPrice", "decimal(17,5)", { "nullable": true }] ],
      "entity": { "dbSet": "Part" } }
  ]
}
```

A column is `[name, sqlType]` or `[name, sqlType, { extra fields }]`. Table rows take the `tables` fields (`registered`, `special`, `companyKeyed`, `dataTableId`, `type`) and `keys` (lists of column names). `entity` defaults to a DbSet named after the table and properties named after the columns.
