// Mapped keys in a phone app's frame (the macOS edition's StreamFrame key parts): the app's keymap is loaded when
// its picture comes, KeyPlanner turns a mapped key into timed touches, TouchPlayer sends them as fingers of their
// own over the control socket, at the picture's frame size when they go. Unmapped keys go on to the phone as typed.
//
//   Ctrl+Shift+K      mapped keys on or off for this app (remembered in its keymap)
//   keyboard button   in the title bar: the switch and Edit keys… (the editor over the picture: Win/KeyEditor.cs)
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using KitePhone.Keys;
using KitePhone.Stream;

namespace KitePhone.Win;

internal sealed class FrameKeys
{
    const int VK_K = 0x4B;

    readonly StreamPicture picture;
    readonly Window owner;
    readonly string key;
    readonly KeyPlanner planner;
    readonly TouchPlayer player;
    readonly HashSet<int> swallowUp = [];
    KeyEditor? editor;
    Popup? note;
    DispatcherTimer? noteTimer;

    /// <summary>Mapping on and something mapped (the title bar's button shows it).</summary>
    public event Action<bool>? ActiveChanged;
    public bool Active => planner.Active;
    public bool Editing => editor is not null;

    public FrameKeys(StreamPicture picture, Window owner)
    {
        this.picture = picture;
        this.owner = owner;
        key = picture.Stream.Request.Package is { Length: > 0 } pkg && KeymapStore.IsValidKey(pkg) ? pkg : KeymapStore.ScreenKey;
        var map = Load();
        planner = new KeyPlanner(map);
        player = new TouchPlayer(Touch) { OnMacroFinished = i => planner.MacroFinished(i) };
        picture.KeyFirst = OnKey;
        picture.FocusLost += ReleaseAll;
        Log($"{map.Bindings.Count} mapped, {(map.Enabled ? "on" : "off")}{(map.Preset is { } p ? $" (preset {p})" : "")}");
    }

    Keymap Load()
    {
        try
        {
            return KeymapStore.Load(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log("could not read the keys: " + e.Message);
            return new Keymap();
        }
    }

    void Save(Keymap map)
    {
        try
        {
            KeymapStore.Save(map, key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log("could not save the keys: " + e.Message);
        }
    }

    static void Log(string text) => KitePhone.Agent.AgentLog.Write("keys: " + text);

    void Touch(TouchPhase phase, ulong pointer, double x, double y)
    {
        if (picture.FractionPosition(x, y) is not { } p)
            return;
        var action = phase switch { TouchPhase.Down => MotionAction.Down, TouchPhase.Up => MotionAction.Up, _ => MotionAction.Move };
        picture.Stream.Send(ControlMessage.Touch(action, pointer, p, phase == TouchPhase.Up ? 0 : 1, 0, 0));
    }

    static bool Held(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int vk);

    /// <summary>A key in the picture before it goes to the phone: true = ours.</summary>
    bool OnKey(int vk, bool down, bool repeat)
    {
        if (editor is not null)
        {
            // the editor is open: keys are for it, never the phone
            if (down)
                editor.Activate();
            return true;
        }
        if (!down)
        {
            if (swallowUp.Remove(vk))
                return true;
            if (!planner.Down.Contains(vk))
                return false;
            var up = planner.KeyUp(vk, picture.Aspect);
            player.Run(up.Steps, up.Macro);
            return up.Consumed;
        }
        bool ctrl = Held(0x11), shift = Held(0x10), alt = Held(0x12), win = Held(0x5B) || Held(0x5C);
        if (vk == VK_K && ctrl && shift && !alt && !win)
        {
            if (!repeat)
                Toggle();
            swallowUp.Add(vk);
            return true;
        }
        var o = planner.KeyDown(vk, ctrl, alt, win, repeat, picture.Aspect);
        if (!o.Consumed)
            return false;
        player.Run(o.Steps, o.Macro);
        return true;
    }

    public void ReleaseAll()
    {
        player.ReleaseAll();
        planner.ReleaseAll();
        swallowUp.Clear();
    }

    /// <summary>Ctrl+Shift+K and the menu's switch.</summary>
    public void Toggle()
    {
        if (editor is not null)
            return;
        var map = planner.Keymap.Clone();
        map.Enabled = !map.Enabled;
        ReleaseAll();
        planner.SetKeymap(map);
        Save(map);
        ActiveChanged?.Invoke(planner.Active);
        Note(!map.Enabled ? "Keys off" : map.Bindings.Count == 0 ? "Keys on: none mapped yet (Edit keys…)" : "Keys on");
        Log(map.Enabled ? "on" : "off");
    }

    /// <summary>The keyboard button's menu: the switch and the editor.</summary>
    public void ShowMenu(FrameworkElement button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        if (planner.Keymap.Bindings.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No keys mapped in this app", IsEnabled = false });
        var on = new MenuItem { Header = "Mapped keys", IsCheckable = true, IsChecked = planner.Keymap.Enabled, InputGestureText = "Ctrl+Shift+K" };
        on.Click += (_, _) => Toggle();
        menu.Items.Add(on);
        var edit = new MenuItem { Header = "Edit keys…", IsEnabled = editor is null };
        edit.Click += (_, _) => OpenEditor();
        menu.Items.Add(edit);
        menu.IsOpen = true;
    }

    public void OpenEditor()
    {
        if (editor is not null || picture.Stream.Ended)
            return;
        ReleaseAll();
        var ed = new KeyEditor(owner, planner.Keymap.Clone(), KeymapPresets.Preset(key), picture.Aspect);
        ed.Done += map =>
        {
            editor = null;
            planner.SetKeymap(map);
            Save(map);
            ActiveChanged?.Invoke(planner.Active);
            picture.FocusPicture();
            Log($"saved {map.Bindings.Count} mapped, {(map.Enabled ? "on" : "off")}");
        };
        editor = ed;
        PlaceEditor();
        ed.Show();
        ed.Activate();
        Log("editing");
    }

    /// <summary>The frame moved or changed size: the editor follows the picture.</summary>
    public void PlaceEditor()
    {
        if (editor is not null && picture.PictureScreenRect() is { } r)
            editor.Place(r);
    }

    public void Close()
    {
        ReleaseAll();
        editor?.Close();
        editor = null;
        if (note is not null)
            note.IsOpen = false;
        noteTimer?.Stop();
    }

    /// <summary>A short note over the picture (a popup: the picture is another window).</summary>
    void Note(string text)
    {
        note ??= new Popup
        {
            AllowsTransparency = true,
            Placement = PlacementMode.Center,
            Child = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 8, 14, 9),
                Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x20, 0x20, 0x20)),
                Child = new TextBlock { Foreground = Brushes.White, FontSize = 13 },
            },
        };
        ((TextBlock)((Border)note.Child).Child).Text = text;
        note.PlacementTarget = picture;
        note.IsOpen = false;
        note.IsOpen = true;
        noteTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        noteTimer.Tick -= HideNote;
        noteTimer.Tick += HideNote;
        noteTimer.Stop();
        noteTimer.Start();
    }

    void HideNote(object? sender, EventArgs e)
    {
        noteTimer?.Stop();
        if (note is not null)
            note.IsOpen = false;
    }
}
