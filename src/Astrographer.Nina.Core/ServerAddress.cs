using System.Net;
using System.Net.Sockets;

namespace Astrographer.Nina.Core;

/// <summary>
/// Which server addresses the plugin may send its token to. HTTPS anywhere; plain HTTP only to this computer or
/// the local network (a test server), so the token never crosses the internet unencrypted.
/// </summary>
public static class ServerAddress {
    /// <summary>The address tidied (no trailing slash), or null with why it can't be used.</summary>
    public static (string? Server, string? Problem) Check(string? value) {
        var server = value?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(server)) {
            return (null, null);
        }
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host)) {
            return (null, "The server must be a web address, such as https://astrographer.app.");
        }
        if (uri.Scheme == "http" && !IsLocal(uri.Host)) {
            return (null, "Plain http:// is only for a server on this computer or the local network. Use https://.");
        }
        return (server, null);
    }

    static bool IsLocal(string host) {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) {
            return true;
        }
        if (!IPAddress.TryParse(host.Trim('[', ']'), out var address)) {
            return false;
        }
        if (IPAddress.IsLoopback(address)) {
            return true;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6) {
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        }
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
}
