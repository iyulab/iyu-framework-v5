using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Met only by a request whose token for the resource (<see cref="IyuTokenResource.PolicyFor"/>) is valid and whose person
/// alone meets the endpoint's other authorization requirements, those that name a credential aside (<see cref="EndpointRequirements"/>).
/// </summary>
/// <remarks>
/// The policy names the resource's scheme, but when an endpoint carries another policy too — a permission's, which lists
/// the session cookie and the application's bearer scheme — ASP.NET Core asks the union of their schemes and merges what
/// they answer. Without this requirement the cookie or the application's own token would meet the merged policy on the
/// resource's endpoint, and a resource token beside another account's cookie would borrow that account's permissions. A
/// requirement is combined the other way — every one must be met — so this one cannot be widened by composition
/// (<see cref="SessionCookieRequirement"/> does the same for the session cookie).
/// </remarks>
internal sealed record ResourceTokenRequirement(string Scheme) : IAuthorizationRequirement;

internal sealed class ResourceTokenRequirementHandler : AuthorizationHandler<ResourceTokenRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ResourceTokenRequirement requirement)
    {
        if (context.Resource is not HttpContext http) return;
        var token = await http.AuthenticateAsync(requirement.Scheme);
        if (token.Succeeded && await EndpointRequirements.MetByAsync(http, token.Principal!))
            context.Succeed(requirement);
    }
}
