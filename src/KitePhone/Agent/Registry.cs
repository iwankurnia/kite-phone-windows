// What the computer remembers about phones (KiteOS kitephone/registry.py):
//   state\phones.json          paired phones (no secrets: adb keeps its own key in %USERPROFILE%\.android)
//   state\<id>\apps.json       the phone's app list
//   icons\<id>\<package>.png
// Everything that comes from the phone (package names, labels, model names) is checked here before it reaches a file
// name, a command or a shortcut. Thread-safe: workers read it while the UI thread changes it.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KitePhone.Agent;

/// <summary>One phones.json entry: {name, android, serials (last 6), guid, added, seen, address, screen [w,h,dpi], codec}.</summary>
internal sealed class PhoneRecord
{
    public string Name { get; set; } = "Phone";
    public string Android { get; set; } = "";
    public List<string> Serials { get; set; } = [];
    public string Guid { get; set; } = "";
    public long Added { get; set; }
    public long Seen { get; set; }
    public string Address { get; set; } = "";
    /// <summary>The phone's own screen [w px, h px, dpi], or null until read.</summary>
    public int[]? Screen { get; set; }
    /// <summary>h264 | h265, or "" until read.</summary>
    public string Codec { get; set; } = "";
    /// <summary>Keys this version does not know, kept as they were.</summary>
    public JsonObject Extra { get; set; } = [];

    public PhoneRecord Clone() => new()
    {
        Name = Name, Android = Android, Serials = [.. Serials], Guid = Guid, Added = Added, Seen = Seen,
        Address = Address, Screen = Screen is null ? null : [.. Screen], Codec = Codec,
        Extra = (JsonObject)Extra.DeepClone(),
    };
}

/// <summary>One apps.json entry {package, label, system?, icon_hash?}.</summary>
internal sealed record AppRecord(string Package, string Label, bool System = false, string IconHash = "");

internal static partial class Names
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+\z")]
    private static partial Regex Pkg();

    [GeneratedRegex(@"^[a-z0-9]{1,16}\z")]
    private static partial Regex Id();

    /// <summary>KiteOS registry.valid_package (PKG_RE).</summary>
    public static bool ValidPackage(string? pkg) => !string.IsNullOrEmpty(pkg) && pkg.Length <= 200 && Pkg().IsMatch(pkg);

    /// <summary>KiteOS registry.valid_id (ID_RE).</summary>
    public static bool ValidId(string? id) => !string.IsNullOrEmpty(id) && Id().IsMatch(id);

    [GeneratedRegex("[^a-z0-9]")]
    private static partial Regex NotIdChar();

    /// <summary>KiteOS registry.phone_id_for: a short id from ro.serialno; a phone that hides its serial gets a hash
    /// of what adb calls it instead.</summary>
    public static string PhoneIdFor(string? serialno, string fallback = "")
    {
        var clean = NotIdChar().Replace((serialno ?? "").ToLowerInvariant(), "");
        if (clean.Length >= 6 && clean != "unknown" && clean != "0123456789abcdef")
            return clean.Length > 16 ? clean[..16] : clean;
        var basis = fallback.Length > 0 ? fallback : (string.IsNullOrEmpty(serialno) ? "phone" : serialno);
        return Text.Sha1Hex(basis)[..12];
    }
}

