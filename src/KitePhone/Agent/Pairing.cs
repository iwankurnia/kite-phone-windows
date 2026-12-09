// QR pairing (KiteOS kitephone/pairing.py; Android 11 and newer: Developer options > Wireless debugging > Pair device
// with QR code). The computer makes up a service name and a password and shows them as a QR code; the phone reads it
// and announces a pairing service under that name (mDNS, _adb-tls-pairing._tcp); the computer finds it and runs
// `adb pair ip:port password`. The password is used once and is never written down.
using System.Security.Cryptography;

namespace KitePhone.Agent;

internal static class Pairing
{
    public const string PairingType = "_adb-tls-pairing._tcp";
    public const string ConnectType = "_adb-tls-connect._tcp";
    public const string NamePrefix = "kiteos-";
    /// <summary>Seconds a QR code stays good.</summary>
    public const int Timeout = 120;

    const string Lower = "abcdefghijklmnopqrstuvwxyz";
    const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    const string Digits = "0123456789";

    /// <summary>Picks one character (secrets.choice); tests pass their own.</summary>
    public static Func<string, char> Choice { get; set; } = alphabet => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];

    public static string MakeName(Func<string, char>? choice = null)
    {
        choice ??= Choice;
        var alphabet = Lower + Digits;
        return NamePrefix + new string(Enumerable.Range(0, 8).Select(_ => choice(alphabet)).ToArray());
    }

    /// <summary>Digits and letters only: nothing the QR's escaping has to deal with.</summary>
    public static string MakePassword(Func<string, char>? choice = null)
    {
        choice ??= Choice;
        var alphabet = Lower + Upper + Digits;
        return new string(Enumerable.Range(0, 12).Select(_ => choice(alphabet)).ToArray());
    }

    static string Escape(string text)
    {
        // the Wi-Fi QR format escapes \ ; , : and "
        var output = text;
        foreach (var ch in "\\;,:\"")
            output = output.Replace(ch.ToString(), "\\" + ch);
        return output;
    }

    public static string QrPayload(string name, string password) => $"WIFI:T:ADB;S:{Escape(name)};P:{Escape(password)};;";

    /// <summary>The address of NAME's service, or null. Some adb builds print the instance with the type behind it.</summary>
    public static string? FindService(IEnumerable<MdnsService> services, string name, string kind = PairingType)
    {
        foreach (var s in services)
        {
            if (s.Type.TrimEnd('.') != kind)
                continue;
            if (s.Instance == name || s.Instance.StartsWith(name + ".", StringComparison.Ordinal))
                return s.Address;
        }
        return null;
    }

    /// <summary>{instance: address} of every phone offering a Wi-Fi connection.</summary>
    public static Dictionary<string, string> ConnectServices(IEnumerable<MdnsService> services)
    {
        var output = new Dictionary<string, string>();
        foreach (var s in services)
            if (s.Type.TrimEnd('.') == ConnectType)
                output[s.Instance] = s.Address;
        return output;
    }

    /// <summary>KiteOS pairing.away_targets: [(phone id, adb name to connect)] for paired phones not connected (LIVE)
    /// that announce Wireless debugging on the network. The announced name connects whatever the port.</summary>
    public static List<(string Id, string Name)> AwayTargets(IEnumerable<MdnsService> services,
        IReadOnlyDictionary<string, PhoneRecord> phones, ISet<string> live)
    {
        var output = new List<(string, string)>();
        var offered = ConnectServices(services);
        foreach (var (pid, rec) in phones)
        {
            if (live.Contains(pid))
                continue;
            var inst = Announced(offered, pid, rec);
            if (inst is not null)
                output.Add((pid, $"{inst}.{ConnectType}"));
        }
        return output;
    }

    /// <summary>The instance name among OFFERED that is this phone (a name it had before, or its serial in the name).</summary>
    public static string? Announced(IReadOnlyDictionary<string, string> offered, string pid, PhoneRecord rec)
    {
        var seen = rec.Serials.Where(s => s.Contains("." + ConnectType, StringComparison.Ordinal))
            .Select(s => s.Split("." + ConnectType)[0]).ToHashSet();
        foreach (var inst in offered.Keys.Order(StringComparer.Ordinal))
            if (seen.Contains(inst) || inst.ToLowerInvariant().StartsWith($"adb-{pid}-", StringComparison.Ordinal))
                return inst;
        return null;
    }

    /// <summary>The phone's ip:port as announced now, or null.</summary>
    public static string? AddressOf(IEnumerable<MdnsService> services, string pid, PhoneRecord rec)
    {
        var offered = ConnectServices(services);
        var inst = Announced(offered, pid, rec);
        return inst is not null ? offered.GetValueOrDefault(inst) : null;
    }
}
