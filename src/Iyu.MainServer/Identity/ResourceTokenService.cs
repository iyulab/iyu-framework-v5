using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Issues a person's token for a registered resource (<see cref="IyuIdentityServiceCollectionExtensions.AddIyuTokenResource"/>)
/// — what the application's account screen calls when the person asks for a token to give an outside client.
/// </summary>
/// <remarks>
/// <para>
/// It is issued only to a person at the application in a session cookie: the subject and the session are the cookie's, the
/// permissions are the claims source's answer now. A bearer token — the application's own or a resource token — does not
/// mint one, so a token cannot outlive or outreach the sign-in it came from. The token belongs to that session: where
/// session ends are on (<see cref="IyuIdentityServiceCollectionExtensions.AddIyuSessionEnds"/>), signing out ends it.
/// </para>
/// <para>
/// The screen that shows the token to the person, and asks before issuing one, is the application's.
/// </para>
/// </remarks>
public sealed class ResourceTokenService
{
    private readonly UserAccessTokenService _tokens;
    private readonly IReadOnlyDictionary<string, TokenResource> _resources;

    internal ResourceTokenService(UserAccessTokenService tokens, IEnumerable<TokenResource> resources)
    {
        _tokens = tokens;
        _resources = resources.ToDictionary(r => r.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// A token for <paramref name="resource"/>, for the person signed in to <paramref name="http"/>'s session cookie.
    /// </summary>
    /// <param name="http">The request of the person at the application.</param>
    /// <param name="resource">A resource registered with <c>AddIyuTokenResource</c>.</param>
    /// <param name="lifetime">How long the token lives; unset, the lifetime the resource was registered with.</param>
    /// <param name="ct">Cancels the question to the claims source.</param>
    /// <returns>
    /// The token, or <c>Ok = false</c> with <c>invalid_grant</c> when the request has no session cookie or the claims
    /// source refuses its subject.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="resource"/> was not registered.</exception>
    public async Task<TokenResult> IssueAsync(HttpContext http, string resource, TimeSpan? lifetime = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (resource is null || !_resources.TryGetValue(resource, out var registration))
            throw new ArgumentException($"No token resource '{resource}' is registered.", nameof(resource));

        var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (!session.Succeeded || session.Principal is null || IyuIdentityClaims.FindSubject(session.Principal) is not { } subject)
            return new(false, "invalid_grant", null, 0, []);

        var sessionId = session.Properties is { } properties ? SessionEndService.SessionOf(properties)?.Id : null;
        return (await _tokens.IssueWithStampAsync(subject, lifetime ?? registration.Lifetime, ct, sessionId, registration.Audience)).Token;
    }
}
