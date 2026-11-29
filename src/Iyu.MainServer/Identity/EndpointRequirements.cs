using System.Security.Claims;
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
    /// other than those <paramref name="skip"/> picks out — gathered the way the authorization middleware gathers them:
    /// named and inline policies, and requirements declared directly on the endpoint.
    /// </summary>
    public static async Task<bool> MetByAsync(HttpContext http, ClaimsPrincipal person, Func<IAuthorizationRequirement, bool> skip)
    {
        if (http.GetEndpoint() is not { } endpoint) return true;

        var metadata = endpoint.Metadata;
        var combined = await AuthorizationPolicy.CombineAsync(
            http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>(),
            metadata.GetOrderedMetadata<IAuthorizeData>(),
            metadata.GetOrderedMetadata<AuthorizationPolicy>());
        var requirements = (combined?.Requirements ?? [])
            .Concat(metadata.GetOrderedMetadata<IAuthorizationRequirementData>().SelectMany(d => d.GetRequirements()))
            .Where(r => !skip(r))
            .ToList();
        if (requirements.Count == 0) return true;

        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(person, http, requirements)).Succeeded;
    }
}
