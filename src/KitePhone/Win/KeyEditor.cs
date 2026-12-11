// The key editor: an overlay on a phone window's picture (Edit Keys… from the title bar's keyboard button). The
// mapped keys are drawn where they touch, as labelled round markers: swipes as arrows, a joystick as its circle with
// its four keys, a hold with a second ring, a macro with a ▶ badge. A floating strip at the top chooses the mode
// (Tap · Swipe · Hold · Joystick · Macro) and has Record/Stop, Reset to Preset, Clear All and Done.
//
//   Tap, Hold   press the key, then click where it touches (Tap: double-click for a double tap)
//   Swipe       press the key, then drag the swipe on the picture
//   Joystick    drag from its centre outwards (the size), then press its keys for up, left, down and right
//   Macro       press the key, Record, tap and swipe on the picture (recorded with their timing, nothing reaches
//               the phone), Stop
//
// Drag a marker to move it (a swipe's arrow head moves its end only); right-click it to change its key or delete it.
// A key already used is taken from what had it (the strip says so). Escape, Enter or Done leaves the editor; the
// frame saves. A port of KiteOS Phone for macOS (KitePhoneStream/KeyEditorView.swift).
//
// Windows: the picture is another process's window (an HwndHost child), so nothing of the frame's own WPF could be
// drawn over it (airspace). The editor is therefore its own borderless, transparent window, owned by the frame and
// placed by the frame exactly over the picture's letterboxed area (Place, in physical screen pixels). A light dim
// covers the picture, so the markers read on any picture and every click lands on the editor, never on the phone.
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KitePhone.Keys;
using static KitePhone.Win.Native;
using KeyBinding = KitePhone.Keys.KeyBinding;          // not System.Windows.Input's

namespace KitePhone.Win;

internal sealed class KeyEditor : Window
{
    public enum Mode { Tap, Swipe, Hold, Joystick, Macro }

    enum StepKind { PickKey, Place, StickKeys, Recording, ChangeKey }