internal static class JsonFiles
{
    public static JsonNode? Load(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>KiteOS registry.save_json: written to a temporary file beside it, then moved over it (atomic).</summary>
    public static void Save(string path, JsonNode data)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var tmp = Path.Combine(folder, ".kite-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            File.WriteAllText(tmp, Sorted(data)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n",
                new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>The keys in order (Python's sort_keys).</summary>
    static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(Sorted).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    public static string Str(JsonNode? node, string fallback = "") =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    public static long Num(JsonNode? node, long fallback = 0)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number)
            return fallback;
        return v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? (long)d : fallback;
    }

    public static bool True(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.True;
}

internal sealed class Registry
{
    readonly object _gate = new();
    readonly Places _places;
    OrderedDictionary<string, PhoneRecord> _phones = new();

    public Registry(Places places)
    {
        _places = places;
        Load();
    }

    public Places Places => _places;

    public void Load()
    {
        var data = JsonFiles.Load(_places.PhonesFile) as JsonObject;
        var phones = new OrderedDictionary<string, PhoneRecord>();
        if (data?["phones"] is JsonObject list)
            foreach (var (id, value) in list)
                if (Names.ValidId(id) && value is JsonObject rec)
                    phones[id] = FromJson(rec);
        lock (_gate)
            _phones = phones;
    }

    static PhoneRecord FromJson(JsonObject o)
    {
        var rec = new PhoneRecord();
        foreach (var (key, value) in o)
        {
            switch (key)
            {
                case "name": rec.Name = JsonFiles.Str(value, "Phone"); break;
                case "android": rec.Android = JsonFiles.Str(value); break;
                case "serials":
                    rec.Serials = value is JsonArray a ? a.Select(x => JsonFiles.Str(x)).Where(x => x.Length > 0).ToList() : [];
                    break;
                case "guid": rec.Guid = JsonFiles.Str(value); break;
                case "added": rec.Added = JsonFiles.Num(value); break;
                case "seen": rec.Seen = JsonFiles.Num(value); break;
                case "address": rec.Address = JsonFiles.Str(value); break;
                case "screen":
                    if (value is JsonArray s && s.Count == 3 && s.All(x => x is JsonValue v && v.GetValueKind() == JsonValueKind.Number))
                        rec.Screen = s.Select(x => (int)JsonFiles.Num(x)).ToArray();
                    break;
                case "codec": rec.Codec = JsonFiles.Str(value); break;
                default: rec.Extra[key] = value?.DeepClone(); break;
            }
        }
        return rec;
    }

    static JsonObject ToJson(PhoneRecord rec)
    {
        var o = (JsonObject)rec.Extra.DeepClone();
        o["name"] = rec.Name;
        o["android"] = rec.Android;
        o["serials"] = new JsonArray(rec.Serials.Select(s => (JsonNode)s).ToArray());
        if (rec.Guid.Length > 0) o["guid"] = rec.Guid;
        o["added"] = rec.Added;
        o["seen"] = rec.Seen;
        if (rec.Address.Length > 0) o["address"] = rec.Address;
        if (rec.Screen is { Length: 3 }) o["screen"] = new JsonArray(rec.Screen.Select(x => (JsonNode)x).ToArray());
        if (rec.Codec.Length > 0) o["codec"] = rec.Codec;
        return o;
    }

    void Save()
    {
        var phones = new JsonObject();
        foreach (var (id, rec) in _phones)
            phones[id] = ToJson(rec);
        JsonFiles.Save(_places.PhonesFile, new JsonObject { ["version"] = 1, ["phones"] = phones });
    }

    /// <summary>A copy of the paired phones, in their order.</summary>
    public OrderedDictionary<string, PhoneRecord> Phones
    {
        get
        {
            lock (_gate)
            {
                var copy = new OrderedDictionary<string, PhoneRecord>();
                foreach (var (k, v) in _phones)
                    copy[k] = v.Clone();
                return copy;
            }
        }
    }

    public IReadOnlyList<string> Ids
    {
        get { lock (_gate) return [.. _phones.Keys]; }
    }

    public int Count
    {
        get { lock (_gate) return _phones.Count; }
    }

    public bool Contains(string? id)
    {
        if (id is null) return false;
        lock (_gate) return _phones.ContainsKey(id);
    }

    public PhoneRecord? Get(string id)
    {
        lock (_gate) return _phones.TryGetValue(id, out var r) ? r.Clone() : null;
    }

    public string NameOf(string id, string fallback = "Phone")
    {
        lock (_gate) return _phones.TryGetValue(id, out var r) ? r.Name : fallback;
    }

    /// <summary>For the tests: put a record as it is.</summary>
    public void Put(string id, PhoneRecord rec)
    {
        lock (_gate) _phones[id] = rec;
    }

    // KiteOS Registry.add
    public PhoneRecord Add(string phoneId, string name, string serial, string android = "", string guid = "")
    {
        lock (_gate)
        {
            if (!_phones.TryGetValue(phoneId, out var rec))
                rec = new PhoneRecord { Added = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            rec.Name = Text.CleanText(name) is { Length: > 0 } n ? n : "Phone";
            rec.Android = Text.CleanText(android, 10);
            if (serial.Length > 0 && !rec.Serials.Contains(serial))
                rec.Serials.Add(serial);
            if (rec.Serials.Count > 6)
                rec.Serials = rec.Serials[^6..];
            if (guid.Length > 0)
                rec.Guid = Text.CleanText(guid, 120);
            rec.Seen = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _phones[phoneId] = rec;
            Save();
            return rec.Clone();
        }
    }

    /// <summary>KiteOS Registry.set_address: the phone's last Wi-Fi address (ip:port).</summary>
    public void SetAddress(string phoneId, string address)
    {
        lock (_gate)
            if (_phones.TryGetValue(phoneId, out var rec) && address.Length > 0 && rec.Address != address)
            {
                rec.Address = address;
                Save();
            }
    }

    /// <summary>KiteOS Registry.set_screen: [w px, h px, dpi].</summary>
    public void SetScreen(string phoneId, int[] screen)
    {
        lock (_gate)
            if (_phones.TryGetValue(phoneId, out var rec) && screen is { Length: 3 } &&
                (rec.Screen is null || !rec.Screen.SequenceEqual(screen)))
            {
                rec.Screen = [.. screen];
                rec.Extra.Remove("screen_dp");
                Save();
            }
    }

    public void SetCodec(string phoneId, string codec)
    {
        lock (_gate)
            if (_phones.TryGetValue(phoneId, out var rec) && codec.Length > 0 && rec.Codec != codec)
            {
                rec.Codec = codec;
                Save();
            }
    }

    public string? FindBySerial(string serial)
    {
        lock (_gate)
        {
            foreach (var (pid, rec) in _phones)
            {
                if (rec.Serials.Contains(serial))
                    return pid;
                if (rec.Guid.Length > 0 && serial.StartsWith(rec.Guid, StringComparison.Ordinal))
                    return pid;
            }
            return null;
        }
    }

    /// <summary>KiteOS Registry.forget: drop the phone and everything kept for it (app list, icons, wallpaper).
    /// Its Start shortcuts are removed by the agent (IShellLinks). Returns the files removed.</summary>
    public List<string> Forget(string phoneId)
    {
        var removed = new List<string>();
        lock (_gate)
        {
            _phones.Remove(phoneId);
            Save();
        }
        if (!Names.ValidId(phoneId))
            return removed;
        foreach (var folder in new[] { _places.PhoneStateDir(phoneId), _places.IconsDir(phoneId) })
        {
            if (!Directory.Exists(folder))
                continue;
            removed.AddRange(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var wallpaper = _places.WallpaperFile(phoneId);
        if (File.Exists(wallpaper))
        {
            try
            {
                File.Delete(wallpaper);
                removed.Add(wallpaper);
            }
            catch (IOException) { }
        }
        return removed;
    }

    // ---- app lists ----
    public List<AppRecord> Apps(string phoneId)
    {
        if (!Names.ValidId(phoneId))
            return [];
        var data = JsonFiles.Load(_places.AppsFile(phoneId)) as JsonObject;
        var output = new List<AppRecord>();
        if (data?["apps"] is JsonArray apps)
            foreach (var a in apps.OfType<JsonObject>())
            {
                var pkg = JsonFiles.Str(a["package"]);
                if (!Names.ValidPackage(pkg))
                    continue;
                output.Add(new AppRecord(pkg, JsonFiles.Str(a["label"], pkg), JsonFiles.True(a["system"]),
                    JsonFiles.Str(a["icon_hash"])));
            }
        return output;
    }

    // KiteOS Registry.save_apps
    public List<AppRecord> SaveApps(string phoneId, IEnumerable<AppRecord> apps, string source)
    {
        var keep = new List<AppRecord>();
        var seen = new HashSet<string>();
        foreach (var a in apps)
        {
            if (!Names.ValidPackage(a.Package) || !seen.Add(a.Package))
                continue;
            keep.Add(new AppRecord(a.Package, Text.CleanText(a.Label) is { Length: > 0 } l ? l : a.Package, a.System,
                a.IconHash.Length > 0 ? Text.CleanText(a.IconHash, 64) : ""));
        }
        keep = keep.OrderBy(a => a.Label.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var list = new JsonArray();
        foreach (var a in keep)
        {
            var o = new JsonObject { ["package"] = a.Package, ["label"] = a.Label };
            if (a.System) o["system"] = true;
            if (a.IconHash.Length > 0) o["icon_hash"] = a.IconHash;
            list.Add(o);
        }
        JsonFiles.Save(_places.AppsFile(phoneId), new JsonObject
        {
            ["source"] = source, ["time"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["apps"] = list,
        });
        return keep;
    }
}
