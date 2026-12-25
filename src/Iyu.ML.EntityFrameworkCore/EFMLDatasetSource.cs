using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// Reads declared datasets from the application's own <typeparamref name="TContext"/>. A column is made of properties the host named;
/// a property it did not name is not selected from the database. The caller bounds what comes back: an anonymous caller is
/// refused, and a caller the registered <see cref="IMLReadGuard"/> says may not read the entity, or one of the entities
/// it refers to that the columns or the filter use, gets no rows.
/// </summary>
/// <remarks>
/// The rows are read in a scope of their own, so services that carry the current request — a tenant the middleware filled in,
/// for one — are not visible to the context, and a global query filter that depends on them sees none. A host with such filters
/// gives the context what it needs from the caller it is handed, not from the request.
/// </remarks>
/// <typeparam name="TContext">The application's <c>DbContext</c>.</typeparam>
public sealed class EFMLDatasetSource<TContext> : IMLDatasetSource where TContext : DbContext
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IReadOnlyList<IEFDatasetPlan> _plans;

    internal EFMLDatasetSource(IServiceScopeFactory scopes, IReadOnlyList<IEFDatasetPlan> plans)
    {
        _scopes = scopes;
        _plans = plans;
        Datasets = plans.Select(p => p.Definition).ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<MLDatasetDefinition> Datasets { get; }

    /// <inheritdoc />
    public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadAsync(
        string dataset, ClaimsPrincipal caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(caller);

        // Refused when asked, not when the first row is awaited: a mistake should fail at the call that made it.
        return Stream(PlanFor(dataset, caller), caller, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, object?>?> InputAsync(
        string dataset, object subject, ClaimsPrincipal caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(caller);

        var plan = PlanFor(dataset, caller);
        plan.CheckSubject(subject);
        return MakeInputAsync(plan, subject, caller, cancellationToken);
    }

    private IEFDatasetPlan PlanFor(string dataset, ClaimsPrincipal caller)
    {
        var plan = _plans.FirstOrDefault(p => string.Equals(p.Definition.Name, dataset, StringComparison.OrdinalIgnoreCase))
                   ?? throw new ArgumentException($"No dataset is declared under the name '{dataset}'.", nameof(dataset));
        if (caller.Identity?.IsAuthenticated != true)
            throw new UnauthorizedAccessException("A dataset is not served to an anonymous caller.");
        return plan;
    }

    private async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Stream(
        IEFDatasetPlan plan, ClaimsPrincipal caller,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        if (await OpenAsync(scope.ServiceProvider, plan, caller, cancellationToken).ConfigureAwait(false) is not { } context)
            yield break;
        await foreach (var row in plan.ReadAsync(context, cancellationToken).ConfigureAwait(false))
            yield return row;
    }

    private async Task<IReadOnlyDictionary<string, object?>?> MakeInputAsync(
        IEFDatasetPlan plan, object subject, ClaimsPrincipal caller, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        return await OpenAsync(scope.ServiceProvider, plan, caller, cancellationToken).ConfigureAwait(false) is { } context
            ? await plan.InputAsync(context, subject, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>The context to read from, or <c>null</c> when the caller may not read everything the dataset is made of.</summary>
    private static async Task<TContext?> OpenAsync(
        IServiceProvider services, IEFDatasetPlan plan, ClaimsPrincipal caller, CancellationToken cancellationToken)
    {
        // The guard first. A column it refuses is refused here as well as when the host starts: this source can be built
        // without the host ever starting, and a column policy that held only at start would then hold nowhere. A caller who may
        // not read the entity gets nothing, and the database is not asked.
        var unsaid = EFMLDeclarations.LayerProblems(services);
        if (unsaid.Count > 0)
            throw new InvalidOperationException("The dataset cannot be read: " + string.Join("; ", unsaid) + ".");
        var guard = services.GetService<IMLReadGuard>();
        var context = services.GetRequiredService<TContext>();
        var missing = EFMLDeclarations.ModelProblems(plan, context.Model, typeof(TContext));
        if (missing.Count > 0)
            throw new InvalidOperationException("The dataset cannot be read: " + string.Join("; ", missing) + ".");
        var refused = EFMLDeclarations.Refusals(plan, context.Model, guard);
        if (refused.Count > 0)
            throw new InvalidOperationException("The dataset cannot be read: " + string.Join("; ", refused) + ".");
        if (guard is not null)
            foreach (var entity in EFMLDeclarations.Entities(plan, context.Model))
                if (!await guard.MayReadAsync(entity, caller, cancellationToken).ConfigureAwait(false))
                    return null;
        return context;
    }
}
