using System.Text.RegularExpressions;

namespace Iyu.MainServer.Identity;

/// <summary>
/// The names a token resource (<see cref="IyuIdentityServiceCollectionExtensions.AddIyuTokenResource"/>) is known by:
/// the authentication scheme that accepts its tokens and the authorization policy its endpoints require.
/// </summary>
public static partial class IyuTokenResource
{
    /// <summary>The authentication scheme that accepts the tokens of <paramref name="resource"/> and nothing else.</summary>
    public static string SchemeFor(string resource) => "iyu:resource:" + resource;

    /// <summary>
    /// The authorization policy an endpoint of <paramref name="resource"/> requires: met only by a token issued for that
    /// resource — not by the session cookie, and not by the application's own bearer token.
    /// </summary>
    public static string PolicyFor(string resource) => "iyu:resource:" + resource;

    /// <summary>The audience a token for <paramref name="resource"/> carries — never the application's own.</summary>
    internal static string AudienceFor(IdentityTokenOptions options, string resource) => options.Audience + "/" + resource;

    internal static bool IsName(string? resource) => resource is { Length: > 0 } && Name().IsMatch(resource);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Name();
}

/// <summary>A registered token resource: its name, the audience its tokens carry and their default lifetime.</summary>
internal sealed record TokenResource(string Name, string Audience, TimeSpan Lifetime);
