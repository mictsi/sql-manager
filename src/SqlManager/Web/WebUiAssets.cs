using System.Net;
using System.Reflection;
using System.Text;

namespace SqlManager;

/// <summary>
/// Serves the front end from embedded resources so the single-file publish stays a single file.
/// </summary>
internal static class WebUiAssets
{
    private const string ResourcePrefix = "SqlManager.Web.wwwroot.";
    private static readonly Assembly Assembly = typeof(WebUiAssets).Assembly;

    public static async Task WriteAssetAsync(HttpListenerContext context, string path)
    {
        var resourceName = ResolveResourceName(path);
        await using var stream = resourceName is null ? null : Assembly.GetManifestResourceStream(resourceName);

        if (stream is null)
        {
            var missing = Encoding.UTF8.GetBytes("Not found.");
            context.Response.StatusCode = 404;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.ContentLength64 = missing.Length;
            ApplyHardeningHeaders(context.Response);
            await context.Response.OutputStream.WriteAsync(missing);
            return;
        }

        context.Response.StatusCode = 200;
        context.Response.ContentType = GetContentType(resourceName!);
        context.Response.ContentLength64 = stream.Length;
        ApplyHardeningHeaders(context.Response);
        await stream.CopyToAsync(context.Response.OutputStream);
    }

    /// <summary>
    /// The page is entirely self-contained, so the policy can forbid every external origin. That
    /// keeps an injected table value or error string from pulling in remote script.
    /// </summary>
    public static void ApplyHardeningHeaders(HttpListenerResponse response)
    {
        response.Headers["Content-Security-Policy"] =
            "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src data:; form-action 'none'; frame-ancestors 'none'; base-uri 'none'";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cache-Control"] = "no-store";
    }

    private static string? ResolveResourceName(string path)
    {
        var relative = path.Trim('/');
        if (string.IsNullOrEmpty(relative))
        {
            relative = "index.html";
        }

        // Only flat asset names are addressable, which removes any traversal question.
        if (relative.Contains('/', StringComparison.Ordinal) || relative.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var candidate = ResourcePrefix + relative;
        return Assembly.GetManifestResourceNames()
            .FirstOrDefault(name => string.Equals(name, candidate, StringComparison.Ordinal));
    }

    private static string GetContentType(string resourceName)
        => resourceName switch
        {
            _ when resourceName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) => "text/html; charset=utf-8",
            _ when resourceName.EndsWith(".css", StringComparison.OrdinalIgnoreCase) => "text/css; charset=utf-8",
            _ when resourceName.EndsWith(".js", StringComparison.OrdinalIgnoreCase) => "text/javascript; charset=utf-8",
            _ when resourceName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) => "image/svg+xml",
            _ => "application/octet-stream"
        };
}
