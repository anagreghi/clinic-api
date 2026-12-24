namespace ClinicApi.Security;

public static class ClientIp
{
    /// <summary>
    /// The caller's IP. Behind a proxy every request arrives with the proxy's IP; Proxy:IpHeader names the header
    /// carrying the client's IP. Only configure a header that the proxy itself overwrites, otherwise clients can forge it.
    /// </summary>
    public static string Of(HttpContext ctx)
    {
        var header = ctx.RequestServices.GetRequiredService<IConfiguration>()["Proxy:IpHeader"];
        return header is { Length: > 0 } && ctx.Request.Headers[header].FirstOrDefault() is { Length: > 0 } ip
            ? ip
            : ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
