using Microsoft.AspNetCore.Http;

namespace Iyu.Shared;

/// <summary>
/// How an endpoint of the family says no where no protocol decides it (OData, OAuth and GraphQL do): Problem Details
/// with a <c>code</c> to branch on. Compiled into each package as source, so none depends on another for it.
/// </summary>
internal static class RouteRefusal
{
    /// <summary>403 — the request was started by another site.</summary>
    internal const string CrossSite = "cross_site";

    /// <summary>415 — the body is not JSON.</summary>
    internal const string NotJson = "not_json";

    /// <summary>400 — the body is JSON, or should be, and is not what the route reads.</summary>
    internal const string InvalidBody = "invalid_body";

    /// <summary>413 — the body is over the route's limit.</summary>
    internal const string TooLarge = "too_large";

    /// <summary>404 — it is not there, or the caller may not know that it is.</summary>
    internal const string NotFound = "not_found";

    /// <summary>403 — the caller may not do this.</summary>
    internal const string Forbidden = "forbidden";

    /// <summary>401 — nobody is signed in.</summary>
    internal const string NotSignedIn = "not_signed_in";

    /// <param name="status">The status code.</param>
    /// <param name="code">What a client branches on: snake_case, part of the contract.</param>
    /// <param name="detail">A sentence for people, which may change; null when the code says it all.</param>
    /// <param name="more">What else the caller needs, as further members of the body.</param>
    internal static IResult Of(int status, string code, string? detail = null, params (string Name, object? Value)[] more)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        foreach (var (name, value) in more) extensions[name] = value;
        return Results.Problem(detail, statusCode: status, extensions: extensions);
    }

    internal static IResult FromAnotherSite() => Of(StatusCodes.Status403Forbidden, CrossSite);

    internal static IResult BodyNotJson() => Of(StatusCodes.Status415UnsupportedMediaType, NotJson);
}