    static readonly string[] ModeTitles = ["Tap", "Swipe", "Hold", "Joystick", "Macro"];
    static readonly Brush Dim = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)));
    static readonly Color Orange = Color.FromRgb(0xFF, 0x95, 0x00);
    static readonly Color Red = Color.FromRgb(0xFF, 0x3B, 0x30);

    Keymap keymap;
    readonly Keymap? preset;
    double frameAspect;

    Mode mode = Mode.Tap;
    // the step: what the next key or click does
    StepKind step = StepKind.PickKey;
    int stepKey;                                   // Place, Recording
    KeyPoint stickCentre;                          // StickKeys
    double stickRadius;
    List<int> stickKeys = [];
    int? stickReplacing;
    int changeIndex = -1;                          // ChangeKey

    Point? dragStart, dragNow;
    (int Index, bool SwipeEnd, Point Last)? moving;
    int? lastPlaced;
    List<MacroStep> recorded = [];
    int? recordStart;
    List<Point> recordPath = [];

    readonly Surface surface;
    readonly Border strip;
    readonly ToggleButton[] modeButtons;
    readonly TextBlock status;
    readonly Button record, reset, clear, done;

    bool finished;
    Rect? placed;

    /// <summary>Raised once with the edited map when Done, Enter or Escape is used; then the window closes.</summary>
    public event Action<Keymap>? Done;

    /// <summary>The picture's width / height (the phone's frame); 0 or less: the placed area is the picture.</summary>
    public double FrameAspect
    {
        get => frameAspect;
        set
        {
            frameAspect = value;
            surface.InvalidateVisual();
        }
    }

    /// <summary>The edited map so far (a copy of the one given; the given one is never changed).</summary>
    public Keymap Keymap => keymap;

    internal KeyEditor(Window owner, Keymap keymap, Keymap? preset, double frameAspect /* picture width/height */)
    {
        this.keymap = keymap.Clone();
        this.preset = preset;
        this.frameAspect = frameAspect;

        Owner = owner;
        Title = "Key editor";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        ShowActivated = true;
        Focusable = true;

        surface = new Surface(this) { Cursor = Cursors.Cross };
        surface.MouseLeftButtonDown += OnMouseDown;
        surface.MouseMove += OnMouseMove;
        surface.MouseLeftButtonUp += OnMouseUp;
        surface.MouseRightButtonDown += OnRightMouseDown;

        // ---- the strip
        modeButtons = new ToggleButton[ModeTitles.Length];
        var modesRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        for (var i = 0; i < ModeTitles.Length; i++)
        {
            var m = (Mode)i;
            var t = new ToggleButton
            {
                Content = ModeTitles[i],
                FontSize = 12,
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                Focusable = false,
                IsChecked = m == mode,
            };
            t.Click += (_, _) => ModeChosen(m);
            modeButtons[i] = t;
            modesRow.Children.Add(t);
        }
        status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 6, 0, 6),
        };
        record = StripButton("Record", RecordPressed);
        reset = StripButton("Reset to Preset", ResetPressed);
        clear = StripButton("Clear All", ClearPressed);
        done = StripButton("Done", Finish);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var b in new[] { record, reset, clear, done })
            buttons.Children.Add(b);
        reset.Visibility = preset is null ? Visibility.Collapsed : Visibility.Visible;

        strip = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Children = { modesRow, status, buttons } },
        };
        strip.Bind(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.Black);
        strip.Bind(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush", Brushes.Gray);
        strip.Bind(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush", Brushes.White);

        var root = new Grid { Children = { surface, strip } };
        root.SizeChanged += (_, _) => strip.Width = Math.Max(0, Math.Min(root.ActualWidth - 16, 460));
        Content = root;
        AutomationNameFor(this, "Key editor");

        PreviewKeyDown += OnKey;
        SourceInitialized += (_, _) => Reapply();
        Loaded += (_, _) =>
        {
            Reapply();
            Activate();
            Focus();
            Keyboard.Focus(this);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reapply);
        ShowStatus();
    }

    static void AutomationNameFor(DependencyObject o, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(o, name);

    static Button StripButton(string title, Action click)
    {
        var b = new Button
        {
            Content = title,
            FontSize = 12,
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(3, 0, 3, 0),
            Focusable = false,
        };
        b.Click += (_, _) => click();
        return b;
    }

    static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    // ------------------------------------------------------------------ placing

    /// <summary>Puts the editor over the picture's letterboxed area, given in physical screen pixels. Called on show
    /// and whenever the frame moves or resizes.</summary>
    public void Place(Rect screenPixels)
    {
        if (screenPixels.IsEmpty || !double.IsFinite(screenPixels.X) || !double.IsFinite(screenPixels.Width))
            return;
        placed = screenPixels;
        // DIPs first (so WPF's own idea of the window agrees), then the exact pixels
        var m = DeviceToDips();
        var tl = m.Transform(screenPixels.TopLeft);
        var br = m.Transform(screenPixels.BottomRight);
        Left = tl.X;
        Top = tl.Y;
        Width = Math.Max(1, br.X - tl.X);
        Height = Math.Max(1, br.Y - tl.Y);
        Reapply();
    }

    Matrix DeviceToDips()
    {
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } own)
            return own.TransformFromDevice;
        if (Owner is { } o && PresentationSource.FromVisual(o)?.CompositionTarget is { } theirs)
            return theirs.TransformFromDevice;
        return Matrix.Identity;
    }

    void Reapply()
    {
        if (placed is not Rect r)
            return;
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero)
            return;
        SetWindowPos(h, IntPtr.Zero, (int)Math.Round(r.X), (int)Math.Round(r.Y),
            Math.Max(1, (int)Math.Round(r.Width)), Math.Max(1, (int)Math.Round(r.Height)),
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    // ------------------------------------------------------------------ geometry

    Rect PictureRect => KeyEditorLogic.Fit(frameAspect, new Size(surface.ActualWidth, surface.ActualHeight));
    double ShortSide => Math.Min(PictureRect.Width, PictureRect.Height);
    KeyPoint Fraction(Point p) => KeyEditorLogic.ToFraction(p, PictureRect);
    Point ToView(KeyPoint f) => KeyEditorLogic.ToView(f, PictureRect);

    // ------------------------------------------------------------------ the strip

    void Say(string text) => status.Text = text;

    void ShowStatus(string prefix = "")
    {
        var lead = prefix.Length == 0 ? "" : prefix + " ";
        record.Content = "Record";
        record.IsEnabled = false;
        switch (step)
        {
            case StepKind.PickKey:
            {
                var text = mode switch
                {
                    Mode.Tap => "Tap: press a key, then click where it taps (double-click for a double tap).",
                    Mode.Swipe => "Swipe: press a key, then drag the swipe on the picture.",
                    Mode.Hold => "Hold: press a key, then click where the finger holds while the key is down.",
                    Mode.Joystick => "Joystick: drag from its centre outwards, then press its keys for up, left, down and right.",
                    _ => "Macro: press a key, then Record, tap and swipe on the picture, and Stop.",
                };
                if (keymap.Bindings.Count > 0)
                    text += " Drag a key to move it; right-click it for more.";
                Say(lead + text);
                break;
            }
            case StepKind.Place:
            {
                var name = KeyNames.Label(stepKey);
                var note = keymap.IndexOf(stepKey) is int i
                    ? $" ({name} {KeyEditorLogic.Describe(keymap.Bindings[i])} now: it will be replaced)"
                    : "";
                switch (mode)
                {
                    case Mode.Tap: Say($"{lead}Click where {name} taps{note}."); break;
                    case Mode.Hold: Say($"{lead}Click where {name} holds{note}."); break;
                    case Mode.Swipe: Say($"{lead}Drag the swipe for {name}{note}."); break;
                    case Mode.Macro:
                        record.IsEnabled = true;
                        Say($"{lead}Press Record, then tap and swipe for {name}{note}.");
                        break;
                    default: Say(lead); break;
                }
                break;
            }
            case StepKind.StickKeys:
            {
                var dir = KeyEditorLogic.StickDirections[Math.Min(stickKeys.Count, 3)];
                var sofar = stickKeys.Count == 0 ? "" : " (" + KeyEditorLogic.Labels(stickKeys) + ")";
                Say($"{lead}Press the key for {dir}{sofar}.");
                break;
            }
            case StepKind.Recording:
                record.Content = "Stop";
                record.IsEnabled = true;
                Say($"{lead}Recording {KeyNames.Label(stepKey)}: tap and swipe on the picture, then Stop. Nothing reaches the phone.");
                break;
            case StepKind.ChangeKey:
            {
                var b = keymap.Bindings[changeIndex];
                Say($"{lead}Press the new key for what {KeyNames.Label(b.Keys.Count > 0 ? b.Keys[0] : 0)} does.");
                break;
            }
        }
        record.Visibility = mode == Mode.Macro ? Visibility.Visible : Visibility.Collapsed;
        surface.InvalidateVisual();
    }

    void ModeChosen(Mode m)
    {
        mode = m;
        for (var i = 0; i < modeButtons.Length; i++)
            modeButtons[i].IsChecked = (Mode)i == m;
        CancelStep();
        ShowStatus();
    }

    void RecordPressed()
    {
        if (step == StepKind.Place && mode == Mode.Macro)
        {
            step = StepKind.Recording;
            recorded = [];
            recordStart = null;
            recordPath = [];
            ShowStatus();
        }
        else if (step == StepKind.Recording)
        {
            StopRecording(stepKey);
        }
    }

    void StopRecording(int k)
    {
        if (recorded.Count > 0 && recorded[^1].Phase != TouchPhase.Up)
            recorded.Add(recorded[^1] with { Phase = TouchPhase.Up });
        var steps = recorded;
        recorded = [];
        recordStart = null;
        recordPath = [];
        if (steps.Count == 0 || KeyBinding.Macro(k, steps).Sanitised is not { } b)
        {
            step = StepKind.Place;
            ShowStatus("Nothing was recorded.");
            return;
        }
        Commit(b);
    }

    void ResetPressed()
    {
        if (preset is null)
            return;
        CancelStep();
        keymap.Bindings = [.. preset.Bindings];
        keymap.Preset = preset.Preset;
        lastPlaced = null;
        ShowStatus($"Back to the {preset.Preset ?? "preset"} keys.");
    }

    void ClearPressed()
    {
        CancelStep();
        keymap.Bindings = [];
        lastPlaced = null;
        ShowStatus("All keys cleared.");
    }

    /// <summary>Leaves the editor: raises Done once with the edited map, then closes.</summary>
    public void Finish()
    {
        if (finished)
            return;
        finished = true;
        CancelStep();
        if (surface.IsMouseCaptured)
            surface.ReleaseMouseCapture();
        Done?.Invoke(keymap);
        Close();
    }

    void CancelStep()
    {
        step = StepKind.PickKey;
        stickKeys = [];
        stickReplacing = null;
        changeIndex = -1;
        dragStart = null;
        dragNow = null;
        moving = null;
        recorded = [];
        recordStart = null;
        recordPath = [];
    }

    void Commit(KeyBinding binding, int? replacing = null)
    {
        var removed = keymap.Put(binding, replacing);
        var at = keymap.Bindings.IndexOf(binding);
        lastPlaced = at < 0 ? null : at;
        var text = $"{KeyEditorLogic.Labels(binding.Keys)} {KeyEditorLogic.Describe(binding)}.";
        if (removed.Count > 0)
            text += " Replaced: " + string.Join(", ",
                removed.Select(r => $"{KeyEditorLogic.Labels(r.Keys)} {KeyEditorLogic.DescribePast(r)}")) + ".";
        CancelStep();
        ShowStatus(text);
    }

    // ------------------------------------------------------------------ keys

    void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        var mods = Keyboard.Modifiers;
        if (key == Key.Escape || key == Key.Enter || (key == Key.F4 && mods.HasFlag(ModifierKeys.Alt)))
        {
            e.Handled = true;
            Finish();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin)
        {
            e.Handled = key is not (Key.LWin or Key.RWin);
            return;
        }
        e.Handled = true;                          // nothing reaches the strip's buttons or the phone
        if (e.IsRepeat)
            return;
        if (mods.HasFlag(ModifierKeys.Windows))
            return;
        if (mods.HasFlag(ModifierKeys.Control) || mods.HasFlag(ModifierKeys.Alt))
        {
            Say("Keys with Ctrl or Alt are not mapped; press the key on its own.");
            return;
        }
        var code = KeyInterop.VirtualKeyFromKey(key);
        if (!KeyNames.IsMappable(code))
        {
            Say("That key cannot be mapped: use letters, digits, punctuation, Space, the arrows, F1–F12 or the keypad's digits.");
            return;
        }
        switch (step)
        {
            case StepKind.PickKey or StepKind.Place:
                if (mode == Mode.Joystick)
                {
                    Say("Drag from the joystick's centre outwards first, then press its four keys.");
                    return;
                }
                step = StepKind.Place;
                stepKey = code;
                ShowStatus();
                break;
            case StepKind.StickKeys:
                if (stickKeys.Contains(code))
                {
                    Say($"{KeyNames.Label(code)} is already one of this joystick's keys; press another.");
                    return;
                }
                stickKeys.Add(code);
                if (stickKeys.Count == 4)
                    Commit(KeyBinding.Joystick(stickKeys, stickCentre, stickRadius), stickReplacing);
                else
                    ShowStatus();
                break;
            case StepKind.Recording:
                Say("Recording: tap and swipe on the picture, then Stop.");
                break;
            case StepKind.ChangeKey:
            {
                if (changeIndex < 0 || changeIndex >= keymap.Bindings.Count)
                {
                    CancelStep();
                    ShowStatus();
                    return;
                }
                var i = changeIndex;
                Commit(keymap.Bindings[i] with { Keys = [code] }, i);
                break;
            }
        }
    }

    // ------------------------------------------------------------------ mouse

    void RecordStep(TouchPhase phase, Point p, int timestamp)
    {
        int t;
        if (recordStart is int s)
            t = unchecked(timestamp - s);
        else
        {
            recordStart = timestamp;
            t = 0;
        }
        var last = recorded.Count > 0 ? recorded[^1] : (MacroStep?)null;
        if (phase == TouchPhase.Move && last is { } l && t - l.T < KeyEditorLogic.RecordMoveEveryMs)
            return;
        if (phase == TouchPhase.Down && last is { } d && d.Phase != TouchPhase.Up)
            return;
        if (phase != TouchPhase.Down && (last is null || last.Value.Phase == TouchPhase.Up))
            return;
        if (recorded.Count >= KeyBinding.MaxMacroSteps)
            return;
        var f = Fraction(p);
        recorded.Add(new MacroStep(t, phase, f.X, f.Y));
        recordPath.Add(p);
        surface.InvalidateVisual();
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Keyboard.Focus(this);
        var p = e.GetPosition(surface);
        surface.CaptureMouse();
        var pic = PictureRect;
        switch (step)
        {
            case StepKind.Recording:
                RecordStep(TouchPhase.Down, p, e.Timestamp);
                return;
            case StepKind.Place when mode is Mode.Tap or Mode.Hold or Mode.Swipe:
                dragStart = p;
                dragNow = p;
                return;
            case StepKind.PickKey:
                if (mode == Mode.Tap && e.ClickCount == 2 && lastPlaced is int i && i < keymap.Bindings.Count
                    && keymap.Bindings[i].Kind == KeyBindingKind.Tap
                    && (ToView(keymap.Bindings[i].At) - p).Length <= KeyEditorLogic.MarkerRadius * 2)
                {
                    keymap.Bindings[i] = keymap.Bindings[i] with { Taps = 2 };
                    ShowStatus($"{KeyNames.Label(keymap.Bindings[i].Keys[0])} double-taps.");
                    return;
                }
                if (KeyEditorLogic.Hit(keymap.Bindings, pic, p) is { } h)
                {
                    moving = (h.Index, h.SwipeEnd, p);
                    return;
                }
                if (mode == Mode.Joystick)
                {
                    dragStart = p;
                    dragNow = p;
                }
                return;
        }
        if (KeyEditorLogic.Hit(keymap.Bindings, pic, p) is { } hit)
            moving = (hit.Index, hit.SwipeEnd, p);
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;
        var p = e.GetPosition(surface);
        if (step == StepKind.Recording)
        {
            RecordStep(TouchPhase.Move, p, e.Timestamp);
            return;
        }
        if (moving is { } m)
        {
            var r = PictureRect;
            if (r.Width <= 0 || r.Height <= 0 || m.Index >= keymap.Bindings.Count)
                return;
            keymap.Bindings[m.Index] = KeyEditorLogic.Move(keymap.Bindings[m.Index], m.SwipeEnd,
                (p.X - m.Last.X) / r.Width, (p.Y - m.Last.Y) / r.Height);
            moving = (m.Index, m.SwipeEnd, p);
            surface.InvalidateVisual();
            return;
        }
        if (dragStart is not null)
        {
            dragNow = p;
            surface.InvalidateVisual();
        }
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var p = e.GetPosition(surface);
        if (surface.IsMouseCaptured)
            surface.ReleaseMouseCapture();
        if (step == StepKind.Recording)
        {
            RecordStep(TouchPhase.Up, p, e.Timestamp);
            return;
        }
        if (moving is not null)
        {
            moving = null;
            surface.InvalidateVisual();
            return;
        }
        if (dragStart is not Point start)
            return;
        dragStart = null;
        dragNow = null;
        var distance = (p - start).Length;
        if (step == StepKind.Place)
        {
            var k = stepKey;
            switch (mode)
            {
                case Mode.Tap: Commit(KeyBinding.Tap(k, Fraction(p))); break;
                case Mode.Hold: Commit(KeyBinding.Hold(k, Fraction(p))); break;
                case Mode.Swipe:
                    if (distance < 10)
                    {
                        Say("Drag a little further for a swipe.");
                        surface.InvalidateVisual();
                        return;
                    }
                    Commit(KeyBinding.Swipe(k, Fraction(start), Fraction(p)));
                    break;
            }
        }
        else if (step == StepKind.PickKey && mode == Mode.Joystick)
        {
            if (distance < 12 || ShortSide <= 0)
            {
                Say("Drag outwards from the joystick's centre to set its size.");
                surface.InvalidateVisual();
                return;
            }
            step = StepKind.StickKeys;
            stickCentre = Fraction(start);
            stickRadius = distance / ShortSide;
            stickKeys = [];
            stickReplacing = null;
            ShowStatus();
        }
        else
        {
            surface.InvalidateVisual();
        }
    }

    void OnRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var p = e.GetPosition(surface);
        if (KeyEditorLogic.Hit(keymap.Bindings, PictureRect, p) is not { } h)
            return;
        var i = h.Index;
        var b = keymap.Bindings[i];
        var menu = new ContextMenu { PlacementTarget = surface, Placement = PlacementMode.MousePoint };
        void Item(string title, Action act, bool on = false)
        {
            var it = new MenuItem { Header = title, IsChecked = on };
            it.Click += (_, _) => act();
            menu.Items.Add(it);
        }
        if (b.Kind == KeyBindingKind.Tap)
            Item("Double Tap", () => ToggleDouble(i), b.TapCount == 2);
        if (b.Kind == KeyBindingKind.Swipe)
        {
            Item("Quick (120 ms)", () => SwipeSpeed(i, 120), b.SwipeMs == 120);
            Item("Normal (180 ms)", () => SwipeSpeed(i, 180), b.SwipeMs == 180);
            Item("Slow (400 ms)", () => SwipeSpeed(i, 400), b.SwipeMs == 400);
        }
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        Item(b.Kind == KeyBindingKind.Joystick ? "Change Keys…" : "Change Key…", () => ChangeKey(i));
        Item("Delete", () => DeleteBinding(i));
        menu.Closed += (_, _) => Keyboard.Focus(this);
        menu.IsOpen = true;
    }

    void ToggleDouble(int i)
    {
        if (i >= keymap.Bindings.Count)
            return;
        var b = keymap.Bindings[i];
        keymap.Bindings[i] = b = b with { Taps = b.TapCount == 2 ? 1 : 2 };
        ShowStatus($"{KeyNames.Label(b.Keys[0])} {KeyEditorLogic.Describe(b)}.");
    }

    void SwipeSpeed(int i, int ms)
    {
        if (i >= keymap.Bindings.Count)
            return;
        var b = keymap.Bindings[i] = keymap.Bindings[i] with { DurationMs = ms };
        ShowStatus($"{KeyNames.Label(b.Keys[0])} swipes in {ms} ms.");
    }

    void ChangeKey(int i)
    {
        if (i >= keymap.Bindings.Count)
            return;
        CancelStep();
        var b = keymap.Bindings[i];
        if (b.Kind == KeyBindingKind.Joystick)
        {
            step = StepKind.StickKeys;
            stickCentre = b.At;
            stickRadius = b.Radius ?? 0.1;
            stickKeys = [];
            stickReplacing = i;
        }
        else
        {
            step = StepKind.ChangeKey;
            changeIndex = i;
        }
        Keyboard.Focus(this);
        ShowStatus();
    }

    void DeleteBinding(int i)
    {
        if (i >= keymap.Bindings.Count)
            return;
        CancelStep();
        var b = keymap.Bindings[i];
        keymap.Bindings.RemoveAt(i);
        lastPlaced = null;
        ShowStatus($"{KeyEditorLogic.Labels(b.Keys)} deleted.");
    }

    // ------------------------------------------------------------------ drawing

    sealed class Surface(KeyEditor editor) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => editor.Render(dc, new Size(ActualWidth, ActualHeight));
    }

    static Color AccentColour()
    {
        var app = Application.Current;
        foreach (var key in new[] { "SystemAccentColorDark1", "SystemAccentColor" })
            if (app?.TryFindResource(key) is Color c)
                return c;
        if (app?.TryFindResource("AccentFillColorDefaultBrush") is SolidColorBrush b)
            return b.Color;
        return Color.FromRgb(0x00, 0x78, 0xD4);
    }

    static Color Mix(Color a, Color b, double t) => Color.FromArgb(a.A,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);

    static SolidColorBrush BrushOf(Color c) => Frozen(new SolidColorBrush(c));

    double PixelsPerDip => VisualTreeHelper.GetDpi(surface).PixelsPerDip;

    void Render(DrawingContext dc, Size size)
    {
        dc.DrawRectangle(Dim, null, new Rect(size));
        var accent = AccentColour();
        // arrows first, markers on top (the video presets' ↑ and ↓ swipes share a line)
        foreach (var arrows in new[] { true, false })
            for (var i = 0; i < keymap.Bindings.Count; i++)
                DrawBinding(dc, keymap.Bindings[i], moving?.Index == i ? Mix(accent, Colors.White, 0.3) : accent, arrows);
        // what is being made
        if (dragStart is Point s && dragNow is Point n)
        {
            var pen = new Pen(Brushes.White, 2) { DashStyle = new DashStyle([2.5, 2], 0) };
            pen.Freeze();
            if (mode == Mode.Joystick)
            {
                var r = (n - s).Length;
                dc.DrawEllipse(null, pen, s, r, r);
            }
            else if (mode == Mode.Swipe)
            {
                dc.DrawLine(pen, s, n);
            }
        }
        if (step == StepKind.StickKeys)
        {
            var keys = stickKeys.Concat(Enumerable.Repeat(-1, 4 - stickKeys.Count)).ToList();
            DrawBinding(dc, KeyBinding.Joystick(keys, stickCentre, stickRadius), Orange, arrows: false);
        }
        if (recordPath.Count > 1)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(recordPath[0], false, false);
                for (var k = 1; k < recordPath.Count; k++)
                {
                    if (k < recorded.Count && recorded[k].Phase == TouchPhase.Down)
                        ctx.BeginFigure(recordPath[k], false, false);
                    else
                        ctx.LineTo(recordPath[k], true, true);
                }
            }
            g.Freeze();
            var pen = new Pen(BrushOf(Red), 2) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }

    void DrawBinding(DrawingContext dc, KeyBinding b, Color colour, bool arrows)
    {
        var pic = PictureRect;
        var c = ToView(b.At);
        var brush = BrushOf(colour);
        if (arrows)
        {
            if (b.Kind == KeyBindingKind.Swipe)
                Arrow(dc, c, ToView(b.To ?? b.At), brush);
            return;
        }
        var label = b.Keys.Count > 0 && b.Keys[0] >= 0 ? KeyNames.Label(b.Keys[0]) : "";
        switch (b.Kind)
        {
            case KeyBindingKind.Tap:
                Marker(dc, c, label, colour);
                if (b.TapCount == 2)
                    Badge(dc, new Point(c.X + 13, c.Y + 12), "×2", brush);
                break;
            case KeyBindingKind.Hold:
                dc.DrawEllipse(null, new Pen(brush, 2), c, 20, 20);
                Marker(dc, c, label, colour);
                break;
            case KeyBindingKind.Swipe:
                Marker(dc, c, label, colour);
                break;
            case KeyBindingKind.Joystick:
            {
                var r = (b.Radius ?? 0.1) * Math.Min(pic.Width, pic.Height);
                dc.DrawEllipse(BrushOf(WithAlpha(colour, 0.25)), new Pen(brush, 2), c, r, r);
                dc.DrawEllipse(brush, null, c, 4, 4);
                var points = KeyEditorLogic.StickLabelPoints(c, r);
                for (var k = 0; k < points.Length; k++)
                {
                    var key = k < b.Keys.Count ? b.Keys[k] : -1;
                    Marker(dc, points[k], key < 0 ? "" : KeyNames.Label(key), colour, 12);
                }
                break;
            }
            case KeyBindingKind.Macro:
                Marker(dc, c, label, colour);
                Badge(dc, new Point(c.X + 13, c.Y - 12), "▶", brush);
                break;
        }
    }

    FormattedText Text(string s, double size, FontWeight weight, Brush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size, brush, PixelsPerDip);

    void Marker(DrawingContext dc, Point c, string label, Color colour, double radius = KeyEditorLogic.MarkerRadius)
    {
        var text = Text(label, label.Length > 2 ? 10 : 13, FontWeights.Bold, Brushes.White);
        var r = Math.Max(radius, text.Width / 2 + 4);
        var ring = new Pen(BrushOf(WithAlpha(Colors.White, 0.9)), 1.5);
        dc.DrawEllipse(BrushOf(WithAlpha(colour, 0.9)), ring, c, r, r);
        dc.DrawText(text, new Point(c.X - text.Width / 2, c.Y - text.Height / 2));
    }

    void Badge(DrawingContext dc, Point c, string label, Brush colour)
    {
        var text = Text(label, 9, FontWeights.Black, colour);
        var r = Math.Max(7, text.Width / 2 + 3);
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(c.X - r, c.Y - 7, 2 * r, 14), 7, 7);
        dc.DrawText(text, new Point(c.X - text.Width / 2, c.Y - text.Height / 2));
    }

    /// <summary>A swipe's arrow, in a lane just to the right of its line (two swipes the opposite ways along one line
    /// keep apart, as traffic does); the end handle stays on the line's end.</summary>
    static void Arrow(DrawingContext dc, Point start, Point end, Brush colour)
    {
        var (a, b, wings) = KeyEditorLogic.ArrowShape(start, end);
        dc.DrawEllipse(colour, null, end, 5, 5);
        var pen = new Pen(colour, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        dc.DrawLine(pen, a, b);
        foreach (var w in wings)
            dc.DrawLine(pen, b, w);
    }
}

