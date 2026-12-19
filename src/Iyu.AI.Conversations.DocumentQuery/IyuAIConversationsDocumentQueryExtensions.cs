using Iyu.DocumentQuery;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations.DocumentQuery;

/// <summary>Adds the engine that answers from the application's documents.</summary>
public static class IyuAIConversationsDocumentQueryExtensions
{
    /// <summary>
    /// Adds the engine that answers a conversation from the application's documents, under the name <c>document-query</c>: it searches
    /// <c>Iyu.DocumentQuery</c> within the scopes <see cref="DocumentQueryEngineOptions.Scopes"/> gives the person who asked, has a model
    /// write the answer from the passages found, and withholds an answer that does not cite them or that holds a number they do not.
    /// The answer's <c>kind</c> is <c>document-query</c>, and its <c>data</c> holds the passages. The host does not start without
    /// <c>AddIyuDocumentQuery</c>, <see cref="DocumentQueryEngineOptions.Scopes"/> and the model connection.
    /// </summary>
    public static IyuAIConversationsBuilder AddDocumentQueryEngine(this IyuAIConversationsBuilder builder, Action<DocumentQueryEngineOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new DocumentQueryEngineOptions();
        configure(options);
        builder.Services.AddScoped<IConversationEngine>(provider => new DocumentQueryConversationEngine(
            provider.GetRequiredService<DocumentQueryService>(),
            provider.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor(options.Connection)),
            options, provider, provider.GetRequiredService<ILogger<DocumentQueryConversationEngine>>()));
        builder.Services.AddSingleton<IValidateOptions<ConversationsOptions>>(provider => new DocumentQueryEngineCheck(provider.GetRequiredService<IServiceProviderIsService>(), options));
        if (options.RewriteFollowUps) builder.RewriteFollowUps();
        return builder;
    }
}

internal sealed class DocumentQueryEngineCheck(IServiceProviderIsService registered, DocumentQueryEngineOptions options) : IValidateOptions<ConversationsOptions>
{
    public ValidateOptionsResult Validate(string? name, ConversationsOptions conversations)
    {
        var missing = new List<string>();
        if (!registered.IsService(typeof(DocumentQueryService))) missing.Add("the documents it searches (AddIyuDocumentQuery<TSource>(...) of Iyu.DocumentQuery)");
        if (options.Scopes is null) missing.Add("Scopes, which says whose documents the person who asks may read");
        if (string.IsNullOrWhiteSpace(options.Instructions)) missing.Add("Instructions");
        if (options.Top is < 1) missing.Add("a Top of one or more");
        if (options.AnswerRewrites < 0) missing.Add("an AnswerRewrites of zero or more");
        if (registered is not IServiceProviderIsKeyedService keyed || !keyed.IsKeyedService(typeof(IChatClient), IyuAI.KeyFor(options.Connection)))
            missing.Add(string.IsNullOrEmpty(options.Connection)
                ? "a model connection (AddIyuAI(...) with a provider)"
                : $"the model connection \"{options.Connection}\" it names (AddIyuAI(\"{options.Connection}\", ...) with a provider)");
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddDocumentQueryEngine needs " + string.Join(", ", missing) + ".");
    }
}
