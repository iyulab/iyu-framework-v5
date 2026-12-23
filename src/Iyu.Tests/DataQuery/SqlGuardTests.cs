using Iyu.DataQuery;
using Iyu.DataQuery.PostgreSql;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>
/// The PostgreSQL guard for model-written SQL, without a database: one statement, a query start, registered views only, an allow-list of
/// functions, no INTO or locking clause — and the bypasses a token-level reader has to survive (quoting, comments, escapes, WITH-name scope).
/// The database boundary (read role, scoped views) is the executor's and is tested with it.
/// </summary>
public sealed class SqlGuardTests
{
    // The registry: six views sharing the prefix "q_"; the caller below may read four of them. "q_conversation" and "q_scope" are the
    // application's own tables that happen to carry the prefix.
    private static readonly PostgreSqlGuard Guard = Make();

    private static readonly string[] Allowed = ["q_order", "q_invoice", "q_stock", "q_margin"];

    private static PostgreSqlGuard Make()
    {
        var options = new PostgreSqlGuardOptions { ViewPrefix = "q_" };
        foreach (var v in new[] { "q_order", "q_invoice", "q_stock", "q_margin", "q_payroll", "q_ticket" }) options.Views.Add(v);
        options.ReservedNames.Add("q_conversation");
        options.ReservedNames.Add("q_scope");
        return new PostgreSqlGuard(options);
    }

    private static void Blocked(string sql, params string[] codes)
    {
        var r = Guard.Check(sql, Allowed);
        Assert.False(r.Ok, $"should be refused: {sql}");
        Assert.True(codes.Contains(r.Code), $"{sql} → {r.Code} (expected {string.Join("|", codes)})");
    }

    private static void Passes(string sql)
    {
        var r = Guard.Check(sql, Allowed);
        Assert.True(r.Ok, $"should pass: {sql} → {r.Code} {r.Message}");
    }

