// KiteOS pages.ManagePage: every app on the phone with its version and size (All, System or User, the apps a
// person installed, first), sorted by name or size. Open, Stop, Save APK and Uninstall (apps a person
// installed); dragging an app into Explorer saves its APK there. An APK (or a folder of one app's APKs) dropped
// on the page, or chosen with Install, is installed on the phone.
using System.Collections.ObjectModel;
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KitePhone.UI;

internal sealed class AppRow(PackageInfo app, ManagePage page)
{
    public PackageInfo App { get; } = app;
    public ManagePage Page { get; } = page;
}

internal sealed class ManagePage : LibraryPage
{
    IReadOnlyList<PackageInfo> apps = [];
    readonly ObservableCollection<AppRow> shown = [];
    readonly ListBox list = new() { SelectionMode = SelectionMode.Single };
    readonly SearchBox search = new("Search apps", 200);
    readonly PillGroup sort = new([("name", "Name"), ("size", "Size")], "name", "Sort by");
    // which apps (KiteOS, owner 2026-12-08): all of them, the phone's own (system) or those a person
    // installed (user, the first shown)
    readonly PillGroup kind = new([("all", "All"), ("system", "System"), ("user", "User")], "user", "Which apps");
    readonly DockPanel filterRow = new() { LastChildFill = true, Margin = new Thickness(24, 0, 24, 8) };
    readonly StackPanel filters = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    AppRow? pressed;
    Point pressAt;

