using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ClinicApi.Security;
using Microsoft.AspNetCore.Hosting;

namespace ClinicApi.Tests;

public sealed partial class HeadersTests : IDisposable
{
    private readonly ApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private HttpClient Client() => _api.CreateClient(new() { BaseAddress = new Uri("https://acolher-api-en.onrender.com"), AllowAutoRedirect = false });

    [Theory]
    [InlineData("/api/services", HttpStatusCode.OK)]
    [InlineData("/api/availability?serviceId=individual", HttpStatusCode.OK)]
    [InlineData("/api/dashboard/appointments", HttpStatusCode.Unauthorized)]
    [InlineData("/api/appointments/ACL-NONE", HttpStatusCode.NotFound)]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/openapi/v1.json", HttpStatusCode.OK)]
    [InlineData("/docs/", HttpStatusCode.OK)]
    [InlineData("/", HttpStatusCode.Redirect)]
    public async Task Every_response_has_the_security_headers(string route, HttpStatusCode status)
    {
        var response = await Client().GetAsync(route);
        Assert.Equal(status, response.StatusCode);

        Assert.Equal("max-age=31536000; includeSubDomains", response.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("same-origin", response.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        var permissions = response.Headers.GetValues("Permissions-Policy").Single();
        Assert.Contains("camera=()", permissions);
        Assert.Contains("geolocation=()", permissions);
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("/api/services")]
    [InlineData("/api/dashboard/appointments")]
    [InlineData("/openapi/v1.json")]
    public async Task Api_responses_have_the_strictest_csp(string route)
    {
        var response = await Client().GetAsync(route);
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("/api/dashboard/appointments")]
    [InlineData("/api/dashboard/time-off")]
    [InlineData("/api/dashboard/login")]
    public async Task Dashboard_responses_are_never_cached(string route)
    {
        var response = route.EndsWith("login")
            ? await Client().PostAsync(route, new StringContent("{}", Encoding.UTF8, "application/json"))
            : await Client().GetAsync(route);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Docs_page_csp_allows_exactly_its_own_inline_script_and_no_other_source()
    {
        var response = await Client().GetAsync("/docs/");
        var html = await response.Content.ReadAsStringAsync();
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();

        Assert.Contains("default-src 'none'", csp);
        Assert.DoesNotContain("'unsafe-eval'", csp);
        Assert.DoesNotContain("*", csp);
        Assert.DoesNotContain("http", csp);
        var scriptSrc = Regex.Match(csp, "script-src ([^;]*)").Groups[1].Value;
        Assert.DoesNotContain("unsafe-inline", scriptSrc);

        // every inline script of the page is allowed by its hash, and every external one comes from this server
        var inline = SecurityHeaders.InlineScript().Matches(html);
        Assert.NotEmpty(inline);
        foreach (Match script in inline)
        {
            var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script.Groups["body"].Value)));
            Assert.Contains($"'sha256-{hash}'", scriptSrc);
        }
        foreach (Match src in ScriptSrc().Matches(html))
        {
            Assert.DoesNotContain("//", src.Groups[1].Value);
            Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync(new Uri(new Uri("https://acolher-api-en.onrender.com/docs/"), src.Groups[1].Value))).StatusCode);
        }
    }

    [Fact]
    public async Task Cors_only_answers_the_configured_origins()
    {
        using var api = _api.WithWebHostBuilder(b => b.UseSetting("Cors:Origins:0", "https://anagreghi.github.io"));
        using var http = api.CreateClient();

        async Task<HttpResponseMessage> PreflightAsync(string origin)
        {
            using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/dashboard/login");
            preflight.Headers.Add("Origin", origin);
            preflight.Headers.Add("Access-Control-Request-Method", "POST");
            preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
            return await http.SendAsync(preflight);
        }

        var allowed = await PreflightAsync("https://anagreghi.github.io");
        Assert.Equal("https://anagreghi.github.io", allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(allowed.Headers.Contains("Access-Control-Allow-Credentials"));

        Assert.False((await PreflightAsync("https://evil.example")).Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False((await PreflightAsync("https://anagreghi.github.io.evil.example")).Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Errors_do_not_show_internal_details()
    {
        var response = await Client().PostAsync("/api/dashboard/login", new StringContent("{not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain("   at ", body);
    }

    [GeneratedRegex("<script[^>]*\\bsrc=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptSrc();
}
