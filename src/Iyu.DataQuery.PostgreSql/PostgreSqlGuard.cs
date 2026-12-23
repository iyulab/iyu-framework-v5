using System.Text;

namespace Iyu.DataQuery.PostgreSql;

/// <summary>What <see cref="PostgreSqlGuard"/> lets through.</summary>
public sealed class PostgreSqlGuardOptions
{
    /// <summary>The functions an aggregate question needs and nothing that reads the session, the catalog or the file system.</summary>
    public static IReadOnlySet<string> DefaultFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "count", "sum", "avg", "min", "max", "round", "coalesce", "nullif", "greatest", "least", "abs", "ceil", "floor",
        "date_trunc", "to_char", "extract", "date_part", "lower", "upper", "length", "concat", "substring", "trim", "string_agg", "now", "current_date",
        "row_number", "rank", "dense_rank", "lag", "lead", "first_value", "last_value",
    };

    /// <summary>Every view a statement may name (the registry), by the name the engine folds it to. Which of them one caller may read is given per check.</summary>
    public ISet<string> Views { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The functions a statement may call — an allow-list: a function not in it is refused, and an empty list refuses every call.</summary>
    public ISet<string> Functions { get; } = new HashSet<string>(DefaultFunctions, StringComparer.Ordinal);

    /// <summary>
    /// The prefix every registered view shares, when there is one (<c>"q_"</c>). An unregistered name with this prefix is read as a view the
    /// model made up (<see cref="SqlGuardCodes.UnknownView"/>, worth asking again) rather than a table it reached for. <c>null</c>: every
    /// unregistered name is <see cref="SqlGuardCodes.TableNotAllowed"/>.
    /// </summary>
    public string? ViewPrefix { get; set; }

    /// <summary>Tables of the application's own that happen to carry <see cref="ViewPrefix"/> (a conversation log, a scope table): reaching
    /// for them is <see cref="SqlGuardCodes.TableNotAllowed"/>, not a made-up view.</summary>
    public ISet<string> ReservedNames { get; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// A <see cref="ISqlGuard"/> for PostgreSQL that reads the statement as tokens, without a SQL parser: strings, quoted identifiers and comments
/// are taken out first (<c>''</c> escapes, <c>E''</c> backslashes, dollar quoting, nested block comments, line comments ending at a line feed or
/// a carriage return), then it checks one statement, a <c>SELECT</c> or <c>WITH</c> start, no write, DDL, transaction or session word anywhere,
/// no <c>INTO</c> or locking clause, every relation a registered view or a <c>WITH</c> name in scope, every call on the allow-list and none
/// schema-qualified, no session words and no cast to a catalog-lookup type. Anything it cannot read with certainty is refused.
/// </summary>
/// <remarks>
/// The reading of string literals assumes <c>standard_conforming_strings = on</c>, the PostgreSQL default; an executor must set it for the
/// transaction it runs the statement in.
/// </remarks>
public sealed class PostgreSqlGuard : ISqlGuard
{
    /// <inheritdoc/>
    public string Dialect => "PostgreSQL";

    private enum Kind { Ident, Number, Param, Str, Op, LParen, RParen, Comma, Semi, Dot }

    private sealed record Token(Kind Kind, string Text, bool Quoted = false);

    private sealed class GuardFail(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    // Words that write, define, change the session or the transaction — refused wherever they stand (a data-modifying WITH included).
    private static readonly HashSet<string> WriteWords = new(StringComparer.Ordinal)
    {
        "insert", "update", "delete", "merge", "truncate", "drop", "alter", "create", "grant", "revoke", "copy", "call", "do",
        "execute", "prepare", "deallocate", "set", "reset", "lock", "vacuum", "analyze", "listen", "notify", "unlisten", "comment",
        "refresh", "cluster", "reindex", "discard", "load", "security", "import", "begin", "commit", "rollback", "savepoint", "release",
    };

    // Words followed by a parenthesis that are not calls: grammar and type names that take a length.
    private static readonly HashSet<string> NotFunctions = new(StringComparer.Ordinal)
    {
        "select", "with", "recursive", "as", "from", "join", "lateral", "on", "using",
        "where", "by", "having", "limit", "offset", "union", "intersect", "except", "all", "any", "some", "distinct",
        "in", "exists", "not", "and", "or", "is", "between", "like", "ilike", "values", "over", "filter", "within",
        "case", "when", "then", "else", "array", "row", "cast", "materialized",
        "numeric", "decimal", "varchar", "char", "character", "varying", "bit", "time", "timestamp", "timestamptz", "interval", "float", "double", "precision",
    };

    // Object-identifier types whose input looks a name up in the catalog (array forms _reg* too). A cast to oid looks nothing up.
    private static readonly HashSet<string> CatalogTypes = new(StringComparer.Ordinal)
    {
        "regclass", "regcollation", "regconfig", "regdictionary", "regnamespace", "regoper", "regoperator", "regproc", "regprocedure", "regrole", "regtype",
    };

    // Words that return session or connection facts without parentheses.
    private static readonly HashSet<string> SessionWords = new(StringComparer.Ordinal)
    {
        "current_catalog", "current_role", "current_schema", "current_user", "session_user", "system_user", "user",
    };

    // Words that end a FROM clause.
    private static readonly HashSet<string> FromEnd = new(StringComparer.Ordinal)
    {
        "where", "group", "having", "order", "limit", "offset", "fetch", "union", "intersect", "except", "window", "for", "into", "returning",
    };

    private static readonly HashSet<string> RelationPrefix = new(StringComparer.Ordinal) { "lateral", "only" };

    // Allowed functions that use FROM to separate arguments (extract(year FROM d)) — a FROM inside their parentheses is not a FROM clause.
    private static readonly HashSet<string> FromArgFunctions = new(StringComparer.Ordinal) { "extract", "substring", "trim" };

    private readonly HashSet<string> _views;
    private readonly HashSet<string> _functions;
    private readonly string? _prefix;
    private readonly HashSet<string> _reserved;

    /// <summary>A guard over a fixed registry and allow-list; the options are copied, so a later change to them does not reach it.</summary>
    public PostgreSqlGuard(PostgreSqlGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _views = new HashSet<string>(options.Views, StringComparer.Ordinal);
        _functions = new HashSet<string>(options.Functions, StringComparer.Ordinal);
        _prefix = string.IsNullOrEmpty(options.ViewPrefix) ? null : options.ViewPrefix;
        _reserved = new HashSet<string>(options.ReservedNames, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public SqlGuardResult Check(string sql, IReadOnlyCollection<string> allowedViews)
    {
        ArgumentNullException.ThrowIfNull(allowedViews);
        if (allowedViews.FirstOrDefault(v => !_views.Contains(v)) is { } unregistered)
            throw new ArgumentException($"The view '{unregistered}' is allowed for the caller but not registered with the guard.", nameof(allowedViews));
        var views = new List<string>();
        var functions = new List<string>();
        try
        {
            var tokens = Lex(sql ?? "");
            if (tokens.Count > 0 && tokens[^1].Kind == Kind.Semi) tokens.RemoveAt(tokens.Count - 1);
            if (tokens.Count == 0) throw new GuardFail(SqlGuardCodes.ParseError, "The statement is empty.");
            if (tokens.Any(t => t.Kind == Kind.Semi)) throw new GuardFail(SqlGuardCodes.MultiStatement, "Only one statement can run.");
            CheckParens(tokens);

            var first = tokens[0];
            if (!(first.Kind == Kind.Ident && !first.Quoted && first.Text is "select" or "with"))
                throw new GuardFail(SqlGuardCodes.NotSelect, $"Only a query (SELECT) can run, not {first.Text.ToUpperInvariant()}.");
            for (var i = 0; i + 1 < tokens.Count; i++)
                if (IsWord(tokens[i], "for") && tokens[i + 1] is { Kind: Kind.Ident, Quoted: false, Text: "update" or "share" or "no" or "key" })
                    throw new GuardFail(SqlGuardCodes.ForbiddenClause, "A locking clause cannot be used.");
            foreach (var t in tokens.Where(t => t.Kind == Kind.Ident && !t.Quoted))
            {
                if (t.Text == "into") throw new GuardFail(SqlGuardCodes.ForbiddenClause, "SELECT INTO cannot be used.");
                if (WriteWords.Contains(t.Text)) throw new GuardFail(SqlGuardCodes.NotSelect, $"Only a query (SELECT) can run, not {t.Text.ToUpperInvariant()}.");
                if (t.Text == "table") throw new GuardFail(SqlGuardCodes.TableNotAllowed, "A TABLE statement cannot be used; only the registered views can be read.");
            }
            // Session words take no parentheses, so the call check would not see them.
            foreach (var t in tokens.Where(t => t.Kind == Kind.Ident && !t.Quoted))
                if (SessionWords.Contains(t.Text)) throw new GuardFail(SqlGuardCodes.FunctionNotAllowed, $"This function cannot be used: {t.Text}.");
            // A reg* cast looks a name up without a call — refused however it is quoted or qualified.
            foreach (var t in tokens.Where(t => t.Kind == Kind.Ident))
                if (CatalogTypes.Contains(t.Text.ToLowerInvariant().TrimStart('_'))) throw new GuardFail(SqlGuardCodes.TypeNotAllowed, $"A cast that looks names up in the catalog cannot be used: {t.Text}.");

            var ctes = CteNames(tokens);
            foreach (var (name, at) in Relations(tokens))
            {
                if (ctes.Visible(at).Contains(name)) continue;
                if (name.Contains('.')) throw new GuardFail(SqlGuardCodes.TableNotAllowed, $"A schema-qualified name cannot be read: {name}.");
                if (!_views.Contains(name))
                {
                    if (_prefix is not null && name.StartsWith(_prefix, StringComparison.Ordinal) && !_reserved.Contains(name))
                        throw new GuardFail(SqlGuardCodes.UnknownView, $"There is no view {name}; use only the views in the schema given.");
                    throw new GuardFail(SqlGuardCodes.TableNotAllowed, $"{name} cannot be read; only the registered views can.");
                }
                if (!allowedViews.Contains(name))
                {
                    views.Clear();
                    views.Add(name);
                    throw new GuardFail(SqlGuardCodes.ViewNotAllowed, $"{name} is outside what the caller may read.");
                }
                if (!views.Contains(name)) views.Add(name);
            }

            foreach (var (name, qualified) in Calls(tokens))
            {
                if (!functions.Contains(name)) functions.Add(name);
                if (qualified) throw new GuardFail(SqlGuardCodes.FunctionNotAllowed, $"A schema-qualified function cannot be used: {name}.");
            }
            var bad = functions.Where(f => !_functions.Contains(f)).ToList();
            if (bad.Count > 0) throw new GuardFail(SqlGuardCodes.FunctionNotAllowed, $"This function cannot be used: {string.Join(", ", bad)}.");
            return new SqlGuardResult(true, null, null, views, functions);
        }
        catch (GuardFail f)
        {
            return new SqlGuardResult(false, f.Code, f.Message, f.Code == SqlGuardCodes.ViewNotAllowed ? views : [], functions);
        }
    }

    private static bool IsWord(Token t, string word) => t.Kind == Kind.Ident && !t.Quoted && t.Text == word;

    private static void CheckParens(List<Token> tokens)
    {
        var depth = 0;
        foreach (var t in tokens)
        {
            if (t.Kind == Kind.LParen) depth++;
            else if (t.Kind == Kind.RParen && --depth < 0) throw new GuardFail(SqlGuardCodes.ParseError, "The parentheses do not pair.");
        }
        if (depth != 0) throw new GuardFail(SqlGuardCodes.ParseError, "The parentheses do not pair.");
    }

    // One WITH name and the token range of its body's parentheses, [Open, Close).
    private sealed record Cte(string Name, int Open, int Close);

    // Where a WITH name is visible (PostgreSQL's rule): the main query sees every name; the i-th body sees only the names defined before it —
    // all of them when the clause is RECURSIVE. So in «WITH a AS (SELECT * FROM pg_user), pg_user AS (…)» the pg_user in a's body is the catalog.
    private sealed class CteScope(List<Cte> ctes, bool recursive)
    {
        public static readonly CteScope Empty = new([], false);

        public IEnumerable<string> Visible(int at)
        {
            var inside = ctes.FindIndex(c => at > c.Open && at < c.Close);
            return inside < 0 || recursive ? ctes.Select(c => c.Name) : ctes.Take(inside).Select(c => c.Name);
        }
    }

    // Only the leading WITH [RECURSIVE] clause defines names: name [(columns)] AS [NOT] [MATERIALIZED] ( … ), joined by commas, then SELECT.
    // «name AS (» elsewhere (WINDOW, a WITH inside a subquery) defines nothing here, so a name used from it is checked as a relation — conservative.
    // A WITH name that hides a registered view, or holds a dot, is refused.
    private CteScope CteNames(List<Token> tokens)
    {
        if (!IsWord(tokens[0], "with")) return CteScope.Empty;
        var ctes = new List<Cte>();
        var i = 1;
        var recursive = i < tokens.Count && IsWord(tokens[i], "recursive");
        if (recursive) i++;
        while (true)
        {
            if (i >= tokens.Count || tokens[i].Kind != Kind.Ident) throw new GuardFail(SqlGuardCodes.ParseError, "The WITH clause cannot be read.");
            var name = tokens[i].Text;
            if (_views.Contains(name) || name.Contains('.')) throw new GuardFail(SqlGuardCodes.TableNotAllowed, $"A registered view's name cannot be a WITH name: {name}.");
            i++;
            if (i < tokens.Count && tokens[i].Kind == Kind.LParen) i = SkipGroup(tokens, i);
            if (i >= tokens.Count || !IsWord(tokens[i], "as")) throw new GuardFail(SqlGuardCodes.ParseError, "The WITH clause cannot be read.");
            i++;
            if (i < tokens.Count && IsWord(tokens[i], "not")) i++;
            if (i < tokens.Count && IsWord(tokens[i], "materialized")) i++;
            if (i >= tokens.Count || tokens[i].Kind != Kind.LParen) throw new GuardFail(SqlGuardCodes.ParseError, "The WITH clause cannot be read.");
            var open = i;
            i = SkipGroup(tokens, i);
            ctes.Add(new Cte(name, open, i - 1));
            if (i < tokens.Count && tokens[i].Kind == Kind.Comma) { i++; continue; }
            if (i < tokens.Count && IsWord(tokens[i], "select")) return new CteScope(ctes, recursive);
            throw new GuardFail(SqlGuardCodes.ParseError, "A WITH clause must be followed by SELECT.");
        }
    }

    // From an opening parenthesis to the position after its pair (pairing is already checked).
    private static int SkipGroup(List<Token> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == Kind.LParen) depth++;
            else if (tokens[i].Kind == Kind.RParen && --depth == 0) return i + 1;
        }
        return tokens.Count;
    }

    // The relation names of every FROM clause («schema.name» when qualified), each with its token position (for WITH-name scope).
    private static List<(string Name, int At)> Relations(List<Token> tokens)
    {
        var found = new List<(string, int)>();
        var fromArgs = new Stack<bool>();   // per parenthesis depth: is it the argument list of a function that uses FROM between arguments
        fromArgs.Push(false);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == Kind.LParen)
            {
                fromArgs.Push(i > 0 && tokens[i - 1].Kind == Kind.Ident && !tokens[i - 1].Quoted && FromArgFunctions.Contains(tokens[i - 1].Text));
                continue;
            }
            if (t.Kind == Kind.RParen) { fromArgs.Pop(); continue; }
            if (!IsWord(t, "from") || fromArgs.Peek()) continue;
            FromClause(tokens, i + 1, found);   // a subquery inside the clause is reached by this loop on its own
        }
        return found;
    }

    // The relation positions of one FROM clause: after FROM, after JOIN, after a comma at the clause's depth. A parenthesis there that starts
    // with SELECT, WITH or VALUES is a subquery and is skipped; any other is a parenthesised join, read as relation positions too.
    // Anything else in a relation position is refused.
    private static void FromClause(List<Token> tokens, int start, List<(string, int)> found)
    {
        var parens = new Stack<bool>();   // per parenthesis: true = transparent (a parenthesised join)
        var skipping = 0;
        var expectRelation = true;
        for (var i = start; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == Kind.LParen)
            {
                if (skipping > 0) { skipping++; continue; }
                var next = i + 1 < tokens.Count ? tokens[i + 1] : null;
                var subquery = next is { Kind: Kind.Ident, Quoted: false, Text: "select" or "with" or "values" };
                if (expectRelation && !subquery) { parens.Push(true); continue; }
                skipping = 1;
                expectRelation = false;
                continue;
            }
            if (t.Kind == Kind.RParen)
            {
                if (skipping > 0) { skipping--; continue; }
                if (parens.Count == 0) return;
                parens.Pop();
                expectRelation = false;
                continue;
            }
            if (skipping > 0) continue;
            if (t.Kind == Kind.Ident && !t.Quoted && FromEnd.Contains(t.Text))
            {
                if (parens.Count == 0) return;
                throw new GuardFail(SqlGuardCodes.ParseError, "The FROM clause cannot be read.");
            }
            if (t.Kind == Kind.Comma || IsWord(t, "join")) { expectRelation = true; continue; }
            if (!expectRelation) continue;
            if (t.Kind == Kind.Ident && !t.Quoted && RelationPrefix.Contains(t.Text)) continue;
            if (t.Kind != Kind.Ident) throw new GuardFail(SqlGuardCodes.ParseError, "The FROM clause cannot be read.");
            var name = t.Text;
            var at = i;
            while (i + 2 < tokens.Count && tokens[i + 1].Kind == Kind.Dot && tokens[i + 2].Kind == Kind.Ident)
            {
                name += "." + tokens[i + 2].Text;
                i += 2;
            }
            // A function in a relation position (FROM generate_series(…)) is left to the call check.
            if (i + 1 < tokens.Count && tokens[i + 1].Kind == Kind.LParen) { expectRelation = false; skipping = 0; continue; }
            found.Add((name, at));
            expectRelation = false;
        }
    }

    // An identifier (qualified or not) directly followed by «(» is a call — space and comments between them are already gone.
    private static List<(string Name, bool Qualified)> Calls(List<Token> tokens)
    {
        var calls = new List<(string, bool)>();
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind != Kind.Ident || tokens[i + 1].Kind != Kind.LParen) continue;
            var qualified = i >= 2 && tokens[i - 1].Kind == Kind.Dot && tokens[i - 2].Kind == Kind.Ident;
            if (!t.Quoted && !qualified && NotFunctions.Contains(t.Text)) continue;
            calls.Add((t.Text, qualified));
        }
        return calls;
    }

    private static bool IdentStart(char c) => char.IsLetter(c) || c == '_' || c > 127;

    private static bool IdentPart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c > 127;

    // Tokens with strings, comments and quoted identifiers handled. Identifiers fold the way PostgreSQL folds them — unquoted ones lower-case
    // ASCII only, quoted ones stay as written — so a WITH name cannot hide a catalog relation that PostgreSQL would not hide.
    private static List<Token> Lex(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && At(s, i + 1) == '-')
            {
                while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                continue;
            }
            if (c == '/' && At(s, i + 1) == '*')
            {
                var depth = 1;
                i += 2;
                while (i < s.Length && depth > 0)
                {
                    if (s[i] == '/' && At(s, i + 1) == '*') { depth++; i += 2; }
                    else if (s[i] == '*' && At(s, i + 1) == '/') { depth--; i += 2; }
                    else i++;
                }
                if (depth > 0) throw new GuardFail(SqlGuardCodes.ParseError, "A comment is not closed.");
                continue;
            }
            if ((c is 'u' or 'U') && At(s, i + 1) == '&' && At(s, i + 2) is '\'' or '"')
                throw new GuardFail(SqlGuardCodes.ParseError, "Unicode escapes (U&) cannot be used.");
            if ((c is 'e' or 'E') && At(s, i + 1) == '\'' && (i == 0 || !IdentPart(s[i - 1])))
            {
                i = SkipString(s, i + 1, backslash: true);
                tokens.Add(new Token(Kind.Str, "''"));
                continue;
            }
            if (c == '\'')
            {
                i = SkipString(s, i, backslash: false);
                tokens.Add(new Token(Kind.Str, "''"));
                continue;
            }
            if (c == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (true)
                {
                    if (i >= s.Length) throw new GuardFail(SqlGuardCodes.ParseError, "A quoted identifier is not closed.");
                    if (s[i] == '"')
                    {
                        if (At(s, i + 1) == '"') { sb.Append('"'); i += 2; continue; }
                        i++;
                        break;
                    }
                    sb.Append(s[i++]);
                }
                if (sb.Length == 0) throw new GuardFail(SqlGuardCodes.ParseError, "An empty quoted identifier cannot be used.");
                tokens.Add(new Token(Kind.Ident, sb.ToString(), Quoted: true));
                continue;
            }
            if (c == '$')
            {
                if (char.IsDigit(At(s, i + 1)))
                {
                    var j = i + 1;
                    while (j < s.Length && char.IsDigit(s[j])) j++;
                    tokens.Add(new Token(Kind.Param, s[i..j]));
                    i = j;
                    continue;
                }
                // Dollar quoting: $$…$$ or $tag$…$tag$
                var k = i + 1;
                while (k < s.Length && IdentPart(s[k]) && s[k] != '$') k++;
                if (At(s, k) != '$') throw new GuardFail(SqlGuardCodes.ParseError, "A $ cannot be read.");
                var tag = s[i..(k + 1)];
                var end = s.IndexOf(tag, k + 1, StringComparison.Ordinal);
                if (end < 0) throw new GuardFail(SqlGuardCodes.ParseError, "A string is not closed.");
                tokens.Add(new Token(Kind.Str, "''"));
                i = end + tag.Length;
                continue;
            }
            if (IdentStart(c))
            {
                var j = i;
                while (j < s.Length && IdentPart(s[j])) j++;
                tokens.Add(new Token(Kind.Ident, FoldAscii(s[i..j])));
                i = j;
                continue;
            }
            if (char.IsDigit(c) || (c == '.' && char.IsDigit(At(s, i + 1))))
            {
                var j = i;
                while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '.' || s[j] == '_')) j++;
                tokens.Add(new Token(Kind.Number, s[i..j]));
                i = j;
                continue;
            }
            switch (c)
            {
                case '(': tokens.Add(new Token(Kind.LParen, "(")); break;
                case ')': tokens.Add(new Token(Kind.RParen, ")")); break;
                case ',': tokens.Add(new Token(Kind.Comma, ",")); break;
                case ';': tokens.Add(new Token(Kind.Semi, ";")); break;
                case '.': tokens.Add(new Token(Kind.Dot, ".")); break;
                case '\\': throw new GuardFail(SqlGuardCodes.ParseError, "A backslash outside a string cannot be read.");
                default: tokens.Add(new Token(Kind.Op, c.ToString())); break;
            }
            i++;
        }
        return tokens;
    }

    private static char At(string s, int i) => i < s.Length ? s[i] : '\0';

    // PostgreSQL folds an unquoted identifier by lower-casing ASCII A–Z only (ToLowerInvariant would fold the Kelvin sign to k).
    private static string FoldAscii(string s) => string.Create(s.Length, s, static (span, src) =>
    {
        for (var k = 0; k < src.Length; k++) span[k] = src[k] is >= 'A' and <= 'Z' ? (char)(src[k] + 32) : src[k];
    });

    // Skips a single-quoted string ('' is one quote; with backslash, the character after \ is part of the string). Returns the position after the closing quote.
    private static int SkipString(string s, int quote, bool backslash)
    {
        var i = quote + 1;
        while (i < s.Length)
        {
            if (backslash && s[i] == '\\') { i += 2; continue; }
            if (s[i] == '\'')
            {
                if (At(s, i + 1) == '\'') { i += 2; continue; }
                return i + 1;
            }
            i++;
        }
        throw new GuardFail(SqlGuardCodes.ParseError, "A string is not closed.");
    }
}
