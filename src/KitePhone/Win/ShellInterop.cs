// COM interop for shortcuts (IShellLinkW + IPersistFile) and AppUserModel properties (IPropertyStore on a
// shortcut or on a window, SHGetPropertyStoreForWindow). Built-in COM, no packages.
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace KitePhone.Win;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PropertyKey
{
    public Guid FormatId;
    public int PropertyId;
    public PropertyKey(Guid fmt, int pid) { FormatId = fmt; PropertyId = pid; }
}

/// <summary>PROPVARIANT, only VT_EMPTY and VT_LPWSTR are used (24 bytes on x64).</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public IntPtr pointer;

    public const ushort VT_EMPTY = 0, VT_LPWSTR = 31;

    public static PropVariant FromString(string s) => new() { vt = VT_LPWSTR, pointer = Marshal.StringToCoTaskMemUni(s) };
    public static PropVariant Empty() => new() { vt = VT_EMPTY };
    public readonly string? AsString() => vt == VT_LPWSTR && pointer != IntPtr.Zero ? Marshal.PtrToStringUni(pointer) : null;
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out uint count);
    void GetAt(uint index, out PropertyKey key);
    void GetValue(ref PropertyKey key, out PropVariant value);
    void SetValue(ref PropertyKey key, ref PropVariant value);
    void Commit();
}

[ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkW
{
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
    void GetIDList(out IntPtr pidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
    void GetHotkey(out short hotkey);
    void SetHotkey(short hotkey);
    void GetShowCmd(out int cmd);
    void SetShowCmd(int cmd);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string rel, uint reserved);
    void Resolve(IntPtr hwnd, uint flags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
}

[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
internal class CShellLink { }

internal static class ShellInterop
{
    static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    public static readonly PropertyKey AppUserModelId = new(AppUserModel, 5);
    public static readonly PropertyKey RelaunchCommand = new(AppUserModel, 2);
    public static readonly PropertyKey RelaunchIconResource = new(AppUserModel, 3);
    public static readonly PropertyKey RelaunchDisplayNameResource = new(AppUserModel, 4);

    static Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant pv);

    static void Set(IPropertyStore store, PropertyKey key, string? value)
    {
        var pv = value is null ? PropVariant.Empty() : PropVariant.FromString(value);
        try { store.SetValue(ref key, ref pv); }
        finally { PropVariantClear(ref pv); }
    }

    public static string? Get(IPropertyStore store, PropertyKey key)
    {
        store.GetValue(ref key, out var pv);
        try { return pv.AsString(); }
        finally { PropVariantClear(ref pv); }
    }

    /// <summary>The window's own taskbar identity (its button, icon and pin). Null values remove them, which
    /// the documentation asks for before the window is destroyed.</summary>
    public static void SetWindowIdentity(IntPtr hwnd, string? appId, string? relaunchCommand, string? displayName,
        string? iconResource)
    {
        if (SHGetPropertyStoreForWindow(hwnd, ref IID_IPropertyStore, out var store) != 0 || store is null)
            return;
        try
        {
            // the relaunch properties first: the taskbar reads them when the id changes
            Set(store, RelaunchCommand, relaunchCommand);
            Set(store, RelaunchDisplayNameResource, displayName);
            Set(store, RelaunchIconResource, iconResource);
            Set(store, AppUserModelId, appId);
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>Writes a .lnk (target, arguments, icon, description, AppUserModelID).</summary>
    public static void WriteShortcut(string path, string target, string arguments, string? icon, string description,
        string appId)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            link.SetPath(target);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
            link.SetDescription(description);
            if (!string.IsNullOrEmpty(icon))
                link.SetIconLocation(icon, 0);
            var store = (IPropertyStore)link;
            Set(store, AppUserModelId, appId);
            store.Commit();
            var tmp = path + ".tmp.lnk";
            ((IPersistFile)link).Save(tmp, true);
            File.Move(tmp, path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>A shortcut's (target, arguments, icon, AppUserModelID), or null when it cannot be read.</summary>
    public static (string Target, string Arguments, string Icon, string AppId)? ReadShortcut(string path)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0x4 /* SLGP_RAWPATH */);
            var args = new StringBuilder(2048);
            link.GetArguments(args, args.Capacity);
            var icon = new StringBuilder(1024);
            link.GetIconLocation(icon, icon.Capacity, out _);
            var appId = Get((IPropertyStore)link, AppUserModelId) ?? "";
            return (target.ToString(), args.ToString(), icon.ToString(), appId);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return null;
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }
}
