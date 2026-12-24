using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClinicApi.Security;

/// <summary>Security headers on every response.</summary>
public static partial class SecurityHeaders
{
    /// <summary>The API only returns JSON: nothing may load, run or frame it.</summary>
    public const string ApiCsp = "default-src 'none'; frame-ancestors 'none'";

    /// <summary>
    /// The API reference page (Scalar): its scripts and styles come from this server. The page's one inline script
    /// (Scalar's start-up call) is allowed by its SHA-256 hash, computed from the HTML actually served, so no other
    /// inline script can run. Scalar injects its styles at runtime, hence 'unsafe-inline' for styles only.
    /// </summary>
    public const string DocsCsp =
        "default-src 'none'; " +
        "script-src 'self'{0}; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "font-src 'self' data:; " +
        "connect-src 'self'; " +
        "base-uri 'none'; " +
        "form-action 'none'; " +
        "frame-ancestors 'none'";

    /// <summary>Turns off browser features the API never uses.</summary>
    public const string PermissionsPolicy =
        "accelerometer=(), camera=(), display-capture=(), geolocation=(), gyroscope=(), magnetometer=(), " +
        "microphone=(), midi=(), payment=(), usb=(), serial=(), hid=(), bluetooth=(), browsing-topics=(), " +
        "publickey-credentials-create=(), publickey-credentials-get=()";

    public const string Hsts = "max-age=31536000; includeSubDomains";

    public static bool IsDocs(PathString path) => path.StartsWithSegments("/docs") || path.StartsWithSegments("/scalar");

    public static void UseSecurityHeaders(this WebApplication app)
    {
        // TLS ends at Render's edge, so the app sees plain HTTP: the header is written on every response
        // (browsers only honour it over HTTPS). Not in Development, where the API runs on http://localhost.
        var hsts = !app.Environment.IsDevelopment();
        app.Use(async (ctx, next) =>
        {
            var headers = ctx.Response.Headers;
            if (hsts)
                headers.StrictTransportSecurity = Hsts;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY"; // older browsers that don't know frame-ancestors
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = PermissionsPolicy;
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            if (IsDocs(ctx.Request.Path))
            {
                headers.ContentSecurityPolicy = string.Format(DocsCsp, "");
                if (IsDocsPage(ctx.Request.Path))
                {
                    await ServeDocsPageAsync(ctx, next);
                    return;
                }
            }
            else
            {
                headers.ContentSecurityPolicy = ApiCsp;
            }

            if (ctx.Request.Path.StartsWithSegments("/api/dashboard"))
            {
                // staff data and tokens: never cached. Set when the response starts, so no endpoint overrides it
                ctx.Response.OnStarting(() =>
                {
                    headers.CacheControl = "no-store";
                    headers.Pragma = "no-cache";
                    return Task.CompletedTask;
                });
            }
            await next(ctx);
        });
    }

    private static bool IsDocsPage(PathString path) =>
        path.Value is "/docs" or "/docs/" or "/docs/index.html";

    /// <summary>Buffers the docs page and allows exactly its inline scripts, by hash.</summary>
    private static async Task ServeDocsPageAsync(HttpContext ctx, RequestDelegate next)
    {
        var original = ctx.Response.Body;
        using var buffer = new MemoryStream();
        ctx.Response.Body = buffer;
        try
        {
            await next(ctx);
        }
        finally
        {
            ctx.Response.Body = original;
        }

        buffer.Position = 0;
        if (ctx.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
        {
            var html = Encoding.UTF8.GetString(buffer.ToArray());
            var hashes = InlineScript().Matches(html)
                .Select(m => $" 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(m.Groups["body"].Value)))}'")
                .Distinct();
            ctx.Response.Headers.ContentSecurityPolicy = string.Format(DocsCsp, string.Concat(hashes));
        }
        await buffer.CopyToAsync(original, ctx.RequestAborted);
    }

    /// <summary>A script element without <c>src</c>, and its exact content.</summary>
    [GeneratedRegex(@"<script(?![^>]*\bsrc\s*=)[^>]*>(?<body>.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    public static partial Regex InlineScript();
}
