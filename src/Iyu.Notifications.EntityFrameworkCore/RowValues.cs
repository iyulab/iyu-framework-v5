using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Iyu.Notifications.EntityFrameworkCore;

/// <summary>
/// Compares a row's enum member (an inbox row's kind) with a contract value in the type the context maps it as. An application's
/// generated entity keeps its own enum (or text) for the column and implements the contract's member over it; a comparison through
/// the contract's member would reach the database as one enum compared with a column of another. The mapped value of a contract
/// value is the one the row's own implementation writes: a fresh row is given the contract value and the mapped property read back.
/// </summary>
internal static class RowValues
{
    private static readonly ConcurrentDictionary<(Type Row, string Member, object Value), object?> Mapped = new();

    /// <summary>The members a row may map as a type of its own, implementing the contract's enum member over it.</summary>
    internal static readonly IReadOnlySet<string> Members = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(INotificationInboxRow.Kind), nameof(INotificationUnreachedRow.Reason),
    };

    /// <summary>The value <paramref name="property"/> holds once the row's contract member <paramref name="member"/> is set to <paramref name="value"/>.</summary>
    internal static object? MappedValue(Type row, IProperty property, PropertyInfo member, object value) =>
        Mapped.GetOrAdd((row, member.Name, value), _ =>
        {
            var instance = Activator.CreateInstance(row)!;
            member.SetValue(instance, value);
            return property.PropertyInfo is { } p ? p.GetValue(instance) : property.FieldInfo?.GetValue(instance);
        });

    /// <summary>
    /// Why <paramref name="row"/> cannot stand for the contract's <paramref name="member"/> through <paramref name="property"/>, or
    /// <c>null</c> when every contract value is written as a value of its own and read back as itself.
    /// </summary>
    internal static string? Problem(Type row, IProperty property, PropertyInfo member)
    {
        if (property.PropertyInfo is null && property.FieldInfo is null) return "a CLR property, not a shadow one,";

        var seen = new Dictionary<object, object>();
        foreach (var value in Enum.GetValues(member.PropertyType))
        {
            object? mapped;
            object? back;
            try
            {
                var instance = Activator.CreateInstance(row)!;
                member.SetValue(instance, value);
                mapped = property.PropertyInfo is { } p ? p.GetValue(instance) : property.FieldInfo!.GetValue(instance);
                back = member.GetValue(instance);
            }
            catch (TargetInvocationException failure)
            {
                return $"{member.PropertyType.Name}.{value} written without an error (it threw {failure.InnerException?.GetType().Name})";
            }

            if (!Equals(back, value)) return $"{member.PropertyType.Name}.{value} read back as itself (it came back as {back ?? "null"})";
            if (mapped is null) return $"{member.PropertyType.Name}.{value} written as a value, not null";
            if (seen.TryGetValue(mapped, out var other))
                return $"{member.PropertyType.Name}.{value} and {other} written as different values (both are {mapped})";
            seen[mapped] = value;
        }

        return null;
    }

    /// <summary>A condition that the mapped <paramref name="member"/> of a row holds what the row writes for <paramref name="value"/>.</summary>
    internal static Expression<Func<TRow, bool>> Is<TRow>(DbContext context, string member, object value)
        where TRow : class
    {
        var property = context.Model.FindEntityType(typeof(TRow))?.FindProperty(member)
                       ?? throw new InvalidOperationException($"{typeof(TRow).Name}.{member} is not mapped.");
        var contract = typeof(TRow).GetInterfaces().Select(i => i.GetProperty(member)).First(p => p is not null && p.PropertyType == value.GetType())!;
        var mapped = MappedValue(typeof(TRow), property, contract, value);

        var row = Expression.Parameter(typeof(TRow), "r");
        var column = Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType], row, Expression.Constant(member));
        // Read through a holder so the value is sent as a parameter, not written into the SQL.
        var holder = Activator.CreateInstance(typeof(Holder<>).MakeGenericType(property.ClrType), mapped)!;
        var parameter = Expression.Property(Expression.Constant(holder), nameof(Holder<object>.Value));
        return Expression.Lambda<Func<TRow, bool>>(Expression.Equal(column, parameter), row);
    }

    /// <summary><paramref name="left"/> and <paramref name="right"/> over one row.</summary>
    internal static Expression<Func<TRow, bool>> And<TRow>(this Expression<Func<TRow, bool>> left, Expression<Func<TRow, bool>> right) =>
        Combine(left, right, Expression.AndAlso);

    /// <summary><paramref name="left"/> or <paramref name="right"/> over one row.</summary>
    internal static Expression<Func<TRow, bool>> Or<TRow>(this Expression<Func<TRow, bool>> left, Expression<Func<TRow, bool>> right) =>
        Combine(left, right, Expression.OrElse);

    private static Expression<Func<TRow, bool>> Combine<TRow>(
        Expression<Func<TRow, bool>> left, Expression<Func<TRow, bool>> right, Func<Expression, Expression, BinaryExpression> join)
    {
        var row = left.Parameters[0];
        var body = new Rebind(right.Parameters[0], row).Visit(right.Body);
        return Expression.Lambda<Func<TRow, bool>>(join(left.Body, body), row);
    }

    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    private sealed class Holder<T>(T value)
    {
        public T Value { get; } = value;
    }
}