/// <summary>The key editor's pure geometry and wording (no WPF state), kept apart so it can be tested.</summary>
internal static class KeyEditorLogic
{
    public const double MarkerRadius = 15;
    /// <summary>A recorded macro keeps a move only this long after the last step (ms).</summary>
    public const int RecordMoveEveryMs = 12;

    /// <summary>A joystick's keys, in the order they are asked for and stored.</summary>
    public static readonly string[] StickDirections = ["up", "left", "down", "right"];

    /// <summary>The picture (width / height = ASPECT) fitted and centred in AREA; the whole area when ASPECT is not
    /// positive.</summary>
    public static Rect Fit(double aspect, Size area)
    {
        if (area.Width <= 0 || area.Height <= 0)
            return new Rect(0, 0, Math.Max(0, area.Width), Math.Max(0, area.Height));
        if (!(aspect > 0) || !double.IsFinite(aspect))
            return new Rect(area);
        var w = area.Width;
        var h = w / aspect;
        if (h > area.Height)
        {
            h = area.Height;
            w = h * aspect;
        }
        return new Rect((area.Width - w) / 2, (area.Height - h) / 2, w, h);
    }

    public static Point ToView(KeyPoint f, Rect picture) =>
        new(picture.X + f.X * picture.Width, picture.Y + f.Y * picture.Height);

