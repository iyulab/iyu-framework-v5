using Microsoft.AspNetCore.Http;

namespace Iyu.Shared;

/// <summary>
/// Whether a request was started by another site — a link, form or script on a page that is not this host's — the one rule
/// every package of the family that refuses such requests applies. Compiled into each of them as source, so none depends on
/// another for it.
/// </summary>
internal static class RequestOrigin
{
    /// <summary>
    /// True when a browser says this request came from another site. A current browser sends <c>Sec-Fetch-Site</c>, and its
    /// word decides: <c>same-origin</c> for the page's own calls and <c>none</c> for a typed address are this site, anything
    /// else is not. It is the browser's comparison of the page with the address it sent the request to — the public one — so
    /// it holds where a proxy in front of the host rewrites the scheme or host the host sees. Without it (an older browser, or
    /// a client that is not a browser) the <c>Origin</c>, or failing that the <c>Referer</c>, is compared with the address this
    /// host was reached at; a client that sends none of them — a monitor, a script holding the caller's credentials — is not
    /// another site.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="readReferer">
    /// Whether a <c>Referer</c> counts when nothing else is sent. A route that a person may open from a link on another site
    /// passes <c>false</c>: an older browser following that link sends a <c>Referer</c> and no <c>Sec-Fetch-Site</c>.
    /// </param>
    internal static bool IsFromAnotherSite(HttpRequest request, bool readReferer = true)
    {
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0)
        {
            return !site.Equals("same-origin", StringComparison.OrdinalIgnoreCase)
                && !site.Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0)
            return !IsThisHost(origin, request);   // the literal "null" (an opaque origin) is not a URL: another site

        var referer = readReferer ? request.Headers.Referer.ToString() : "";
        return referer.Length > 0 && !IsThisHost(referer, request);
    }

    private static bool IsThisHost(string source, HttpRequest request)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return false;
        var port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return uri.Scheme.Equals(request.Scheme, StringComparison.OrdinalIgnoreCase)
            && uri.Host.Equals(request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Port == port;
    }
}
