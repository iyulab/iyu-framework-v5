using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Met by a person, however they signed in — and by a service client only where the endpoint also asks for a permission
/// code. Part of the default policy <see cref="IyuIdentityServiceCollectionExtensions.AddIyuIdentity"/> sets.
/// </summary>
/// <remarks>
/// A service client's token names the client as its subject and carries the codes it was given. Where a code is asked for, the code
/// decides. Where none is, nothing holds the client to what it was given: an endpoint meant for the people who sign in would serve a
/// client that was given nothing there. A requirement of another kind does not hold it either — an assertion, another claim, any code at
/// all — so none of them counts.
/// Every requirement of every policy on the endpoint is in the context, so a group that asks for a signed-in caller does not shut a
/// client out of an endpoint in it that names a code.
/// </remarks>
/// <param name="permissionClaimType">The claim that carries a code (<see cref="IdentityTokenOptions.PermissionClaimType"/>).</param>
internal sealed class SignedInPersonRequirement(string permissionClaimType) : AuthorizationHandler<SignedInPersonRequirement>, IAuthorizationRequirement
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SignedInPersonRequirement requirement)
    {
        if (!context.User.HasClaim(c => c.Type == IyuIdentityClaims.ServiceClientStampClaimType)
            || context.Requirements.Any(AsksForACode))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }

    private bool AsksForACode(IAuthorizationRequirement requirement)
        => requirement is ClaimsAuthorizationRequirement claims
            && claims.ClaimType == permissionClaimType
            && claims.AllowedValues?.Any() == true;
}
