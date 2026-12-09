// The Phone window's demo: the real PhoneWindow on a pretend agent, for looking at it and capturing it.
//   UiCheck.exe [--theme light|dark|system] [--page apps|photos|files|manage|settings|pair] [--large]
//               [--banner] [--scroll] [--away] [--max] [--software] [--title T] [--selftest]
// --software renders without the GPU so PrintWindow (build/winshot.ps1) can capture the window.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KitePhone.Core;
using KitePhone.UI;

namespace KitePhone.Demo;

public static class DemoMain
{
    [STAThread]
    public static int Main(string[] args)
    {
        string Arg(string name, string fallback)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }
        bool Has(string name) => args.Contains(name);

        Environment.SetEnvironmentVariable("KITE_PHONE_HOME", Path.Combine(Assets.Dir, "home"));
        if (Has("--software")) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
#pragma warning disable WPF0001 // ThemeMode is marked experimental
        app.ThemeMode = Arg("--theme", "system") switch
        {
            "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System,
        };
#pragma warning restore WPF0001
        if (Has("--large")) Ui.TextScale = 1.5;
        Assets.Make();
        if (Has("--selftest")) return SelfTest.Run();

        string page = Arg("--page", "apps");
        var agent = new FakeAgent(Has("--away"), noPhones: false);
        var w = new PhoneWindow(agent) { Title = Arg("--title", "Phone") };
        if (Has("--max")) w.WindowState = WindowState.Maximized;
        if (double.TryParse(Arg("--width", ""), out var width)) w.Width = width;
        w.Loaded += async (_, _) =>
        {
            await Task.Delay(300);
            switch (page)
            {
                case "photos" or "files" or "manage": w.SelectTab(page); break;
                case "settings": w.OpenSettings(true); break;
                case "pair":
                    w.AddPhone();
                    await agent.StartPairingAsync();
                    break;
            }
            if (Has("--banner"))
                agent.Say("error", "Unlock Galaxy S24 once: after a restart its apps cannot open until it has been unlocked.");
            await Task.Delay(900);
            if (page == "photos" && Has("--scroll"))
            {
                var sv = Find<ScrollViewer>(w).Where(s => s.IsVisible && s.ScrollableHeight > 0).OrderByDescending(s => s.ExtentHeight).FirstOrDefault();
                sv?.ScrollToVerticalOffset(1400);
                await Task.Delay(700);
                // choose one tile on screen, as a click would
                var tiles = Find<FrameworkElement>(w).Where(e => e.GetType().Name == "TileView" && e.IsVisible)
                    .Where(e => e.TranslatePoint(new Point(0, 0), w).Y is > 300 and < 600).Skip(1).Take(1).ToList();
                foreach (var t in tiles)
                    t.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                foreach (var t in tiles)
                    t.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            }
            if (page == "settings" && Has("--scroll"))
                Find<ScrollViewer>(w).Where(s => s.IsVisible && s.ScrollableHeight > 0).FirstOrDefault()?.ScrollToEnd();
            if (page == "files")
            {
                var lb = Find<ListBox>(w).FirstOrDefault(l => l.IsVisible && l.SelectionMode == SelectionMode.Extended);
                if (lb is not null) lb.SelectedIndex = 2;
            }
        };
        app.Run(w);
        return 0;
    }

    internal static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in Find<T>(c)) yield return d;
        }
    }
}
