namespace Poultry.Infrastructure.Database;

/// <summary>Batch loaders that reproduce Prisma include/select of relations on already-loaded rows.</summary>
public static class Relations
{
    /// <summary>Many-to-one: row[fk] -> Table.id, attached as row[name] (null when fk is null or missing).</summary>
    public static async Task IncludeOneAsync(this Db db, IReadOnlyCollection<Row> rows, string name, string table, string fk,
        string columns = "*")
    {
        var ids = Db.Ids(rows.Select(r => r.StrN(fk)));
        var related = ids.Length == 0
            ? new Dictionary<string, Row>()
            : (await db.QueryAsync($"""SELECT {SelectWithId(columns)} FROM "{table}" WHERE id = ANY(@ids)""", new { ids }))
                .ToDictionary(r => r.Str("__id"), r => Strip(r, columns));
        foreach (var row in rows)
            row[name] = row.StrN(fk) is { } id && related.TryGetValue(id, out var r) ? r.Clone() : null;
    }

    /// <summary>One-to-one back relation: Table.fkInChild = row.id (e.g. B2CSale.payment).</summary>
    public static async Task IncludeReverseOneAsync(this Db db, IReadOnlyCollection<Row> rows, string name, string table, string fkInChild,
        string columns = "*")
    {
        var ids = Db.Ids(rows.Select(r => r.StrN("id")));
        var related = ids.Length == 0
            ? new Dictionary<string, Row>()
            : (await db.QueryAsync($"""SELECT {SelectWithFk(columns, fkInChild)} FROM "{table}" WHERE "{fkInChild}" = ANY(@ids)""", new { ids }))
                .GroupBy(r => r.Str("__fk")).ToDictionary(g => g.Key, g => StripFk(g.First(), columns));
        foreach (var row in rows)
            row[name] = related.TryGetValue(row.Str("id"), out var r) ? r.Clone() : null;
    }

    /// <summary>One-to-many: Table.fkInChild = row.id, attached as a list.</summary>
    public static async Task IncludeManyAsync(this Db db, IReadOnlyCollection<Row> rows, string name, string table, string fkInChild,
        string? where = null, string? orderBy = null, object? args = null, string columns = "*")
    {
        var ids = Db.Ids(rows.Select(r => r.StrN("id")));
        var parameters = new Dictionary<string, object?> { ["__ids"] = ids };
        if (args is not null)
            foreach (var p in args.GetType().GetProperties())
                parameters[p.Name] = p.GetValue(args);
        var related = ids.Length == 0
            ? []
            : await db.QueryAsync(
                $"""SELECT {SelectWithFk(columns, fkInChild)} FROM "{table}" WHERE "{fkInChild}" = ANY(@__ids) {(where is null ? "" : "AND " + where)} {(orderBy is null ? "" : "ORDER BY " + orderBy)}""",
                parameters);
        var groups = related.GroupBy(r => r.Str("__fk")).ToDictionary(g => g.Key, g => g.Select(r => StripFk(r, columns)).ToList());
        foreach (var row in rows)
            row[name] = groups.TryGetValue(row.Str("id"), out var list) ? list : new List<Row>();
    }

    private static string SelectWithId(string columns) => columns == "*" ? "*, id AS \"__id\"" : columns + ", id AS \"__id\"";
    private static string SelectWithFk(string columns, string fk) => (columns == "*" ? "*" : columns) + $", \"{fk}\" AS \"__fk\"";

    private static Row Strip(Row row, string columns) => row.Without("__id");
    private static Row StripFk(Row row, string columns) => row.Without("__fk");
}
