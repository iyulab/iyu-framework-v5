namespace Iyu.Core.Attributes;

/// <summary>
/// Marker for a read-model property computed from aggregated child rows.
/// Emitted by mdd-booster on M3L <c>@rollup</c> declarations. The aggregate is
/// computed when the corresponding SQL view is read — EF Core never writes to it.
/// </summary>
/// <param name="expression">
/// The original rollup expression from M3L (e.g. <c>sum(items.amount)</c>).
/// Retained for diagnostics and schema introspection.
/// </param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class RollupAttribute(string expression) : Attribute
{
    public string Expression { get; } = expression;
}
