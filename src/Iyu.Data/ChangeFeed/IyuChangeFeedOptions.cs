namespace Iyu.Data.ChangeFeed;

/// <summary>Which datasets record their changes, and how the record is read.</summary>
public sealed class IyuChangeFeedOptions
{
    private readonly Dictionary<Type, ChangeFeedDataset> _byType = [];
    private readonly Dictionary<string, ChangeFeedDataset> _byName = new(StringComparer.Ordinal);

    /// <summary>
    /// Records every add, change and removal of <typeparamref name="TEntity"/> (and of the entities derived from it) saved
    /// through the context.
    /// </summary>
    /// <param name="dataset">The name readers ask for. Defaults to the entity's type name.</param>
    /// <param name="keysVisibleToEveryReader">
    /// Whether every reader the dataset's read policy admits may learn the key of any of its rows. The record names the
    /// keys of removed rows, and of changed rows the reader cannot see, without reading them through the rows' narrowing —
    /// so an entity with a global query filter is refused when the host starts, and a set whose controller narrows its
    /// rows is refused when tracked, unless this is <see langword="true"/>.
    /// </param>
    public IyuChangeFeedOptions Track<TEntity>(string? dataset = null, bool keysVisibleToEveryReader = false)
        where TEntity : class
    {
        var name = dataset ?? typeof(TEntity).Name;
        ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(dataset));
        if (name.Contains('|') || name.StartsWith('$'))
            throw new ArgumentException(
                "A dataset name cannot contain '|', which its tokens are written with, nor start with '$', which the " +
                "record's own rows use.", nameof(dataset));
        if (_byType.ContainsKey(typeof(TEntity)))
            throw new InvalidOperationException($"{typeof(TEntity).Name} is already tracked.");
        if (_byName.ContainsKey(name))
            throw new InvalidOperationException($"The dataset name '{name}' is already used.");

        var entry = new ChangeFeedDataset(name, typeof(TEntity), keysVisibleToEveryReader);
        _byType.Add(typeof(TEntity), entry);
        _byName.Add(name, entry);
        return this;
    }

    /// <summary>
    /// How the record is read on this database. Left unset, SQL Server and PostgreSQL are recognised from the context's
    /// provider and any other provider is refused when the host starts.
    /// </summary>
    public ChangeFeedDialect? Dialect { get; set; }

    /// <summary>
    /// How long a change stays readable. <see cref="IIyuChangeFeed.PurgeAsync"/> removes older ones, and a token that
    /// stands before what was removed is refused with <see cref="ChangeFeedTokenExpiredException"/>: its reader reads the
    /// whole dataset again. <see langword="null"/> (the default) keeps every change.
    /// </summary>
    public TimeSpan? Retention { get; set; }

    internal IReadOnlyCollection<ChangeFeedDataset> Datasets => _byType.Values;

    internal ChangeFeedDataset? ForName(string name) => _byName.GetValueOrDefault(name);

    internal ChangeFeedDataset? ForType(Type entity)
    {
        for (var type = entity; type is not null; type = type.BaseType)
            if (_byType.TryGetValue(type, out var found)) return found;
        return null;
    }
}

internal sealed record ChangeFeedDataset(string Name, Type Entity, bool KeysVisibleToEveryReader);
