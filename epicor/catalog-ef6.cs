// Live catalog on EF6 (epicor/catalog-ef6.cs): the catalog lookup (docs/CATALOG.md) answered from the Epicor Entity
// Framework 6 model, for the Epicor versions whose data model is EF6 (11.3 and 12.1). The same answers as
// epicor/catalog.cs, from the context's MetadataWorkspace: the store model gives tables, columns, store types and the
// primary key; the mapping gives each column's C# property and the entity set's name. It reads metadata only: no SQL,
// no data. Needs the library reference EntityFramework.dll. The library package for those versions uses it in place
// of epicor/catalog.cs.
// Exposes tpLiveCatalog(db, context) -> lookup:
//   db       the EF6 context (Erp.ErpContext, an ObjectContext);
//   context  { company, user, plant }, the caller's session.
// Nullability: the Epicor convention, as epicor/catalog.cs: date and time columns allow NULL, the rest don't.
// What differs from the EF Core catalog: keys lists the primary key only (EF6's model has no index metadata).
// UD columns: a regenerated EF6 model splits an entity across its table and the table's _UD table (a second mapping
// fragment, keyed SysRowID = ForeignSysRowID), as EF Core's does. Each table is listed with its own columns, as SQL sees
// them; the _UD table is of type UD and names the table it extends (entity.split), and the base table lists it
// (entity.splits), so LINQ reads p.MyField_c through the one entity. "ef" answers "ef6", so the LINQ writer writes EF6 LINQ.
var tpLiveCatalog = new Func<System.Data.Entity.Core.Objects.ObjectContext, JObject, Func<string, JObject, JToken>>((db, context) => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    // The database's name, for three-part names (docs/CATALOG.md, database): a property of the store connection; runs nothing.
    var entityConnection = db.Connection as System.Data.Entity.Core.EntityClient.EntityConnection;
    var database = entityConnection != null && entityConnection.StoreConnection != null ? entityConnection.StoreConnection.Database ?? "" : "";
    // Every table an entity set is mapped to, by schema.table: the store entity set, the entity set's name (the context's
    // property, Db.Part), the entity's C# type, column -> property, and for a _UD table the table it extends. By table
    // name and by entity set name too (an entity's own table only), and each base table's _UD tables.
    var byKey = new Dictionary<string, (System.Data.Entity.Core.Metadata.Edm.EntitySet store, string dbSet, string clrType, Dictionary<string, string> props, string splitOf)>(ci);
    var byName = new Dictionary<string, List<string>>(ci);
    var byDbSet = new Dictionary<string, List<string>>(ci);
    var splitsOf = new Dictionary<string, List<string>>(ci);
    void Add(Dictionary<string, List<string>> index, string name, string key) { List<string> keys; if (!index.TryGetValue(name, out keys)) index[name] = keys = new List<string>(); keys.Add(key); }
    string TableOf(System.Data.Entity.Core.Metadata.Edm.EntitySet store) { return store.Table ?? store.Name; }   // Table is null when it is the set's own name
    foreach (var container in db.MetadataWorkspace.GetItems<System.Data.Entity.Core.Mapping.EntityContainerMapping>(System.Data.Entity.Core.Metadata.Edm.DataSpace.CSSpace))
        foreach (var setMapping in container.EntitySetMappings)
            foreach (var typeMapping in setMapping.EntityTypeMappings) {
                // A view (a defining query) isn't a table, as for EF Core; a set with no schema can't be named.
                var fragments = typeMapping.Fragments.Where(f => f.StoreEntitySet != null && f.StoreEntitySet.Schema != null && f.StoreEntitySet.DefiningQuery == null).ToList();
                // The entity's own table: the fragment that isn't a _UD table (the first, if every one is).
                var own = fragments.FirstOrDefault(f => !TableOf(f.StoreEntitySet).EndsWith("_UD", StringComparison.OrdinalIgnoreCase)) ?? fragments.FirstOrDefault();
                if (own == null) continue;
                var ownKey = own.StoreEntitySet.Schema + "." + TableOf(own.StoreEntitySet);
                var dbSet = setMapping.EntitySet.Name;
                var clrType = (ci.Equals(own.StoreEntitySet.Schema, "Ice") ? "Ice.Tables." : "Erp.Tables.") + setMapping.EntitySet.ElementType.Name;
                foreach (var fragment in fragments.OrderBy(f => f == own ? 0 : 1)) {
                    var store = fragment.StoreEntitySet;
                    var table = TableOf(store);
                    var key = store.Schema + "." + table;
                    if (byKey.ContainsKey(key)) continue;
                    var props = new Dictionary<string, string>(ci);
                    foreach (var pm in fragment.PropertyMappings.OfType<System.Data.Entity.Core.Mapping.ScalarPropertyMapping>()) props[pm.Column.Name] = pm.Property.Name;
                    var splitOf = fragment == own ? null : ownKey;
                    byKey[key] = (store, dbSet, clrType, props, splitOf);
                    Add(byName, table, key);
                    if (splitOf == null) Add(byDbSet, dbSet, key);
                    else Add(splitsOf, splitOf, key);
                }
            }
    // A column's store type as SQL spells it: nvarchar(50), nvarchar(max), decimal(17,5), int.
    string StoreType(System.Data.Entity.Core.Metadata.Edm.EdmProperty p) {
        var name = (p.TypeName ?? "").ToLowerInvariant();
        if (name.Contains("(")) return name;
        switch (name) {
            case "nvarchar": case "varchar": case "nchar": case "char": case "varbinary": case "binary":
                if (p.IsMaxLength) return name + "(max)";
                return p.MaxLength.HasValue ? name + "(" + p.MaxLength.Value.ToString(inv) + ")" : name;
            case "decimal": case "numeric":
                return p.Precision.HasValue ? name + "(" + p.Precision.Value.ToString(inv) + "," + (p.Scale ?? 0).ToString(inv) + ")" : name;
            // A time type's places when the store model gives them, so datetime2(3) doesn't come back as bare
            // datetime2. Without them it stays bare, which a caller treats as unknown.
            case "datetime2": case "time": case "datetimeoffset":
                return p.Precision.HasValue ? name + "(" + p.Precision.Value.ToString(inv) + ")" : name;
            default: return name;
        }
    }
    var columnCache = new Dictionary<string, JArray>(ci);
    // A table's columns in the store's order, each with its C# property when the entity maps it.
    JArray Columns(string key) {
        JArray cached; if (columnCache.TryGetValue(key, out cached)) return cached;
        var t = byKey[key]; var list = new JArray(); int seq = 0;
        foreach (var p in t.store.ElementType.Properties) {
            var lower = StoreType(p);
            // "nullable" is the Epicor convention (dates and times NULL, the rest NOT NULL with a default), which the
            // LINQ writer types C# by; "storeNullable" is the store model's own answer, for a caller checking what the
            // column takes.
            var col = new JObject { ["name"] = p.Name, ["seq"] = ++seq, ["sqlType"] = lower, ["nullable"] = lower.StartsWith("date", StringComparison.Ordinal) || lower.StartsWith("time", StringComparison.Ordinal) || lower.StartsWith("smalldatetime", StringComparison.Ordinal), ["storeNullable"] = p.Nullable };
            string prop; if (t.props.TryGetValue(p.Name, out prop)) col["property"] = prop;
            list.Add(col);
        }
        columnCache[key] = list; return list;
    }
    // The store key's column names (SysRowID; ForeignSysRowID in a _UD table).
    JArray KeyColumns(string key) { return new JArray(byKey[key].store.ElementType.KeyMembers.Select(m => (JToken)m.Name)); }
    JObject Entry(string key) {
        var t = byKey[key]; var cols = Columns(key);
        var e = new JObject { ["schema"] = t.store.Schema, ["table"] = TableOf(t.store), ["dataTableId"] = TableOf(t.store), ["registered"] = true, ["special"] = false,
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
                var props = new JObject(); foreach (var c in Columns(k)) if (c["property"] != null) props[S(c["name"])] = c["property"];
                var res = new JObject { ["dbSet"] = t.dbSet, ["clrType"] = t.clrType, ["properties"] = props };
                if (t.splitOf != null) {
                    // The split key pairs the base table's key with the _UD table's (SysRowID = ForeignSysRowID).
                    var own = KeyColumns(t.splitOf); var mine = KeyColumns(k);
                    var b = byKey[t.splitOf];
                    res["split"] = new JObject { ["schema"] = b.store.Schema, ["table"] = TableOf(b.store), ["on"] = new JArray(own.Select((c, i) => new JArray(c, mine[i]))) };
                }
                List<string> splits;
                if (splitsOf.TryGetValue(k, out splits)) res["splits"] = new JArray(splits.Select(s => new JObject { ["schema"] = byKey[s].store.Schema, ["table"] = TableOf(byKey[s].store) }));
                return res;
            }
            case "dbSet": {
                List<string> keys; if (!byDbSet.TryGetValue(S(args["name"]) ?? "", out keys)) return new JArray();
                return new JArray(keys.Select(k => new JObject { ["schema"] = k.Substring(0, k.IndexOf('.')), ["table"] = k.Substring(k.IndexOf('.') + 1) }));
            }
            case "keys": {
                // The primary key only: EF6's model has no index metadata. The Epicor EF6 primary key is SysRowID.
                var k = Find(args); if (k == null) return new JArray();
                var pk = KeyColumns(k);
                var res = new JArray(); if (pk.Count > 0) res.Add(pk);
                return res;
            }
            case "database": return database;
            case "context": return context;
            case "optionHintSetting": return "QueryHint";
            case "ef": return "ef6";
            default: return null;
        }
    };
});
