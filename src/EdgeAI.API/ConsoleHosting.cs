using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace EdgeAI.API;

/// <summary>
/// Serves the built Angular console from this process when Console:Root names its folder. For a server without containers
/// or a separate web server; with nginx in front the setting stays empty.
/// </summary>
public static class ConsoleHosting
{
    /// <summary>Component styles and bindings need inline styles; scripts come only from this origin.</summary>
    private const string ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    private static readonly string[] _platformPaths = ["/api", "/openapi", "/swagger", "/health", "/metrics", AgentDownloads.Path];

    public static void UseConsole(this WebApplication app)
    {
        if (app.Configuration["Console:Root"] is not { Length: > 0 } root)
        {
            return;
        }

        var files = new PhysicalFileProvider(Path.GetFullPath(root));
        if (!files.GetFileInfo("index.html").Exists)
        {
            throw new InvalidOperationException($"Console:Root '{root}' contains no index.html.");
        }

        // A page address such as /devices/42 is handled in the browser: it gets the start page, a missing file gets 404.
        app.Use((context, next) =>
        {
            var path = context.Request.Path;
            if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) && !Path.HasExtension(path) && !_platformPaths.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
            {
                context.Request.Path = "/index.html";
            }

            return next(context);
        });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files, OnPrepareResponse = Prepare });
    }

    private static void Prepare(StaticFileResponseContext file)
    {
        var headers = file.Context.Response.Headers;
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";
        // File names contain a content hash, except the start page, which must always be current.
        headers.CacheControl = file.File.Name == "index.html" ? "no-cache" : "public, max-age=31536000, immutable";
    }
}
