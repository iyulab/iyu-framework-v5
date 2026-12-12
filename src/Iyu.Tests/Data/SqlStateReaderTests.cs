using System.Data.Common;
using Iyu.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Iyu.Tests.Data;

/// <summary>
/// The SQLSTATE of a failure, read without an HTTP request: the provider's own, else a translator's, found anywhere in the
/// exception's chain.
/// </summary>
public class SqlStateReaderTests
{
    private sealed class StateException(string? sqlState) : DbException("provider text")
    {
        public override string? SqlState { get; } = sqlState;
    }

    private sealed class Translating(string state) : ISqlStateTranslator
    {
        public string? SqlStateOf(DbException exception) => state;
    }

    private sealed class Silent : ISqlStateTranslator
    {
        public string? SqlStateOf(DbException exception) => null;
    }

    [Fact]
    public void A_provider_exception_wrapped_by_a_save_is_read_through_the_wrapper()
    {
        var reader = new SqlStateReader([]);

        Assert.Equal("40P01", reader.Of(new DbUpdateException("save failed", new StateException("40P01"))));
        Assert.Equal("40P01", reader.Of(new StateException("40P01")));
    }

    [Fact]
    public void The_providers_own_sqlstate_wins_over_a_translation()
        => Assert.Equal("23505", new SqlStateReader([new Translating("40001")]).Of(new StateException("23505")));

    [Fact]
    public void A_provider_that_reports_none_is_named_by_the_first_translator_that_knows_it()
        => Assert.Equal("40001", new SqlStateReader([new Silent(), new Translating("40001"), new Translating("23505")])
            .Of(new InvalidOperationException("outer", new StateException(null))));

    [Fact]
    public void A_failure_with_no_provider_exception_or_no_known_state_has_none()
    {
        var reader = new SqlStateReader([new Silent()]);

        Assert.Null(reader.Of(new InvalidOperationException("not a data store failure")));
        Assert.Null(reader.Of(new DbUpdateException("save failed", new StateException(null))));
    }
}
