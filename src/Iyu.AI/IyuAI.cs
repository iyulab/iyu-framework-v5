using Microsoft.Extensions.AI;

namespace Iyu.AI;

/// <summary>Names shared by the host's model connection and the features that use it.</summary>
public static class IyuAI
{
    /// <summary>
    /// The key the host's model connection is registered under. A feature resolves its <see cref="IChatClient"/> with this key, so
    /// it gets the connection <c>AddIyuAI</c> set up even when the host registers an unkeyed <see cref="IChatClient"/> of its own
    /// for something else.
    /// </summary>
    public const string ServiceKey = "Iyu.AI";

    /// <summary>
    /// The key the connection <paramref name="name"/> is registered under: <see cref="ServiceKey"/> for the host's own (a null or
    /// empty name), <c>Iyu.AI:</c> and the name for one added with <c>AddIyuAI(name, …)</c>.
    /// </summary>
    public static string KeyFor(string? name) => string.IsNullOrEmpty(name) ? ServiceKey : ServiceKey + ":" + name;

    internal const string PurposeKey = "iyu.purpose";

    /// <summary>
    /// Marks what a call is for (<c>"board-assistant"</c>, <c>"data-query.sql"</c>). The mark travels with an
    /// <see cref="AIAnswerException"/> and the scripted client, and is taken off before the call reaches the model service.
    /// </summary>
    public static ChatOptions WithPurpose(this ChatOptions options, string purpose)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        (options.AdditionalProperties ??= [])[PurposeKey] = purpose;
        return options;
    }

    /// <summary>The purpose <see cref="WithPurpose"/> put on <paramref name="options"/>, or <see langword="null"/>.</summary>
    public static string? PurposeOf(ChatOptions? options) =>
        options?.AdditionalProperties?.TryGetValue(PurposeKey, out var value) == true ? value as string : null;
}
