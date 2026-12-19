using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Iyu.Shared;

/// <summary>
/// Adds a package's tables to the model of a context whose source is not edited. It wraps whatever builds the model instead of
/// replacing it, so the tables of several packages — and the customizer of the context's provider — add up, in any order.
/// </summary>
/// <typeparam name="TPackage">A type of the package. EF Core keeps one extension for each full type name, whatever the assembly, so
/// without it the copies compiled into two packages would be one.</typeparam>
/// <param name="call">The options call that added this, named in the refusals below.</param>
/// <param name="apply">Maps the tables. The same for every context the package serves.</param>
/// <param name="instead">What a host calls from its own customizer instead.</param>
internal sealed class ModelTablesExtension<TPackage>(string call, Action<ModelBuilder> apply, string instead) : IDbContextOptionsExtension
{
    public DbContextOptionsExtensionInfo Info => new ExtensionInfo(this, call);

    /// <summary>Adds the tables of <paramref name="apply"/> to the options; a second call for the same package changes nothing.</summary>
    internal static DbContextOptionsBuilder AddTo(DbContextOptionsBuilder options, string call, Action<ModelBuilder> apply, string instead)
    {
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new ModelTablesExtension<TPackage>(call, apply, instead));
        return options;
    }

    public void ApplyServices(IServiceCollection services)
    {
        // A provider that is configured later registers its customizer only when there is none, so the one wrapped here is the
        // provider's when it came first and the relational one — what every relational provider uses — when it did not.
        var wrapped = services.LastOrDefault(s => s.ServiceType == typeof(IModelCustomizer));
        if (wrapped is not null) services.Remove(wrapped);
        services.AddSingleton<IModelCustomizer>(provider => new AddingCustomizer(Resolve(provider, wrapped), apply));
    }

    /// <summary>Refuses options under which the tables would be left out without a word.</summary>
    public void Validate(IDbContextOptions options)
    {
        var core = options.FindExtension<CoreOptionsExtension>();
        if (core?.ReplacedServices?.Keys.Any(k => k.Item1 == typeof(IModelCustomizer)) == true)
            throw new InvalidOperationException(
                $"{call} cannot add its tables: the context's options replace IModelCustomizer, which builds the model instead. " +
                $"Call {instead} from that customizer and leave {call} out.");
        if (core?.InternalServiceProvider is not null)
            throw new InvalidOperationException(
                $"{call} cannot add its tables to a context that uses UseInternalServiceProvider. Call {instead} in OnModelCreating instead.");
    }

    private static IModelCustomizer Resolve(IServiceProvider provider, ServiceDescriptor? wrapped) => wrapped switch
    {
        null => ActivatorUtilities.CreateInstance<RelationalModelCustomizer>(provider),
        { ImplementationInstance: IModelCustomizer instance } => instance,
        { ImplementationFactory: { } factory } => (IModelCustomizer)factory(provider),
        _ => (IModelCustomizer)ActivatorUtilities.CreateInstance(provider, wrapped.ImplementationType!),
    };

    private sealed class AddingCustomizer(IModelCustomizer inner, Action<ModelBuilder> apply) : IModelCustomizer
    {
        public void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            inner.Customize(modelBuilder, context);
            apply(modelBuilder);
        }
    }

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension, string call) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;

        public override string LogFragment => call + " ";

        public override int GetServiceProviderHashCode() => 0;

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) => debugInfo["Iyu:" + call] = "1";
    }
}
