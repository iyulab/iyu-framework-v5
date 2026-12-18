using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations;

/// <summary>Turns the conversation layer on.</summary>
public static class IyuAIConversationsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the conversation layer. Name the engine that answers on the returned builder — or several, and what chooses among them
    /// (<c>SelectEngine</c>) — and register an
    /// <see cref="IConversationStore"/> — <c>AddIyuAIConversations&lt;TContext, TConversation, TTurn&gt;</c> of
    /// <c>Iyu.AI.Conversations.EntityFrameworkCore</c> does that and calls this. Without either the host does not start, and the message
    /// names what is missing.
    /// </summary>
    public static IyuAIConversationsBuilder AddIyuAIConversations(this IServiceCollection services, Action<ConversationsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<ConversationsOptions>();
        if (configure is not null) options.Configure(configure);
        options.ValidateOnStart();
        // The engines are counted when the host starts, from the registrations as they are then.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ConversationsOptions>, ConversationsCheck>(
            provider => new ConversationsCheck(provider.GetRequiredService<IServiceProviderIsService>(), services)));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ConversationTurnRunner>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, ConversationTurnRunner>(
            provider => provider.GetRequiredService<ConversationTurnRunner>()));
        services.TryAddScoped<ConversationService>();
        return new IyuAIConversationsBuilder(services);
    }
}

/// <summary>Names the engines that answer, and what chooses among them.</summary>
public sealed class IyuAIConversationsBuilder
{
    internal IyuAIConversationsBuilder(IServiceCollection services) => Services = services;

    /// <summary>The service collection the layer is registered in.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Adds an engine of the application's own, resolved in a scope of each turn.</summary>
    public IyuAIConversationsBuilder AddEngine<TEngine>()
        where TEngine : class, IConversationEngine
    {
        Services.AddScoped<IConversationEngine, TEngine>();
        return this;
    }

    /// <summary>
    /// Names what chooses the engine for each question, in a host with more than one engine. Without it such a host does not start.
    /// </summary>
    public IyuAIConversationsBuilder SelectEngine<TSelector>()
        where TSelector : class, IConversationEngineSelector
    {
        Services.RemoveAll<IConversationEngineSelector>();
        Services.AddScoped<IConversationEngineSelector, TSelector>();
        return this;
    }

    /// <summary>
    /// Chooses the engine for each question by a rule: <paramref name="choose"/> answers an engine's name from the question
    /// (<see cref="ConversationQuestion.ReadAs"/> where it was rewritten, <see cref="ConversationQuestion.Caller"/> for who asks).
    /// </summary>
    public IyuAIConversationsBuilder SelectEngine(Func<ConversationQuestion, string> choose)
    {
        ArgumentNullException.ThrowIfNull(choose);
        Services.RemoveAll<IConversationEngineSelector>();
        Services.AddScoped<IConversationEngineSelector>(_ => new RuleSelector(choose));
        return this;
    }

    /// <summary>
    /// Chooses the engine for each question by asking a model, from what <paramref name="configure"/> says each engine answers: every
    /// engine of the host is described, and one is named to answer when the model names none
    /// (<see cref="ModelEngineSelectorOptions.Otherwise"/>) — the host does not start otherwise. The model is sent the question and those
    /// descriptions only. A follow-up is judged as it was rewritten (<see cref="RewriteFollowUps"/>); without rewriting, «and last
    /// month?» is judged by those words alone.
    /// </summary>
    public IyuAIConversationsBuilder SelectEngineByModel(Action<ModelEngineSelectorOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Services.AddOptions<ModelEngineSelectorOptions>().Configure(configure).ValidateOnStart();
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ModelEngineSelectorOptions>, ModelEngineSelectorCheck>());
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IEngineNamesCheck, ModelEngineSelectorNames>());
        return SelectEngine<ModelEngineSelector>();
    }

    /// <summary>
    /// Makes a question that leans on the ones before it («and last month?») stand on its own before the engine is asked, with one call to
    /// a model — for an engine that answers one question at a time. The engine is given it as <see cref="ConversationQuestion.ReadAs"/>, and
    /// the page is told. The first question of a conversation is never rewritten.
    /// </summary>
    public IyuAIConversationsBuilder RewriteFollowUps(Action<FollowUpOptions>? configure = null)
    {
        var options = Services.AddOptions<FollowUpOptions>();
        if (configure is not null) options.Configure(configure);
        options.ValidateOnStart();
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<FollowUpOptions>, FollowUpCheck>());
        Services.TryAddScoped<FollowUpReader>();
        return this;
    }

    /// <summary>
    /// Adds the engine that just talks, through the host's model connection (<c>AddIyuAI(…)</c>): the model is given the instructions, the
    /// turns before and the question, and its answer is streamed as it is written. It knows nothing of the application's data.
    /// </summary>
    public IyuAIConversationsBuilder AddChatEngine(Action<ChatEngineOptions>? configure = null)
    {
        var options = new ChatEngineOptions();
        configure?.Invoke(options);
        Services.AddSingleton(options);
        Services.AddScoped<IConversationEngine>(provider => new ChatConversationEngine(
            provider.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor(options.Connection)), options));
        return this;
    }
}

internal sealed class RuleSelector(Func<ConversationQuestion, string> choose) : IConversationEngineSelector
{
    public ValueTask<string> SelectAsync(ConversationQuestion question, IReadOnlyList<string> engines, CancellationToken cancellationToken) => new(choose(question));
}

internal sealed class ConversationsCheck(IServiceProviderIsService registered, IServiceCollection services) : IValidateOptions<ConversationsOptions>
{
    public ValidateOptionsResult Validate(string? name, ConversationsOptions options)
    {
        var missing = new List<string>();
        if (!registered.IsService(typeof(IConversationStore)))
            missing.Add($"an {nameof(IConversationStore)} (AddIyuAIConversations<TContext, TConversation, TTurn> of Iyu.AI.Conversations.EntityFrameworkCore, or your own)");
        var engines = services.Count(s => s.ServiceType == typeof(IConversationEngine));
        if (engines == 0) missing.Add("an engine that answers (AddChatEngine(...) or AddEngine<T>())");
        if (engines > 1 && !registered.IsService(typeof(IConversationEngineSelector)))
            missing.Add($"a way to choose among its {engines} engines (SelectEngine(...))");
        foreach (var chat in services.Select(s => s.ImplementationInstance as ChatEngineOptions).OfType<ChatEngineOptions>())
        {
            if (registered is IServiceProviderIsKeyedService keyed && keyed.IsKeyedService(typeof(IChatClient), IyuAI.KeyFor(chat.Connection))) continue;
            missing.Add(string.IsNullOrEmpty(chat.Connection)
                ? "a model connection for the chat engine (AddIyuAI(...) with a provider)"
                : $"the model connection \"{chat.Connection}\" the chat engine names (AddIyuAI(\"{chat.Connection}\", ...) with a provider)");
        }
        if (options.TurnTimeout <= TimeSpan.Zero) missing.Add("TurnTimeout longer than zero");
        if (options.MaxQuestionLength < 1) missing.Add("MaxQuestionLength of one or more");
        if (options.MaxTurns < 1) missing.Add("MaxTurns of one or more");
        if (options.HistoryTurns < 0) missing.Add("HistoryTurns of zero or more");
        if (options.KeepDeleted < TimeSpan.Zero) missing.Add("KeepDeleted of zero or longer");
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddIyuAIConversations needs " + string.Join(", ", missing) + ".");
    }
}