    public ManagePage(IPageHost host) : base(host, "Manage apps")
    {
        search.Changed += Fill;
        sort.Changed += _ => Fill();
        kind.Changed += _ => Fill();
        // the search and the two choices sit on their own row under the title, so the title is never cut
        sort.Margin = new Thickness(0, 0, 8, 0);
        filters.Children.Add(sort);
        filters.Children.Add(kind);
        DockPanel.SetDock(filters, Dock.Right);
        filterRow.Children.Add(filters);
        search.HorizontalAlignment = HorizontalAlignment.Left;
        search.Margin = new Thickness(0, 0, 12, 0);
        filterRow.Children.Add(search);
        HeadRight.Children.Add(Ui.Button("Install...", Ui.GAdd, click: (_, _) => ChooseAndInstall()));

        list.SetResourceReference(StyleProperty, "KiteBareList");
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "KiteRowItem");
        list.ItemTemplate = Ui.TemplateOf<AppRowView>();
        list.ItemsSource = shown;
        list.Padding = new Thickness(18, 0, 18, 16);
        Ui.AutomationName(list, "Apps on the phone");
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = Ui.Ancestor<Button>(e.OriginalSource as DependencyObject) is null ? RowAt(e.OriginalSource) : null;
            pressAt = e.GetPosition(this);
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (pressed is null || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - pressAt;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var row = pressed;
            pressed = null;
            DragApp(row.App);
        };
        list.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        list.MouseDoubleClick += (_, e) =>
        {
            if (RowAt(e.OriginalSource) is { App.Launchable: true } r) Host.Launch(r.App.Package);
        };
        list.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (RowAt(e.OriginalSource) is not { } r) return;
            list.SelectedItem = r;
            Menu(r.App, list);
            e.Handled = true;
        };
        var body = new DockPanel();
        DockPanel.SetDock(filterRow, Dock.Top);
        body.Children.Add(filterRow);
        body.Children.Add(list);
        Build(body);
        Reset();
    }

    static AppRow? RowAt(object source) => Ui.Ancestor<ListBoxItem>(source as DependencyObject)?.DataContext as AppRow;

    protected override void Reset()
    {
        apps = [];
        shown.Clear();
        Count.Text = "";
        ShowEmpty(PhoneId is null ? "The phone is not connected. Its apps show here when it is." : "");
    }

    protected override void Load() => LoadApps(again: false);

    protected override void Rescan() => LoadApps(again: true);

    async void LoadApps(bool again)
    {
        string? id = PhoneId;
        if (id is null || Loading || (apps.Count > 0 && !again)) return;
        int gen = Generation;
        Busy(true);
        if (apps.Count == 0) ShowEmpty("Reading the phone's apps...");
        IReadOnlyList<PackageInfo>? got;
        try { got = await Lib.PackagesAsync(id, Cancel); }
        catch (Exception) { got = null; }
        if (gen != Generation) return;
        Busy(false);
        if (got is null)
        {
            if (apps.Count == 0)
                ShowEmpty("The phone's apps could not be read. This needs the KiteOS Phone companion " +
                          "1.0.27 or later on the phone (it is updated when the phone connects).");
            return;
        }
        if (shown.Count > 0 && got.SequenceEqual(apps, PackageSame.Instance)) return;   // read again, nothing changed
        apps = got;
        Fill();
    }

    void Fill()
    {
        if (apps.Count == 0) return;
        string term = search.Term.ToLowerInvariant();
        string k = kind.ActiveId;
        var list2 = apps.Where(a => (k == "all" || (k == "system") == a.System) &&
                                    (term.Length == 0 || a.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                                     a.Package.Contains(term, StringComparison.OrdinalIgnoreCase)));
        list2 = sort.ActiveId == "size"
            ? list2.OrderByDescending(Words.AppSize)
            : list2.OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase);
        string? keep = (list.SelectedItem as AppRow)?.App.Package;
        shown.Clear();
        foreach (var a in list2) shown.Add(new AppRow(a, this));
        list.SelectedItem = shown.FirstOrDefault(r => r.App.Package == keep);
        Count.Text = shown.Count.ToString();
        ShowEmpty(shown.Count > 0 ? "" : "No app is called that.");
    }

    // ------------------------------------------------------------ the menu and its actions
    internal void Menu(PackageInfo a, FrameworkElement on)
    {
        var menu = new ContextMenu { PlacementTarget = on };
        menu.Items.Add(PhotosPage.MenuItem("Open", Ui.GOpen, () => Host.Launch(a.Package), a.Launchable));
        menu.Items.Add(PhotosPage.MenuItem("Stop", Ui.GStop, () => Stop(a)));
        menu.Items.Add(PhotosPage.MenuItem("Save APK...", Ui.GSave, () => SaveApk(a)));
        menu.Items.Add(new Separator());
        menu.Items.Add(PhotosPage.MenuItem("Uninstall...", Ui.GDelete, () => Uninstall(a), Words.Removable(a)));
        menu.IsOpen = true;
    }

    internal void Open(PackageInfo a) => Host.Launch(a.Package);

    async void Stop(PackageInfo a)
    {
        string? id = PhoneId;
        if (id is null) return;
        try { await Lib.StopAsync(id, a.Package); Note($"{a.Label} stopped."); }
        catch (Exception e) { Note($"{a.Label} could not be stopped: {Why(e)}.", "error"); }
    }

    async void SaveApk(PackageInfo a)
    {
        string? id = PhoneId;
        if (id is null) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"Save {a.Label}", InitialDirectory = KnownFolders.Downloads() };
        if (dialog.ShowDialog(Host.Owner) != true) return;
        Note($"Copying {a.Label} from the phone...");
        BeginWork($"Copying {a.Label}");
        try
        {
            string path = await Lib.SaveApkAsync(id, a, dialog.FolderName, Cancel);
            Note($"Saved {Path.GetFileName(path.TrimEnd('\\'))}.");
        }
        catch (Exception) { Note($"{a.Label} could not be copied from the phone.", "error"); }
        finally { EndWork(); }
    }

    async void Uninstall(PackageInfo a)
    {
        string? id = PhoneId;
        if (id is null) return;
        string what = a.System ? $"Remove the update of {a.Label}?" : $"Uninstall {a.Label}?";
        string text = a.System ? "The phone goes back to the version it came with." : "It is removed from the phone with its data.";
        if (!Dialog.Confirm(Host.Owner, what, text, "Uninstall", destructive: true)) return;
        try
        {
            await Lib.UninstallAsync(id, a.Package);
            Note($"{a.Label} is uninstalled.");
            LoadApps(again: true);
        }
        catch (Exception e)
        {
            Note($"{a.Label} was not uninstalled: {(e is PhoneError ? e.Message : "the phone refused.")}", "error");
        }
    }

    /// <summary>KiteOS ManagePage.on_drag_begin: the APK (a folder for split APKs) into the cache.</summary>
    void DragApp(PackageInfo a)
    {
        string? id = PhoneId;
        if (id is null) return;
        DragOut(async () =>
        {
            BeginWork($"Copying {a.Label}");
            try
            {
                string folder = CacheFolder(true, "apks", id, a.Package);
                Directory.CreateDirectory(folder);
                return [await Lib.SaveApkAsync(id, a, folder, Cancel)];
            }
            catch (Exception) { return []; }
            finally { EndWork(); }
        }, "The app could not be copied from the phone.");
    }

    void ChooseAndInstall()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Install on the phone", Filter = "Android apps (APK)|*.apk",
        };
        if (dialog.ShowDialog(Host.Owner) == true) Install(dialog.FileName);
    }

    protected override void Dropped(string[] paths)
    {
        foreach (var p in paths) Install(p);
    }

    /// <summary>KiteOS ManagePage.install: an APK, or a folder of one app's APKs (split APKs).</summary>
    async void Install(string path)
    {
        string? id = PhoneId;
        if (id is null)
        {
            Note("The phone is not connected.", "error");
            return;
        }
        string name = Path.GetFileName(path.TrimEnd('\\', '/'));
        bool folder = Directory.Exists(path);
        if (!(folder || name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)))
        {
            Note($"{name} is not an Android app (APK).", "error");
            return;
        }
        var parts = folder ? Directory.GetFiles(path, "*.apk").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList() : [path];
        if (parts.Count == 0)
        {
            Note($"{name} is not an Android app (APK).", "error");
            return;
        }
        Note($"Installing {name} on the phone... The phone may ask you to allow it.");
        var progress = BeginWork($"Installing {name}");
        try
        {
            await Lib.InstallAsync(id, parts, progress);
            Note($"{name} is installed on the phone.");
            LoadApps(again: true);
        }
        catch (Exception e)
        {
            string words = e is PhoneError or InvalidOperationException ? e.Message : "";
            var last = words.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            Note($"{name} was not installed: {last ?? "the phone refused."}", "error");
        }
        finally { EndWork(); }
    }

    /// <summary>Two reads of the app list are the same (PackageInfo's Parts list compares by reference).</summary>
    sealed class PackageSame : IEqualityComparer<PackageInfo>
    {
        public static readonly PackageSame Instance = new();
        public bool Equals(PackageInfo? x, PackageInfo? y) =>
            x is not null && y is not null && x with { Parts = [] } == y with { Parts = [] } && x.Parts.SequenceEqual(y.Parts);
        public int GetHashCode(PackageInfo p) => p.Package.GetHashCode();
    }
}

