using System;

namespace Common.Network.Session;

/// <summary>Recognises the address of a rented server, <c>&lt;guid&gt;.bannerlordcoop.com</c>. Its DNS name is gone while it sleeps.</summary>
public static class RentedServerAddress
{
    private const string DomainSuffix = ".bannerlordcoop.com";

    /// <summary>Reads the server's GUID from <paramref name="host"/>; false for every other address.</summary>
    public static bool TryGetServerGuid(string host, out Guid serverGuid)
    {
        serverGuid = Guid.Empty;
        if (host == null || !host.EndsWith(DomainSuffix, StringComparison.OrdinalIgnoreCase)) return false;

        return Guid.TryParseExact(host.Substring(0, host.Length - DomainSuffix.Length), "D", out serverGuid);
    }
}
