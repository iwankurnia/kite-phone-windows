// This computer's own Wi-Fi leg (KiteOS sessions.host_wifi / slower_link / on_24ghz; owner, 2026-12-12). The phone's
// sending speed was the only link speed known, but the computer's own Wi-Fi can be the slow part: a phone sending at
// 259 Mbit/s on 5 GHz, and a laptop on a crowded 2.4 GHz channel where a 6 Mbit/s stream queued. Read whenever the
// link is measured, no timer; a computer that reaches the phone over a cable is not the slow part and is not asked.
//
// Windows: which adapter carries the phone comes from the route to it (no packet is sent), its speed from the adapter
// and its channel from the WLAN service. The calls that name networks (WlanQueryInterface's current_connection, scans,
// BSS lists) are left alone: since Windows 11 24H2 they ask the person for their location.
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace KitePhone.Agent;

/// <summary>This computer's Wi-Fi link to the phone: its sending speed in Mbit/s (null = not known) and whether it is
/// on the 2.4 GHz band.</summary>
internal sealed record HostLink(int? Mbps, bool On24GHz);

internal static class HostWifi
{
    /// <summary>The fastest a 2.4 GHz link is taken to be. 6 GHz numbers its channels from 1 again; a link faster
    /// than this on channel 1 to 14 is there, not on 2.4 GHz.</summary>
    const int Most24GHz = 700;

    /// <summary>The Wi-Fi link this computer reaches HOST (the phone's address) over; null over a cable, without a
    /// route, or when Windows says nothing.</summary>
    public static HostLink? Read(string host)
    {
        try
        {
            if (!IPAddress.TryParse(host.Trim('[', ']'), out var address))
                return null;
            using var probe = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(address, 9);          // UDP: only the route is chosen, nothing is sent
            if (probe.LocalEndPoint is not IPEndPoint here)
                return null;
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(here.Address)));
            if (adapter is null)
                return null;
            int? mbps = adapter.Speed > 0 ? (int)Math.Min(int.MaxValue, adapter.Speed / 1_000_000) : null;
            return Link(mbps, Guid.TryParse(adapter.Id, out var id) ? Channel(id) : null);
        }
        catch (Exception e) when (e is SocketException or NetworkInformationException or DllNotFoundException
                                      or EntryPointNotFoundException)
        {
            AgentLog.Write("own Wi-Fi: " + e.Message);
            return null;
        }
    }

    /// <summary>A speed and a channel number as Windows gives them, as a link.</summary>
    internal static HostLink Link(int? mbps, int? channel) =>
        new(mbps is > 0 ? mbps : null, channel is >= 1 and <= 14 && mbps is not > Most24GHz);

    static int? Channel(Guid adapter)
    {
        if (WlanOpenHandle(2, IntPtr.Zero, out _, out var client) != 0)
            return null;
        try
        {
            if (WlanQueryInterface(client, adapter, ChannelNumber, IntPtr.Zero, out var size, out var data, IntPtr.Zero) != 0)
                return null;
            try
            {
                return size >= 4 ? Marshal.ReadInt32(data) : null;
            }
            finally
            {
                WlanFreeMemory(data);
            }
        }
        finally
        {
            WlanCloseHandle(client, IntPtr.Zero);
        }
    }

    const int ChannelNumber = 8;                // wlan_intf_opcode_channel_number

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr client);
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    static extern uint WlanCloseHandle(IntPtr client, IntPtr reserved);
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    static extern uint WlanQueryInterface(IntPtr client, in Guid adapter, int opCode, IntPtr reserved, out uint size,
        out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    static extern void WlanFreeMemory(IntPtr memory);
}
