using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Iyu.Shared;

/// <summary>
/// The columns of a model's index, read in a way that runs on EF Core 10 and 11 alike. EF Core 11 lets an index reach into a complex
/// type and so changed the type <c>IIndex.Properties</c> returns: a package built against 10 that calls it fails on 11 with a
/// <see cref="MissingMethodException"/>. The list itself reads as the base type on both.
/// </summary>
internal static class IndexColumns
{
    private static readonly PropertyInfo Columns = typeof(IReadOnlyIndex).GetProperty("Properties")
        ?? throw new MissingMemberException(typeof(IReadOnlyIndex).FullName, "Properties");

    public static IReadOnlyList<IReadOnlyPropertyBase> Of(IReadOnlyIndex index) =>
        (IReadOnlyList<IReadOnlyPropertyBase>)Columns.GetValue(index)!;
}
