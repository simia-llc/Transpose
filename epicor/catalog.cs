// Live catalog (epicor/catalog.cs): the catalog lookup (docs/CATALOG.md) answered from the Epicor EF model, for readers and
// writers running inside an Epicor Function. It reads metadata only: no SQL, no data. Needs the library
// reference Microsoft.EntityFrameworkCore.Relational.dll. In the Transpose library it's part of Convert, SaveBaq and
// RunBaq; an app with its own context can also add this fragment after the shared ones.
// Exposes tpLiveCatalog(model, database, context) -> lookup:
//   model     the context's EF model (db.Model);
//   database  the database's name (db.Database.GetDbConnection().Database: a property, runs nothing);
//   context   { company, user, plant }, the caller's session.
// Nullability: EF marks the NOT NULL key columns in Epicor nullable, so its answer isn't the database's. This uses
// the Epicor convention instead: date and time columns allow NULL, the rest don't.
// Company keys: a Company column, the default (docs/CATALOG.md); EF's primary keys here are SysRowID.
// UD columns: Epicor splits an entity across its table and the table's _UD table (EF entity splitting). Each table is
// listed with its own columns, as SQL sees them; the _UD table's entity names the table it extends (entity.split) and
// the base table's lists it (entity.splits), so LINQ reads p.MyJobNum_c through the one entity.
var tpLiveCatalog = new Func<Microsoft.EntityFrameworkCore.Metadata.IModel, string, JObject, Func<string, JObject, JToken>>((model, database, context) => {
    var ci = StringComparer.OrdinalIgnoreCase;
    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    // Every table, by schema.table: its entity, the table as a store object, and for a _UD table the table it extends.
    // By table name and by DbSet name (the CLR type's short name) too, built once.
    var byKey = new Dictionary<string, (Microsoft.EntityFrameworkCore.Metadata.IEntityType et, Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier so, string splitOf)>(ci);
    var byName = new Dictionary<string, List<string>>(ci);
    var byDbSet = new Dictionary<string, List<string>>(ci);
    var splitsOf = new Dictionary<string, List<string>>(ci);
    void Name(string table, string key) { if (!byName.ContainsKey(table)) byName[table] = new List<string>(); byName[table].Add(key); }
    foreach (var et in model.GetEntityTypes()) {
        var table = Microsoft.EntityFrameworkCore.RelationalEntityTypeExtensions.GetTableName(et);
        var schema = Microsoft.EntityFrameworkCore.RelationalEntityTypeExtensions.GetSchema(et);
        if (table == null || schema == null) continue;
        var key = schema + "." + table;
        if (byKey.ContainsKey(key)) continue;
        byKey[key] = (et, Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, schema), null);
        Name(table, key);
        var dbSet = DbSetOf(et);
        if (!byDbSet.ContainsKey(dbSet)) byDbSet[dbSet] = new List<string>();
        byDbSet[dbSet].Add(key);
        foreach (var f in Microsoft.EntityFrameworkCore.RelationalEntityTypeExtensions.GetMappingFragments(et)) {
            var so = f.StoreObject;
            if (so.StoreObjectType != Microsoft.EntityFrameworkCore.Metadata.StoreObjectType.Table || so.Schema == null) continue;
            var fkey = so.Schema + "." + so.Name;
            if (byKey.ContainsKey(fkey)) continue;
            byKey[fkey] = (et, so, key);
            Name(so.Name, fkey);
            if (!splitsOf.ContainsKey(key)) splitsOf[key] = new List<string>();
            splitsOf[key].Add(fkey);
        }
    }
    string DbSetOf(Microsoft.EntityFrameworkCore.Metadata.IEntityType et) { var n = et.Name ?? ""; var dot = n.LastIndexOf('.'); return dot < 0 ? n : n.Substring(dot + 1); }
    var columnCache = new Dictionary<string, JArray>(ci);
    // A table's columns: the entity's properties mapped to that table, with that table's column names and types.
    JArray Columns(string key) {
        JArray cached; if (columnCache.TryGetValue(key, out cached)) return cached;
        var t = byKey[key]; var list = new JArray(); int seq = 0;
        foreach (var p in t.et.GetDeclaredProperties()) {
            var name = Microsoft.EntityFrameworkCore.RelationalPropertyExtensions.GetColumnName(p, t.so);
            var type = Microsoft.EntityFrameworkCore.RelationalPropertyExtensions.GetColumnType(p, t.so);
            if (name == null || type == null) continue;
            var lower = type.ToLowerInvariant();
            // "nullable": the Epicor convention, which the LINQ writer types C# by; "storeNullable": the model's own
            // answer for this table's column.
            list.Add(new JObject { ["name"] = name, ["seq"] = ++seq, ["sqlType"] = lower, ["nullable"] = lower.StartsWith("date", StringComparison.Ordinal) || lower.StartsWith("time", StringComparison.Ordinal) || lower.StartsWith("smalldatetime", StringComparison.Ordinal),
                ["storeNullable"] = Microsoft.EntityFrameworkCore.RelationalPropertyExtensions.IsColumnNullable(p, t.so), ["property"] = p.Name });
        }
        columnCache[key] = list; return list;
    }
    JArray KeyColumns(string key) {
        var t = byKey[key]; var pk = t.et.FindPrimaryKey();
        return pk == null ? new JArray() : new JArray(pk.Properties.Select(p => (JToken)Microsoft.EntityFrameworkCore.RelationalPropertyExtensions.GetColumnName(p, t.so)));
    }
    JObject Entry(string key) {
        var t = byKey[key]; var cols = Columns(key);
        var e = new JObject { ["schema"] = t.so.Schema, ["table"] = t.so.Name, ["dataTableId"] = t.so.Name, ["registered"] = true, ["special"] = false,
            ["companyKeyed"] = cols.Any(c => ci.Equals(S(c["name"]), "Company")) };
        if (t.splitOf != null) e["type"] = "UD";
        return e;
    }
    string Find(JObject args) { var k = S(args["schema"]) + "." + S(args["table"]); return byKey.ContainsKey(k) ? k : null; }
    return (kind, args) => {
        args = args ?? new JObject();
        switch (kind) {
            case "tables": {
                List<string> keys; if (!byName.TryGetValue(S(args["name"]) ?? "", out keys)) return new JArray();
                return new JArray(keys.Where(k => S(args["schema"]) == null || ci.Equals(k.Substring(0, k.IndexOf('.')), S(args["schema"]))).Select(Entry));
            }
            case "dataTable": { List<string> keys; return byName.TryGetValue(S(args["id"]) ?? "", out keys) ? new JArray(keys.Select(Entry)) : new JArray(); }
            case "columns": {
                var k = Find(args); if (k == null) return new JArray();
                return new JArray(Columns(k).Select(c => new JObject { ["name"] = c["name"], ["seq"] = c["seq"], ["sqlType"] = c["sqlType"], ["nullable"] = c["nullable"], ["storeNullable"] = c["storeNullable"] }));
            }
            case "entity": {
                var k = Find(args); if (k == null) return null;
                var t = byKey[k];
                var props = new JObject(); foreach (var c in Columns(k)) props[S(c["name"])] = c["property"];
                var res = new JObject { ["dbSet"] = DbSetOf(t.et), ["clrType"] = t.et.Name, ["properties"] = props };
                if (t.splitOf != null) {
                    var own = KeyColumns(t.splitOf); var mine = KeyColumns(k);
                    var b = byKey[t.splitOf];
                    res["split"] = new JObject { ["schema"] = b.so.Schema, ["table"] = b.so.Name, ["on"] = new JArray(own.Select((c, i) => new JArray(c, mine[i]))) };
                }
                List<string> splits;
                if (splitsOf.TryGetValue(k, out splits)) res["splits"] = new JArray(splits.Select(s => new JObject { ["schema"] = byKey[s].so.Schema, ["table"] = byKey[s].so.Name }));
                return res;
            }
            case "dbSet": {
                List<string> keys; if (!byDbSet.TryGetValue(S(args["name"]) ?? "", out keys)) return new JArray();
                return new JArray(keys.Select(k => new JObject { ["schema"] = k.Substring(0, k.IndexOf('.')), ["table"] = k.Substring(k.IndexOf('.') + 1) }));
            }
            case "keys": {
                // Unique keys EF knows: the primary key and, for an entity's own table, its unique indexes. The Epicor EF
                // primary key is SysRowID (ForeignSysRowID in a _UD table).
                var k = Find(args); if (k == null) return new JArray();
                var t = byKey[k]; var res = new JArray();
                var pk = KeyColumns(k); if (pk.Count > 0) res.Add(pk);
                if (t.splitOf == null)
                    foreach (var ix in t.et.GetIndexes())
                        if (ix.IsUnique && Microsoft.EntityFrameworkCore.RelationalIndexExtensions.GetFilter(ix) == null) {
                            var cols = ix.Properties.Select(p => Microsoft.EntityFrameworkCore.RelationalPropertyExtensions.GetColumnName(p, t.so)).ToList();
                            if (cols.All(c => c != null)) res.Add(new JArray(cols));
                        }
                return res;
            }
            case "database": return database;
            case "context": return context;
            case "optionHintSetting": return "QueryHint";
            default: return null;
        }
    };
});
