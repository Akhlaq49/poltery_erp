using System.Collections.Concurrent;
using System.Text;

namespace Poultry.Infrastructure.Database;

/// <summary>
/// Rewrites the PostgreSQL-flavoured SQL used by the services into T-SQL that runs on SQL Server 2012 and later:
/// casts (<c>::text</c>, <c>::"Enum"</c>) are dropped, <c>ILIKE</c> becomes <c>LIKE</c>, <c>TRUE</c>/<c>FALSE</c> become
/// 1/0, bare boolean predicates get <c>= 1</c>, <c>SELECT EXISTS(...)</c> becomes a CASE, <c>LIMIT</c>/<c>OFFSET</c> become
/// <c>TOP</c> or <c>OFFSET … FETCH</c>, and ORDER BY on nullable columns keeps PostgreSQL's NULL placement
/// (NULLS LAST for ASC, NULLS FIRST for DESC). Results are cached per statement text.
/// </summary>
public static class SqlServerDialect
{
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    public static string Translate(string sql) => Cache.GetOrAdd(sql, static s => Rewrite(s));

    private enum Kind { Space, Word, Quoted, String, Param, Number, Punct }

    private sealed record Token(Kind Kind, string Text)
    {
        public string Upper => Kind == Kind.Word ? Text.ToUpperInvariant() : Text;
        public bool Is(string word) => Kind == Kind.Word && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);
        public bool IsIdentifier => Kind is Kind.Word or Kind.Quoted;
        public string Name => Kind == Kind.Quoted ? Text[1..^1] : Text;
    }

    private static string Rewrite(string sql)
    {
        var tokens = Tokenize(sql);
        tokens = DropCasts(tokens);
        tokens = Keywords(tokens);
        tokens = BooleanPredicates(tokens);
        tokens = SelectExists(tokens);
        tokens = NullOrdering(tokens);
        tokens = Paging(tokens);
        var builder = new StringBuilder(sql.Length + 32);
        foreach (var token in tokens)
            builder.Append(token.Text);
        return builder.ToString();
    }

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var start = i;
            if (char.IsWhiteSpace(c))
            {
                while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
                tokens.Add(new Token(Kind.Space, sql[start..i]));
            }
            else if (c == '\'')
            {
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'') { i += 2; continue; }
                    if (sql[i] == '\'') { i++; break; }
                    i++;
                }
                tokens.Add(new Token(Kind.String, sql[start..i]));
            }
            else if (c == '"')
            {
                i++;
                while (i < sql.Length && sql[i] != '"') i++;
                i = Math.Min(i + 1, sql.Length);
                tokens.Add(new Token(Kind.Quoted, sql[start..i]));
            }
            else if (c == '@' && i + 1 < sql.Length && (char.IsLetterOrDigit(sql[i + 1]) || sql[i + 1] == '_'))
            {
                i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                tokens.Add(new Token(Kind.Param, sql[start..i]));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$')) i++;
                tokens.Add(new Token(Kind.Word, sql[start..i]));
            }
            else if (char.IsDigit(c))
            {
                while (i < sql.Length && (char.IsDigit(sql[i]) || sql[i] == '.')) i++;
                tokens.Add(new Token(Kind.Number, sql[start..i]));
            }
            else if (c == ':' && i + 1 < sql.Length && sql[i + 1] == ':')
            {
                i += 2;
                tokens.Add(new Token(Kind.Punct, "::"));
            }
            else if ((c is '<' or '>' or '!') && i + 1 < sql.Length && sql[i + 1] is '=' or '>')
            {
                i += 2;
                tokens.Add(new Token(Kind.Punct, sql[start..i]));
            }
            else
            {
                i++;
                tokens.Add(new Token(Kind.Punct, c.ToString()));
            }
        }
        return tokens;
    }

    private static Token Space => new(Kind.Space, " ");
    private static Token Word(string text) => new(Kind.Word, text);
    private static Token Punct(string text) => new(Kind.Punct, text);

    private static int NextSignificant(List<Token> tokens, int index)
    {
        for (var i = index + 1; i < tokens.Count; i++)
            if (tokens[i].Kind != Kind.Space)
                return i;
        return -1;
    }

    private static int PreviousSignificant(List<Token> tokens, int index)
    {
        for (var i = index - 1; i >= 0; i--)
            if (tokens[i].Kind != Kind.Space)
                return i;
        return -1;
    }

    private static int MatchingParen(List<Token> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i] is { Kind: Kind.Punct, Text: "(" }) depth++;
            else if (tokens[i] is { Kind: Kind.Punct, Text: ")" } && --depth == 0) return i;
        }
        return tokens.Count - 1;
    }

    /// <summary>x::text, @p::"Enum" → x, @p (enums are stored as nvarchar).</summary>
    private static List<Token> DropCasts(List<Token> tokens)
    {
        var result = new List<Token>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is { Kind: Kind.Punct, Text: "::" } && i + 1 < tokens.Count && tokens[i + 1].IsIdentifier)
            {
                i++;
                continue;
            }
            result.Add(tokens[i]);
        }
        return result;
    }

    /// <summary>ILIKE → LIKE (the CI collation is case-insensitive), LIKE @p gets ESCAPE '\', TRUE/FALSE → 1/0, DISTINCT ON (x) → DISTINCT.</summary>
    private static List<Token> Keywords(List<Token> tokens)
    {
        var result = new List<Token>(tokens.Count + 8);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Is("TRUE")) { result.Add(new Token(Kind.Number, "1")); continue; }
            if (token.Is("FALSE")) { result.Add(new Token(Kind.Number, "0")); continue; }
            if (token.Is("DISTINCT") && NextSignificant(tokens, i) is var on and >= 0 && tokens[on].Is("ON") &&
                NextSignificant(tokens, on) is var open and >= 0 && tokens[open] is { Text: "(" })
            {
                result.Add(Word("DISTINCT"));
                i = MatchingParen(tokens, open);
                continue;
            }
            if (token.Is("ILIKE") || token.Is("LIKE"))
            {
                result.Add(Word("LIKE"));
                var next = NextSignificant(tokens, i);
                if (next >= 0 && tokens[next].Kind == Kind.Param)
                {
                    for (var j = i + 1; j <= next; j++)
                        result.Add(tokens[j]);
                    result.Add(Space);
                    result.Add(Word("ESCAPE"));
                    result.Add(Space);
                    result.Add(new Token(Kind.String, "'\\'"));
                    i = next;
                }
                continue;
            }
            result.Add(token);
        }
        return result;
    }

    private static readonly HashSet<string> PredicateStart = ["WHERE", "AND", "OR", "NOT", "(", "ON", "WHEN", "HAVING"];
    private static readonly HashSet<string> PredicateEnd = ["AND", "OR", ")", "ORDER", "GROUP", "LIMIT", "OFFSET", "THEN", "HAVING", "UNION", ";"];

    /// <summary>WHERE "isActive" AND NOT t."isArchived" → WHERE "isActive" = 1 AND NOT t."isArchived" = 1.</summary>
    private static List<Token> BooleanPredicates(List<Token> tokens)
    {
        var result = new List<Token>(tokens.Count + 8);
        for (var i = 0; i < tokens.Count; i++)
        {
            result.Add(tokens[i]);
            if (!tokens[i].IsIdentifier || !SqlServerColumns.Booleans.Contains(tokens[i].Name))
                continue;
            // Start of the column reference (alias."column").
            var first = i;
            var dot = PreviousSignificant(tokens, i);
            if (dot >= 0 && tokens[dot] is { Kind: Kind.Punct, Text: "." })
                first = PreviousSignificant(tokens, dot);
            var before = PreviousSignificant(tokens, first);
            if (before < 0 || !PredicateStart.Contains(tokens[before].Upper))
                continue;
            var after = NextSignificant(tokens, i);
            if (after >= 0 && !PredicateEnd.Contains(tokens[after].Upper))
                continue;
            result.Add(Space);
            result.Add(Punct("="));
            result.Add(Space);
            result.Add(new Token(Kind.Number, "1"));
        }
        return result;
    }

    /// <summary>SELECT EXISTS (subquery) → SELECT CASE WHEN EXISTS (subquery) THEN 1 ELSE 0 END.</summary>
    private static List<Token> SelectExists(List<Token> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].Is("EXISTS"))
                continue;
            var before = PreviousSignificant(tokens, i);
            if (before < 0 || !tokens[before].Is("SELECT"))
                continue;
            var open = NextSignificant(tokens, i);
            if (open < 0 || tokens[open].Text != "(")
                continue;
            var close = MatchingParen(tokens, open);
            tokens.InsertRange(close + 1, [Space, Word("THEN"), Space, new Token(Kind.Number, "1"), Space, Word("ELSE"), Space,
                new Token(Kind.Number, "0"), Space, Word("END")]);
            tokens.InsertRange(i, [Word("CASE"), Space, Word("WHEN"), Space]);
            i += 4;
        }
        return tokens;
    }

    /// <summary>Paren depth of every token, and whether each paren group belongs to an OVER (...) window.</summary>
    private static int[] Depths(List<Token> tokens)
    {
        var depths = new int[tokens.Count];
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is { Kind: Kind.Punct, Text: ")" }) depth--;
            depths[i] = depth;
            if (tokens[i] is { Kind: Kind.Punct, Text: "(" }) depth++;
        }
        return depths;
    }

    private static readonly HashSet<string> ClauseEnd = ["LIMIT", "OFFSET", ")", ";", "UNION", "FETCH"];

    /// <summary>ORDER BY x ASC → ORDER BY CASE WHEN x IS NULL THEN 1 ELSE 0 END, x ASC (and the reverse for DESC) on nullable columns.</summary>
    private static List<Token> NullOrdering(List<Token> tokens)
    {
        var depths = Depths(tokens);
        for (var i = tokens.Count - 1; i >= 0; i--)
        {
            if (!tokens[i].Is("ORDER"))
                continue;
            var by = NextSignificant(tokens, i);
            if (by < 0 || !tokens[by].Is("BY"))
                continue;
            var depth = depths[i];
            // Skip window ORDER BY (inside OVER (...)) and statements with SELECT DISTINCT.
            if (IsInsideOver(tokens, depths, i) || HasDistinct(tokens, depths, i))
                continue;
            var end = by + 1;
            while (end < tokens.Count && !(depths[end] == depth && ClauseEnd.Contains(tokens[end].Upper)) && depths[end] >= depth)
                end++;
            // Split the items at top-level commas.
            var items = new List<(int Start, int End)>();
            var itemStart = by + 1;
            for (var j = by + 1; j < end; j++)
                if (depths[j] == depth && tokens[j] is { Kind: Kind.Punct, Text: "," })
                {
                    items.Add((itemStart, j));
                    itemStart = j + 1;
                }
            items.Add((itemStart, end));
            var rewritten = new List<Token>();
            var changed = false;
            foreach (var (start, stop) in items)
            {
                var significant = Enumerable.Range(start, stop - start).Where(k => tokens[k].Kind != Kind.Space).ToList();
                var direction = "ASC";
                if (significant.Count > 0 && (tokens[significant[^1]].Is("ASC") || tokens[significant[^1]].Is("DESC")))
                {
                    direction = tokens[significant[^1]].Upper;
                    significant.RemoveAt(significant.Count - 1);
                }
                var isColumn = significant.Count == 1 && tokens[significant[0]].IsIdentifier ||
                               significant.Count == 3 && tokens[significant[0]].IsIdentifier &&
                               tokens[significant[1]].Text == "." && tokens[significant[2]].IsIdentifier;
                if (rewritten.Count > 0)
                    rewritten.Add(Punct(","));
                rewritten.Add(Space);
                var expression = significant.Select(k => tokens[k]).ToList();
                if (isColumn && SqlServerColumns.Nullable.Contains(expression[^1].Name))
                {
                    changed = true;
                    rewritten.AddRange([Word("CASE"), Space, Word("WHEN"), Space]);
                    rewritten.AddRange(expression);
                    rewritten.AddRange([Space, Word("IS"), Space, Word("NULL"), Space, Word("THEN"), Space,
                        new Token(Kind.Number, direction == "ASC" ? "1" : "0"), Space, Word("ELSE"), Space,
                        new Token(Kind.Number, direction == "ASC" ? "0" : "1"), Space, Word("END"), Punct(","), Space]);
                }
                rewritten.AddRange(expression);
                rewritten.Add(Space);
                rewritten.Add(Word(direction));
            }
            if (!changed)
                continue;
            rewritten.Add(Space);
            tokens.RemoveRange(by + 1, end - by - 1);
            tokens.InsertRange(by + 1, rewritten);
            depths = Depths(tokens);
        }
        return tokens;
    }

    private static bool IsInsideOver(List<Token> tokens, int[] depths, int index)
    {
        var depth = depths[index];
        if (depth == 0)
            return false;
        for (var i = index - 1; i >= 0; i--)
            if (depths[i] == depth - 1 && tokens[i] is { Kind: Kind.Punct, Text: "(" })
                return PreviousSignificant(tokens, i) is var p and >= 0 && tokens[p].Is("OVER");
        return false;
    }

    private static int SelectFor(List<Token> tokens, int[] depths, int index)
    {
        var depth = depths[index];
        for (var i = index - 1; i >= 0; i--)
        {
            if (depths[i] < depth)
                return -1;
            if (depths[i] == depth && tokens[i].Is("SELECT"))
                return i;
        }
        return -1;
    }

    private static bool HasDistinct(List<Token> tokens, int[] depths, int index)
    {
        var select = SelectFor(tokens, depths, index);
        return select >= 0 && NextSignificant(tokens, select) is var n and >= 0 && tokens[n].Is("DISTINCT");
    }

    /// <summary>LIMIT n → TOP (n); OFFSET s LIMIT n / LIMIT n OFFSET s → OFFSET s ROWS FETCH NEXT n ROWS ONLY.</summary>
    private static List<Token> Paging(List<Token> tokens)
    {
        while (true)
        {
            var depths = Depths(tokens);
            var limit = tokens.FindIndex(t => t.Is("LIMIT"));
            var offset = -1;
            for (var i = 0; i < tokens.Count && offset < 0; i++)
                if (tokens[i].Is("OFFSET") && !IsFetchOffset(tokens, i))
                    offset = i;
            var anchor = limit >= 0 ? limit : offset;
            if (anchor < 0)
                return tokens;
            var depth = depths[anchor];
            int Value(int keyword) => NextSignificant(tokens, keyword);
            // Look for the partner keyword at the same depth in the same statement.
            if (limit >= 0)
            {
                offset = -1;
                for (var i = SelectFor(tokens, depths, limit) + 1; i < tokens.Count && depths[i] >= depth; i++)
                    if (depths[i] == depth && tokens[i].Is("OFFSET")) { offset = i; break; }
            }
            var select = SelectFor(tokens, depths, anchor);
            var limitValue = limit >= 0 ? tokens[Value(limit)] : null;
            var offsetValue = offset >= 0 ? tokens[Value(offset)] : null;
            // Remove the keywords (higher index first).
            foreach (var keyword in new[] { limit, offset }.Where(k => k >= 0).OrderDescending())
                tokens.RemoveRange(keyword, Value(keyword) - keyword + 1);
            var position = Math.Min(limit < 0 ? int.MaxValue : limit, offset < 0 ? int.MaxValue : offset);
            if (offsetValue is null)
            {
                // TOP (n) after SELECT [DISTINCT].
                var insertAt = select + 1;
                if (NextSignificant(tokens, select) is var d and >= 0 && tokens[d].Is("DISTINCT"))
                    insertAt = d + 1;
                tokens.InsertRange(insertAt, [Space, Word("TOP"), Space, Punct("("), limitValue!, Punct(")")]);
                continue;
            }
            var paging = new List<Token> { Space };
            var hasOrder = false;
            depths = Depths(tokens);
            for (var i = select + 1; i < position && i < tokens.Count; i++)
                if (depths[i] == depth && tokens[i].Is("ORDER"))
                    hasOrder = true;
            if (!hasOrder)
                paging.AddRange([Word("ORDER"), Space, Word("BY"), Space, Punct("("), Word("SELECT"), Space, Word("NULL"), Punct(")"), Space]);
            paging.AddRange([Word("OFFSET"), Space, offsetValue, Space, Word("ROWS")]);
            if (limitValue is not null)
                paging.AddRange([Space, Word("FETCH"), Space, Word("NEXT"), Space, limitValue, Space, Word("ROWS"), Space, Word("ONLY")]);
            paging.Add(Space);
            tokens.InsertRange(position, paging);
        }
    }

    /// <summary>An OFFSET already produced by this rewrite (followed by "n ROWS").</summary>
    private static bool IsFetchOffset(List<Token> tokens, int index)
    {
        var value = NextSignificant(tokens, index);
        var rows = value < 0 ? -1 : NextSignificant(tokens, value);
        return rows >= 0 && tokens[rows].Is("ROWS");
    }
}
