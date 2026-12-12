using System.Data.Common;

namespace Iyu.Data;

/// <summary>
/// Reads the standard SQLSTATE of a data store failure — as the provider reports it through
/// <see cref="DbException.SqlState"/>, or as a registered <see cref="ISqlStateTranslator"/> names it for a provider that
/// reports none — so code with no HTTP request (a background worker, a queue consumer) classifies a failure the same way
/// the host's write error handler does.
/// </summary>
/// <remarks>
/// Registered by <c>AddIyuMainServer</c> over every registered translator; outside that host, construct it with the
/// translators of the providers in use (SQL Server's is <c>SqlServerSqlStateTranslator</c> in <c>Iyu.Data.SqlServer</c>).
/// </remarks>
public sealed class SqlStateReader(IEnumerable<ISqlStateTranslator> translators)
{
    private readonly ISqlStateTranslator[] _translators = translators.ToArray();

    /// <summary>
    /// The SQLSTATE of the first provider exception in <paramref name="exception"/>'s chain — the exception itself or one
    /// it wraps, such as Entity Framework's <c>DbUpdateException</c> — that has one; <see langword="null"/> when none does.
    /// </summary>
    public string? Of(Exception exception) => Of(exception, _translators);

    /// <inheritdoc cref="Of(Exception)"/>
    /// <param name="exception">What was thrown.</param>
    /// <param name="translators">The translators to ask, in order, for a provider exception that reports no SQLSTATE.</param>
    public static string? Of(Exception exception, IEnumerable<ISqlStateTranslator> translators)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(translators);

        var registered = translators as ISqlStateTranslator[] ?? translators.ToArray();
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is DbException db && Of(db, registered) is { } state)
                return state;
        return null;
    }

    /// <summary>
    /// The SQLSTATE of one provider exception: the one it reports, else the first a translator names, else
    /// <see langword="null"/>.
    /// </summary>
    public static string? Of(DbException exception, IEnumerable<ISqlStateTranslator> translators)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(translators);

        if (exception.SqlState is { Length: > 0 } reported) return reported;
        foreach (var translator in translators)
            if (translator.SqlStateOf(exception) is { Length: > 0 } translated) return translated;
        return null;
    }
}
