using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// The stored values of an entity that is not stored: its own come from the instance, and those of the entities it refers to from
/// the database, found by the keys the instance holds.
/// </summary>
internal static class SubjectValues
{
    private static readonly MethodInfo LookUpMethod =
        typeof(SubjectValues).GetMethod(nameof(LookUpAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    public static async Task<object?[]> ReadAsync(
        DbContext context, Type entityType, object subject, IReadOnlyList<EFPropertyPath> paths, IReadOnlySet<int> needed, CancellationToken cancellationToken)
    {
        var values = new object?[paths.Count];
        var lookups = new Dictionary<string, Lookup>(StringComparer.Ordinal);
        foreach (var place in needed)
        {
            var path = paths[place];
            object? holder = subject;
            var entity = context.Model.FindEntityType(entityType)!;
            var steps = 0;
            // An owned entity is part of the instance; the first navigation out of it leads to the database.
            while (holder is not null && steps < path.Via.Count && entity.FindNavigation(path.Via[steps].Name) is { ForeignKey.IsOwnership: true } owned)
            {
                holder = path.Via[steps++].GetValue(holder);
                entity = owned.TargetEntityType;
            }

            if (holder is null) continue;
            if (steps == path.Via.Count)
            {
                values[place] = path.Property.GetValue(holder);
                continue;
            }

            var name = string.Join('.', path.Via.Take(steps + 1).Select(p => p.Name));
            if (!lookups.TryGetValue(name, out var lookup))
                lookups.Add(name, lookup = new Lookup(holder, entity.FindNavigation(path.Via[steps].Name)!, steps + 1, []));
            lookup.Places.Add(place);
        }

        foreach (var lookup in lookups.Values)
        {
            if (KeyOf(lookup.Holder, lookup.Navigation) is not { } key) continue;
            var target = lookup.Navigation.TargetEntityType.ClrType;
            var found = await ((Task<object?[]?>)LookUpMethod.MakeGenericMethod(target)
                .Invoke(null, [context, lookup.Navigation, key, lookup.Places.Select(p => paths[p]).ToList(), lookup.Skip, cancellationToken])!).ConfigureAwait(false);
            for (var i = 0; found is not null && i < found.Length; i++)
                values[lookup.Places[i]] = found[i];
        }
        return values;
    }

    // The key of the entity a navigation leads to, or null when it leads nowhere. An entity set on the navigation itself says it
    // better than a foreign key, which is often left at its default until the row is saved.
    private static object[]? KeyOf(object holder, INavigation navigation)
    {
        if (!navigation.IsOnDependent) return null; // what points at a row that is not stored yet is not stored either
        var key = navigation.ForeignKey;
        object? from = navigation.PropertyInfo?.GetValue(holder) is { } referred ? referred : null;
        var properties = from is null ? key.Properties : key.PrincipalKey.Properties;
        from ??= holder;

        var values = new object[properties.Count];
        for (var i = 0; i < values.Length; i++)
        {
            if (properties[i].PropertyInfo is not { } property)
                throw new InvalidOperationException(
                    $"{navigation.DeclaringEntityType.ClrType.Name}.{navigation.Name} cannot be followed from an instance: its key '{properties[i].Name}' is not a property of the class. Set {navigation.Name} itself.");
            if (property.GetValue(from) is not { } value) return null;
            values[i] = value;
        }
        return values;
    }

    private static async Task<object?[]?> LookUpAsync<TTarget>(
        DbContext context, INavigation navigation, object[] key, List<EFPropertyPath> paths, int skip, CancellationToken cancellationToken)
        where TTarget : class
    {
        var target = Expression.Parameter(typeof(TTarget), "t");
        var isIt = navigation.ForeignKey.PrincipalKey.Properties
            .Select((p, i) =>
            {
                var side = Expression.Call(typeof(EF), nameof(EF.Property), [p.ClrType], target, Expression.Constant(p.Name));
                return (Expression)Expression.Equal(side, QueryParameter.Of(key[i], p.ClrType));
            })
            .Aggregate(Expression.AndAlso);
        var values = Expression.NewArrayInit(typeof(object), paths.Select(p => Expression.Convert(p.On(target, skip), typeof(object))));

        return await context.Set<TTarget>().AsNoTracking()
            .Where(Expression.Lambda<Func<TTarget, bool>>(isIt, target))
            .Select(Expression.Lambda<Func<TTarget, object?[]>>(values, target))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record Lookup(object Holder, INavigation Navigation, int Skip, List<int> Places);
}
