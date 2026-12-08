using System.Net;
using System.Net.Sockets;

namespace GridSim.Core.Compute;

/// <summary>What kind of address a compute server listens on or a client connects to (technical ch. 50, phase 2).</summary>
public enum AddressScope
{
    /// <summary>127.0.0.0/8 or ::1.</summary>
    Loopback,

    /// <summary>A site-local address: RFC 1918 (10/8, 172.16/12, 192.168/16), IPv4 link-local (169.254/16), IPv6
    /// unique-local (fc00::/7) or IPv6 link-local (fe80::/10).</summary>
    Private,

    /// <summary>Every interface (0.0.0.0 or ::). Never accepted: it would include any public interface.</summary>
    Unspecified,

    /// <summary>Anything else, including multicast and broadcast. Never accepted.</summary>
    Public
}

/// <summary>The compute service's address rules: loopback by default, private ranges only when asked for, public
/// addresses and every-interface binds never (there is no override).</summary>
public static class ComputeNetwork
{
    /// <summary>The scope of <paramref name="address"/>. An IPv4-mapped IPv6 address is judged as its IPv4 address.</summary>
    public static AddressScope Classify(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return AddressScope.Unspecified;
        if (IPAddress.IsLoopback(address)) return AddressScope.Loopback;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            bool priv = b[0] == 10
                        || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                        || (b[0] == 192 && b[1] == 168)
                        || (b[0] == 169 && b[1] == 254);
            return priv ? AddressScope.Private : AddressScope.Public;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = address.GetAddressBytes();
            bool ula = (b[0] & 0xFE) == 0xFC;
            bool linkLocal = b[0] == 0xFE && (b[1] & 0xC0) == 0x80;
            return ula || linkLocal ? AddressScope.Private : AddressScope.Public;
        }
        return AddressScope.Public;
    }

    /// <summary>Why <paramref name="address"/> may not be used, or null when it may: loopback always, a private address
    /// only with <paramref name="allowLan"/>, nothing else ever.</summary>
    public static string? Refusal(IPAddress address, bool allowLan) => Classify(address) switch
    {
        AddressScope.Loopback => null,
        AddressScope.Private => allowLan ? null : $"{address} is a private-network address; give --allow-lan to use one",
        AddressScope.Unspecified => $"{address} is not a loopback address: it means every interface, which would include public ones; name one loopback or private address",
        _ => $"{address} is not a loopback or private-network address; the compute service never uses a public address"
    };
}
