using System.Net;
using System.Security.Claims;

namespace BoardChat;

/// <summary>
/// The sample's own pages, which a real application has in its own form: a start page that says who you are (the stand-in sign-in, kept in
/// a cookie so a link, a reload and a frame are the same person) and where each way of using a board is, and a page of the application
/// that puts the published board inside itself with one same-origin <c>&lt;iframe&gt;</c>. The boards' pages themselves are the library's.
/// </summary>
public static class SamplePages
{
    public const string UserCookie = "sample-user";

    /// <summary>The people the start page offers. What each may do is <see cref="SampleBoardAccess"/>'s to say.</summary>
    public static readonly string[] Users = ["analyst", "finance", "viewer", "reviewer", "partner"];

    public static void Map(WebApplication app)
    {
        // The name is the header's when one is sent, so it is written into the page encoded.
        app.MapGet("/", (ClaimsPrincipal user) => Results.Content(Start(WebUtility.HtmlEncode(user.Identity?.Name ?? "analyst")), "text/html; charset=utf-8"));

        // Becomes someone, then goes where the link said — only to a page of this host. A stand-in: any link can switch the sample's person,
        // which a real sign-in never allows.
        app.MapGet("/as/{name}", (string name, string? then, HttpContext http) =>
        {
            if (!Users.Contains(name)) return Results.NotFound();
            http.Response.Cookies.Append(UserCookie, name, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Path = "/" });
            // The framework's own test of «a page of this host»: it refuses //host, /\host and the forms a browser reads as another host.
            return Results.LocalRedirect(then is not null && Microsoft.AspNetCore.Http.HttpResults.RedirectHttpResult.IsLocalUrl(then) ? then : "/");
        });

        // A page of the application with the board in it: the frame is the whole embedding.
        app.MapGet("/app/sales", (ClaimsPrincipal user) => Results.Content(Embedding(WebUtility.HtmlEncode(user.Identity?.Name ?? "analyst")), "text/html; charset=utf-8"));
    }

    private const string Style = """
        <style>
          body{font:15px/1.5 system-ui,sans-serif;margin:0;background:#f6f7f9;color:#1d2430}
          main{max-width:880px;margin:48px auto;padding:0 20px}
          h1{font-size:24px;margin:0 0 4px} p.lead{color:#5b6472;margin:0 0 28px}
          .modes{display:grid;grid-template-columns:repeat(auto-fit,minmax(250px,1fr));gap:14px}
          .mode{background:#fff;border:1px solid #e2e5ea;border-radius:12px;padding:18px 18px 16px;text-decoration:none;color:inherit;display:block}
          .mode:hover{border-color:#4f6bed} .mode b{display:block;font-size:16px;margin-bottom:4px} .mode span{color:#5b6472;font-size:13.5px}
          .who{margin-top:28px;color:#5b6472;font-size:13.5px} .who a{margin-right:10px}
          header{display:flex;align-items:center;gap:12px;padding:12px 20px;background:#1d2430;color:#fff}
          header a{color:#c9d3ff} .frame{position:absolute;inset:52px 0 0 0} iframe{border:0;width:100%;height:100%}
        </style>
        """;

    private static string Start(string current) => $$"""
        <!DOCTYPE html>
        <html lang="en"><head><meta charset="utf-8"><title>Board chat sample</title>{{Style}}</head>
        <body><main>
          <h1>Board chat sample</h1>
          <p class="lead">Dummy sales served over OData, and boards made from them. You are <b>{{current}}</b>.</p>
          <div class="modes">
            <a class="mode" href="/as/analyst?then=/uboard/ui/boards/{{SampleData.OverviewBoard}}"><b>Build by talking</b><span>As the analyst: ask the assistant for a chart or a change, review the revisions, publish.</span></a>
            <a class="mode" href="/as/viewer?then=/uboard/ui/view/{{SampleData.OverviewBoard}}"><b>Read and ask</b><span>As a viewer: the published board, and questions about it answered from what you see and may read.</span></a>
            <a class="mode" href="/as/viewer?then=/app/sales"><b>Inside an application page</b><span>The same reader's page, framed by a page of this application.</span></a>
            <a class="mode" href="/uboard/ui"><b>All boards</b><span>The boards {{current}} may open.</span></a>
          </div>
          <p class="who">Be someone else:
            {{string.Join(" ", Users.Select(u => $"<a href=\"/as/{u}\">{u}</a>"))}}
          </p>
        </main></body></html>
        """;

    private static string Embedding(string current) => $$"""
        <!DOCTYPE html>
        <html lang="en"><head><meta charset="utf-8"><title>Sales — an application page</title>{{Style}}</head>
        <body>
          <header><b>An application</b><span>Sales</span><span style="flex:1"></span><span>{{current}}</span><a href="/">Start page</a></header>
          <div class="frame"><iframe src="/uboard/ui/view/{{SampleData.OverviewBoard}}" title="Sales overview"></iframe></div>
        </body></html>
        """;
}
