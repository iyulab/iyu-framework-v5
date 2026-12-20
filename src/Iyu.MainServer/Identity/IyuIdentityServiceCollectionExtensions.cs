using System.Text;
using Iyu.Core.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using JwtSecurityToken = System.IdentityModel.Tokens.Jwt.JwtSecurityToken;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Wires the identity runtime into DI. <see cref="AddIyuIdentity"/> is the core every host uses — cookie + JWT bearer
/// dual-scheme authentication, per-permission authorization policies from a catalog, and the services that open a
/// person's session (cookie or access token) from the application's <see cref="IUserClaimsSource"/>. Each further
/// surface is turned on by its own call and asks for its own store: <see cref="AddIyuServiceClients"/>
/// (<see cref="IServiceClientStore"/>), <see cref="AddIyuUserCredentials"/> (<see cref="IUserCredentialStore"/>),
/// <see cref="AddIyuRefreshTokens"/> (<see cref="IRefreshTokenStore"/>), <see cref="AddIyuExternalSignIn"/>
/// (<see cref="IExternalLoginResolver"/>), <see cref="AddIyuSessionEnds"/>
/// (<see cref="ISessionEndStore"/>).
/// </summary>
public static class IyuIdentityServiceCollectionExtensions
{
    /// <summary>Named authorization policy for the service-client management endpoints: met only by a request that
    /// carries a session cookie (a person at the application), never by a bearer token — a person's or a service
    /// client's — even when another policy on the same endpoint accepts bearer tokens.</summary>
    public const string CookiePolicyName = "iyu:identity:cookie";

    /// <param name="services">The service collection.</param>
    /// <param name="tokenOptions">Signing key, issuer, audience and lifetimes.</param>
    /// <param name="permissionCatalog">Every permission code the application uses. Each becomes an authorization policy
    /// of the same name.</param>
    /// <param name="permissionClaimType">The claim type permission codes travel in.</param>
    /// <param name="permissionImplications">Codes that also count as holding others — <c>new("orders.write",
    /// "orders.read")</c> lets an <c>orders.write</c> holder satisfy the <c>orders.read</c> policy without being given
    /// <c>orders.read</c> too. Transitive; every code named must be in the catalog. See <see cref="PermissionHierarchy"/>.</param>
    public static IServiceCollection AddIyuIdentity(
        this IServiceCollection services,
        IdentityTokenOptions tokenOptions,
        IEnumerable<string> permissionCatalog,
        string permissionClaimType = "perm",
        IEnumerable<PermissionImplication>? permissionImplications = null)
    {
        ArgumentNullException.ThrowIfNull(tokenOptions);
        ArgumentNullException.ThrowIfNull(permissionCatalog);
        var catalog = permissionCatalog.Distinct(StringComparer.Ordinal).ToList();
        var hierarchy = new PermissionHierarchy(catalog, permissionImplications ?? []);
        if (string.IsNullOrEmpty(tokenOptions.SigningKey) ||
            System.Text.Encoding.UTF8.GetByteCount(tokenOptions.SigningKey) < 32)
            throw new ArgumentException(
                "IdentityTokenOptions.SigningKey must be at least 32 bytes (256 bits) for HS256.",
                nameof(tokenOptions));
        if (tokenOptions.SessionRevalidationInterval < TimeSpan.Zero)
            throw new ArgumentException(
                "IdentityTokenOptions.SessionRevalidationInterval cannot be negative. TimeSpan.Zero re-reads a "
                + "session's claims on every request.",
                nameof(tokenOptions));

        tokenOptions.PermissionClaimType = permissionClaimType;
        services.AddSingleton(tokenOptions);
        services.AddSingleton(hierarchy);
        // TryAdd, not Add — see the same call in Iyu.FileServer's gateway registration: a host that
        // registered its own TimeProvider first would otherwise have it silently replaced here,
        // which is what token expiry and secret-rotation timestamps are read from.
        services.TryAddSingleton(TimeProvider.System);

        // A person's session is assembled from the app's claims source, not by hand — see UserSessionService.
        // The source is the app's to register; a host without one is refused at startup.
        services.TryAddScoped<UserSessionService>();
        services.TryAddScoped<UserAccessTokenService>();
        services.AddHostedService<UserClaimsSourceGuard>();
        // A store registered for a surface that was never turned on — refuse to start that way. See IdentitySurfaceGuard.
        services.AddHostedService<IdentitySurfaceGuard>();

        // Cookie sessions are only as durable as the Data Protection key ring that seals them — refuse to start
        // where that ring would be lost with the container. See CookieKeyRingValidator.
        services.AddSingleton<IValidateOptions<KeyManagementOptions>, CookieKeyRingValidator>();
        services.AddOptions<KeyManagementOptions>().ValidateOnStart();

        // The session cookie is also the default sign-in scheme, which is where an external sign-in handler puts
        // the identity it receives unless told otherwise — refuse to start that way. See ExternalSignInSchemeGuard.
        services.AddHostedService<ExternalSignInSchemeGuard>();

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(tokenOptions.SigningKey));
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(opts =>
            {
                opts.Cookie.HttpOnly = true;
                opts.SlidingExpiration = true;
                opts.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                opts.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                // A session is re-read from the claims source while it lives — see UserSessionService. Whether one
                // is due is decided from the cookie alone; the scoped service is resolved only when it is. Where
                // session ends are on, a session is first asked whether it — or the external session it was opened
                // from — has ended: on every request, since nothing else would notice. See SessionEndService.
                opts.Events.OnValidatePrincipal = ctx => ValidateSessionAsync(ctx, tokenOptions);
            })
            .AddJwtBearer(opts => ConfigureBearer(opts, tokenOptions, key, tokenOptions.Audience));

