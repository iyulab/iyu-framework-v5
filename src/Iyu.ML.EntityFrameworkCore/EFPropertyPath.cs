using System.Collections;
using System.Linq.Expressions;
using System.Reflection;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// One stored value a declaration reads: a property of the dataset's entity, or of an entity reached from it through reference
/// navigations (<c>o =&gt; o.Machine.Line.Name</c>).
/// </summary>
internal sealed class EFPropertyPath
{
    private EFPropertyPath(IReadOnlyList<PropertyInfo> via, PropertyInfo property, MemberExpression expression)
    {
        Via = via;
        Property = property;
        Expression = expression;
    }

    /// <summary>The navigations that lead to the entity, nearest first; empty for a property of the dataset's own entity.</summary>
    public IReadOnlyList<PropertyInfo> Via { get; }

    public PropertyInfo Property { get; }

    /// <summary>The access as it was written, on the lambda's own parameter.</summary>
    public MemberExpression Expression { get; }

    /// <summary>Tells one path from another; two spellings of the same path are equal.</summary>
    public string Key => string.Join('.', Via.Append(Property).Select(p => p.Name));

    /// <summary>
    /// The same path from another expression, leaving out its first <paramref name="skip"/> navigations. A value behind a navigation may
    /// be missing even when its own type cannot be: it comes as nullable, so it arrives as null.
    /// </summary>
    public Expression On(Expression entity, int skip = 0)
    {
        var value = Via.Skip(skip).Append(Property).Aggregate(entity, System.Linq.Expressions.Expression.Property);
        return Via.Count > skip && value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null
            ? System.Linq.Expressions.Expression.Convert(value, typeof(Nullable<>).MakeGenericType(value.Type))
            : value;
    }

    /// <summary>
    /// The stored value a chain of member accesses on <paramref name="root"/> reads, or <c>null</c> when the node is not such a
    /// chain. What follows the stored value — the hour of a time, the length of a text — is not part of the path.
    /// </summary>
    public static EFPropertyPath? Of(Expression node, ParameterExpression root)
    {
        var chain = new Stack<MemberExpression>();
        var current = node;
        while (current is MemberExpression member)
        {
            chain.Push(member);
            current = member.Expression;
        }
        if (current != root || chain.Count == 0) return null;

        var via = new List<PropertyInfo>();
        while (true)
        {
            var access = chain.Pop();
            if (access.Member is not PropertyInfo { GetMethod.IsPublic: true } property)
                throw new ArgumentException($"'{access.Member.Name}' is not a public property; a dataset reads public properties.");
            if (chain.Count == 0 || !MayBeEntity(property.PropertyType))
                return new EFPropertyPath(via, property, access);
            via.Add(property);
        }
    }

    // Whether it really is an entity is the model's answer, asked when the host starts; a type that cannot be one ends the path.
    private static bool MayBeEntity(Type type) =>
        type.IsClass && type != typeof(string) && !typeof(IEnumerable).IsAssignableFrom(type);
}