/// <summary>One app of Manage (KiteOS ManagePage.row): icon, name, "Version · size · Off", Open and ....</summary>
internal sealed class AppRowView : Grid
{
    readonly Image icon = new() { Width = 32, Height = 32 };
    readonly TextBlock name = Ui.Text("");
    readonly TextBlock sub = Ui.Text("", TextKind.Caption);
    readonly Button open;
    readonly Button more;

    public AppRowView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        Children.Add(icon);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(name);
        words.Children.Add(sub);
        SetColumn(words, 1);
        Children.Add(words);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        open = Ui.Button("Open", kind: ButtonKind.Flat, click: (_, _) =>
        {
            if (DataContext is AppRow r) r.Page.Open(r.App);
        });
        open.Margin = new Thickness(0, 0, 4, 0);
        more = Ui.RoundButton(Ui.GMore, "More", (_, _) =>
        {
            if (DataContext is AppRow r) r.Page.Menu(r.App, more!);
        });
        controls.Children.Add(open);
        controls.Children.Add(more);
        SetColumn(controls, 2);
        Children.Add(controls);
        DataContextChanged += (_, _) => Show();
    }

    void Show()
    {
        if (DataContext is not AppRow r) return;
        var a = r.App;
        name.Text = a.Label;
        long size = Words.AppSize(a);
        sub.Text = string.Join(" · ", new[]
        {
            a.Version.Length > 0 ? $"Version {a.Version}" : "", size > 0 ? Words.Size(size) : "", a.Enabled ? "" : "Off",
        }.Where(x => x.Length > 0));
        icon.Source = Images.Icon(a.Icon, 32, this) ?? Images.GenericPhone;
        open.Visibility = a.Launchable ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = a.Package;
        Ui.AutomationName(this, a.Label);
    }
}
