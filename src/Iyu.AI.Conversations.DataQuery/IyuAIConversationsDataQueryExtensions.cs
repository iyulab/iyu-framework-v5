using Iyu.DataQuery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations.DataQuery;

/// <summary>Lets a conversation be answered from the application's data.</summary>
public static class IyuAIConversationsDataQueryExtensions
{
    /// <summary>
    /// Adds the engine that answers through the host's <see cref="DataQueryService"/> (<c>AddIyuDataQuery(…)</c> with its guard, executor and
    /// view access), as the person who asks. Its answers have the kind <c>data-query</c>.
    /// </summary>
    public static IyuAIConversationsBuilder AddDataQueryEngine(this IyuAIConversationsBuilder builder, Action<DataQueryEngineOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = new DataQueryEngineOptions();
        configure?.Invoke(options);
        builder.Services.AddScoped<IConversationEngine>(provider => new DataQueryConversationEngine(provider.GetRequiredService<DataQueryService>(), options));
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ConversationsOptions>, DataQueryEngineCheck>());
        if (options.RewriteFollowUps)
        {
            builder.RewriteFollowUps();
            builder.Services.AddOptions<FollowUpOptions>().PostConfigure<IOptions<DataQueryOptions>>((followUps, queries) =>
                followUps.Connection ??= queries.Value.StatementConnection);
        }
        return builder;
    }
}

internal sealed class DataQueryEngineCheck(IServiceProviderIsService registered) : IValidateOptions<ConversationsOptions>
{
    public ValidateOptionsResult Validate(string? name, ConversationsOptions options) => registered.IsService(typeof(DataQueryService))
        ? ValidateOptionsResult.Success
        : ValidateOptionsResult.Fail("AddDataQueryEngine needs the question flow it answers through: AddIyuDataQuery(...) of Iyu.DataQuery.");
}
