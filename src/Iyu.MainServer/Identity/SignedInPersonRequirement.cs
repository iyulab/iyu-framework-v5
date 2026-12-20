using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;

namespace Iyu.MainServer.Identity;

/// <summary>
/// Met by a person, however they signed in — and by a service client only where the endpoint asks for something more than a signed-in
/// caller. Part of the default policy <see cref="IyuIdentityServiceCollectionExtensions.AddIyuIdentity"/> sets.
/// </summary>
/// <remarks>
/// A service client's token names its owner as its subject and carries the codes it was given. Where a code is asked for, the code
/// decides. Where none is, nothing holds the client to what it was given: an endpoint that serves the caller's own things would serve it
/// its owner's. Every requirement of every policy on the endpoint is in the context, so a group that asks for a signed-in caller does not
/// shut a client out of an endpoint in it that names a code.
/// </remarks>
internal sealed class SignedInPersonRequirement : AuthorizationHandler<SignedInPersonRequirement>, IAuthorizationRequirement
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SignedInPersonRequirement requirement)
    {
        if (!context.User.HasClaim(c => c.Type == IyuIdentityClaims.ServiceClientStampClaimType)
            || context.Requirements.Any(r => r is not (SignedInPersonRequirement or DenyAnonymousAuthorizationRequirement)))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