        services.AddSingleton<IAuthorizationHandler>(SessionCookieRequirement.Instance);
        services.AddAuthorization(opts =>
        {
            // A code's policy is met by the code itself or by any code that implies it.
            foreach (var perm in catalog)
                opts.AddPolicy(perm, p => p
                    .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme, JwtBearerDefaults.AuthenticationScheme)
                    .RequireClaim(permissionClaimType, hierarchy.SatisfiedBy(perm)));
            // The scheme says which handler to ask; the requirement says the cookie must be what answered — schemes of
            // several policies are unioned, requirements are not (SessionCookieRequirement).
            opts.AddPolicy(CookiePolicyName, p => p
                .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(SessionCookieRequirement.Instance));
            opts.FallbackPolicy = new AuthorizationPolicyBuilder(
                    CookieAuthenticationDefaults.AuthenticationScheme, JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser().Build();
            // What a bare RequireAuthorization() asks for — every module's routes among them. Left as the platform's, it names
            // no scheme and so asks the default one, the cookie: a person's token would open an endpoint that asks for nothing and
            // be refused by one that asks for a signed-in caller. A service client is let in by a code, not by having signed in
            // (SignedInPersonRequirement). A policy the application chose is its own.
            if (IsPlatformDefault(opts.DefaultPolicy))
                opts.DefaultPolicy = new AuthorizationPolicyBuilder(opts.FallbackPolicy).AddRequirements(new SignedInPersonRequirement(permissionClaimType)).Build();
        });
        return services;
    }

    /// <summary>The default policy nobody has set: an authenticated user, by whichever scheme is the default.</summary>
    private static bool IsPlatformDefault(AuthorizationPolicy policy)
        => policy.AuthenticationSchemes.Count == 0 && policy.Requirements is [DenyAnonymousAuthorizationRequirement];

    /// <summary>
    /// The one way this application's bearer tokens are validated — its own scheme, and each resource's
    /// (<see cref="AddIyuTokenResource"/>), which differ only in the audience they accept.
    /// </summary>
    private static void ConfigureBearer(JwtBearerOptions opts, IdentityTokenOptions tokenOptions, SecurityKey key, string audience)
    {
        opts.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = tokenOptions.Issuer,
            ValidateAudience = true, ValidAudience = audience,
            ValidateIssuerSigningKey = true, IssuerSigningKey = key,
            // Only the algorithm the application signs with — declared, not left to what the key accepts
            // (another HMAC under the same key, or a key of another kind added later).
            ValidAlgorithms = [IdentityTokenSigning.Algorithm], RequireSignedTokens = true,
            ValidateLifetime = true,
        };
        // A token was signed before whatever happened to its client, its session or its account since. This is
        // where they meet: a service client's token against its client (ServiceClientTokenValidator), a
        // person's token against its session where session ends are on (SessionEndService), and — where the
        // application asks for it — against the account (UserSessionService). The event is always attached:
        // whether session ends are on is known per request, not when this runs.
        opts.Events = new JwtBearerEvents
        {
            OnTokenValidated = async ctx =>
            {
                if (tokenOptions.ValidateServiceClientTokens) await ValidateServiceClientTokenAsync(ctx);
                if (ctx.Result is null) await ValidateTokenSessionAsync(ctx);
                if (ctx.Result is null && tokenOptions.ValidateUserAccessTokens) await ValidateUserAccessTokenAsync(ctx);
            },
        };
    }

    private static async Task ValidateServiceClientTokenAsync(TokenValidatedContext ctx)
    {
        // Only AddIyuServiceClients registers the validator. Without it no service-client token
        // is issued here, so one that carries the stamp is refused rather than waved through.
        if (ctx.HttpContext.RequestServices.GetService<ServiceClientTokenValidator>() is not { } validator)
        {
            if (ctx.Principal!.HasClaim(c => c.Type == IyuIdentityClaims.ServiceClientStampClaimType))
                ctx.Fail("Service clients are not turned on in this application.");
            return;
        }
        var reason = await validator.RejectionAsync(ctx.Principal!, ctx.HttpContext.RequestAborted);
        if (reason is not null)
            ctx.Fail("The service client behind this token has been revoked, rotated or re-scoped.");
    }

    private static async Task ValidateUserAccessTokenAsync(TokenValidatedContext ctx)
    {
        // A service client's token is its client's, not a person's — it was checked above, or is not checked at all.
        if (ctx.Principal!.HasClaim(c => c.Type == IyuIdentityClaims.ServiceClientStampClaimType)) return;

        var sessions = ctx.HttpContext.RequestServices.GetRequiredService<UserSessionService>();
        if (await sessions.AccessTokenRefusalAsync(ctx.Principal!, ctx.HttpContext.RequestAborted) is { } refusal)
            ctx.Fail(refusal);
    }

    private static Task RevalidateIfDue(CookieValidatePrincipalContext ctx, IdentityTokenOptions options)
        => UserSessionService.IsRevalidationDue(ctx, options)
            ? ctx.HttpContext.RequestServices.GetRequiredService<UserSessionService>().RevalidateAsync(ctx, options)
            : Task.CompletedTask;

    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext ctx, IdentityTokenOptions options)
    {
        // Only AddIyuSessionEnds registers the service. Without it nothing records an end to ask about — and a cookie
        // that names no session has nothing to ask.
        if (SessionEndService.NamesASession(ctx.Properties)
            && ctx.HttpContext.RequestServices.GetService<SessionEndService>() is { } ends
            && await ends.EndIfEndedAsync(ctx))
            return;
        await RevalidateIfDue(ctx, options);
    }

    private static async Task ValidateTokenSessionAsync(TokenValidatedContext ctx)
    {
        // A token names its session when it was issued with a refresh token (UserTokenService) or for a resource
        // (ResourceTokenService) — and, for a resource, the external provider's session behind the sign-in, when there is
        // one. One issued on its own names none and has nothing to ask.
        string? Payload(string name) => ctx.SecurityToken switch
        {
            JsonWebToken jwt when jwt.TryGetPayloadValue<string>(name, out var value) => value,
            JwtSecurityToken jwt => jwt.Payload.TryGetValue(name, out var value) ? value as string : null,
            _ => null,
        };
        var sessionId = Payload(IyuIdentityClaims.SessionIdClaimType);
        var provider = Payload(IyuIdentityClaims.ProviderClaimType);
        if ((string.IsNullOrEmpty(sessionId) && string.IsNullOrEmpty(provider))
            || ctx.HttpContext.RequestServices.GetService<SessionEndService>() is not { } ends)
            return;
        var ct = ctx.HttpContext.RequestAborted;
        if (await ends.HasTokenSessionEndedAsync(sessionId, ct))
            ctx.Fail("The session this token belongs to has ended.");
        else if (await ends.HasTokenProviderSessionEndedAsync(provider, Payload(IyuIdentityClaims.ProviderSessionIdClaimType), ct))
            ctx.Fail("The external session this token's sign-in was opened from has ended.");
    }

    /// <summary>
    /// Turns on refresh tokens for people: registers <see cref="UserTokenService"/>, which the app's own
    /// sign-in endpoint calls, and makes <c>POST /api/auth/token</c> accept <c>grant_type=refresh_token</c>.
    /// </summary>
    /// <remarks>
    /// The app registers <see cref="IRefreshTokenStore"/> itself, with whatever lifetime its storage needs
    /// (<see cref="IUserClaimsSource"/> is already required by <see cref="AddIyuIdentity"/>). A missing store
    /// is a startup error under service-provider validation (on by default in Development), and otherwise an
    /// <see cref="InvalidOperationException"/> naming it the first time the service is resolved. Apps that do
    /// not call this need no store: the grant answers <c>unsupported_grant_type</c>.
    /// </remarks>
    public static IServiceCollection AddIyuRefreshTokens(this IServiceCollection services)
    {
        services.TryAddScoped<UserTokenService>();
        return services;
    }

    /// <summary>
    /// Turns on service clients — machine credentials a person issues under their own permissions: registers
    /// <see cref="ServiceClientService"/> and <see cref="ServiceClientTokenService"/>, makes <c>POST /api/auth/token</c>
    /// accept <c>grant_type=client_credentials</c>, has <see cref="IdentityEndpointRouteExtensions.MapIyuIdentity"/> map
    /// the owner's management endpoints (<c>/api/service-clients</c>), and checks every service-client token against the
    /// store while it lives (<see cref="IdentityTokenOptions.ValidateServiceClientTokens"/>).
    /// </summary>
    /// <remarks>
    /// The app registers <see cref="IServiceClientStore"/> itself. A host that registers that store without calling this
    /// is refused at startup — the grant would answer <c>unsupported_grant_type</c> and the management endpoints would not
    /// exist, which reads the same as a credential that stopped working.
    /// </remarks>
    public static IServiceCollection AddIyuServiceClients(this IServiceCollection services)
    {
        services.TryAddScoped<ServiceClientTokenService>();
        services.TryAddScoped<ServiceClientService>();
        services.AddMemoryCache();
        services.TryAddScoped<ServiceClientTokenValidator>();
        return services;
    }

    /// <summary>
    /// Turns on the local password check: registers <see cref="UserCredentialService"/>, which the app's own sign-in
    /// endpoint calls before opening the session.
    /// </summary>
    /// <remarks>
    /// The app registers <see cref="IUserCredentialStore"/> itself. The hasher is ASP.NET Core Identity's
    /// <see cref="PasswordHasher{TUser}"/> unless the app registers its own <see cref="IPasswordHasher{TUser}"/> of
    /// <see cref="IUser"/>, before or after this call — which it must when its stored hashes are in another format.
    /// </remarks>
    public static IServiceCollection AddIyuUserCredentials(this IServiceCollection services)
    {
        services.TryAddSingleton<IPasswordHasher<IUser>, PasswordHasher<IUser>>();
        services.TryAddScoped<UserCredentialService>();
        return services;
    }

    /// <summary>
    /// Turns on sign-in through external providers: a cookie scheme of its own holds what a provider said until the
    /// application has decided which local account that is, and <see cref="IdentityEndpointRouteExtensions.MapIyuExternalSignIn"/>
    /// maps the endpoints that start a sign-in and complete it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The application still registers each provider's handler — <c>AddOpenIdConnect("oidc", …)</c> and the like — and
    /// its <see cref="IExternalLoginResolver"/> (a host without one is refused at startup). A handler needs no
    /// <c>SignInScheme</c>: <see cref="IyuExternalSignInDefaults.AuthenticationScheme"/> becomes the default sign-in
    /// scheme, which is where remote handlers put what they receive — never the session cookie.
    /// </para>
    /// <para>
    /// The same default means a <c>HttpContext.SignInAsync(principal)</c> that names no scheme lands there too, not in the
    /// session. A person's session is opened by <see cref="UserSessionService.SignInAsync"/>, which names its scheme.
    /// Signing out keeps the session cookie as its default, so a <c>SignOutAsync()</c> that names no scheme still ends
    /// the session.
    /// </para>
    /// <para>
    /// The external cookie lives five minutes — long enough to come back from the provider — and is removed by the
    /// completion endpoint whatever its outcome.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddIyuExternalSignIn(this IServiceCollection services)
    {
        services.AddAuthentication(o =>
            {
                o.DefaultSignInScheme = IyuExternalSignInDefaults.AuthenticationScheme;
                // Signing out falls back to the sign-in default when it has none of its own — without this, an
                // application's SignOutAsync() that names no scheme would end the external cookie and leave the session.
                o.DefaultSignOutScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddCookie(IyuExternalSignInDefaults.AuthenticationScheme, o =>
            {
                o.Cookie.Name = ".Iyu.External";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
                o.SlidingExpiration = false;
                // Nothing challenges this scheme; if something did, it answers with a status rather than a login page.
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
            });
        services.AddHostedService<ExternalLoginResolverGuard>();
        return services;
    }

    /// <summary>
    /// Makes the end of a session stick: registers <see cref="SessionEndService"/>, so that signing out, signing in
    /// again, revoking a refresh token, or the end of the provider's session a session was opened from is recorded —
    /// and asked about every time a session cookie or an access token naming that session is presented.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without it, signing out removes the browser's cookie and revoking a refresh token stops the next refresh, and
    /// that is all: a copy of the cookie, or an access token already issued, is accepted until it expires.
    /// </para>
    /// <para>
    /// The app registers <see cref="ISessionEndStore"/> itself — its own, or
    /// <see cref="DistributedCacheSessionEndStore"/> over its distributed cache. A host that calls this without
    /// a store is refused at startup, and so is one that registers a store without calling this.
    /// </para>
    /// <para>
    /// The application's own sign-outs are recorded by the framework. What tells the application that a provider's
    /// session ended — an OpenID Connect back-channel logout notice, or a channel of the application's own — calls
    /// <see cref="SessionEndService.EndProviderSessionAsync"/>.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddIyuSessionEnds(this IServiceCollection services)
    {
        services.TryAddScoped<SessionEndService>();
        services.AddHostedService<SessionEndStoreGuard>();
        return services;
    }

    /// <summary>
    /// Turns on a person's tokens bound to one named resource — a surface of this application that an outside client
    /// (an agent, a desktop tool) uses in the person's name, and that the person's other paths must not open to it.
    /// Registers <see cref="ResourceTokenService"/>, which issues them, an authentication scheme that accepts only them
    /// (<see cref="IyuTokenResource.SchemeFor"/>) and a policy that names that scheme alone
    /// (<see cref="IyuTokenResource.PolicyFor"/>) for the resource's endpoints to require.
    /// </summary>
    /// <param name="services">The service collection, after <see cref="AddIyuIdentity"/>.</param>
    /// <param name="resource">The resource's name: lower-case letters, digits and hyphens.</param>
    /// <param name="lifetime">How long a token for it lives unless the issuer asks for less or more.</param>
    /// <remarks>
    /// <para>
    /// The token's audience is the resource's (<c>{Audience}/{resource}</c>), not the application's. The application's
    /// bearer scheme accepts its own audience only, so the token is refused wherever that scheme guards — every policy
    /// the application builds, the fallback policy, every permission's policy — without any of them knowing the resource
    /// exists. Only an endpoint that requires <see cref="IyuTokenResource.PolicyFor"/> admits it, and that policy admits
    /// nothing else: not the session cookie, not the application's own token.
    /// </para>
    /// <para>
    /// It carries the person's own permissions, assembled from <see cref="IUserClaimsSource"/> when it is issued; what it
    /// narrows is where it is accepted. It is validated like the application's own tokens — its session's end and, where
    /// <see cref="IdentityTokenOptions.ValidateUserAccessTokens"/> is on, the account. There is no refresh token for it.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddIyuTokenResource(this IServiceCollection services, string resource, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!IyuTokenResource.IsName(resource))
            throw new ArgumentException(
                $"'{resource}' is not a resource name: use lower-case letters, digits and hyphens.", nameof(resource));
        if (lifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "Lifetime must be positive.");
        var tokenOptions = services.LastOrDefault(d => d.ServiceType == typeof(IdentityTokenOptions))?.ImplementationInstance
            as IdentityTokenOptions
            ?? throw new InvalidOperationException($"Call {nameof(AddIyuIdentity)} before {nameof(AddIyuTokenResource)}.");
        if (services.Any(d => d.ServiceType == typeof(TokenResource) && (d.ImplementationInstance as TokenResource)?.Name == resource))
            throw new InvalidOperationException($"The token resource '{resource}' is already registered.");

        var registration = new TokenResource(resource, IyuTokenResource.AudienceFor(tokenOptions, resource), lifetime);
        services.AddSingleton(registration);
        if (lifetime > tokenOptions.LongestResourceTokenLifetime) tokenOptions.LongestResourceTokenLifetime = lifetime;
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, ResourceTokenRequirementHandler>());
        services.TryAddScoped(sp => new ResourceTokenService(
            sp.GetRequiredService<UserAccessTokenService>(), sp.GetServices<TokenResource>()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(tokenOptions.SigningKey));
        var scheme = IyuTokenResource.SchemeFor(resource);
        services.AddAuthentication().AddJwtBearer(scheme, opts => ConfigureBearer(opts, tokenOptions, key, registration.Audience));
        // The scheme says which handler to ask; the requirement says the resource's token must be what answered, and that
        // its person alone meets the endpoint's other policies — schemes of several policies are unioned, requirements
        // are not (ResourceTokenRequirement).
        services.AddAuthorization(opts => opts.AddPolicy(IyuTokenResource.PolicyFor(resource), p => p
            .AddAuthenticationSchemes(scheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new ResourceTokenRequirement(scheme))));
        return services;
    }
}
