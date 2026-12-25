namespace Iyu.ML;

/// <summary>What a dataset column is for.</summary>
public enum MLColumnRole
{
    /// <summary>An input the model reads.</summary>
    Feature,

    /// <summary>The true answer the model is trained to give. At most one per dataset; a dataset without one serves tasks that have no label.</summary>
    Label,

    /// <summary>
    /// The moment the row's question was asked. At most one. It is not an input: a model that reads the date learns the past by heart.
    /// <see cref="MLTimeSplit"/> cuts by it.
    /// </summary>
    Time,

    /// <summary>
    /// What rows belong together, such as the order they are lines of. At most one, and not an input. Rows of one group resemble each
    /// other in ways a new row will not, so a group must not be both learned from and tested on.
    /// </summary>
    Group,

    /// <summary>Tells which record a row is, so an answer finds its way back to it. A dataset may have several. Not an input: it only names the row.</summary>
    Key,

    /// <summary>The moment the label became known, which may be long after <see cref="Time"/>. At most one, only with a label, and not an input.</summary>
    LabelKnownAt,
}

/// <summary>One column of a dataset: its name and what it is for.</summary>
/// <param name="Name">The column name; it is the header of an exported file and the key of a row.</param>
/// <param name="Role">What the column is for.</param>
public sealed record MLColumn(string Name, MLColumnRole Role);

/// <summary>
/// A named table a model is trained from: which columns are inputs, which one is the answer, and which say when, whose and what a
/// row is without being either. An engine is given the inputs and the answer alone. The definition says nothing about
/// where the rows come from — that is an <see cref="IMLDatasetSource"/> — and nothing about which engine reads them.
/// </summary>
public sealed class MLDatasetDefinition
{
    private static readonly (MLColumnRole Role, string Called)[] Once =
        [(MLColumnRole.Label, "label"), (MLColumnRole.Time, "time"), (MLColumnRole.Group, "group"), (MLColumnRole.LabelKnownAt, "label-known-at")];

    /// <summary>Creates a definition, refusing one a file or a row could not carry unambiguously.</summary>
    /// <param name="name">The dataset's name.</param>
    /// <param name="columns">The columns, in the order an exported file lists them.</param>
    /// <exception cref="ArgumentException">The name is empty, a column name is empty or repeated (ignoring case), there is no feature, there is more than one column of a role a dataset has once, or it says when a label became known without having one.</exception>
    public MLDatasetDefinition(string name, IEnumerable<MLColumn> columns)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A dataset needs a name.", nameof(name));
        ArgumentNullException.ThrowIfNull(columns);

        var list = columns.ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in list)
        {
            if (column is null || string.IsNullOrWhiteSpace(column.Name))
                throw new ArgumentException($"Dataset '{name}' has a column with no name.", nameof(columns));
            if (!seen.Add(column.Name))
                throw new ArgumentException($"Dataset '{name}' names the column '{column.Name}' more than once (names are compared ignoring case).", nameof(columns));
        }

        if (!list.Any(c => c.Role == MLColumnRole.Feature))
            throw new ArgumentException($"Dataset '{name}' has no feature column.", nameof(columns));
        foreach (var (role, called) in Once)
            if (list.Count(c => c.Role == role) > 1)
                throw new ArgumentException($"Dataset '{name}' has more than one {called} column.", nameof(columns));
        if (list.Any(c => c.Role == MLColumnRole.LabelKnownAt) && !list.Any(c => c.Role == MLColumnRole.Label))
            throw new ArgumentException($"Dataset '{name}' says when its label became known and has no label column.", nameof(columns));

        Name = name;
        Columns = list;
    }

    /// <summary>The dataset's name.</summary>
    public string Name { get; }

    /// <summary>The columns, in the order an exported file lists them.</summary>
    public IReadOnlyList<MLColumn> Columns { get; }

    /// <summary>The input columns, in column order.</summary>
    public IEnumerable<string> Features => Columns.Where(c => c.Role == MLColumnRole.Feature).Select(c => c.Name);

    /// <summary>The label column, or <c>null</c> when the dataset has none.</summary>
    public string? Label => Only(MLColumnRole.Label);

    /// <summary>The column saying when a row's question was asked, or <c>null</c> when the dataset has none.</summary>
    public string? Time => Only(MLColumnRole.Time);

    /// <summary>The column saying which rows belong together, or <c>null</c> when the dataset has none.</summary>
    public string? Group => Only(MLColumnRole.Group);

    /// <summary>The columns saying which record a row is, in column order.</summary>
    public IEnumerable<string> Keys => Columns.Where(c => c.Role == MLColumnRole.Key).Select(c => c.Name);

    /// <summary>The column saying when the label became known, or <c>null</c> when the dataset has none.</summary>
    public string? LabelKnownAt => Only(MLColumnRole.LabelKnownAt);

    private string? Only(MLColumnRole role) => Columns.FirstOrDefault(c => c.Role == role)?.Name;
}
