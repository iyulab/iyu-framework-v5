using Iyu.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Iyu.AI.Conversations.EntityFrameworkCore;

/// <summary>Turns the conversation layer on for a host that keeps its tables in its own Entity Framework context.</summary>
public static class IyuAIConversationsEntityFrameworkCoreExtensions
{
    /// <summary>Registers the conversation layer with its conversations in two tables of <typeparamref name="TContext"/>.</summary>
    /// <typeparam name="TContext">The application's <c>DbContext</c>, which holds both tables.</typeparam>
    /// <typeparam name="TConversation">The entity of the conversation table.</typeparam>
    /// <typeparam name="TTurn">The entity of the turn table.</typeparam>
    /// <remarks>
    /// The host does not start when the context does not map the two entities with a key on <c>Id</c> and every member of their
    /// interfaces; the message names what is missing. The store reads and writes outside a request too (the end of a turn, the removal of
    /// deleted conversations), so the context must not need one. The list orders by a <c>DateTimeOffset</c>, which SQLite cannot do: a
    /// host on SQLite maps those columns as a number (<c>DateTimeOffsetToBinaryConverter</c>).
    /// </remarks>
    public static IyuAIConversationsBuilder AddIyuAIConversations<TContext, TConversation, TTurn>(
        this IServiceCollection services, Action<ConversationsOptions>? configure = null)
        where TContext : DbContext
        where TConversation : class, IConversationRow, new()
        where TTurn : class, IConversationTurnRow, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IConversationStore, EFConversationStore<TContext, TConversation, TTurn>>();
        services.AddHostedService(provider => new EFConversationModelCheck(provider, typeof(TContext), typeof(TConversation), typeof(TTurn)));
        return services.AddIyuAIConversations(configure);
    }
}

/// <summary>Fails the host's start when the application's context does not map what the store reads and writes.</summary>
internal sealed class EFConversationModelCheck : IHostedService
{
    public EFConversationModelCheck(IServiceProvider services, Type context, Type conversation, Type turn)
    {
        using var scope = services.CreateScope();
        var model = ((DbContext)scope.ServiceProvider.GetRequiredService(context)).Model;
        var problems = new List<string>();
        foreach (var (entity, contract, role) in new[]
                 {
                     (conversation, typeof(IConversationRow), "the conversations"), (turn, typeof(IConversationTurnRow), "their turns"),
                 })
        {
            if (model.FindEntityType(entity) is not { } mapped)
            {
                problems.Add($"map {entity.Name} in {context.Name} ({role})");
                continue;
            }
            if (mapped.FindPrimaryKey() is not { Properties: [{ Name: nameof(IConversationRow.Id) }] })
                problems.Add($"give {entity.Name} ({role}) a single-column key on Id");

            // The store asks by the contract's member names, which the database answers through the mapped property of the same name.
            foreach (var member in contract.GetProperties())
            {
                var property = mapped.FindProperty(member.Name);
                if (property is null)
                    problems.Add($"map {entity.Name}.{member.Name} ({role})");
                else if (property.ClrType != member.PropertyType
                         && !(member.Name == nameof(IConversationRow.OwnerId) && RowKeys.Supported.Contains(property.ClrType)))
                    problems.Add($"map {entity.Name}.{member.Name} ({role}) as {Describe(member.PropertyType)}, not {Describe(property.ClrType)}");
            }
        }
        if (problems.Count > 0)
            throw new InvalidOperationException("AddIyuAIConversations needs the host to " + string.Join("; and to ", problems) + ".");
    }

    private static string Describe(Type type) => Nullable.GetUnderlyingType(type) is { } inner ? inner.Name + "?" : type.Name;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
