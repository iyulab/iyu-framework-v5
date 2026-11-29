namespace Iyu.Core.Attributes;

/// <summary>
/// Marker for a read-model property computed from an expression on the same
/// row. Emitted by mdd-booster on M3L <c>@computed</c> declarations. The
/// database computes it — when the corresponding SQL view is read, or, for a
/// field declared <c>@persisted</c>, on every write of the row, as a stored
/// column the view reads. EF Core never writes to it.
/// </summary>
/// <param name="expression">
/// Original computed expression from M3L (e.g. <c>supply_total * 0.1</c>).
/// Retained for diagnostics.
/// </param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class ComputedAttribute(string expression) : Attribute
{
    public string Expression { get; } = expression;
}
