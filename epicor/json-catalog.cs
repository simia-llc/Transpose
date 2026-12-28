// JSON catalog (epicor/json-catalog.cs): a catalog lookup (docs/CATALOG.md) answered from a catalog held as JSON.
// SelfTest uses it to run reader cases inside Epicor without the live catalog. Needs nothing. Exposes tpJsonCatalog(catalog) -> lookup.
var tpJsonCatalog = new Func<JObject, Func<string, JObject, JToken>>(source => {
    var ci = StringComparer.OrdinalIgnoreCase;
    var tables = ((source["tables"] as JArray) ?? new JArray()).OfType<JObject>().ToList();
    string S(JToken t) { return t != null && t.Type == JTokenType.String ? (string)t : null; }
    bool Flag(JToken t, bool otherwise) { return t != null && t.Type == JTokenType.Boolean ? (bool)t : otherwise; }
    // "defaultNullability": "epicor" answers nullability for columns that don't say: the Epicor convention, where date
    // and time columns allow NULL and every other column is NOT NULL with a default.
    var epicorNulls = S(source["defaultNullability"]) == "epicor";
    JArray Columns(JObject t) {
        var list = new JArray(); int seq = 0;
        foreach (var c in ((t["columns"] as JArray) ?? new JArray()).OfType<JArray>()) {
            var col = new JObject { ["name"] = S(c[0]), ["seq"] = ++seq, ["sqlType"] = S(c[1]) };
            if (epicorNulls) { var st = (S(c[1]) ?? "").ToLowerInvariant(); col["nullable"] = st.StartsWith("date", StringComparison.Ordinal) || st.StartsWith("time", StringComparison.Ordinal) || st.StartsWith("smalldatetime", StringComparison.Ordinal); }
            if (c.Count > 2 && c[2] is JObject extra) foreach (var p in extra.Properties()) col[p.Name] = p.Value.DeepClone();
            list.Add(col);
        }
        return list;
    }
    JObject Entry(JObject t) {
        var row = new JObject { ["schema"] = S(t["schema"]), ["table"] = S(t["table"]), ["dataTableId"] = S(t["dataTableId"]) ?? S(t["table"]),
            ["registered"] = Flag(t["registered"], true), ["special"] = Flag(t["special"], false) };
        row["companyKeyed"] = t["companyKeyed"] != null ? Flag(t["companyKeyed"], false) : Columns(t).Any(c => ci.Equals(S(c["name"]), "Company"));
        return row;
    }
    JObject Find(JObject args) { return tables.FirstOrDefault(x => ci.Equals(S(x["schema"]), S(args["schema"])) && ci.Equals(S(x["table"]), S(args["table"]))); }
    return (kind, args) => {
        switch (kind) {
            case "tables": return new JArray(tables.Where(t => ci.Equals(S(t["table"]), S(args["name"])) && (S(args["schema"]) == null || ci.Equals(S(t["schema"]), S(args["schema"])))).Select(Entry));
            case "dataTable": return new JArray(tables.Where(t => Flag(t["registered"], true) && ci.Equals(S(t["dataTableId"]) ?? S(t["table"]), S(args["id"]))).Select(Entry));
            case "columns": { var t = Find(args); return t == null ? new JArray() : Columns(t); }
            case "entity": {
                var t = Find(args);
                if (t == null) return null;
                var e = (t["entity"] as JObject) ?? new JObject();
                var names = (e["properties"] as JObject) ?? new JObject();
                var props = new JObject();
                foreach (var c in Columns(t)) { var n = S(c["name"]); props[n] = S(names[n]) ?? n; }
                var res = new JObject { ["dbSet"] = S(e["dbSet"]) ?? S(t["table"]), ["clrType"] = S(e["clrType"]) ?? (S(t["schema"]) + ".Tables." + S(t["table"])), ["properties"] = props };
                if (e["split"] != null) res["split"] = e["split"].DeepClone();
                if (e["splits"] != null) res["splits"] = e["splits"].DeepClone();
                return res;
            }
            // A table an entity is split onto (a _UD table) is reached through the entity's own table, never by its DbSet.
            case "dbSet": return new JArray(tables.Where(t => (t["entity"] as JObject)?["split"] == null && ci.Equals(S((t["entity"] as JObject)?["dbSet"]) ?? S(t["table"]), S(args["name"]))).Select(t => new JObject { ["schema"] = S(t["schema"]), ["table"] = S(t["table"]) }));
            case "keys": { var t = Find(args); return (t?["keys"] as JArray)?.DeepClone() ?? new JArray(); }
            // "ef": "ef6" makes the LINQ writer write Entity Framework 6 LINQ by default (docs/languages/LINQ.md).
            case "database": case "optionHintSetting": case "context": case "ef": return source[kind];
            default: return null;
        }
    };
});