    /// <summary>The point as fractions of the picture, clamped to it.</summary>
    public static KeyPoint ToFraction(Point p, Rect picture) =>
        picture.Width <= 0 || picture.Height <= 0
            ? new KeyPoint(0.5, 0.5)
            : new KeyPoint((p.X - picture.X) / picture.Width, (p.Y - picture.Y) / picture.Height).Clamped;

    /// <summary>Where a joystick's four key labels sit: up, left, down, right of CENTRE by RADIUS.</summary>
    public static Point[] StickLabelPoints(Point centre, double radius) =>
    [
        new(centre.X, centre.Y - radius), new(centre.X - radius, centre.Y),
        new(centre.X, centre.Y + radius), new(centre.X + radius, centre.Y),
    ];

    /// <summary>The binding under P, the topmost (last drawn) first: a swipe's end handle, a marker, a joystick's
    /// key labels. SwipeEnd says the end handle was hit.</summary>
    public static (int Index, bool SwipeEnd)? Hit(IReadOnlyList<KeyBinding> bindings, Rect picture, Point p)
    {
        const double r = MarkerRadius + 2;
        bool Near(Point a) => (a - p).Length <= r;
        var shortSide = Math.Min(picture.Width, picture.Height);
        for (var i = bindings.Count - 1; i >= 0; i--)
        {
            var b = bindings[i];
            if (b.Kind == KeyBindingKind.Swipe && b.To is KeyPoint to && Near(ToView(to, picture)))
                return (i, true);
            var at = ToView(b.At, picture);
            if (Near(at))
                return (i, false);
            if (b.Kind == KeyBindingKind.Joystick
                && StickLabelPoints(at, (b.Radius ?? 0.1) * shortSide).Any(Near))
                return (i, false);
        }
        return null;
    }

