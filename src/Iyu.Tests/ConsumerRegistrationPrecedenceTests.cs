using System.Reflection;
using Iyu.Data.WriteRules;
using Iyu.DocConvert;
using Iyu.MainServer;
using Iyu.MainServer.Identity;
using Iyu.FileServer;
using Iyu.Tests.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests;

/// <summary>
/// A framework default never wins over the consumer's own registration. For every service a registration
/// entry point puts in the container that is the framework's — its type, or the implementation it chose,
/// is in an <c>Iyu</c> namespace, and a consumer can see it — the consumer registers its own first, the
/// entry point runs, and the container must still hand out the consumer's. A default added with
/// <c>Add…</c> instead of <c>TryAdd…</c> is registered last and so resolved: the consumer's replacement
/// is silently ignored, which no test that only resolves the default can see.
///
/// Measured by behaviour, not by a list of which types a consumer is "likely" to replace: every such
/// service is checked. A set the container enumerates (<see cref="Enumerated"/>, or anything registered
/// more than once) takes the consumer's beside the framework's, and the consumer's must still be among
/// them. What the call is made to register is not a default (<see cref="NotADefault"/>), each with why.
/// </summary>
public class ConsumerRegistrationPrecedenceTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    /// <summary>
    /// Registrations that are not defaults: what the call exists to register, or a value it builds from
    /// its own arguments — the call is where the consumer states it, so a different one registered
    /// before the call is a contradiction the call settles. Each entry says which.
    /// </summary>
    private static readonly IReadOnlyDictionary<Type, string> NotADefault = new Dictionary<Type, string>
    {
        [typeof(IdentityTokenOptions)] = "AddIyuIdentity's own argument",
        [typeof(PermissionHierarchy)] = "built from AddIyuIdentity's permission arguments",
        [typeof(IyuMainServerOptions)] = "built by AddIyuMainServer's configure callback",
        [typeof(Iyu.Server.OData.IyuEntityPairRegistry)] = "the entity pairs AddIyuMainServer's configure callback registers",
        [typeof(GotenbergOptions)] = "AddIyuDocConvert's own configure callback",
        [typeof(IDocumentConverter)] = "what AddIyuDocConvert is for — a host with a converter of its own does not call it",
        [typeof(FileGatewayOptions)] = "AddIyuFileGateway's own configure callback",
        [typeof(FileSystemOptions)] = "the local-filesystem AddIyuFileGateway overload's own configure callback",
        [typeof(Iyu.UBoard.IBoardStore)] = "what the Entity Framework AddIyuUBoard is for — a host with a store of its own calls AddIyuUBoard",
        [typeof(Iyu.Notifications.INotificationInbox)] = "what the Entity Framework AddIyuNotifications is for — the host's own tables",
        [typeof(Iyu.Notifications.INotificationUnreachedLog)] = "what the Entity Framework AddIyuNotifications is for — the host's own tables",
        [typeof(Iyu.Notifications.INotificationTargetSource)] = "what the Entity Framework AddIyuNotifications is for — the host's own tables",
        [typeof(Iyu.AI.Conversations.IConversationStore)] = "what the Entity Framework AddIyuAIConversations is for — the host's own tables",
        [typeof(Iyu.Lowline.ILowlineRecordIndex)] = "what the Entity Framework AddIyuLowline is for — the host's own tables",
        [typeof(Iyu.Lowline.EntityFrameworkCore.EFLowlineStore<Iyu.Tests.Lowline.LowlineTestDb, Iyu.Tests.Lowline.LowlineTestRecord, Iyu.Tests.Lowline.LowlineTestTuning>)] =
            "the Entity Framework AddIyuLowline's own store, by its concrete type",
        [typeof(Iyu.Data.ChangeFeed.ChangeFeedRegistration)] = "built from AddIyuChangeFeed's own type arguments and configure callback",
        [typeof(Iyu.Core.Attachments.IAttachmentStorage)] =
            "what a storage overload of AddIyuFileGateway is for — a host with a backend of its own calls the overload without storage",
    };

    /// <summary>
    /// Contracts read as a set although an entry point registers one member — told apart here because a
    /// single <c>TryAddEnumerable</c> and a single <c>Add…</c> leave the same descriptor.
    /// </summary>
    private static readonly IReadOnlySet<Type> Enumerated = new HashSet<Type>
    {
        typeof(Microsoft.Extensions.Hosting.IHostedService),
        typeof(Microsoft.AspNetCore.Diagnostics.IExceptionHandler),
        typeof(Microsoft.AspNetCore.Http.IProblemDetailsWriter),
        typeof(Microsoft.AspNetCore.Authorization.IAuthorizationHandler),
        typeof(Microsoft.Extensions.Options.IValidateOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>),
        typeof(Iyu.Data.ISqlStateTranslator),
        typeof(Iyu.Core.Authorization.IAuthorizationSurfaceProvider),
    };

    /// <summary>The options pipeline's own contracts: always read as a set.</summary>
    private static readonly IReadOnlySet<Type> OptionsPlumbing = new HashSet<Type>
    {
        typeof(Microsoft.Extensions.Options.IValidateOptions<>),
        typeof(Microsoft.Extensions.Options.IConfigureOptions<>),
        typeof(Microsoft.Extensions.Options.IPostConfigureOptions<>),
    };

    public static TheoryData<string> EntryPoints => new(Entries.Keys);

    private static readonly IReadOnlyDictionary<string, Action<IServiceCollection>> Entries =
        new Dictionary<string, Action<IServiceCollection>>
        {
            ["AddIyuMainServer"] = s => s.AddIyuMainServer<RuleContext>(
                configureDb: db => db.UseInMemoryDatabase(nameof(ConsumerRegistrationPrecedenceTests)),
                configure: _ => { }),
            ["AddIyuIdentity"] = s => s.AddIyuIdentity(
                new IdentityTokenOptions { SigningKey = Key }, permissionCatalog: ["orders.read"]),
            ["AddIyuServiceClients"] = s => s.AddIyuServiceClients(),
            ["AddIyuUserCredentials"] = s => s.AddIyuUserCredentials(),
            ["AddIyuRefreshTokens"] = s => s.AddIyuRefreshTokens(),
            ["AddIyuExternalSignIn"] = s => s.AddIyuExternalSignIn(),
            ["AddIyuSessionEnds"] = s => s.AddIyuSessionEnds(),
            ["AddIyuTokenResource"] = s => s.AddIyuIdentity(
                new IdentityTokenOptions { SigningKey = Key }, permissionCatalog: ["orders.read"]).AddIyuTokenResource("boards", TimeSpan.FromMinutes(5)),
            ["AddIyuDocConvert"] = s => s.AddIyuDocConvert(),
            ["AddIyuWriteRules"] = s => s.AddIyuWriteRules(typeof(ConsumerRegistrationPrecedenceTests).Assembly),
            ["AddIyuSqlServerErrors"] = s => Iyu.Data.SqlServer.SqlServerServiceExtensions.AddIyuSqlServerErrors(s),
            ["AddIyuFileGateway"] = s => s.AddIyuFileGateway(gw => { gw.SigningKey = Key; }),
            ["AddIyuFileGateway (local filesystem)"] = s => s.AddIyuFileGateway(
                gw => { gw.SigningKey = Key; }, fs => { fs.RootPath = Path.GetTempPath(); }),
            ["AddIyuBackChannelLogout"] = s => Iyu.MainServer.Identity.IyuBackChannelLogoutExtensions.AddIyuBackChannelLogout(s),
            ["AddIyuUBoard"] = s => Iyu.UBoard.IyuUBoardServiceCollectionExtensions.AddIyuUBoard(s, o => o.Boards()),
            ["AddIyuUBoard (Entity Framework)"] = s => Iyu.UBoard.EntityFrameworkCore.IyuUBoardEntityFrameworkCoreExtensions
                .AddIyuUBoard<Iyu.Tests.UBoard.UBoardTestDb, Iyu.Tests.UBoard.UBoardRow, Iyu.Tests.UBoard.UBoardRevisionRow,
                    Iyu.Tests.UBoard.UBoardPublicationRow>(s),
            ["AddIyuUBoardMainServerCatalog"] = s => Iyu.UBoard.MainServer.IyuUBoardMainServerExtensions.AddIyuUBoardMainServerCatalog(s),
            ["AddIyuUBoardIronHive"] = s => Iyu.UBoard.IronHive.IyuUBoardIronHiveExtensions.AddIyuUBoardIronHive(s),
            ["AddIyuLowline"] = s => Iyu.Lowline.IyuLowlineServiceCollectionExtensions.AddIyuLowline(s, _ => { }),
            ["AddIyuLowline (Entity Framework)"] = s => Iyu.Lowline.EntityFrameworkCore.IyuLowlineEntityFrameworkCoreExtensions
                .AddIyuLowline<Iyu.Tests.Lowline.LowlineTestDb, Iyu.Tests.Lowline.LowlineTestRecord, Iyu.Tests.Lowline.LowlineTestTuning>(s, _ => { }),
            ["AddIyuBulkImport"] = s => Iyu.BulkImport.IyuBulkImportServiceCollectionExtensions.AddIyuBulkImport(s,
                o => o.AddTemplate(new Iyu.BulkImport.ImportTemplate("t", "t", [new("a", "A")]))),
            ["AddIyuBulkImport (Entity Framework)"] = s => Iyu.BulkImport.EntityFrameworkCore.IyuBulkImportEntityFrameworkCoreExtensions
                .AddIyuBulkImport<Iyu.Tests.BulkImport.ImportTestDb>(s, o => o.AddTemplate(new Iyu.BulkImport.ImportTemplate("t", "t", [new("a", "A")]))),
            ["AddIyuAI"] = s => Iyu.AI.IyuAIServiceCollectionExtensions.AddIyuAI(s).UseScripted(_ => "ok"),
            ["AddIyuAI (IronHive)"] = s => Iyu.AI.IronHive.IyuAIIronHiveExtensions.UseIronHive(Iyu.AI.IyuAIServiceCollectionExtensions.AddIyuAI(s),
                o => { o.BaseUrl = "https://models.example.test/v1"; o.Model = "m"; }),
            ["AddIyuAIConversations (Entity Framework)"] = s => Iyu.AI.Conversations.EntityFrameworkCore.IyuAIConversationsEntityFrameworkCoreExtensions
                .AddIyuAIConversations<Iyu.Tests.AI.ConversationDb, Iyu.Tests.AI.ConversationEntity, Iyu.Tests.AI.ConversationTurnEntity>(s),
            ["AddIyuDataQuery"] = s => Iyu.DataQuery.IyuDataQueryServiceCollectionExtensions.AddIyuDataQuery(s),
            ["AddIyuDataQueryPostgreSql"] = s => Iyu.DataQuery.PostgreSql.IyuDataQueryPostgreSqlServiceCollectionExtensions.AddIyuDataQueryPostgreSql(s,
                new Iyu.DataQuery.PostgreSql.PostgreSqlGuardOptions(), o => { o.ConnectionString = "Host=localhost"; o.ReaderPassword = "p"; }),
            ["AddIyuDataQuerySqlServer"] = s => Iyu.DataQuery.SqlServer.IyuDataQuerySqlServerServiceCollectionExtensions.AddIyuDataQuerySqlServer(s,
                new Iyu.DataQuery.SqlServer.SqlServerGuardOptions(), o => o.ConnectionString = "Server=localhost"),
            ["AddIyuDocumentQuery"] = s => Iyu.DocumentQuery.IyuDocumentQueryServiceCollectionExtensions
                .AddIyuDocumentQuery<Iyu.Tests.DocumentQuery.MemoryDocumentSource>(s),
            ["AddIyuDocumentQueryFluxIndex"] = s => Iyu.DocumentQuery.FluxIndex.IyuDocumentQueryFluxIndexServiceCollectionExtensions
                .AddIyuDocumentQueryFluxIndex(s, o => { o.ConnectionString = "Host=localhost"; o.Embedding = _ => { }; }),
            ["AddIyuNotifications"] = s => Iyu.Notifications.IyuNotificationsServiceCollectionExtensions.AddIyuNotifications(s, _ => { }),
            ["AddIyuNotifications (Entity Framework)"] = s => Iyu.Notifications.EntityFrameworkCore.IyuNotificationsEntityFrameworkCoreExtensions
                .AddIyuNotifications<Iyu.Tests.Notifications.NotifTestDb, Iyu.Tests.Notifications.NotifInboxRow,
                    Iyu.Tests.Notifications.NotifUnreachedRow, Iyu.Tests.Notifications.NotifTargetRow>(s, _ => { }),
            ["AddIyuChangeFeed"] = s => Iyu.Data.ChangeFeed.ChangeFeedServiceCollectionExtensions
                .AddIyuChangeFeed<Iyu.Tests.Data.CfContext, Iyu.Tests.Data.CfRecord>(s, o => o.Track<Iyu.Tests.Data.CfItem>()),
            ["AddIyuML"] = s => Iyu.ML.IyuMLServiceCollectionExtensions.AddIyuML(s, _ => { }),
            ["AddIyuMLEntityFramework"] = s => Iyu.ML.EntityFrameworkCore.IyuMLEntityFrameworkExtensions
                .AddIyuMLEntityFramework<Iyu.Tests.ML.MLTestDb>(s, ef => ef.Dataset<Iyu.Tests.ML.MLReading>("readings", d => d.Feature(r => r.Temperature))),
            ["AddIyuMLMainServerReadGuard"] = s => Iyu.MainServer.ML.IyuMainServerMLExtensions.AddIyuMLMainServerReadGuard(s),
        };

    /// <summary>
    /// Registration entry points this test does not measure, each with why. With <see cref="Entries"/> it covers every
    /// public <c>AddIyu…</c> method on <see cref="IServiceCollection"/> in the framework's assemblies — a new entry point
    /// fails <see cref="Every_registration_entry_point_is_measured_or_says_why_not"/> until it is put in one or the other.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotMeasured = new Dictionary<string, string>
    {
        ["AddIyuReport"] = "registers only a factory for the report engine's own type — nothing of the framework's to replace",
        ["AddIyuChat"] = "binds options from configuration and registers nothing of the framework's to replace",
    };

    [Fact]
    public void Every_registration_entry_point_is_measured_or_says_why_not()
    {
        var measured = Entries.Keys.Select(k => k.Split(' ')[0]).ToHashSet(StringComparer.Ordinal);
        var all = FrameworkAssemblies()
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t.IsAbstract && t.IsSealed)   // static classes
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.Name.StartsWith("AddIyu", StringComparison.Ordinal)
                && m.GetParameters() is [var first, ..] && first.ParameterType == typeof(IServiceCollection))
            .Select(m => m.Name)
            .ToHashSet(StringComparer.Ordinal);

        var unaccounted = all.Where(n => !measured.Contains(n) && !NotMeasured.ContainsKey(n)).Order().ToList();
        var stale = NotMeasured.Keys.Concat(measured).Where(n => !all.Contains(n)).Order().ToList();
        Assert.True(unaccounted.Count == 0 && stale.Count == 0,
            $"Not measured and not explained: {string.Join(", ", unaccounted)}. Named here but no such entry point: {string.Join(", ", stale)}.");
    }

    private static IEnumerable<Assembly> FrameworkAssemblies()
    {
        var names = typeof(ConsumerRegistrationPrecedenceTests).Assembly.GetReferencedAssemblies()
            .Where(n => n.Name is { } name && (name == "Iyu" || name.StartsWith("Iyu.", StringComparison.Ordinal)));
        return names.Select(Assembly.Load);
    }

    [Theory]
    [MemberData(nameof(EntryPoints))]
    public void The_consumers_registration_of_a_framework_contract_is_the_one_resolved(string entryPoint)
    {
        var register = Entries[entryPoint];

        var baseline = new ServiceCollection();
        register(baseline);
        var contracts = baseline
            .Where(d => d.ServiceKey is null && IsFrameworkRegistration(d) && FakeOf(d.ServiceType) is not null)
            .GroupBy(d => d.ServiceType)
            .ToList();
        Assert.True(contracts.Count > 0, $"{entryPoint} registers no framework service this test can measure.");

        var overridden = new List<string>();
        foreach (var contract in contracts)
        {
            var type = contract.Key;
            if (NotADefault.ContainsKey(type)) continue;

            var mine = FakeOf(type)!;
            var services = new ServiceCollection();
            services.AddSingleton(type, mine);
            try
            {
                register(services);
            }
            catch (InvalidOperationException)
            {
                // Refused out loud because the host already registered one ("a host describes its sources in one
                // place") — the opposite of silently winning over it.
                continue;
            }

            // Read from the registrations, as the container resolves them — the last single registration of a
            // service is the one handed out, and an enumerated contract hands out all of them — rather than by
            // resolving, which would build the framework's own services and their required ports.
            var mineIsThere = services.Any(d => d.ServiceKey is null && ReferenceEquals(d.ImplementationInstance, mine));
            var enumerated = contract.Count() > 1 || Enumerated.Contains(type)
                || type.IsGenericType && OptionsPlumbing.Contains(type.GetGenericTypeDefinition());
            var kept = enumerated
                ? mineIsThere
                : ReferenceEquals(services.Last(d => d.ServiceKey is null && d.ServiceType == type).ImplementationInstance, mine);
            if (!kept) overridden.Add(type.FullName!);
        }

        Assert.True(overridden.Count == 0,
            $"{entryPoint} registers its default over the consumer's own for: {string.Join(", ", overridden)}. " +
            "Register the default with TryAdd… (or TryAddEnumerable for an enumerated contract).");
    }

    /// <summary>
    /// A framework contract, or a framework default for some other contract (<c>IPasswordHasher&lt;IUser&gt;</c>
    /// is the framework's choice of hasher even though the interface is not its own).
    /// </summary>
    private static bool IsFrameworkRegistration(ServiceDescriptor d)
        => !d.ServiceType.IsGenericTypeDefinition && d.ServiceType.IsVisible
           && (IsFrameworkType(d.ServiceType)
               || IsFrameworkType(d.ImplementationType ?? d.ImplementationInstance?.GetType()));

    private static bool IsFrameworkType(Type? type)
        => type?.Namespace is { } ns && (ns == "Iyu" || ns.StartsWith("Iyu.", StringComparison.Ordinal));

    /// <summary>
    /// A stand-in only ever compared by reference: a proxy for an interface, an uninitialized instance of a
    /// concrete class. An abstract class or a delegate has none here, and is not measured.
    /// </summary>
    private static object? FakeOf(Type contract)
    {
        if (contract.IsInterface) return DispatchProxy.Create(contract, typeof(Unimplemented));
        if (contract.IsAbstract || typeof(Delegate).IsAssignableFrom(contract)) return null;
        return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(contract);
    }

    /// <summary>A stand-in that is only ever compared by reference, never called.</summary>
    public class Unimplemented : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException("A registration stand-in is never called.");
    }
}
