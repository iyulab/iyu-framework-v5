using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Iyu.DataQuery.SqlServer;

/// <summary>What <see cref="SqlServerGuard"/> lets through. Names are compared without regard to case, as SQL Server's default collations
/// compare them.</summary>
public sealed class SqlServerGuardOptions
{
    /// <summary>The functions an aggregate question needs and nothing that reads the session, the catalog or the file system.</summary>
    public static IReadOnlySet<string> DefaultFunctions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "count", "count_big", "sum", "avg", "min", "max", "round", "coalesce", "nullif", "isnull", "iif", "greatest", "least", "abs", "ceiling", "floor",
        "year", "month", "day", "datepart", "datename", "dateadd", "datediff", "datetrunc", "datefromparts", "eomonth", "format",
        "lower", "upper", "len", "concat", "substring", "left", "right", "trim", "ltrim", "rtrim", "string_agg",
        "getdate", "sysdatetime", "current_timestamp",
        "row_number", "rank", "dense_rank", "lag", "lead", "first_value", "last_value",
    };

    /// <summary>Every view a statement may name (the registry), by its name without a schema. Which of them one caller may read is given per check.</summary>
    public ISet<string> Views { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The functions a statement may call — an allow-list: a function not in it is refused, and an empty list refuses every call.
    /// <c>CAST</c> and <c>CONVERT</c> are always allowed.</summary>
    public ISet<string> Functions { get; } = new HashSet<string>(DefaultFunctions, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The prefix every registered view shares, when there is one (<c>"q_"</c>). An unregistered name with this prefix is read as a view the
    /// model made up (<see cref="SqlGuardCodes.UnknownView"/>, worth asking again) rather than a table it reached for. <c>null</c>: every
    /// unregistered name is <see cref="SqlGuardCodes.TableNotAllowed"/>.
    /// </summary>
    public string? ViewPrefix { get; set; }

    /// <summary>Tables of the application's own that happen to carry <see cref="ViewPrefix"/>: reaching for them is
    /// <see cref="SqlGuardCodes.TableNotAllowed"/>, not a made-up view.</summary>
    public ISet<string> ReservedNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A <see cref="ISqlGuard"/> for SQL Server that reads the statement with Microsoft's T-SQL parser and lets through only what it knows: one
/// <c>SELECT</c> made of the kinds of clause and expression an aggregate question needs, every relation a registered view or a <c>WITH</c>
/// name declared before it, every call on the allow-list. A construct that is not on its list — a hint, <c>INTO</c>, <c>FOR JSON</c>, a
/// variable, a rowset function — is refused because it is not there, not because someone thought of it.
/// </summary>
/// <remarks>
/// T-SQL needs no separator between statements (<c>SELECT 1 a SELECT 2 b</c> runs both), so a statement's end is the grammar's to find.
/// The parser reads <c>"…"</c> as a name, as a connection from .NET does (<c>QUOTED_IDENTIFIER ON</c>).
/// </remarks>
public sealed class SqlServerGuard : ISqlGuard
{
    // The parser and the walk over its tree call themselves once per level of nesting, and a stack that runs out ends the process: the size
    // of a statement is bounded first, and the reading runs on a stack made for that size.
    private const int MaxTokens = 5000;
    private const int MaxNesting = 200;
    private const int StackSize = 64 * 1024 * 1024;

    private sealed class GuardFail(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private static readonly HashSet<Type> Known =
    [
        // The statement and its clauses.
        typeof(TSqlScript), typeof(TSqlBatch), typeof(SelectStatement), typeof(WithCtesAndXmlNamespaces), typeof(CommonTableExpression),
        typeof(QuerySpecification), typeof(QueryParenthesisExpression), typeof(BinaryQueryExpression), typeof(SelectScalarExpression),
        typeof(SelectStarExpression), typeof(TopRowFilter), typeof(FromClause), typeof(WhereClause), typeof(HavingClause),
        typeof(GroupByClause), typeof(ExpressionGroupingSpecification), typeof(CompositeGroupingSpecification), typeof(RollupGroupingSpecification),
        typeof(CubeGroupingSpecification), typeof(GroupingSetsGroupingSpecification), typeof(GrandTotalGroupingSpecification),
        typeof(OrderByClause), typeof(ExpressionWithSortOrder), typeof(OffsetClause), typeof(OverClause), typeof(WindowClause), typeof(WindowDefinition),
        typeof(WindowFrameClause), typeof(WindowDelimiter), typeof(WithinGroupClause),
        // Relations.
        typeof(NamedTableReference), typeof(SchemaObjectName), typeof(QueryDerivedTable), typeof(InlineDerivedTable), typeof(RowValue),
        typeof(QualifiedJoin), typeof(UnqualifiedJoin), typeof(JoinParenthesisTableReference),
        // Conditions.
        typeof(BooleanComparisonExpression), typeof(BooleanBinaryExpression), typeof(BooleanNotExpression), typeof(BooleanParenthesisExpression),
        typeof(BooleanIsNullExpression), typeof(BooleanTernaryExpression), typeof(InPredicate), typeof(LikePredicate), typeof(ExistsPredicate),
        typeof(SubqueryComparisonPredicate), typeof(DistinctPredicate),
        // Values.
        typeof(Identifier), typeof(MultiPartIdentifier), typeof(IdentifierOrValueExpression), typeof(ColumnReferenceExpression), typeof(IntegerLiteral),
        typeof(NumericLiteral), typeof(RealLiteral), typeof(MoneyLiteral), typeof(StringLiteral), typeof(NullLiteral), typeof(IdentifierLiteral), typeof(BinaryExpression),
        typeof(UnaryExpression), typeof(ParenthesisExpression), typeof(ScalarSubquery), typeof(SearchedCaseExpression), typeof(SearchedWhenClause),
        typeof(SimpleCaseExpression), typeof(SimpleWhenClause), typeof(AtTimeZoneCall), typeof(VariableReference),
        // Calls, and the types a cast may name.
        typeof(FunctionCall), typeof(ParameterlessCall), typeof(CoalesceExpression), typeof(NullIfExpression), typeof(IIfCall), typeof(LeftFunctionCall),
        typeof(RightFunctionCall), typeof(CastCall), typeof(TryCastCall), typeof(ConvertCall), typeof(TryConvertCall), typeof(SqlDataTypeReference),
    ];

    private readonly Dictionary<string, string> _views;
    private readonly HashSet<string> _functions;
    private readonly string? _prefix;
    private readonly HashSet<string> _reserved;

    /// <summary>A guard over a fixed registry and allow-list; the options are copied, so a later change to them does not reach it.</summary>
    public SqlServerGuard(SqlServerGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _views = options.Views.ToDictionary(v => v, StringComparer.OrdinalIgnoreCase);
        _functions = new HashSet<string>(options.Functions, StringComparer.OrdinalIgnoreCase);
        _prefix = string.IsNullOrEmpty(options.ViewPrefix) ? null : options.ViewPrefix;
        _reserved = new HashSet<string>(options.ReservedNames, StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public string Dialect => "SQL Server (T-SQL)";

    /// <inheritdoc/>
    public string? DialectNotes =>
        "In T-SQL, AVG and / of whole numbers drop the fraction: write AVG(1.0 * x) and 1.0 * a / b.";

    /// <inheritdoc />
    public SqlGuardResult Check(string sql, IReadOnlyCollection<string> allowedViews)
    {
        ArgumentNullException.ThrowIfNull(allowedViews);
        if (allowedViews.FirstOrDefault(v => !_views.ContainsKey(v)) is { } unregistered)
            throw new ArgumentException($"The view '{unregistered}' is allowed for the caller but not registered with the guard.", nameof(allowedViews));
        SqlGuardResult? result = null;
        Exception? failure = null;
        var reading = new Thread(() =>
        {
            try
            {
                result = Read(sql ?? "", new HashSet<string>(allowedViews, StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, StackSize) { IsBackground = true };
        reading.Start();
        reading.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return result!;
    }

    private SqlGuardResult Read(string sql, HashSet<string> allowed)
    {
        var walk = new Walk(this, allowed);
        try
        {
            var script = Parse(sql);
            var statements = script.Batches.SelectMany(b => b.Statements).ToList();
            if (statements.Count == 0) throw new GuardFail(SqlGuardCodes.ParseError, "The statement is empty.");
            if (statements.Count > 1) throw new GuardFail(SqlGuardCodes.MultiStatement, "Only one statement can run.");
            if (statements[0] is not SelectStatement) throw new GuardFail(SqlGuardCodes.NotSelect, "Only a query (SELECT) can run.");
            script.Accept(walk);
            return new SqlGuardResult(true, null, null, walk.Views, walk.Functions);
        }
        catch (GuardFail e)
        {
            return new SqlGuardResult(false, e.Code, e.Message, e.Code == SqlGuardCodes.ViewNotAllowed ? walk.Views[^1..] : walk.Views, walk.Functions);
        }
    }

    private static TSqlScript Parse(string sql)
    {
        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        var tokens = parser.GetTokenStream(new StringReader(sql), out var errors);
        if (errors.Count > 0) throw Unreadable(errors);
        int count = 0, depth = 0;
        foreach (var token in tokens)
        {
            if (token.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) continue;
            count++;
            if (token.TokenType == TSqlTokenType.LeftParenthesis) depth++;
            else if (token.TokenType == TSqlTokenType.RightParenthesis) depth--;
            if (count > MaxTokens || depth > MaxNesting) throw new GuardFail(SqlGuardCodes.ParseError, "The statement is too long or too deeply nested.");
        }
        var fragment = parser.Parse(tokens, out errors);
        if (errors.Count > 0 || fragment is not TSqlScript script) throw Unreadable(errors);
        return script;
    }

    private static GuardFail Unreadable(IList<ParseError> errors) =>
        new(SqlGuardCodes.ParseError, errors.Count > 0 ? errors[0].Message : "The statement cannot be read.");

    private sealed class Walk(SqlServerGuard guard, HashSet<string> allowed) : TSqlFragmentVisitor
    {
        // The WITH names declared so far. A name refers to a WITH query only after it is declared (or within itself): before that the same
        // name is the table or view of the database.
        private readonly HashSet<string> _with = new(StringComparer.Ordinal);

        private bool _withRead;

        public List<string> Views { get; } = [];

        public List<string> Functions { get; } = [];

        // Called for every node of the tree, whatever its type.
        public override void Visit(TSqlFragment node)
        {
            if (Known.Contains(node.GetType())) return;
            throw node switch
            {
                TableHint or OptimizerHint => new GuardFail(SqlGuardCodes.ForbiddenClause, "A hint cannot be used."),
                UserDataTypeReference or XmlDataTypeReference => new GuardFail(SqlGuardCodes.TypeNotAllowed, "Only the built-in number, text, date and bit types can be cast to."),
                SchemaObjectFunctionTableReference or OpenJsonTableReference or GlobalFunctionTableReference or BuiltInFunctionTableReference
                    => new GuardFail(SqlGuardCodes.FunctionNotAllowed, "A function cannot be read as a table."),
                PivotedTableReference or UnpivotedTableReference => new GuardFail(SqlGuardCodes.ForbiddenClause, "PIVOT cannot be used; write a CASE expression per column."),
                TableReference => new GuardFail(SqlGuardCodes.TableNotAllowed, "Only the registered views can be read."),
                GlobalVariableExpression v => new GuardFail(SqlGuardCodes.FunctionNotAllowed, $"{v.Name} cannot be used."),
                PrimaryExpression => new GuardFail(SqlGuardCodes.FunctionNotAllowed, "This kind of call or value cannot be used."),
                _ => new GuardFail(SqlGuardCodes.ForbiddenClause, $"A clause of this kind cannot be used ({node.GetType().Name})."),
            };
        }

        public override void ExplicitVisit(SelectStatement node)
        {
            if (node.Into is not null) throw new GuardFail(SqlGuardCodes.ForbiddenClause, "SELECT INTO cannot be used.");
            // The tree gives the query before its WITH; its names have to be known first.
            node.WithCtesAndXmlNamespaces?.Accept(this);
            _withRead = true;
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(WithCtesAndXmlNamespaces node)
        {
            if (_withRead) return;
            if (node.XmlNamespaces is not null || node.ChangeTrackingContext is not null)
                throw new GuardFail(SqlGuardCodes.ForbiddenClause, "WITH can only name queries.");
            foreach (var query in node.CommonTableExpressions)
            {
                _with.Add(query.ExpressionName.Value);
                query.Accept(this);
            }
        }

        public override void ExplicitVisit(NamedTableReference node)
        {
            if (node.TableHints.Count > 0) throw new GuardFail(SqlGuardCodes.ForbiddenClause, "A table hint cannot be used.");
            if (node.TableSampleClause is not null || node.TemporalClause is not null)
                throw new GuardFail(SqlGuardCodes.ForbiddenClause, "TABLESAMPLE and FOR SYSTEM_TIME cannot be used.");
            var name = node.SchemaObject.BaseIdentifier.Value;
            if (node.SchemaObject.Identifiers.Count != 1)
                throw new GuardFail(SqlGuardCodes.TableNotAllowed, "A name with a schema cannot be used; name a registered view alone.");
            if (_with.Contains(name)) return;
            if (_with.FirstOrDefault(w => string.Equals(w, name, StringComparison.OrdinalIgnoreCase)) is { } declared)
                throw new GuardFail(SqlGuardCodes.ParseError, $"Write the WITH name as it is declared: {declared}.");
            if (guard._views.TryGetValue(name, out var view))
            {
                if (!Views.Contains(view)) Views.Add(view);
                if (allowed.Contains(view)) return;
                Views.Remove(view);
                Views.Add(view);
                throw new GuardFail(SqlGuardCodes.ViewNotAllowed, $"The view {view} is not among the ones this question may use.");
            }
            if (guard._prefix is { } prefix && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !guard._reserved.Contains(name))
                throw new GuardFail(SqlGuardCodes.UnknownView, $"There is no view named {name}.");
            throw new GuardFail(SqlGuardCodes.TableNotAllowed, $"{name} is not a registered view.");
        }

        public override void ExplicitVisit(QualifiedJoin node)
        {
            if (node.JoinHint != JoinHint.None) throw new GuardFail(SqlGuardCodes.ForbiddenClause, "A join hint cannot be used.");
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(ColumnReferenceExpression node)
        {
            if (node.ColumnType is not (ColumnType.Regular or ColumnType.Wildcard))
                throw new GuardFail(SqlGuardCodes.ForbiddenClause, "Only a column's name can be used.");
            base.ExplicitVisit(node);
        }

        // The application's own statements carry parameters, which the executor names @p1, @p2 …
        public override void ExplicitVisit(VariableReference node)
        {
            if (node.Name.Length < 3 || !node.Name.StartsWith("@p", StringComparison.OrdinalIgnoreCase) || !node.Name.AsSpan(2).ContainsOnlyDigits())
                throw new GuardFail(SqlGuardCodes.ForbiddenClause, "A variable cannot be used.");
        }

        public override void ExplicitVisit(SqlDataTypeReference node)
        {
            if (node.SqlDataTypeOption is SqlDataTypeOption.None or SqlDataTypeOption.Cursor or SqlDataTypeOption.Table or SqlDataTypeOption.Sql_Variant)
                throw new GuardFail(SqlGuardCodes.TypeNotAllowed, "Only the built-in number, text, date and bit types can be cast to.");
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            if (node.CallTarget is not null) throw new GuardFail(SqlGuardCodes.FunctionNotAllowed, "A call with a schema or on a value cannot be used.");
            Call(node.FunctionName.Value);
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(ParameterlessCall node)
        {
            Call(node.ParameterlessCallType switch
            {
                ParameterlessCallType.CurrentTimestamp => "current_timestamp",
                ParameterlessCallType.CurrentUser => "current_user",
                ParameterlessCallType.SessionUser => "session_user",
                ParameterlessCallType.SystemUser => "system_user",
                ParameterlessCallType.User => "user",
                var other => other.ToString(),
            });
        }

        public override void ExplicitVisit(CoalesceExpression node) { Call("coalesce"); base.ExplicitVisit(node); }

        public override void ExplicitVisit(NullIfExpression node) { Call("nullif"); base.ExplicitVisit(node); }

        public override void ExplicitVisit(IIfCall node) { Call("iif"); base.ExplicitVisit(node); }

        public override void ExplicitVisit(LeftFunctionCall node) { Call("left"); base.ExplicitVisit(node); }

        public override void ExplicitVisit(RightFunctionCall node) { Call("right"); base.ExplicitVisit(node); }

        private void Call(string name)
        {
            var lower = name.ToLowerInvariant();
            if (!Functions.Contains(lower)) Functions.Add(lower);
            if (!guard._functions.Contains(name)) throw new GuardFail(SqlGuardCodes.FunctionNotAllowed, $"The function {lower} cannot be used.");
        }
    }
}

internal static class Digits
{
    public static bool ContainsOnlyDigits(this ReadOnlySpan<char> text) => text.Length > 0 && !text.ContainsAnyExceptInRange('0', '9');
}
