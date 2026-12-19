using System.Text.RegularExpressions;
using Microsoft.OData.UriParser.Aggregation;

namespace Iyu.Server.OData;

/// <summary>
/// What to say about an option that stands beside an <c>$apply</c> which groups or aggregates. Every other option applies to
/// what the apply returns, so one written for the rows behind it names something that is not there any more.
/// </summary>
internal static partial class IyuApplyAdvice
{
    public const string ExpandOfGroups =
        "$expand has nothing to expand beside an $apply that groups or aggregates: the answer holds groups, not rows. To show a "
        + "property of a related entity, group by it: $apply=groupby((Navigation/Property),aggregate(...)).";

    public static bool ShapesOutput(ApplyClause? apply) =>
        apply is not null && apply.Transformations.Any(t => t is GroupByTransformationNode or AggregateTransformationNode);

    /// <summary>The way out of the library's own message for a property the groups do not have; empty for any other message.</summary>
    public static string For(string? message) =>
        message is not null && NotInTheGroups().Match(message) is { Success: true } found
            ? $" Beside an $apply that groups or aggregates, the other options see only what it returns, and '{found.Groups["name"].Value}' is not in it. "
              + "To choose the rows that are counted, filter them first, inside it: $apply=filter(...)/groupby(...). To sort by or show the property, add it to the groupby."
            : "";

    [GeneratedRegex(@"grouping expression '(?<name>[^']*)' must evaluate to a property access value", RegexOptions.CultureInvariant)]
    private static partial Regex NotInTheGroups();
}
