namespace Iyu.Data.ChangeFeed;

/// <summary>
/// One row of the change record: a dataset row that was added, changed or removed, in the order its writing transaction
/// committed. The application maps the entity (in its own model, next to the rows it records) and the framework writes it.
/// </summary>
/// <remarks>
/// <para>
/// The row carries the key and the kind of change only, never the row's content: a reader fetches the content through the
/// dataset's ordinary read path, under the same policies.
/// </para>
/// <para>
/// <see cref="Seq"/> is written by the database engine, not by the application: a SQL Server <c>rowversion</c> column, or a
/// PostgreSQL <c>xid8</c> column whose default is <c>pg_current_xact_id()</c>, mapped as a computed <see cref="long"/>. It must
/// be indexed (alone, or after <see cref="Dataset"/>), or a read scans the whole record.
/// </para>
/// </remarks>
public interface IIyuChangeRecord
{
    /// <summary>The row's own key. Written by the framework; breaks ties between rows of one transaction.</summary>
    Guid Id { get; set; }

    /// <summary>The name the dataset was turned on under.</summary>
    string Dataset { get; set; }

    /// <summary>The changed row's key, as invariant text.</summary>
    string Key { get; set; }

    /// <summary><see langword="true"/> when the row was removed; otherwise it was added or changed.</summary>
    bool Removed { get; set; }

    /// <summary>When the change was saved (before its commit).</summary>
    DateTimeOffset At { get; set; }

    /// <summary>The engine's write sequence. Never set by the application; the value it holds when saved is ignored.</summary>
    long Seq { get; set; }
}
