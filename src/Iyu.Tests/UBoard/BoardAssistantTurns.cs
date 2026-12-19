using Iyu.UBoard;

namespace Iyu.Tests.UBoard;

internal static class BoardAssistantTurns
{
    /// <summary>The answer a turn ends with, for a test that does not look at what came before it.</summary>
    public static async Task<BoardAssistantAnswer> AnswerAsync(this IBoardAssistant assistant, BoardAssistantTurn turn, CancellationToken cancellationToken = default)
    {
        BoardAssistantEvent? last = null;
        await foreach (var said in assistant.TakeTurnAsync(turn, cancellationToken)) last = said;
        return (BoardAssistantAnswer)last!;
    }
}
