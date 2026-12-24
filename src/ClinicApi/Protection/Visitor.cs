using System.Net;
using System.Net.Sockets;

namespace ClinicApi.Protection;

/// <summary>Identifies visitors by network address, for the usage limits and the security log.</summary>
public sealed class Visitor(IConfiguration configuration)
{
    /// <summary>
    /// The caller's address. Behind a proxy every request arrives with the proxy's IP; Proxy:IpHeader names the header
    /// carrying the client's IP. Only configure a header that the proxy itself overwrites, otherwise clients can forge it.
    /// A value that isn't an IP address is ignored, so the header can't smuggle arbitrary text into the limits or the log.
    /// </summary>
    public IPAddress? AddressOf(HttpContext ctx) =>
        configuration["Proxy:IpHeader"] is { Length: > 0 } header
        && IPAddress.TryParse(ctx.Request.Headers[header].FirstOrDefault(), out var reported)
            ? reported
            : ctx.Connection.RemoteIpAddress;

    /// <summary>The key the usage limits count by.</summary>
    public string KeyFor(HttpContext ctx) => AddressOf(ctx) is { } ip ? Network(ip) : "unknown";

    // with IPv6 each connection gets a whole /64 block: counting single addresses wouldn't limit anything
    public static string Network(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6)
            return ip.ToString();
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }
}
