using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// What is wrong with a declared dataset, said once and asked twice: when the host starts, so a mistake stops it, and again at
/// every read, so a source that was built without the host ever starting — a service provider assembled by hand, a test — cannot
/// serve a column the guard refuses. Neither question is cached: a guard's answer is read when it is needed.
/// </summary>
internal static class EFMLDeclarations
{
    /// <summary>
    /// What is missing from the host's turning the layer on: <c>AddIyuML</c> not called at all, or no word about read permissions.
    /// The neutral layer checks these when the host starts; asked here as well, because a source that works without being told
    /// how read permissions apply serves everything to anyone signed in, which is the one thing that must never be a default.
    /// </summary>
    public static List<string> LayerProblems(IServiceProvider scoped)
    {
        var problems = new List<string>();
        if (scoped.GetService<IyuMLRegistration>() is null)
        {
            problems.Add("the ML layer is not turned on: call AddIyuML, which is where the host says how read permissions apply");
            return problems;
        }

        var guards = scoped.GetServices<IMLReadGuard>().Count();
        var noPolicies = scoped.GetRequiredService<IOptions<IyuMLOptions>>().Value.ReadPoliciesNotUsed;
        if (guards == 0 && !noPolicies)
            problems.Add("the host has neither registered an IMLReadGuard nor said NoReadPolicies()");
        if (guards > 1)
            problems.Add("more than one IMLReadGuard is registered");
        return problems;
    }

    /// <summary>What the guard refuses. Every road to a value is asked about: the property, the navigations that lead to it and their foreign keys.</summary>
    public static List<string> Refusals(IEFDatasetPlan plan, IModel model, IMLReadGuard? guard)
    {
        var problems = new List<string>();
        if (guard is null) return problems;

        foreach (var read in Resolve(plan, model).Reads)
            if (guard.RefusalFor(read.Entity, read.Property) is { } refusal)
                problems.Add($"dataset '{plan.Definition.Name}': {read.Entity.Name}.{read.Property} cannot be read as a {read.Use} — {refusal}");
        return problems.Distinct().ToList();
    }

    /// <summary>The entities the dataset reads: the one its rows come from and every one a navigation reaches.</summary>
    public static IReadOnlyList<Type> Entities(IEFDatasetPlan plan, IModel model) => Resolve(plan, model).Entities;

    /// <summary>The entity, navigations or properties that are not part of the context's model.</summary>
    public static List<string> ModelProblems(IEFDatasetPlan plan, IModel model, Type contextType) =>
        plan.Reads.Select(r => r.Root).Distinct().Where(root => model.FindEntityType(root) is null)
            .Select(root => $"dataset '{plan.Definition.Name}': {root.Name} is not part of the {contextType.Name} model")
            .Concat(Resolve(plan, model).Problems).ToList();

    private static Resolution Resolve(IEFDatasetPlan plan, IModel model)
    {
        var resolution = new Resolution([plan.EntityType], [], []);
        foreach (var read in plan.Reads)
        {
            var type = read.Root;
            if (!resolution.Entities.Contains(type)) resolution.Entities.Add(type);
            var entity = model.FindEntityType(type);
            if (entity is null) continue; // said once for the entity, not for each of its properties
            foreach (var step in read.Path.Via)
            {
                var navigation = entity?.FindNavigation(step.Name);
                if (navigation is null || navigation.IsCollection)
                {
                    resolution.Problems.Add($"dataset '{plan.Definition.Name}': {type.Name}.{step.Name} is not a reference to another entity ({read.Use})");
                    entity = null;
                    break;
                }

                resolution.Reads.Add(new Read(type, step.Name, read.Use));
                // Which row a navigation leads to is what its foreign key holds, so following one reads the key as well.
                var holder = navigation.IsOnDependent ? type : navigation.TargetEntityType.ClrType;
                if (!navigation.ForeignKey.IsOwnership)
                    resolution.Reads.AddRange(navigation.ForeignKey.Properties.Select(p => new Read(holder, p.Name, read.Use)));

                entity = navigation.TargetEntityType;
                type = entity.ClrType;
                if (!navigation.ForeignKey.IsOwnership && !resolution.Entities.Contains(type)) resolution.Entities.Add(type);
            }

            if (entity is null) continue;
            resolution.Reads.Add(new Read(type, read.Path.Property.Name, read.Use));
            if (entity.FindProperty(read.Path.Property.Name) is null)
                resolution.Problems.Add($"dataset '{plan.Definition.Name}': {type.Name}.{read.Path.Property.Name} is not a mapped column ({read.Use})");
        }
        return resolution;
    }

    private sealed record Read(Type Entity, string Property, string Use);

    private sealed record Resolution(List<Type> Entities, List<Read> Reads, List<string> Problems);
}
