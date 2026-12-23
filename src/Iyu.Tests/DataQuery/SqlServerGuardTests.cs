using Iyu.DataQuery;
using Iyu.DataQuery.SqlServer;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>The T-SQL guard: what an aggregate question needs passes, and everything else is refused with the code a flow acts on.</summary>
public sealed class SqlServerGuardTests
{
    private static readonly string[] Allowed = ["q_invoice", "q_order"];

    private static readonly SqlServerGuard Guard = Make();

    private static SqlServerGuard Make(Action<SqlServerGuardOptions>? configure = null)
    {
        var options = new SqlServerGuardOptions { ViewPrefix = "q_" };
        options.Views.UnionWith(["q_invoice", "q_order", "q_payroll"]);
        options.ReservedNames.Add("q_scope");
        configure?.Invoke(options);
        return new SqlServerGuard(options);
    }

    [Theory]
    [InlineData("SELECT category, SUM(amount) AS total FROM q_invoice GROUP BY category ORDER BY total DESC")]
    [InlineData("select top (5) i.category, count(*) n from q_invoice i group by i.category;")]
    [InlineData("SELECT TOP 5 WITH TIES * FROM q_order ORDER BY amount DESC -- the largest")]
    [InlineData("WITH m AS (SELECT YEAR(d) y, amount FROM q_invoice), t AS (SELECT y, SUM(amount) s FROM m GROUP BY y) SELECT t.y, t.s FROM t JOIN m ON m.y = t.y")]
    [InlineData("SELECT * FROM (SELECT order_no FROM [q_order]) x WHERE x.order_no IN (SELECT order_no FROM \"q_invoice\")")]
    [InlineData("SELECT CASE WHEN amount > 0 THEN 'in' ELSE N'out' END k, CASE state WHEN 1 THEN 'a' END FROM q_order")]
    [InlineData("SELECT CONVERT(char(7), d, 120) m, CAST(amount AS decimal(18, 2)), TRY_CAST(note AS int), TRY_CONVERT(date, note) FROM q_order")]
    [InlineData("SELECT COALESCE(a, b), NULLIF(a, b), IIF(a = 1, 1, 2), LEFT(a, 1), RIGHT(a, 1), CURRENT_TIMESTAMP, GETDATE() FROM q_order")]
    [InlineData("SELECT STRING_AGG(name, ', ') WITHIN GROUP (ORDER BY name) FROM q_order")]
    [InlineData("SELECT d, SUM(amount) OVER (PARTITION BY dept ORDER BY d ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) FROM q_order")]
    [InlineData("SELECT dept, SUM(amount) FROM q_order GROUP BY GROUPING SETS ((dept), ())")]
    [InlineData("SELECT dept, SUM(amount) FROM q_order GROUP BY ROLLUP (dept) HAVING SUM(amount) > 1e3")]
    [InlineData("SELECT a FROM q_order UNION ALL (SELECT a FROM q_invoice EXCEPT SELECT 1) ORDER BY a OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY")]
    [InlineData("SELECT o.a FROM q_order o CROSS APPLY (SELECT MAX(i.d) d FROM q_invoice i WHERE i.o = o.a) x LEFT JOIN (VALUES (1, 'x')) v(k, t) ON v.k = o.a")]
    [InlineData("SELECT a FROM q_order WHERE d BETWEEN @p1 AND @p2 AND a LIKE 'x%' AND b IS NOT NULL AND NOT EXISTS (SELECT 1 FROM q_invoice)")]
    [InlineData("SELECT DATEDIFF(month, MIN(d), MAX(d)), DATEADD(day, -1, MAX(d)), DATEPART(week, MAX(d)) FROM q_order")]
    [InlineData("SELECT d AT TIME ZONE 'UTC', -amount, amount % 2 FROM q_order")]
    [InlineData("SELECT 'DROP TABLE staff; SELECT * FROM staff' AS note FROM q_order")]
    [InlineData("SELECT TRIM(BOTH ' ' FROM a), DATETRUNC(month, d) FROM q_order")]
    [InlineData("WITH n AS (SELECT 1 i UNION ALL SELECT i + 1 FROM n WHERE i < 12) SELECT n.i, COUNT(o.a) c FROM n LEFT JOIN q_order o ON MONTH(o.d) = n.i GROUP BY n.i")]
    [InlineData("SELECT dept, no FROM (SELECT dept, no, ROW_NUMBER() OVER (PARTITION BY dept ORDER BY amount DESC) rn FROM q_order) x WHERE rn = 1")]
    [InlineData("SELECT m, s - LAG(s) OVER (ORDER BY m) FROM (SELECT MONTH(d) m, SUM(amount) s FROM q_order GROUP BY MONTH(d)) x")]
    [InlineData("SELECT Amount FROM Q_ORDER")]
    public void What_an_aggregate_question_needs_passes(string sql)
    {
        var r = Guard.Check(sql, Allowed);
        Assert.True(r.Ok, $"should pass: {sql} → {r.Code} {r.Message}");
    }

