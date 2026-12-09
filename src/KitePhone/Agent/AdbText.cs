// What adb prints, parsed (KiteOS kitephone/adb.py). Plain functions, so the tests feed them what a real adb printed.
using System.Text.RegularExpressions;

namespace KitePhone.Agent;

/// <summary>One line of `adb devices -l` (KiteOS: {serial, state, product, model, device, transport_id, usb, wifi}).</summary>
internal sealed record Device(string Serial, string State, bool Wifi)
{
    public string Product { get; init; } = "";
    public string Model { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public string TransportId { get; init; } = "";
    public string Usb { get; init; } = "";
}

/// <summary>One line of `adb mdns services`: (instance, service type, "ip:port").</summary>
internal sealed record MdnsService(string Instance, string Type, string Address);

internal static partial class AdbText
{
    // KiteOS adb.parse_devices
    public static List<Device> ParseDevices(string text)
    {
        var output = new List<Device>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
                continue;
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2)
                continue;
            var serial = words[0];
            var rest = words.Skip(1).ToList();
            string state;
            if (rest[0] == "no" && rest.Count > 1 && rest[1].StartsWith("permissions", StringComparison.Ordinal))
            {
                state = "no-permissions";
                rest.Clear();
            }
            else
            {
                state = rest[0];
                rest.RemoveAt(0);
            }
            var dev = new Device(serial, state, IsWifi(serial));
            foreach (var word in rest)
            {
                var i = word.IndexOf(':');
                if (i < 0)
                    continue;
                var (key, value) = (word[..i], word[(i + 1)..]);
                dev = key switch
                {
                    "product" => dev with { Product = value },
                    "model" => dev with { Model = value },
                    "device" => dev with { DeviceName = value },
                    "transport_id" => dev with { TransportId = value },
                    "usb" => dev with { Usb = value },
                    _ => dev,
                };
            }
            output.Add(dev);
        }
        return output;
    }

    [GeneratedRegex(@"^[\d.]+:\d+\z")]
    private static partial Regex Ip4Serial();
    [GeneratedRegex(@"^\[[0-9a-fA-F:]+\]:\d+\z")]
    private static partial Regex Ip6Serial();

    /// <summary>KiteOS adb.is_wifi: Wi-Fi serials are ip:port or an mDNS name (adb-...._adb-tls-connect._tcp).</summary>
    public static bool IsWifi(string serial) =>
        Ip4Serial().IsMatch(serial) || Ip6Serial().IsMatch(serial) || serial.Contains("._adb-tls-connect.", StringComparison.Ordinal);

    // KiteOS adb.parse_mdns
    public static List<MdnsService> ParseMdns(string text)
    {
        var output = new List<MdnsService>();
        foreach (var line in (text ?? "").Split('\n'))
        {
            var parts = line.Split('\t').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (parts.Count >= 3 && parts[1].StartsWith("_adb", StringComparison.Ordinal))
                output.Add(new MdnsService(parts[0], parts[1].TrimEnd('.'), parts[2]));
        }
        return output;
    }

    [GeneratedRegex(@"Successfully paired to \S+(?: \[guid=([^\]]+)\])?")]
    private static partial Regex Paired();

    /// <summary>KiteOS adb.pair_ok: adb pair may exit 0 when it failed, so the words decide. -> guid, "paired" or null.</summary>
    public static string? PairOk(string text)
    {
        var m = Paired().Match(text ?? "");
        if (!m.Success)
            return null;
        return m.Groups[1].Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : "paired";
    }

    /// <summary>KiteOS adb.connect_ok: adb connect exits 0 on failure too.</summary>
    public static bool ConnectOk(string text)
    {
        var low = (text ?? "").ToLowerInvariant();
        return low.Contains("connected to") && !(low.Contains("failed") || low.Contains("cannot") || low.Contains("unable"));
    }

    [GeneratedRegex(@"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3}):(\d{1,5})\z", RegexOptions.ECMAScript)]
    private static partial Regex Address();

    /// <summary>KiteOS adb.valid_address: ip:port typed by a person.</summary>
    public static bool ValidAddress(string? addr)
    {
        var m = Address().Match(addr ?? "");
        if (!m.Success)
            return false;
        for (var i = 1; i <= 4; i++)
            if (int.Parse(m.Groups[i].Value) > 255)
                return false;
        var port = int.Parse(m.Groups[5].Value);
        return port is > 0 and <= 65535;
    }
}

/// <summary>KiteOS adb.TrackParser: `adb track-devices` prints each new device list as a block: four hex digits giving
/// its length, then the list. Feed it what was read; it returns the newest complete list (or null while a block is
/// unfinished). An adb that prints plain text lists (no length) is handled too.</summary>
internal sealed partial class TrackParser
{
    string _buf = "";

    [GeneratedRegex("^[0-9a-fA-F]{4}$")]
    private static partial Regex Hex4();

    public List<Device>? Feed(string text)
    {
        // adb on Windows writes "\r\n" but counts only the "\n" in each block's length; with the "\r" kept, every
        // block after the first was read one character off, a new phone came in as "006fadb-…" and stayed away
        // (owner's phone, 2026-12-10). No serial or state holds a "\r".
        _buf += text.Replace("\r", "");
        List<Device>? newest = null;
        while (true)
        {
            if (_buf.Length < 4)
                break;
            var head = _buf[..4];
            if (!Hex4().IsMatch(head))
            {
                if (_buf.EndsWith('\n'))
                {
                    newest = AdbText.ParseDevices(_buf);
                    _buf = "";
                }
                break;
            }
            var size = Convert.ToInt32(head, 16);
            if (_buf.Length < 4 + size)
                break;
            newest = AdbText.ParseDevices(_buf.Substring(4, size));
            _buf = _buf[(4 + size)..];
        }
        return newest;
    }
}