    /// <summary>The binding moved by DX, DY (fractions of the picture): a swipe's end only when SWIPEEND, else all
    /// of it (a swipe's both ends, a macro's every touch).</summary>
    public static KeyBinding Move(KeyBinding b, bool swipeEnd, double dx, double dy)
    {
        KeyPoint Shift(KeyPoint k) => new KeyPoint(k.X + dx, k.Y + dy).Clamped;
        if (swipeEnd && b.To is KeyPoint to)
            return b with { To = Shift(to) };
        return b with
        {
            At = Shift(b.At),
            To = b.To is KeyPoint t ? Shift(t) : null,
            Steps = b.Steps?.Select(s =>
            {
                var q = Shift(new KeyPoint(s.X, s.Y));
                return new MacroStep(s.T, s.Phase, q.X, q.Y);
            }).ToList(),
        };
    }

    /// <summary>A swipe's arrow from START to END: the shaft A→B in a lane 7 to its right, stopping short of the end
    /// (clear of a marker there), and the two ends of its head.</summary>
    public static (Point A, Point B, Point[] Wings) ArrowShape(Point start, Point end)
    {
        var len = (end - start).Length;
        const double lane = 7;
        var ox = len > 0 ? -(end.Y - start.Y) / len * lane : 0;
        var oy = len > 0 ? (end.X - start.X) / len * lane : 0;
        var shortBy = len > 0 ? Math.Min(MarkerRadius + 6, len / 2) / len : 0;
        var a = new Point(start.X + ox, start.Y + oy);
        var b = new Point(end.X + ox - (end.X - start.X) * shortBy, end.Y + oy - (end.Y - start.Y) * shortBy);
        var angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
        const double head = 12;
        var wings = new[] { Math.PI * 0.82, -Math.PI * 0.82 }
            .Select(side => new Point(b.X + head * Math.Cos(angle + side), b.Y + head * Math.Sin(angle + side)))
            .ToArray();
        return (a, b, wings);
    }

    public static string Labels(IEnumerable<int> keys) => string.Join(" ", keys.Select(KeyNames.Label));

    public static string Describe(KeyBinding b) => b.Kind switch
    {
        KeyBindingKind.Tap => b.TapCount == 2 ? "double-taps" : "taps",
        KeyBindingKind.Swipe => "swipes",
        KeyBindingKind.Hold => "holds",
        KeyBindingKind.Joystick => "moves a joystick",
        _ => "plays a macro",
    };

    public static string DescribePast(KeyBinding b) => b.Kind switch
    {
        KeyBindingKind.Tap => b.TapCount == 2 ? "double-tapped" : "tapped",
        KeyBindingKind.Swipe => "swiped",
        KeyBindingKind.Hold => "held",
        KeyBindingKind.Joystick => "was a joystick",
        _ => "played a macro",
    };
}
