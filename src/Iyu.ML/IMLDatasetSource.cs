using System.Security.Claims;

namespace Iyu.ML;

/// <summary>
/// The port a training set is read through. An implementation turns a declared dataset into rows from wherever the host keeps
/// them; the layer that uses the rows — an exporter, a baseline fit, an engine adapter — never learns where that is.
/// </summary>
/// <remarks>
/// The caller is part of the question. Exporting rows is reading them, so the identity that asks is the identity whose read
/// permissions apply; an implementation must not return what that caller could not read directly, and must not serve a
/// dataset to an anonymous caller. The parameter is required for that reason and has no default. A source over the host's own
/// data consults the registered <see cref="IMLReadGuard"/>: it refuses a column the guard refuses when the datasets are
/// declared, and returns no rows to a caller the guard says may not read the entity.
/// </remarks>
public interface IMLDatasetSource
{
    /// <summary>The datasets this source can read.</summary>
    IReadOnlyList<MLDatasetDefinition> Datasets { get; }

    /// <summary>
    /// Reads the rows of <paramref name="dataset"/>. Each row is keyed by the definition's column names; a column a row has no
    /// value for is absent or <c>null</c>.
    /// </summary>
    /// <param name="dataset">The dataset's name, as in <see cref="Datasets"/>.</param>
    /// <param name="caller">Who is asking; their read permissions bound what is returned.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">No dataset has that name.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not read the dataset.</exception>
    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadAsync(
        string dataset, ClaimsPrincipal caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the input of a prediction about something that is not stored yet: the row <paramref name="dataset"/> would hold for it,
    /// without the label and when it became known. The same declaration makes both, so a model is asked with values worked out the way it was trained on.
    /// </summary>
    /// <param name="dataset">The dataset's name, as in <see cref="Datasets"/>.</param>
    /// <param name="subject">
    /// What the prediction is about: an instance of the dataset's entity with what is known filled in — the keys of what it refers to, and
    /// the time the question is asked when the dataset has one. A property that was not set reads as what the instance holds, so a
    /// number that may be unknown should be nullable. The dataset's row filter does not apply: it chooses rows to learn from.
    /// </param>
    /// <param name="caller">Who is asking; the same read permissions apply as for the rows.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The input, or <c>null</c> when the caller may not read what it is made of.</returns>
    /// <exception cref="ArgumentException">No dataset has that name, or the subject is of another type or has no time.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not read the dataset.</exception>
    Task<IReadOnlyDictionary<string, object?>?> InputAsync(
        string dataset, object subject, ClaimsPrincipal caller, CancellationToken cancellationToken = default);
}
