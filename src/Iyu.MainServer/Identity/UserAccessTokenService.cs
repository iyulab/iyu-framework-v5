using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Logging;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Issues a person's access token — the bearer counterpart of <see cref="UserSessionService.SignInAsync"/>, for a
/// client that cannot hold a cookie and does not use refresh tokens.
/// </summary>
/// <remarks>
/// <para>
/// The application still decides who the person is (a password it checked, an external provider's identity it
/// matched to an account) and then calls <see cref="IssueAsync"/> with that account's subject. The token is
/// assembled here, the same way a session cookie and a refreshed token are: the claims
/// <see cref="IUserClaimsSource"/> answers for the subject, and <c>sub</c> written from the subject. Nothing here
/// checks a credential.
/// </para>
/// <para>
/// <b>An access token issued here cannot be taken back on its own.</b> It names no session, so neither signing out
/// nor revoking ends it; a person deactivated after it was issued keeps using it until it expires, unless the
/// application checks every token against the account (<see cref="IdentityTokenOptions.ValidateUserAccessTokens"/>).
/// Keep it short, or use <see cref="UserTokenService"/> — a refresh asks the source again, and revoking its refresh
/// token ends its access tokens too where session ends are on — for a client that stays signed in.
/// </para>
/// <para>
/// Registered by <see cref="IyuIdentityServiceCollectionExtensions.AddIyuIdentity"/>; it needs nothing beyond the
/// claims source every host already registers.
/// </para>
/// <para>
/// There is no public way to sign a person's token over claims the caller put together: nothing re-reads a bearer
/// token while it lives, so such a token would carry whatever permissions the caller wrote, for as long as it lasts.
/// </para>
/// </remarks>
public sealed class UserAccessTokenService
{
    private readonly IUserClaimsSource _claims;
    private readonly IdentityTokenOptions _opts;
    private readonly TimeProvider _clock;
    private readonly ILogger<UserAccessTokenService> _log;

    public UserAccessTokenService(IUserClaimsSource claims, IdentityTokenOptions opts, TimeProvider clock,
        ILogger<UserAccessTokenService> log)
    {
        _claims = claims; _opts = opts; _clock = clock; _log = log;
    }

    /// <summary>
    /// An access token for <paramref name="subject"/>, carrying the claims the source answers.
    /// </summary>
    /// <param name="subject">The account the application authenticated; the token's <c>sub</c>.</param>
    /// <param name="lifetime">
    /// How long the token is valid. Unset, <see cref="IdentityTokenOptions.UserAccessTokenLifetime"/>, or
    /// <see cref="IdentityTokenOptions.Lifetime"/> when that is unset too. A longer one serves a client that works
    /// offline and cannot come back for another — at the price stated on this type.
    /// </param>
    /// <param name="ct">Cancels the question to the claims source.</param>
    /// <returns>
    /// The token, or — when the source refuses the subject — <c>Ok = false</c> with <c>invalid_grant</c> and no token.
    /// </returns>
    public async Task<TokenResult> IssueAsync(string subject, TimeSpan? lifetime = null, CancellationToken ct = default)
        => (await IssueWithStampAsync(subject, lifetime, ct)).Token;

    /// <summary>
    /// <see cref="IssueAsync"/>, and the security stamp the source answered with the claims — what a refresh
    /// token issued alongside is opened under.
    /// </summary>
    /// <param name="subject">The account.</param>
    /// <param name="lifetime">See <see cref="IssueAsync"/>.</param>
    /// <param name="sessionId">
    /// The session the token belongs to (<see cref="IyuIdentityClaims.SessionIdClaimType"/>) — a refresh token's
    /// sign-in; <c>null</c> for a token issued on its own.
    /// </param>
    /// <param name="ct">Cancels the question to the claims source.</param>
    /// <param name="audience">
    /// The audience the token carries — a token resource's (<see cref="ResourceTokenService"/>); <c>null</c> for the
    /// application's own.
    /// </param>
    /// <param name="providerSession">
    /// The external provider's session the sign-in was opened from, when there is one — the token is ended with it.
    /// </param>
    internal async Task<(TokenResult Token, string? SecurityStamp)> IssueWithStampAsync(
        string subject, TimeSpan? lifetime, CancellationToken ct, string? sessionId = null, string? audience = null,
        SessionKey? providerSession = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (lifetime is { } requested && requested <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lifetime), requested, "Lifetime must be positive.");

        var claims = await _claims.GetClaimsAsync(subject, ct);
        if (claims is null)
        {
            _log.LogWarning("access token refused for {Subject}: the claims source declined the subject", subject);
            return (new(false, "invalid_grant", null, 0, []), null);
        }

        // The subject is written here, not left to the source: a token and a cookie opened for the same person
        // then name them the same way, whatever the source answered.
        var assembled = IyuIdentityClaims.ForSubject(claims, subject, JwtRegisteredClaimNames.Sub).ToList();
        if (sessionId is not null)
        {
            // The session is the framework's to name, like the subject: a source's claim of that name would make the
            // token belong to a session it was not issued in.
            assembled.RemoveAll(c => c.Type == IyuIdentityClaims.SessionIdClaimType);
            assembled.Add(new(IyuIdentityClaims.SessionIdClaimType, sessionId));
        }
        // Like the session: the framework's to name, never carried over from the source's answer.
        assembled.RemoveAll(c => c.Type is IyuIdentityClaims.ProviderClaimType or IyuIdentityClaims.ProviderSessionIdClaimType);
        if (providerSession is { Provider: { } provider } external)
        {
            assembled.Add(new(IyuIdentityClaims.ProviderClaimType, provider));
            assembled.Add(new(IyuIdentityClaims.ProviderSessionIdClaimType, external.Id));
        }
        var effective = lifetime ?? _opts.UserAccessTokenLifetime ?? _opts.Lifetime;
        if (effective <= TimeSpan.Zero)
            throw new InvalidOperationException(
                $"{nameof(IdentityTokenOptions)}.{nameof(IdentityTokenOptions.UserAccessTokenLifetime)} (or "
                + $"{nameof(IdentityTokenOptions.Lifetime)}) must be positive.");

        var jwt = IdentityTokenSigning.Sign(_opts, assembled, effective, _clock.GetUtcNow(), audience);
        var permissions = assembled.Where(c => c.Type == _opts.PermissionClaimType).Select(c => c.Value).ToArray();
        return (new(true, null, jwt, (int)effective.TotalSeconds, permissions),
            IyuIdentityClaims.FindSecurityStamp(assembled));
    }
}
