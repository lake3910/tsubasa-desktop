using System.Net.NetworkInformation;

namespace TsubasaDesk.Core.Networking;

/// <summary>Best-effort detection before handing the default route to Wintun.</summary>
public static class NetworkConflictDetector
{
    private static readonly string[] VirtualAdapterMarkers =
    [
        "wintun", "wireguard", "openvpn", "tap-windows", "clash", "mihomo", "tailscale", "zerotier"
    ];

    public static IReadOnlyList<string> ActiveVpnAdapters()
    {
        return Find(adapter =>
        {
            var text = (adapter.Name + " " + adapter.Description).ToLowerInvariant();
            return VirtualAdapterMarkers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
        });
    }

    public static IReadOnlyList<string> ActiveTsubasaAdapters() => Find(adapter =>
        adapter.Name.Contains("TsubasaDesk", StringComparison.OrdinalIgnoreCase)
        || adapter.Description.Contains("TsubasaDesk", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> Find(Func<NetworkInterface, bool> predicate)
    {
        var found = new List<string>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up
                    || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (predicate(adapter)) found.Add(adapter.Name + " — " + adapter.Description);
            }
        }
        catch { /* Detection is advisory; the core still reports a real conflict. */ }
        return found;
    }
}
