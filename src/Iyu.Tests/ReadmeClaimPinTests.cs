using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Iyu.Tests;

/// <summary>
/// A README paragraph that claims a security boundary at runtime — what is refused, who may call, what never reaches the browser —
/// carries a marker right after it naming the tests that hold that claim: <c>&lt;!-- pinned-by: Class.Method, Class.Method --&gt;</c>.
/// </summary>
/// <remarks>
/// The other README tests hold its form (the samples compile, the versions agree, the links resolve); none of them notices when a
/// paragraph promises behaviour nothing checks. A marker makes the promise and its proof one edit apart: renaming or deleting a
/// pinning test fails here, and a reviewer reading the paragraph can open the test. The boundary is drawn by the marker — a paragraph
/// without one is outside this check, which is why markers are added to every paragraph that states a security boundary, not to
/// paragraphs that only describe configuration.
/// </remarks>
public sealed partial class ReadmeClaimPinTests
{
    [GeneratedRegex(@"^<!--\s*pinned-by:\s*(?<names>[^>]+?)\s*-->\s*$")]
    private static partial Regex Marker();

    private sealed record Pin(int Line, string Paragraph, IReadOnlyList<string> Names);

    private static string[] ReadmeLines() =>
        File.ReadAllLines(Path.Combine(Path.GetDirectoryName(PackageMetadataTests.SourceRoot())!, "README.md"));

    private static List<Pin> Pins()
    {
        var lines = ReadmeLines();
        var pins = new List<Pin>();
        for (var i = 0; i < lines.Length; i++)
        {
            var match = Marker().Match(lines[i].Trim());
            if (!match.Success) continue;
            var previous = i - 1;
            while (previous >= 0 && lines[previous].Trim().Length == 0) previous--;
            var names = match.Groups["names"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            pins.Add(new Pin(i + 1, previous >= 0 ? lines[previous].Trim() : "", names));
        }
        return pins;
    }

    private static readonly Lazy<ILookup<string, MethodInfo>> TestsByName = new(() =>
        typeof(ReadmeClaimPinTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<FactAttribute>(inherit: true).Any())
                .Select(m => (Name: t.Name + "." + m.Name, Method: m)))
            .ToLookup(x => x.Name, x => x.Method));

    [Fact]
    public void The_readme_pins_its_security_claims()
    {
        // Not vacuous: the check is only worth something while the markers are there.
        Assert.True(Pins().Count >= 10, $"Expected the README's security paragraphs to carry pinned-by markers; found {Pins().Count}.");
    }

    [Fact]
    public void Every_test_a_marker_names_exists_once()
    {
        var problems = Pins()
            .SelectMany(p => p.Names.Select(n => (p.Line, Name: n, Count: TestsByName.Value[n].Count())))
            .Where(x => x.Count != 1)
            .Select(x => $"README.md:{x.Line} names {x.Name}, which is {(x.Count == 0 ? "not a test in Iyu.Tests" : "more than one test")}")
            .ToList();

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_marker_follows_a_paragraph_and_names_a_test()
    {
        var problems = Pins()
            .Where(p => p.Names.Count == 0 || p.Paragraph.Length == 0 || p.Paragraph.StartsWith('#')
                        || p.Paragraph.StartsWith("```", StringComparison.Ordinal) || p.Paragraph.StartsWith("<!--", StringComparison.Ordinal))
            .Select(p => $"README.md:{p.Line}: a pinned-by marker belongs right after the paragraph it pins and names at least one test")
            .ToList();

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
