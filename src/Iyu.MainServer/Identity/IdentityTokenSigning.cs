using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Signs the application's own access tokens — a service client's (<see cref="ServiceClientTokenService"/>) and a
/// person's (<see cref="UserAccessTokenService"/>) — with the key and issuer the bearer scheme validates against.
/// </summary>
/// <remarks>
/// Needs no store: what a token says is decided by whoever calls this. Not public for the same reason — a token signed
/// over claims an application put together would carry whatever permissions it wrote, for as long as it lives.
/// </remarks>
internal static class IdentityTokenSigning
{
    /// <summary>
    /// The one algorithm the application signs its own tokens with — and so the only one the bearer scheme accepts.
    /// Signing and validation read this one declaration; neither leaves it to whatever the key happens to support.
    /// </summary>
    public const string Algorithm = SecurityAlgorithms.HmacSha256;

    /// <summary>
    /// A token over <paramref name="claims"/>, valid for <paramref name="lifetime"/> from <paramref name="now"/>, signed with
    /// <paramref name="opts"/>' key and issuer. <paramref name="audience"/> is the token's audience; <c>null</c> for the
    /// application's own (<see cref="IdentityTokenOptions.Audience"/>).
    /// </summary>
    public static string Sign(IdentityTokenOptions opts, IEnumerable<Claim> claims, TimeSpan lifetime, DateTimeOffset now,
        string? audience = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(opts.SigningKey));
        var creds = new SigningCredentials(key, Algorithm);
        var token = new JwtSecurityToken(opts.Issuer, audience ?? opts.Audience, claims,
            notBefore: now.UtcDateTime, expires: now.Add(lifetime).UtcDateTime, signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