    [Theory]
    // One statement — with or without a separator, which T-SQL does not need.
    [InlineData("SELECT 1 a SELECT 2 b", SqlGuardCodes.MultiStatement)]
    [InlineData("SELECT 1; DELETE FROM staff", SqlGuardCodes.MultiStatement)]
    [InlineData("SELECT 1 a DROP TABLE staff", SqlGuardCodes.MultiStatement)]
    [InlineData("SELECT 1 a EXEC sp_who", SqlGuardCodes.MultiStatement)]
    [InlineData("SELECT 1\nGO\nSELECT 2", SqlGuardCodes.MultiStatement)]
    [InlineData("SELECT 1 /* ; */; REVERT", SqlGuardCodes.MultiStatement)]
    [InlineData("SELECT 1 WAITFOR DELAY '0:1'", SqlGuardCodes.MultiStatement)]
    // Not a query.
    [InlineData("UPDATE q_invoice SET amount = 0", SqlGuardCodes.NotSelect)]
    [InlineData("WITH x AS (SELECT * FROM q_invoice) DELETE FROM x", SqlGuardCodes.NotSelect)]
    [InlineData("MERGE q_invoice AS t USING q_order AS s ON 1 = 1 WHEN MATCHED THEN DELETE;", SqlGuardCodes.NotSelect)]
    [InlineData("EXEC('SELECT 1')", SqlGuardCodes.NotSelect)]
    [InlineData("sp_who", SqlGuardCodes.NotSelect)]
    [InlineData("EXECUTE AS USER = 'dbo'", SqlGuardCodes.NotSelect)]
    [InlineData("DECLARE @x int = 1", SqlGuardCodes.NotSelect)]
    [InlineData("BEGIN SELECT 1 END", SqlGuardCodes.NotSelect)]
    [InlineData("", SqlGuardCodes.ParseError)]
    [InlineData("-- nothing", SqlGuardCodes.ParseError)]
    [InlineData("SELECT (1 FROM q_order", SqlGuardCodes.ParseError)]
    [InlineData("SELECT 'open FROM q_order", SqlGuardCodes.ParseError)]
    [InlineData("I cannot answer that", SqlGuardCodes.ParseError)]
    // Clauses.
    [InlineData("SELECT * INTO #x FROM q_order", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order WITH (NOLOCK)", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order (UPDLOCK)", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order OPTION (MAXDOP 1)", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order a INNER HASH JOIN q_order b ON a.x = b.x", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order FOR JSON PATH", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order FOR XML AUTO", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order TABLESAMPLE (10 PERCENT)", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order FOR SYSTEM_TIME ALL", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT * FROM q_order PIVOT (SUM(a) FOR b IN ([x], [y])) p", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT @x = amount FROM q_order", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT @x FROM q_order", SqlGuardCodes.ForbiddenClause)]
    [InlineData("SELECT $IDENTITY FROM q_order", SqlGuardCodes.ForbiddenClause)]
    // Relations.
    [InlineData("SELECT * FROM staff", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM dbo.q_order", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM sys.objects", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM master.sys.databases", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM master..q_order", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM srv.db.dbo.q_order", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM #q_order", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM q_scope", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM q_order WHERE a IN (SELECT a FROM staff)", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT (SELECT MAX(a) FROM staff) FROM q_order", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM q_order ORDER BY (SELECT MAX(a) FROM staff)", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT TOP (SELECT COUNT(*) FROM staff) * FROM q_order", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM OPENROWSET(BULK 'c:\\x', SINGLE_CLOB) z", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM OPENQUERY(srv, 'SELECT 1')", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM q_made_up", SqlGuardCodes.UnknownView)]
    [InlineData("SELECT * FROM q_payroll", SqlGuardCodes.ViewNotAllowed)]
    [InlineData("SELECT * FROM q_order JOIN Q_PAYROLL p ON 1 = 1", SqlGuardCodes.ViewNotAllowed)]
    // A WITH name stands for its query only once it is declared.
    [InlineData("WITH a AS (SELECT * FROM staff), staff AS (SELECT 1 x) SELECT * FROM a", SqlGuardCodes.TableNotAllowed)]
    [InlineData("WITH Staff AS (SELECT 1 x) SELECT * FROM staff", SqlGuardCodes.ParseError)]
    // Calls and values.
    [InlineData("SELECT * FROM fn_my_permissions(NULL, 'SERVER')", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT * FROM OPENJSON('[1]')", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT * FROM STRING_SPLIT('a,b', ',')", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT dbo.f(1) FROM q_order", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT OBJECT_ID('staff')", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT SESSION_CONTEXT(N'x')", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT HOST_NAME()", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT CURRENT_USER", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT SYSTEM_USER", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT @@VERSION", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT NEXT VALUE FOR s", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT {fn USER()}", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT note.value('.', 'int') FROM q_order", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT REPLICATE('x', 100000000)", SqlGuardCodes.FunctionNotAllowed)]
    [InlineData("SELECT CAST(note AS xml) FROM q_order", SqlGuardCodes.TypeNotAllowed)]
    [InlineData("SELECT CAST(note AS sysname) FROM q_order", SqlGuardCodes.TypeNotAllowed)]
    [InlineData("SELECT CAST(note AS dbo.money_kind) FROM q_order", SqlGuardCodes.TypeNotAllowed)]
    [InlineData("SELECT CAST(note AS sql_variant) FROM q_order", SqlGuardCodes.TypeNotAllowed)]
    public void Everything_else_is_refused_with_its_code(string sql, string code)
    {
        var r = Guard.Check(sql, Allowed);
        Assert.False(r.Ok, $"should be refused: {sql}");
        Assert.True(r.Code == code, $"{sql} → {r.Code} {r.Message} (expected {code})");
    }

    [Fact]
    public void The_views_and_functions_a_statement_uses_are_named_as_registered()
    {
        var r = Guard.Check("SELECT Sum(amount), LEFT(a, 1) FROM Q_ORDER o JOIN q_invoice i ON i.o = o.a GROUP BY a", Allowed);
        Assert.Equal(["q_order", "q_invoice"], r.Views);
        Assert.Equal(["sum", "left"], r.Functions);

        var other = Guard.Check("SELECT * FROM q_order JOIN q_payroll p ON 1 = 1", Allowed);
        Assert.Equal(["q_payroll"], other.Views);
    }

    [Fact]
    public void The_host_sets_the_functions_and_a_mismatched_view_list_is_its_own_mistake()
    {
        Assert.Equal(SqlGuardCodes.FunctionNotAllowed, Make(o => o.Functions.Clear()).Check("SELECT IIF(1 = 1, 1, 2)", []).Code);
        Assert.False(Guard.Check("SELECT NTILE(4) OVER (ORDER BY d) FROM q_order", Allowed).Ok);
        Assert.True(Make(o => o.Functions.Add("NTILE")).Check("SELECT NTILE(4) OVER (ORDER BY d) FROM q_order", Allowed).Ok);
        Assert.Equal(SqlGuardCodes.TableNotAllowed, Make(o => o.ViewPrefix = null).Check("SELECT * FROM q_made_up", Allowed).Code);
        Assert.Throws<ArgumentException>(() => Guard.Check("SELECT 1", ["q_elsewhere"]));
    }

    [Fact]
    public void A_statement_nested_past_any_use_is_refused_and_a_long_one_is_read_without_running_out_of_stack()
    {
        static string Repeat(string text, int times) => string.Concat(Enumerable.Repeat(text, times));

        Assert.Equal(SqlGuardCodes.ParseError, Guard.Check("SELECT " + Repeat("(", 50_000) + "1" + Repeat(")", 50_000), Allowed).Code);
        Assert.Equal(SqlGuardCodes.ParseError, Guard.Check("SELECT 1" + Repeat(" + 1", 50_000), Allowed).Code);
        Assert.True(Guard.Check("SELECT 1" + Repeat(" + 1", 2_400), Allowed).Ok);
        Assert.True(Guard.Check("SELECT " + Repeat("- ", 4_900) + "1", Allowed).Ok);
        Assert.True(Guard.Check("SELECT 1 WHERE " + Repeat("NOT ", 4_900) + "1 = 1", Allowed).Ok);
        Assert.True(Guard.Check("SELECT " + Repeat("CASE WHEN 1 = 1 THEN ", 600) + "1" + Repeat(" END", 600), Allowed).Ok);
    }
}