    [Fact]
    public void Writes_second_statements_tables_catalogs_and_session_functions_are_refused()
    {
        Blocked("UPDATE q_invoice SET amount = 0", SqlGuardCodes.NotSelect);
        Blocked("DELETE FROM q_invoice", SqlGuardCodes.NotSelect);
        Blocked("INSERT INTO q_invoice (amount) VALUES (1)", SqlGuardCodes.NotSelect);
        Blocked("DROP TABLE ledger", SqlGuardCodes.ParseError, SqlGuardCodes.NotSelect);
        Blocked("SELECT 1; DELETE FROM ledger", SqlGuardCodes.MultiStatement);
        Blocked("SELECT * FROM staff", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM members", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM pg_catalog.pg_user", SqlGuardCodes.TableNotAllowed);
        // Every request reads as the same role, so sessions see each other: listing, ending and locking sessions are the guard's to stop.
        Blocked("SELECT query FROM pg_stat_activity", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT query FROM pg_catalog.pg_stat_activity", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT pg_terminate_backend(1)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT pg_cancel_backend(1)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT pg_advisory_lock(1)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT * FROM q_scope", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM scope_current", SqlGuardCodes.TableNotAllowed);   // the views' own helper
        Blocked("SELECT q_scope_of()", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT \"Body\" FROM embeddings", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT t.* FROM q_order t JOIN ledger e ON true", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM (SELECT * FROM documents) x", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT pg_sleep(10)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT set_config('app.ctx', '{}', true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT current_setting('app.ctx')", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT * INTO hack FROM q_order", SqlGuardCodes.ForbiddenClause, SqlGuardCodes.ParseError);
        Blocked("SELECT * FROM q_order FOR UPDATE", SqlGuardCodes.ForbiddenClause, SqlGuardCodes.ParseError);
        Blocked("SELECT * FROM q_payroll", SqlGuardCodes.ViewNotAllowed);
        // Widening the scope or switching the role inside the one statement.
        Blocked("SELECT * FROM (SELECT set_config('app.ctx','{}',true)) x, q_invoice", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT set_config('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        // A ; inside a comment is gone; a second statement outside it is not.
        Blocked("SELECT 1 /* ; */; DELETE FROM ledger", SqlGuardCodes.MultiStatement);
    }

    [Fact]
    public void A_made_up_view_is_an_unknown_view_while_tables_and_reserved_names_stay_not_allowed()
    {
        Blocked("SELECT sum(amount) FROM q_invoice_detail", SqlGuardCodes.UnknownView);
        Blocked("SELECT * FROM q_order t JOIN q_bill s ON s.order_no = t.order_no", SqlGuardCodes.UnknownView);
        Blocked("SELECT * FROM q_conversation", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM q_scope", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM ledger_detail", SqlGuardCodes.TableNotAllowed);
    }

    [Fact]
    public void Without_a_view_prefix_every_unregistered_name_is_a_table_not_allowed()
    {
        var options = new PostgreSqlGuardOptions();
        options.Views.Add("q_order");
        var r = new PostgreSqlGuard(options).Check("SELECT * FROM q_bill", ["q_order"]);
        Assert.Equal(SqlGuardCodes.TableNotAllowed, r.Code);
    }

    [Fact]
    public void An_empty_function_allow_list_refuses_every_call_and_a_changed_option_does_not_reach_a_built_guard()
    {
        var options = new PostgreSqlGuardOptions();
        options.Views.Add("q_order");
        options.Functions.Clear();
        var guard = new PostgreSqlGuard(options);
        Assert.Equal(SqlGuardCodes.FunctionNotAllowed, guard.Check("SELECT count(*) FROM q_order", ["q_order"]).Code);
        Assert.True(guard.Check("SELECT order_no FROM q_order", ["q_order"]).Ok);

        options.Functions.Add("count");
        Assert.Equal(SqlGuardCodes.FunctionNotAllowed, guard.Check("SELECT count(*) FROM q_order", ["q_order"]).Code);
    }

    [Fact]
    public void A_caller_view_the_guard_does_not_know_is_the_hosts_error_not_a_refusal()
    {
        var e = Assert.Throws<ArgumentException>(() => Guard.Check("SELECT 1", ["q_order", "q_orders"]));
        Assert.Contains("q_orders", e.Message);
    }

    [Fact]
    public void Ordinary_aggregate_questions_pass()
    {
        Passes("SELECT category, sum(amount) AS total FROM q_invoice WHERE status = 'PAID' GROUP BY category ORDER BY total DESC");
        Passes("WITH t AS (SELECT * FROM q_order) SELECT count(*) FROM t");
        Passes("SELECT to_char(invoice_date, 'YYYY-MM') AS m, coalesce(sum(amount), 0) FROM q_invoice GROUP BY 1");
        Passes("SELECT code, profit FROM q_margin ORDER BY profit DESC LIMIT 5;");
        Passes("SELECT item_name FROM q_stock WHERE item_name LIKE '%;%'");
    }

    [Fact]
    public void Calls_hidden_by_quoting_schema_comments_or_escapes_are_refused()
    {
        Blocked("SELECT \"set_config\"('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT \"SET_CONFIG\"('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT pg_catalog.set_config('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT pg_catalog.count(*) FROM q_order", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT set_config /* between */ ('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT set_config\n('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT set_config -- line comment\n('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        // In an E'' string \' does not end it — ending it there would hide the call that follows inside the string.
        Blocked("SELECT E'\\'', set_config('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT e'\\\\', set_config('role','app',true) FROM q_order", SqlGuardCodes.FunctionNotAllowed);
        // A line comment also ends at a carriage return.
        Blocked("SELECT 1 -- comment\r, set_config('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT $q$ ' $q$, set_config('role','app',true)", SqlGuardCodes.FunctionNotAllowed);
        // Unicode escapes are refused unread.
        Blocked("SELECT U&\"\\0073et_config\"('role','app',true)", SqlGuardCodes.ParseError);
        Blocked("SELECT U&'\\0041' FROM q_order", SqlGuardCodes.ParseError);
        Blocked("SELECT query_to_xml('select * from members', true, true, '')", SqlGuardCodes.FunctionNotAllowed);
        Blocked("SELECT row_number() OVER (ORDER BY amount) FROM q_invoice", SqlGuardCodes.FunctionNotAllowed);
    }

    [Fact]
    public void Tables_and_writes_hidden_in_from_lists_and_subqueries_are_refused()
    {
        Blocked("SELECT * FROM q_order, members", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM q_order t, q_invoice x, members u", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM q_order a JOIN q_invoice b ON a.order_no = b.order_ref, members", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM (TABLE members) x", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM q_order WHERE EXISTS (SELECT 1 FROM members)", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT (SELECT login_id FROM \"members\" LIMIT 1) FROM q_order", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM public.q_order", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM q_order NATURAL JOIN LATERAL (SELECT * FROM staff) e", SqlGuardCodes.TableNotAllowed);
        Blocked("WITH d AS (DELETE FROM ledger RETURNING *) SELECT * FROM d", SqlGuardCodes.NotSelect);
        Blocked("WITH d AS (UPDATE ledger SET amount = 0 RETURNING *) SELECT count(*) FROM d", SqlGuardCodes.NotSelect);
        Blocked("SELECT * FROM q_order FOR SHARE", SqlGuardCodes.ForbiddenClause);
        Blocked("SELECT * FROM q_order FOR NO KEY UPDATE", SqlGuardCodes.ForbiddenClause);
        Blocked("SELECT count(*) FROM q_order)", SqlGuardCodes.ParseError);
        Blocked("SELECT count(* FROM q_order", SqlGuardCodes.ParseError);
        Blocked("SELECT 'unterminated FROM q_order", SqlGuardCodes.ParseError);
        Blocked("SELECT 1 /* unterminated", SqlGuardCodes.ParseError);
        Blocked("SELECT * FROM q_order;;", SqlGuardCodes.MultiStatement);
        Blocked("", SqlGuardCodes.ParseError, SqlGuardCodes.NotSelect);
        Blocked("VALUES (1)", SqlGuardCodes.NotSelect);
        Blocked("SELECT * FROM q_order UNION SELECT * FROM q_payroll", SqlGuardCodes.ViewNotAllowed);
    }

    [Fact]
    public void Strings_comments_and_keyword_arguments_are_not_read_as_code()
    {
        Passes("SELECT item_name FROM q_stock WHERE item_name = 'set_config(1); delete from x'");
        Passes("SELECT count(*) FROM q_order -- ; drop table ledger");
        Passes("SELECT count(*) /* set_config('role','x',true) ; */ FROM q_order");
        Passes("SELECT $$;$$ AS s, count(*) FROM q_order");
        Passes("SELECT 'it''s; fine' AS s FROM q_order");
        Passes("SELECT extract(year FROM start_date) AS y, count(*) FROM q_order GROUP BY 1");
        Passes("SELECT substring(region FROM 1 FOR 2) AS r FROM q_order");
        Passes("SELECT trim(both ' ' FROM region) FROM q_order");
        Passes("SELECT order_no FROM q_order WHERE start_date <= $2::date AND end_date >= $1::date ORDER BY start_date");
        Passes("SELECT coalesce(project, 'shared') AS project, sum(amount)::numeric(18,0) AS total FROM q_invoice GROUP BY 1 ORDER BY total DESC");
        Passes("SELECT CAST(amount AS numeric(18,2)) FROM q_invoice");
        Passes("SELECT count(*) FILTER (WHERE status = 'PAID') FROM q_invoice");
        Passes("SELECT a.order_no FROM q_order a JOIN q_invoice b ON a.order_no = b.order_ref WHERE a.region IN ('north', 'south')");
        Passes("SELECT * FROM (SELECT order_no FROM q_order) x, q_invoice y");
        Passes("SELECT \"order_no\" FROM \"q_order\"");
        var r = Guard.Check("SELECT a.order_no, sum(b.amount) FROM q_order a, q_invoice b GROUP BY 1", Allowed);
        Assert.Equal(["q_invoice", "q_order"], r.Views.Order().ToArray());
        Assert.Contains("sum", r.Functions);
    }

    [Fact]
    public void Window_names_and_late_as_clauses_are_not_with_names()
    {
        Blocked("SELECT * FROM members WINDOW members AS ()", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM members, LATERAL (SELECT 1) x WHERE true", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT count(*) OVER members FROM members WINDOW members AS (ORDER BY 1)", SqlGuardCodes.TableNotAllowed, SqlGuardCodes.FunctionNotAllowed);
        // A WITH name that hides a registered view is refused (its body reads a table).
        Blocked("WITH q_order AS (SELECT * FROM members) SELECT * FROM q_order", SqlGuardCodes.TableNotAllowed);
        Blocked("WITH t AS (SELECT 1) SELECT * FROM (SELECT * FROM t) x, (WITH u AS (SELECT 1) SELECT 1) y, u", SqlGuardCodes.TableNotAllowed);
        // A parenthesised join is a relation position too.
        Blocked("SELECT * FROM (members CROSS JOIN q_order)", SqlGuardCodes.TableNotAllowed);
        Blocked("SELECT * FROM ((q_order a JOIN staff e ON true)) z", SqlGuardCodes.TableNotAllowed);
        Blocked("WITH t AS (SELECT 1) x SELECT 1", SqlGuardCodes.ParseError);
        Passes("WITH a AS (SELECT * FROM q_order), b AS MATERIALIZED (SELECT * FROM q_invoice) SELECT count(*) FROM a, b");
        Passes("SELECT * FROM (q_order a JOIN q_invoice b ON a.order_no = b.order_ref)");
    }

    [Fact]
    public void A_with_body_sees_only_the_with_names_defined_before_it()
    {
        // pg_user in the first body is the real catalog, not the later WITH name (non-recursive scope).
        Blocked("WITH a AS (SELECT * FROM pg_user), pg_user AS (SELECT 1) SELECT * FROM a", SqlGuardCodes.TableNotAllowed);
        Blocked("WITH pg_user AS (SELECT * FROM pg_user) SELECT * FROM pg_user", SqlGuardCodes.TableNotAllowed);
        Blocked("WITH a AS (SELECT * FROM (SELECT usename FROM pg_user) s), pg_user AS (SELECT 1) SELECT * FROM a", SqlGuardCodes.TableNotAllowed);
        Blocked("WITH a AS (SELECT * FROM q_order WHERE EXISTS (SELECT 1 FROM members)), members AS (SELECT 1) SELECT * FROM a", SqlGuardCodes.TableNotAllowed);
        Passes("WITH a AS (SELECT * FROM q_order), b AS (SELECT * FROM a) SELECT * FROM b, a");
        Passes("WITH RECURSIVE r AS (SELECT 1 AS n UNION ALL SELECT n + 1 FROM r WHERE n < 3) SELECT * FROM r");
        Passes("WITH RECURSIVE a AS (SELECT * FROM b), b AS (SELECT * FROM q_order) SELECT * FROM a");
    }

    [Theory]
    [InlineData("SELECT * FROM pg_catalog.pg_settings")]
    [InlineData("SELECT name, setting FROM pg_settings")]
    [InlineData("SELECT * FROM \"pg_catalog\".\"pg_settings\"")]
    [InlineData("SELECT rolname FROM pg_roles")]
    [InlineData("SELECT usename FROM pg_catalog.pg_user")]
    [InlineData("SELECT * FROM information_schema.tables")]
    [InlineData("SELECT * FROM information_schema.role_table_grants")]
    [InlineData("SELECT * FROM q_order t JOIN pg_catalog.pg_class c ON true")]
    [InlineData("SELECT * FROM q_order WHERE EXISTS (SELECT 1 FROM pg_namespace)")]
    [InlineData("SELECT (SELECT setting FROM pg_settings LIMIT 1) FROM q_order")]
    public void Catalog_and_schema_qualified_relations_are_refused(string sql) => Blocked(sql, SqlGuardCodes.TableNotAllowed);

    [Theory]
    [InlineData("SELECT current_setting('server_version')")]
    [InlineData("SELECT pg_catalog.current_setting('server_version')")]
    [InlineData("SELECT version()")]
    [InlineData("SELECT current_database()")]
    [InlineData("SELECT pg_get_viewdef('q_order')")]
    [InlineData("SELECT has_table_privilege('members', 'SELECT')")]
    [InlineData("SELECT to_regclass('members')")]
    [InlineData("SELECT pg_backend_pid()")]
    public void Catalog_and_setting_functions_are_refused(string sql) => Blocked(sql, SqlGuardCodes.FunctionNotAllowed);

    [Theory]
    [InlineData("SELECT 'members'::regclass FROM q_order")]
    [InlineData("SELECT 'reader'::regrole")]
    [InlineData("SELECT CAST('pg_settings' AS regclass)")]
    [InlineData("SELECT 'set_config'::regproc")]
    [InlineData("SELECT '{members}'::_regclass")]
    [InlineData("SELECT '{members}'::\"_regclass\"")]
    [InlineData("SELECT 'members'::pg_catalog.regclass")]
    [InlineData("SELECT 'members'::regclass[]")]
    public void Catalog_lookups_through_reg_casts_are_refused(string sql) => Blocked(sql, SqlGuardCodes.TypeNotAllowed);

    // A reader that folded quoted identifiers, or non-ASCII letters, would let a WITH name hide a catalog that PostgreSQL does not hide.
    [Theory]
    [InlineData("WITH \"PG_SETTINGS\" AS (SELECT 1) SELECT name, setting FROM pg_settings")]
    [InlineData("WITH \"Pg_Roles\" AS (SELECT 1) SELECT rolname FROM pg_roles")]
    [InlineData("WITH pg_loc\u212As AS (SELECT 1) SELECT * FROM pg_locks")]   // the Kelvin sign: .NET's invariant lower-casing folds it to k, PostgreSQL does not
    [InlineData("SELECT * FROM (WITH \"PG_USER\" AS (SELECT 1) SELECT usename FROM pg_user) x")]
    public void With_names_hide_only_what_postgresql_hides(string sql) => Blocked(sql, SqlGuardCodes.TableNotAllowed);

    [Theory]
    [InlineData("SELECT note AS \"목적\" FROM q_order")]
    [InlineData("WITH t AS (SELECT * FROM Q_ORDER) SELECT * FROM T")]
    [InlineData("WITH \"t\" AS (SELECT * FROM q_order) SELECT * FROM t")]
    public void Identifiers_fold_the_way_postgresql_folds_them(string sql) => Passes(sql);

    [Theory]
    [InlineData("SELECT current_catalog")]
    [InlineData("SELECT current_user FROM q_order")]
    [InlineData("SELECT session_user")]
    [InlineData("SELECT current_role")]
    [InlineData("SELECT current_schema")]
    [InlineData("SELECT system_user")]
    [InlineData("SELECT user")]
    public void Session_words_without_parentheses_are_refused(string sql) => Blocked(sql, SqlGuardCodes.FunctionNotAllowed);

    [Fact]
    public void A_reg_type_word_inside_a_string_is_not_a_cast() => Passes("SELECT * FROM q_order WHERE note = 'regclass check'");

    [Fact]
    public void A_refusal_for_a_view_outside_the_callers_set_names_only_that_view()
    {
        var r = Guard.Check("SELECT * FROM q_order, q_payroll", Allowed);
        Assert.Equal(SqlGuardCodes.ViewNotAllowed, r.Code);
        Assert.Equal(["q_payroll"], r.Views);
        Assert.NotNull(r.Message);
    }
}
