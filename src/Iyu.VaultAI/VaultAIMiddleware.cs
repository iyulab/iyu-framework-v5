using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace Iyu.VaultAI;

public static class VaultAIMiddleware
{
    private const string ViewerRoot = "vaultai-web/";

    private const string ViewerAbsent =
        "The report viewer is not part of this build of Iyu.VaultAI: the package was built without its web part (Node.js 22.12 or later was not found at build time). "
        + "Use the package from the feed, or build with Node.js available. The report API is not affected.";

    public static IApplicationBuilder UseVaultAIReports(this IApplicationBuilder app)
    {
        var settings = app.ApplicationServices
            .GetRequiredService<IOptions<VaultAISettings>>().Value;

        // "VaultAI" 섹션 미구성 시 미들웨어 자체를 등록하지 않는다
        // (AddVaultAIReports가 IVaultAIClient 등록을 생략한 상태).
        if (string.IsNullOrWhiteSpace(settings.Url))
            return app;

        var env = app.ApplicationServices
            .GetRequiredService<IWebHostEnvironment>();
        var client = app.ApplicationServices
            .GetRequiredService<IVaultAIClient>();

        // Everything below — the report folders, the API, the viewer — is held to the module's authorization policy.
        // This guard is registered first so the static-file and directory-browser middleware that follow never
        // answer an unauthorized request.
        VaultAIAuthorization.EnsureConfigured(app.ApplicationServices, settings);
        var guardBasePath = "/" + settings.BasePath.Trim('/');
        app.Use(async (context, next) =>
        {
            if (VaultAIAuthorization.Guards(context.Request.Path, guardBasePath)
                && !await VaultAIAuthorization.AuthorizeAsync(context, settings))
                return;
            await next();
        });

        // 사전 집계 데이터 주입기(소비앱이 등록). 미등록이면 {{data}}는 빈 안내로 치환된다.
        var dataProvider = app.ApplicationServices
            .GetService<IReportDataProvider>();

        var reportPath = Path.IsPathRooted(settings.ReportPath)
            ? settings.ReportPath
            : Path.Combine(env.ContentRootPath, settings.ReportPath);

        var basePath = "/" + settings.BasePath.Trim('/');

        // 리포트 파일 디렉터리 브라우징: {basePath}-files (예: /ai-reports-files)
        // reports 루트를 통째 노출 → output·logs·prompt.md 등을 브라우저에서 열람.
        // SPA prefix({basePath})와 분리된 별도 경로라 fallback 충돌 없음.
        Directory.CreateDirectory(reportPath);
        var filesRequestPath = basePath + "-files";
        var filesProvider    = new PhysicalFileProvider(reportPath);
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider          = filesProvider,
            RequestPath           = filesRequestPath,
            ServeUnknownFileTypes = true,                       // .log 등 미등록 확장자 허용
            DefaultContentType    = "text/plain; charset=utf-8"
        });
        app.UseDirectoryBrowser(new DirectoryBrowserOptions
        {
            FileProvider = filesProvider,
            RequestPath  = filesRequestPath
        });

        // The viewer as the build embedded it (Iyu.VaultAI.csproj): the resources "vaultai-web/<path>". A path is looked up as written, so
        // no request can reach anything that is not one of those files.
        var assembly = typeof(VaultAIMiddleware).Assembly;
        var viewer = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ViewerRoot, StringComparison.Ordinal))
            .ToDictionary(name => name[ViewerRoot.Length..], name => name, StringComparer.Ordinal);
        var baseElement = $"<base href=\"{WebUtility.HtmlEncode(basePath)}/\">";

        // index.html에 주입할 config 스크립트 (소비앱 설정 → SPA 런타임에 전달)
        var configJson = JsonSerializer.Serialize(new { basePath, title = settings.Title }, VaultAIReportsApi.WebJson);
        var configScript = $"<script>window.__VAULT_AI_CONFIG__={configJson}</script>";

        // 단일 Use() 미들웨어로 API + 정적파일 + SPA fallback 모두 처리.
        app.Use(async (context, next) =>
        {
            var path   = context.Request.Path.Value ?? "";
            var method = context.Request.Method;

            // ── API: /api/vault-ai/** ───────────────────────────────────────────
            if (path.StartsWith("/api/vault-ai/", StringComparison.OrdinalIgnoreCase))
            {
                // A request that changes something (a generation is an LLM call; an edit or a delete changes the reports) must not be one
                // another site started in a signed-in user's browser. The viewer, typed requests and non-browser callers pass.
                if (path.StartsWith("/api/vault-ai/reports", StringComparison.OrdinalIgnoreCase)
                    && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)
                    && VaultAIAuthorization.IsInitiatedByAnotherSite(context.Request))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                        new { error = "Another site cannot change reports or start a generation." }, VaultAIReportsApi.WebJson);
                    return;
                }

                // GET /api/vault-ai/reports → 목록
                if (method == "GET"
                    && path.Equals("/api/vault-ai/reports", StringComparison.OrdinalIgnoreCase))
                {
                    await context.Response.WriteAsJsonAsync(
                        VaultAIReportsApi.GetReports(reportPath), VaultAIReportsApi.WebJson);
                    return;
                }

                // /api/vault-ai/reports/{folder}[/**] 이하 모든 CRUD
                if (path.StartsWith("/api/vault-ai/reports/", StringComparison.OrdinalIgnoreCase))
                {
                    VaultAIReportsApi.TryParseSegments(path, out var folder, out var action, out var file);

                    // GET .../outputs/{file}
                    if (method == "GET"
                        && string.Equals(action, "outputs", StringComparison.OrdinalIgnoreCase)
                        && file is not null)
                    {
                        await VaultAIReportsApi.GetOutputAsync(context, reportPath);
                        return;
                    }

                    // POST .../generate
                    if (method == "POST"
                        && string.Equals(action, "generate", StringComparison.OrdinalIgnoreCase))
                    {
                        await VaultAIReportsApi.GenerateAsync(
                            context, reportPath, client, settings.ReportAgentId, settings, dataProvider);
                        return;
                    }

                    // POST .../start — starts a generation and answers 202 at once; the output is written when the run ends.
                    if (method == "POST"
                        && string.Equals(action, "start", StringComparison.OrdinalIgnoreCase)
                        && file is null)
                    {
                        await VaultAIReportsApi.StartGenerationAsync(
                            context, reportPath, client, settings.ReportAgentId, settings, folder, dataProvider);
                        return;
                    }

                    // PATCH .../{folder}  (action == null) — editing is held to VaultAI:ReportEditPolicy as well, when named.
                    if (method == "PATCH" && action is null)
                    {
                        if (!await VaultAIAuthorization.AuthorizeEditAsync(context, settings)) return;
                        await VaultAIReportsApi.PatchInfoAsync(context, reportPath);
                        return;
                    }

                    // DELETE .../outputs/{file} — same extra check as the edit above.
                    if (method == "DELETE"
                        && string.Equals(action, "outputs", StringComparison.OrdinalIgnoreCase)
                        && file is not null)
                    {
                        if (!await VaultAIAuthorization.AuthorizeEditAsync(context, settings)) return;
                        await VaultAIReportsApi.DeleteOutputAsync(context, reportPath);
                        return;
                    }

                    context.Response.StatusCode = 404;
                    return;
                }

                await next();
                return;
            }

            // The generation trigger that was a GET on the viewer's path ({basePath}/{folder}/new) is gone: a GET must not start an LLM
            // call. It answers 410 and names the route that replaced it, so a monitor or a bookmark that still calls it fails visibly
            // instead of receiving the viewer's page.
            if ((method == "GET" || method == "HEAD")
                && path.StartsWith(basePath + "/", StringComparison.OrdinalIgnoreCase)
                && path[(basePath.Length + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries) is [var oldFolder, var last]
                && string.Equals(last, "new", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status410Gone;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = $"A generation is started with POST /api/vault-ai/reports/{oldFolder}/start, or the viewer's button.",
                }, VaultAIReportsApi.WebJson);
                return;
            }

            // ── Static + SPA: {basePath}/** (GET/HEAD 전용) ────────────────────
            // 정확히 basePath이거나 그 하위만 — "{basePath}-files" 같은 형제 경로는 제외.
            if ((method == "GET" || method == "HEAD")
                && (path.Equals(basePath, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(basePath + "/", StringComparison.OrdinalIgnoreCase)))
            {
                var subpath = path.Length > basePath.Length
                    ? path[basePath.Length..].TrimStart('/')
                    : "";

                if (!viewer.ContainsKey("index.html"))
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    context.Response.ContentType = "text/plain; charset=utf-8";
                    await context.Response.WriteAsync(ViewerAbsent);
                    return;
                }

                // A path with an extension is one of the viewer's files.
                if (!string.IsNullOrEmpty(subpath) && Path.HasExtension(subpath))
                {
                    if (!viewer.TryGetValue(subpath, out var resource))
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return;
                    }
                    context.Response.ContentType = GetContentType(subpath);
                    await using var file = assembly.GetManifestResourceStream(resource)!;
                    await file.CopyToAsync(context.Response.Body);
                    return;
                }

                // Any other path is a page of the viewer: the page, with the <base> its relative addresses resolve against (the host
                // chooses BasePath) and the host's settings for the script.
                await using var stream = assembly.GetManifestResourceStream(viewer["index.html"])!;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var html = await reader.ReadToEndAsync();
                var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
                html = html.Insert(head + "<head>".Length, baseElement + configScript);
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(html, Encoding.UTF8);
                return;
            }

            await next();
        });

        return app;
    }

    private static string GetContentType(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".js" or ".mjs" => "application/javascript",
            ".css"          => "text/css",
            ".html"         => "text/html; charset=utf-8",
            ".json"         => "application/json",
            ".svg"          => "image/svg+xml",
            ".png"          => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".ico"          => "image/x-icon",
            ".txt"          => "text/plain; charset=utf-8",
            ".woff"         => "font/woff",
            ".woff2"        => "font/woff2",
            ".wasm"         => "application/wasm",   // declart-wasm 스트리밍 인스턴스화용
            _               => "application/octet-stream"
        };
    }
}
