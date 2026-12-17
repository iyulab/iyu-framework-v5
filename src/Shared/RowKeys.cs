using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Iyu.Shared;

/// <summary>
/// Compares a row's key member with a value in the type the context maps it as. The row contracts are in strings, but an
/// application's generated entities may keep <c>Guid</c> (or integer) keys and implement the string members over them; a
/// comparison through the string member would reach the database as a string compared with that column, and match nothing. Compiled as source into each package that stores rows over an application's own tables.
/// </summary>
internal static class RowKeys
{
    /// <summary>The key types a string member may stand for.</summary>
    internal static readonly IReadOnlySet<Type> Supported = new HashSet<Type> { typeof(string), typeof(Guid), typeof(int), typeof(long) };

    /// <summary>
    /// The rows whose mapped <paramref name="member"/> equals <paramref name="value"/>; none when the value cannot be a value of
    /// that type (another application's id, a typo).
    /// </summary>
    internal static IQueryable<TRow> WhereKey<TRow>(this IQueryable<TRow> rows, DbContext context, string member, string value)
        where TRow : class
    {
        var type = context.Model.FindEntityType(typeof(TRow))?.FindProperty(member)?.ClrType ?? typeof(string);
        if (!TryConvert(value, type, out var typed)) return rows.Where(_ => false);

        var row = Expression.Parameter(typeof(TRow), "r");
        var property = Expression.Call(typeof(EF), nameof(EF.Property), [type], row, Expression.Constant(member));
        // Read through a holder so the value is sent as a parameter, not written into the SQL.
        var holder = Activator.CreateInstance(typeof(Holder<>).MakeGenericType(type), typed)!;
        var parameter = Expression.Property(Expression.Constant(holder), nameof(Holder<object>.Value));
        return rows.Where(Expression.Lambda<Func<TRow, bool>>(Expression.Equal(property, parameter), row));
    }

    private static bool TryConvert(string value, Type type, out object? typed)
    {
        typed = null;
        if (type == typeof(string)) { typed = value; return true; }
        if (type == typeof(Guid)) { var ok = Guid.TryParse(value, out var g); typed = g; return ok; }
        if (type == typeof(int)) { var ok = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i); typed = i; return ok; }
        if (type == typeof(long)) { var ok = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l); typed = l; return ok; }
        return false;
    }

    private sealed class Holder<T>(T value)
    {
        public T Value { get; } = value;
    }
}
