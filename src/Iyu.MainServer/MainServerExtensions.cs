using System.Reflection;
using Iyu.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.OData;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Iyu.MainServer;

/// <summary>
/// Composite bootstrap for the Iyu runtime — a single entry point that wires
/// EF Core, OData, and any optional surface (GraphQL — <c>Iyu.MainServer.GraphQL</c>) into an ASP.NET Core host. Consumers register
/// entity pairs via the configuration callback, then call
/// <see cref="UseIyuMainServer"/> once the app is built.
/// </summary>
public static class MainServerExtensions
{
    /// <summary>
    /// Registers the Iyu runtime services. The <paramref name="configure"/>
    /// callback receives an <see cref="IyuMainServerOptions"/> onto which
    /// consumers (or generator-emitted registration classes) register OData
    /// entity pairs, and those of any optional surface.
    /// </summary>
    /// <typeparam name="TContext">The concrete <see cref="IyuDbContext"/> the application uses.</typeparam>
    /// <param name="services">The DI container.</param>
    /// <param name="configureDb">
    /// EF Core options configuration (provider selection, connection string,
    /// etc.). The <see cref="IyuTimestampInterceptor"/> is added automatically
    /// by <see cref="IyuDbContext.OnConfiguring"/>.
    /// </param>
    /// <param name="configure">Entity pair registration callback.</param>
    /// <returns>The same <paramref name="services"/> for chaining.</returns>
    public static IServiceCollection AddIyuMainServer<TContext>(
        this IServiceCollection services,
        Action<DbContextOptionsBuilder> configureDb,
        Action<IyuMainServerOptions> configure)
        where TContext : IyuDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureDb);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new IyuMainServerOptions();
        configure(options);
        ApplyEntityPolicies(options);

        // Maps write-path failures (unique/FK/concurrency violations, write-rule refusals, a missing
        // table, ...) to a structured error with a stable code — 409, 400, 422 or 500 by cause, instead
        // of a bare 500 — see IyuWriteExceptionHandler. Wired
        // unconditionally: it costs nothing for a consumer that never hits it, matching this
        // extension's own AddDbContext line just above.
        // The search binder runs inside the OData query pipeline, which hands it no request; the accessor is
        // how it reads what the request was refused (see IyuStringSearchBinder).
        services.AddHttpContextAccessor();
        services.AddExceptionHandler<IyuWriteExceptionHandler>();
        // SQLite reports no SQLSTATE; this names its "no such table" so the database that lacks a table is told as that.
        // It names nothing else, so it changes the answer to no other failure.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISqlStateTranslator, SqliteSqlStateTranslator>());
        services.TryAddSingleton<SqlStateReader>();
        // A problem answered under the OData route is written as an OData error, like every refusal the
        // controller makes there (see IyuODataProblemDetailsWriter).
        AddODataProblemDetailsWriter(services, new IyuODataProblemDetailsWriter(options.ODataRoutePrefix, options));
        services.AddProblemDetails();

        // The write-rule interceptor is attached here rather than in IyuDbContext.OnConfiguring
        // (where the framework's own stateless interceptors live) because rules come from DI and
        // may hold scoped dependencies — OnConfiguring cannot see the application container.
        // ISaveChangesInterceptor is not a singleton interceptor and EF does not resolve
        // application interceptors from the app container on its own, so AddDbContext's
        // (sp, options) overload is the documented seam for this.
        // Registered unconditionally: with no rules registered the interceptor is a no-op, the
        // same "costs nothing for a consumer that never hits it" posture as the exception handler.
        services.TryAddScoped<Iyu.Data.WriteRules.IyuWriteRuleInterceptor>();
        services.AddDbContext<TContext>((sp, db) =>
        {
            configureDb(db);
            db.AddInterceptors(sp.GetRequiredService<Iyu.Data.WriteRules.IyuWriteRuleInterceptor>());
            // After the write rules, so the change record describes the save the rules leave (AddIyuChangeFeed).
            if (sp.GetService<Iyu.Data.ChangeFeed.IyuChangeFeedInterceptor>() is { } changeFeed)
                db.AddInterceptors(changeFeed);
        });
        services.AddHostedService(sp => new ChangeFeedModelCheck(sp));
        services.AddHostedService<ChangeFeedPurge>();
        // Let the generic OData controller and any other consumer resolve the
        // base class IyuDbContext from DI without knowing the concrete type.
        services.AddScoped<IyuDbContext>(sp => sp.GetRequiredService<TContext>());
        // Resolved via [FromServices] on IyuODataController's write actions, not
        // constructor injection — adding a constructor parameter would break every
        // generated controller subclass, which calls only `base(context)`.
        services.AddSingleton(options.ODataModel.Registry);
        // The If-Match check for writes outside OData — the same model, ETag handler and time zone the OData
        // route writes @odata.etag with, so a version read through OData is the one a dedicated endpoint checks.
        services.TryAddSingleton(sp =>
        {
            var odata = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ODataOptions>>().Value;
            var route = odata.RouteComponents[options.ODataRoutePrefix];
            return new Iyu.Server.OData.IfMatchPrecondition(
                route.EdmModel,
                route.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.OData.Abstracts.IETagHandler>(),
                options.ODataModel.Registry,
                odata.TimeZone);
        });
        // The $search rule for endpoints outside OData (and the reference allowance the OData binder reads).
        services.TryAddTransient(sp => new Iyu.Server.OData.IyuSearch(
            options.ODataModel.Registry, sp.GetService<Microsoft.AspNetCore.Authorization.IAuthorizationService>()));

        // Authorization surface report — lets a consumer pin "no registered entity is exposed
        // without a policy" as a contract test instead of standing up an unauthorized caller per
        // (entity, surface) pair by hand. OData's provider is registered here; every other surface
        // registers its own (IIyuMainServerSurface.ConfigureServices), and enumerating providers from
        // DI is what lets a surface join without this method learning its name.
        services.AddSingleton<Iyu.Core.Authorization.IAuthorizationSurfaceProvider>(
            _ => new Iyu.Server.OData.ODataAuthorizationSurfaceProvider(options.ODataModel.Registry));
        // TryAdd: a report the consumer registered before this call is the one resolved.
        services.TryAddSingleton<Iyu.Core.Authorization.IAuthorizationSurfaceReport, AuthorizationSurfaceReport>();

        var mvc = services.AddControllers()
            .AddJsonOptions(json =>
            {
                // Enums carrying [EnumMember(Value=...)] serialize by that wire name here,
                // matching IyuEdmModelBuilder's /$data behavior (Iyu.Server.OData) so /api
                // and /$data cannot disagree on the same enum's spelling. An enum with no
                // [EnumMember] attributes falls through to the plain converter below,
                // unaffected — see EnumMemberJsonConverterFactory.CanConvert.
                json.JsonSerializerOptions.Converters.Add(new Iyu.Data.EnumMemberJsonConverterFactory());
                json.JsonSerializerOptions.Converters.Add(
                    new System.Text.Json.Serialization.JsonStringEnumConverter());
            })
            .AddOData(odata => odata
                .Select().Filter().OrderBy().Expand().Count().SetMaxTop(null)
                // No global $top ceiling: each registered set carries its own limit and page size as
                // model-bound query settings (IyuEdmModelBuilder.DefaultMaxTop / DefaultPageSize / Page).
                // $search is registered per route component (the OData query pipeline resolves
                // ISearchBinder from the per-route sub-container, not the global DI container).
                // Without a binder, $search is silently ignored and returns the full set.
                .AddRouteComponents(
                    options.ODataRoutePrefix,
                    options.ODataModel.GetEdmModel(),
                    routeServices => routeServices
                        // The binder reads the registry (a searchable reference counts only if its type is served)
                        // and the request (the references this caller may not search — IyuNavigationAuthorizationFilter).
                        .AddSingleton<Microsoft.AspNetCore.OData.Query.Expressions.ISearchBinder>(
                            _ => new Iyu.Server.OData.IyuStringSearchBinder(
                                options.ODataModel.Registry, new Microsoft.AspNetCore.Http.HttpContextAccessor()))
                        // $filter's `in` must resolve [EnumMember] wire values the way `eq` does;
                        // the stock binder does not for collection constants (see IyuFilterBinder).
                        .AddSingleton<
                            Microsoft.AspNetCore.OData.Query.Expressions.IFilterBinder,
                            Iyu.Server.OData.IyuFilterBinder>()
                        // Query-option failures are answered with the exception's stack trace
                        // unless the error serializer withholds it (see IyuODataErrorSerializer).
                        .AddSingleton<Microsoft.AspNetCore.OData.Formatter.Serialization.IODataSerializerProvider>(
                            sp => new Iyu.Server.OData.IyuODataSerializerProvider(
                                sp, options.IncludeODataErrorDetails))));

        // POST/PATCH bind the body as the read type, whose navigations are read shape, not input —
        // see IyuNavigationValidationProvider for why a required one would otherwise refuse every create.
        mvc.AddMvcOptions(o => o.ModelMetadataDetailsProviders.Add(
            new IyuNavigationValidationProvider(options.ODataModel.Registry)));

        // The generated OData controllers (concrete IyuODataController<> subclasses)
        // live alongside the entity registrations, not in the entry assembly. MVC's
        // default part discovery only walks the entry assembly's closure, so under a
        // test host (entry = testhost) or any non-standard host those controllers are
        // never found and every endpoint silently 404s. Register the assemblies that
        // plausibly host them — the TContext's assembly and the registration
        // callback's declaring assembly cover the standard method-group pattern —
        // plus any the consumer named explicitly. Deduplicated so production (where
        // discovery already found them) does not double-register controller types.
        RegisterControllerParts(mvc.PartManager, CandidateControllerAssemblies(typeof(TContext), configure, options));

        // Wire OData per-set authorization only when some registered pair actually uses
        // RestrictPolicy — the same "only pay for what you use" gate the GraphQL surface applies for
        // its own authorization bridge. AddAuthorizationCore
        // guarantees a working IAuthorizationService even for a consumer that calls
        // RestrictPolicy without ever calling AddIyuIdentity.
        // ComputeODataReach attaches the same convention on a host with no policy: the navigation check that read
        // authorization runs on is also what publishes the reach (IIyuODataReachFeature).
        if (options.ComputeODataReach
            || options.ODataModel.Registry.All.Any(
                p => p.ReadPolicy is not null || p.WritePolicy is not null || p.PropertyReadPolicies.Count > 0))
        {
            services.AddAuthorizationCore();
            mvc.AddMvcOptions(o => o.Conventions.Add(
                new IyuODataAuthorizationConvention(options.ODataModel.Registry)));
        }

        // Optional surfaces (GraphQL — Iyu.MainServer.GraphQL) wire themselves, entity policies included;
        // UseIyuMainServer maps them.
        foreach (var surface in options.Surfaces)
            surface.ConfigureServices(services, options);

        // Stash the options so UseIyuMainServer can finish the pipeline wiring.
        services.AddSingleton(options);

        // A pipeline composed by hand can leave the error responses out without anything failing — said once
        // at startup. See PipelineCompositionCheck.
        services.AddSingleton<PipelineComposition>();
        services.AddHostedService<PipelineCompositionCheck>();

        return services;
    }

    /// <summary>
    /// Places the OData route's writer ahead of the writers ASP.NET Core supplies, wherever they were registered.
    /// </summary>
    /// <remarks>
    /// The problem-details service asks writers in registration order and takes the first that can write. Appending
    /// would leave the default writer first whenever the host called <c>AddProblemDetails()</c> (or
    /// <c>AddControllers()</c>) before <c>AddIyuMainServer</c> — a common order that would silently undo this. A
    /// writer of the host's own registered earlier is still asked first: that is the host choosing a format.
    /// </remarks>
    private static void AddODataProblemDetailsWriter(IServiceCollection services, IProblemDetailsWriter writer)
    {
        var descriptor = ServiceDescriptor.Singleton(writer);
        for (var i = 0; i < services.Count; i++)
        {
            var existing = services[i];
            if (existing.ServiceType == typeof(IProblemDetailsWriter)
                && existing.ImplementationType?.Assembly.GetName().Name?.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) == true)
            {
                services.Insert(i, descriptor);
                return;
            }
        }
        services.Add(descriptor);
    }

    /// <summary>
    /// Refuses an entity policy no surface can enforce, then hands each declared one to the OData set that serves
    /// its type. Optional surfaces apply theirs in <see cref="IIyuMainServerSurface.ConfigureServices"/>.
    /// </summary>
    private static void ApplyEntityPolicies(IyuMainServerOptions options)
    {
        var registry = options.ODataModel.Registry;
        foreach (var (readType, policy) in options.EntityPolicies)
        {
            var set = registry.FindByReadType(readType);
            if (set is null && !options.Surfaces.Any(s => s.Serves(readType)))
                throw new InvalidOperationException(
                    $"Authorization is declared for '{readType.FullName}', but no surface serves it. Register its "
                    + "entity pair (options.ODataModel.AddEntityPair, or a surface's own) or remove the declaration.");
            if (set is not null)
                registry.RestrictPolicy(set.SetName, policy.Read, policy.Write, policy.Delete);
        }

        foreach (var (key, readPolicy) in options.PropertyPolicies)
        {
            var (readType, property) = key;
            var where = $"'{readType.FullName}.{property}'";
            var set = registry.FindByReadType(readType);
            if (set is null && !options.Surfaces.Any(s => s.Serves(readType)))
                throw new InvalidOperationException(
                    $"A read policy is declared for {where}, but no surface serves '{readType.FullName}'. "
                    + "Register its entity pair (options.ODataModel.AddEntityPair, or a surface's own) or remove the declaration.");
            // A policy one surface ignores is a hole in the surface that is told about it: refused unless the surface
            // says it enforces property policies.
            if (options.Surfaces.FirstOrDefault(s => s.Serves(readType) && !s.EnforcesPropertyPolicies) is { } ignoring)
                throw new InvalidOperationException(
                    $"A read policy is declared for {where}, but the surface '{ignoring.GetType().Name}' also serves "
                    + $"'{readType.FullName}' and does not enforce property policies. Leave the type off that surface "
                    + "or remove the declaration.");
            if (set is null) continue; // served only by optional surfaces, which apply it in ConfigureServices
            if (options.ODataModel.IsExcluded(readType, property))
                throw new InvalidOperationException(
                    $"A read policy is declared for {where}, but the property was removed from the model — with Exclude, or because the "
                    + "framework withholds it by default (a service client's SecretHash) — so no caller can read it. Remove one of the two.");
            registry.RestrictProperty(set.SetName, property, readPolicy);
        }
    }

    /// <summary>
    /// Completes the Iyu runtime pipeline: routing, controllers (OData), and
    /// the endpoints of any optional surface (GraphQL at <c>/graphql</c>). Call once in <c>Program.cs</c>
    /// after <c>var app = builder.Build();</c>.
    /// </summary>
    /// <remarks>
    /// It is three calls in this order — <see cref="UseIyuErrorResponses"/>, <c>UseRouting()</c>,
    /// <see cref="MapIyuMainServer"/> — and nothing else. A host that needs its own middleware at a particular
    /// place makes those three calls itself; whatever this method gains in a later release it gains in one of
    /// the two named pieces, so a pipeline composed from them does not fall behind.
    /// </remarks>
    public static WebApplication UseIyuMainServer(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseIyuErrorResponses();
        app.UseRouting();
        app.MapIyuMainServer();
        return app;
    }

    /// <summary>
    /// The middleware that gives the runtime's failures their response bodies: the exception handler that
    /// answers an unhandled exception (a write conflict as <c>409</c>, anything else as <c>500</c>), and, under
    /// the OData route, an error body for a failure that would otherwise have none — a set policy's
    /// <c>401</c>/<c>403</c>, a path that names no set (<c>404</c>), a verb nothing there answers (<c>405</c>).
    /// </summary>
    /// <remarks>
    /// Place it before <c>UseRouting()</c> and before any middleware whose failures it should answer.
    /// <see cref="UseIyuMainServer"/> calls it first; call it yourself only when composing the pipeline by hand.
    /// Left out, nothing fails loudly: the same statuses are returned with no body.
    /// </remarks>
    public static IApplicationBuilder UseIyuErrorResponses(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // First in the pipeline so it wraps everything mapped below it — the authentication/authorization
        // middleware a consumer adds before this (see RestrictPolicyEndToEndTests) runs ahead of it, which is
        // fine: this handler only cares about write-path exceptions from inside the routed action, not the
        // auth pipeline.
        app.UseExceptionHandler();

        // A failure answered with no body under the OData route — a policy's 401/403, a path that names no set
        // (404), a verb nothing serves (405) — gets an error body there too, written by the same problem-details
        // writer as every other failure on the route. Scoped to the route: the rest of the host is left as it is.
        var options = app.ApplicationServices.GetRequiredService<IyuMainServerOptions>();
        app.UseWhen(
            context => IyuODataProblemDetailsWriter.IsUnderRoute(context.Request, options.ODataRoutePrefix),
            route => route.UseStatusCodePages());
        app.ApplicationServices.GetRequiredService<PipelineComposition>().ErrorResponsesUsed = true;
        return app;
    }

    /// <summary>
    /// Maps the runtime's endpoints: the OData controllers, and the endpoints of every optional surface the
    /// host turned on (GraphQL at <c>/graphql</c>).
    /// </summary>
    /// <remarks>
    /// <see cref="UseIyuMainServer"/> calls it last; call it yourself only when composing the pipeline by hand,
    /// after <c>UseRouting()</c> and whatever middleware belongs between routing and the endpoints.
    /// </remarks>
    public static IEndpointRouteBuilder MapIyuMainServer(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapControllers();
        var options = endpoints.ServiceProvider.GetRequiredService<IyuMainServerOptions>();
        foreach (var surface in options.Surfaces)
            surface.MapEndpoints(endpoints);
        endpoints.ServiceProvider.GetRequiredService<PipelineComposition>().EndpointsMapped = true;
        return endpoints;
    }

    /// <summary>
    /// Assembles the set of assemblies that may host the OData controllers: the
    /// consumer's explicit <see cref="IyuMainServerOptions.ControllerAssemblies"/>,
    /// the <c>TContext</c> assembly, the assembly declaring the registration
    /// callback, and the one hosting OData's own <c>MetadataController</c>. The
    /// callback's assembly is a best-effort signal — it resolves to the
    /// controller-hosting assembly for the standard method-group form but to the
    /// caller for a lambda wrapper, which is exactly what
    /// <see cref="IyuMainServerOptions.ControllerAssemblies"/> exists to cover.
    /// </summary>
    private static IEnumerable<Assembly> CandidateControllerAssemblies(
        Type contextType,
        Action<IyuMainServerOptions> configure,
        IyuMainServerOptions options)
    {
        var seen = new HashSet<Assembly>();

        foreach (var asm in options.ControllerAssemblies)
        {
            if (asm is not null && seen.Add(asm))
                yield return asm;
        }

        if (seen.Add(contextType.Assembly))
            yield return contextType.Assembly;

        var callbackAssembly = configure.Method.DeclaringType?.Assembly;
        if (callbackAssembly is not null && seen.Add(callbackAssembly))
            yield return callbackAssembly;

        // $metadata and the service document are served by MetadataController, which lives in
        // OData's own assembly — never the entry assembly, so default discovery reaches it only
        // through the entry assembly's dependency graph. Under a test host that graph is the
        // runner's, so `AddRouteComponents` publishes the route and nothing answers it: an
        // integration test asking for $metadata gets a 404 that looks like a modelling mistake.
        // The same asymmetry the consumer-assembly registration above exists to remove, and the
        // dedup guard makes it free where discovery already found it.
        var metadataAssembly = typeof(Microsoft.AspNetCore.OData.Routing.Controllers.MetadataController).Assembly;
        if (seen.Add(metadataAssembly))
            yield return metadataAssembly;
    }

    /// <summary>
    /// Adds an <see cref="AssemblyPart"/> for each candidate assembly not already
    /// present in the part manager. The dedup guard is essential: adding an
    /// assembly whose controllers were already discovered would register duplicate
    /// controller types and produce ambiguous-action failures at routing time.
    /// </summary>
    private static void RegisterControllerParts(ApplicationPartManager partManager, IEnumerable<Assembly> assemblies)
    {
        var present = new HashSet<Assembly>(
            partManager.ApplicationParts.OfType<AssemblyPart>().Select(p => p.Assembly));

        foreach (var assembly in assemblies)
        {
            if (present.Add(assembly))
                partManager.ApplicationParts.Add(new AssemblyPart(assembly));
        }
    }
}
