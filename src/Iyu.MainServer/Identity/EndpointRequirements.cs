using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Iyu.MainServer.Identity;

/// <summary>
/// The authorization requirements of the endpoint being reached, checked against one principal alone — for a
/// requirement that names which authentication must have answered (<see cref="SessionCookieRequirement"/>), so that
/// the endpoint's other policies are met by that same person and not by the principal merged from every scheme asked.
/// </summary>
internal static class EndpointRequirements
{
    /// <summary>
    /// Whether <paramref name="person"/> alone meets every authorization requirement of the endpoint being reached,
    /// other than those that name a credential — gathered the way the authorization middleware gathers them:
    /// named and inline policies, and requirements declared directly on the endpoint.
    /// </summary>
    /// <remarks>
    /// A requirement that names a credential (<see cref="SessionCookieRequirement"/>, <see cref="ResourceTokenRequirement"/>) is what
    /// asks this. The middleware checks each of them on its own, and each checks the rest of the endpoint against its own person; checked
    /// from here they would ask each other without end. What is asked of them here is that they are <paramref name="person"/>'s too: an
    /// endpoint that takes two credentials acts for one person.
    /// </remarks>
    public static async Task<bool> MetByAsync(HttpContext http, ClaimsPrincipal person)
    {
        if (http.GetEndpoint() is not { } endpoint) return true;

        var metadata = endpoint.Metadata;
        var combined = await AuthorizationPolicy.CombineAsync(
            http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>(),
            metadata.GetOrderedMetadata<IAuthorizeData>(),
            metadata.GetOrderedMetadata<AuthorizationPolicy>());
        var requirements = (combined?.Requirements ?? [])
            .Concat(metadata.GetOrderedMetadata<IAuthorizationRequirementData>().SelectMany(d => d.GetRequirements()))
            .ToList();

        var credentials = requirements.Select(CredentialScheme).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        foreach (var scheme in credentials.Count > 1 ? credentials : [])
        {
            var other = await http.AuthenticateAsync(scheme);
            if (!other.Succeeded || IyuIdentityClaims.FindSubject(other.Principal!) is not { } subject
                || subject != IyuIdentityClaims.FindSubject(person))
                return false;
        }

        requirements.RemoveAll(r => CredentialScheme(r) is not null);
        if (requirements.Count == 0) return true;

        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(person, http, requirements)).Succeeded;
    }

    /// <summary>The scheme of the credential a requirement names, or <c>null</c> for one that names none.</summary>
    private static string? CredentialScheme(IAuthorizationRequirement requirement) => requirement switch
    {
        SessionCookieRequirement => CookieAuthenticationDefaults.AuthenticationScheme,
        ResourceTokenRequirement token => token.Scheme,
        _ => null,
    };
}
