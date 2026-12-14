using System.Text.Json.Nodes;
using Iyu.UBoard;
using Xunit;

namespace Iyu.Tests.UBoard;

/// <summary>
/// The assistant's instructions the host writes: the screen build's text with the data root and the board filled in. The route tests use
/// <see cref="Fixture"/> so they hold without Node.js; the last test reads what this build embedded, when it embedded one.
/// </summary>
public class BoardAssistantInstructionsTests
{
    internal static BoardAssistantInstructions Fixture(string dataRoot) => BoardAssistantInstructions.Parse(JsonNode.Parse("""
        {"marks":{"dataRoot":"/@root","revision":"@rev","document":"@doc"},
         "edit":"Edit rules; read /@root/<Entity>.","view":"View rules; read /@root/<Entity>.",
         "board":"# board r@rev\n@doc","unsaved":"# board not saved"}
        """)!, dataRoot);

    [Fact]
    public void The_host_data_root_the_revision_and_the_stored_document_in_one_line_are_what_fill_the_marks()
    {
        var instructions = Fixture("/odata");
        var board = new BoardRecord("plan", "Plan", "{\n  \"title\": \"매출 <합계> & 비용\",\n  \"tiles\": [1.50, 2]\n}", 12, null);

        Assert.Equal("Edit rules; read /odata/<Entity>.", instructions.Rules(canEdit: true));
        Assert.Equal("View rules; read /odata/<Entity>.", instructions.Rules(canEdit: false));
        Assert.Equal("# board r12\n{\"title\":\"매출 <합계> & 비용\",\"tiles\":[1.50,2]}", instructions.Context(board));
        Assert.Equal("# board not saved", instructions.Context(null));
    }

    [Fact]
    public void The_instructions_this_build_embedded_are_the_screen_rules_with_every_mark_filled()
    {
        var instructions = BoardAssistantInstructions.Load("/odata");
        if (instructions is null) return; // built without Node.js: the turn route answers 503, as the route tests show

        var edit = instructions.Rules(canEdit: true);
        var view = instructions.Rules(canEdit: false);
        var saved = instructions.Context(new BoardRecord("plan", "Plan", """{"title":"Plan"}""", 2, null));
        var unsaved = instructions.Context(null);

        Assert.Contains("you build and change it", edit, StringComparison.Ordinal);
        Assert.Contains("/odata/<Entity>", edit, StringComparison.Ordinal);
        Assert.Contains("may open and read it but not change it", view, StringComparison.Ordinal);
        Assert.DoesNotContain("# The open board", edit, StringComparison.Ordinal);
        Assert.Equal("# The open board\nRevision 2.\n{\"title\":\"Plan\"}", saved);
        Assert.StartsWith("# The open board\nRevision 0 (nothing saved yet", unsaved, StringComparison.Ordinal);
        foreach (var text in new[] { edit, view, saved, unsaved })
            Assert.DoesNotContain("__iyu_uboard_", text, StringComparison.Ordinal);
    }
}
