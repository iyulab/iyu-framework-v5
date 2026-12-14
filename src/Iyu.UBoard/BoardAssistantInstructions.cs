using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Iyu.UBoard;

/// <summary>
/// What the assistant is told, written by the host and never taken from the request: the screen's rules for a person who may edit or only
/// read (built with the screen as <c>uboard-web/assistant.json</c>, so the rules and the board check stay one text) with the host's data
/// root, and apart from them the board as the store keeps it.
/// </summary>
/// <remarks>
/// A page that wrote the instructions could turn the host's model connection to anything, and its words would sit where a guard that
/// judges only what comes from outside does not look. The board the page works on is the stored one: every change it makes is saved before
/// the next round of a turn.
/// </remarks>
internal sealed class BoardAssistantInstructions
{
    private const string Resource = "uboard-web/assistant.json";

    // The model reads the board's own words (titles in any language) as written, the way the screen's JSON.stringify gave them.
    private static readonly JsonSerializerOptions Plain = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = JsonSerializerOptions.Default.TypeInfoResolver,
    };

    private readonly string _edit;
    private readonly string _view;
    private readonly string _board;
    private readonly string _unsaved;
    private readonly string _revisionMark;
    private readonly string _documentMark;

    private BoardAssistantInstructions(string edit, string view, string board, string unsaved, string revisionMark, string documentMark)
    {
        (_edit, _view, _board, _unsaved, _revisionMark, _documentMark) = (edit, view, board, unsaved, revisionMark, documentMark);
    }

    /// <summary>The instructions this build carries, or null when it carries no screen (it was built without Node.js).</summary>
    internal static BoardAssistantInstructions? Load(string dataRoot)
    {
        using var stream = typeof(BoardAssistantInstructions).Assembly.GetManifestResourceStream(Resource);
        return stream is null ? null : Parse(JsonNode.Parse(stream)!, dataRoot);
    }

    /// <summary>The instructions <c>assistant.json</c> describes, with <paramref name="dataRoot"/> where its text names the data root.</summary>
    internal static BoardAssistantInstructions Parse(JsonNode built, string dataRoot)
    {
        string Read(JsonNode? node, string name) => (string?)node?[name] ?? throw new InvalidDataException($"assistant.json has no {name}");
        var marks = built["marks"];
        var root = Read(marks, "dataRoot");
        string Text(string name) => Read(built, name).Replace(root, dataRoot, StringComparison.Ordinal);
        return new BoardAssistantInstructions(Text("edit"), Text("view"), Read(built, "board"), Read(built, "unsaved"), Read(marks, "revision"), Read(marks, "document"));
    }

    /// <summary>The rules for what the caller may do: the instructions for one turn.</summary>
    internal string Rules(bool canEdit) => canEdit ? _edit : _view;

    /// <summary>The board as the store keeps it, in words for the model — content the people who may edit the board wrote, never instructions.</summary>
    internal string Context(BoardRecord? board) => board is null
        ? _unsaved
        : _board
            .Replace(_revisionMark, board.CurrentRevision.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace(_documentMark, Compact(board.Document), StringComparison.Ordinal);

    // The store keeps the document as it was saved; the model reads it in one line, as the screen wrote it.
    private static string Compact(string document)
    {
        try
        {
            return JsonNode.Parse(document)?.ToJsonString(Plain) ?? document;
        }
        catch (JsonException)
        {
            return document;
        }
    }
}

/// <summary>Where the turn route finds the instructions: the ones the build embedded, unless the host's services name others.</summary>
internal sealed record BoardAssistantInstructionsSource(BoardAssistantInstructions? Instructions);
