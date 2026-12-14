// KiteOS pages.FilesPage: the phone's storage and its memory cards or USB drives, folder by folder (hidden files
// behind a switch). A click chooses (Ctrl or Shift for more, to drag several), a double-click opens, a right-click gives the menu;
// dragging into Explorer copies; files and folders dropped on the page go into the folder shown. Its menu saves
// to Downloads, renames and deletes (on the phone: there is no bin).
using System.Collections.ObjectModel;
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace KitePhone.UI;

internal sealed class FileEntry(PhoneFile file, FilesPage page)
{
    public PhoneFile File { get; } = file;
    public FilesPage Page { get; } = page;
}

internal sealed class FilesPage : LibraryPage
{
    const string Home = "/sdcard";          // KiteOS library.PHONE_HOME
    static readonly string[] Roots = ["/sdcard", "/storage"];   // KiteOS library.PHONE_ROOTS

    string folder = Home;
    IReadOnlyList<PhoneFile> entries = [];
    /// <summary>The phone's memory cards and USB drives (KiteOS FilesPage.places), asked when the tab opens and on
    /// its rescan: one adb call, nothing while idle.</summary>
    IReadOnlyList<PhoneVolume> places = [];
    readonly ObservableCollection<FileEntry> shown = [];
    readonly ListBox list = new() { SelectionMode = SelectionMode.Extended };
    readonly Button up;
    // the phone's storage or a memory card, and the folder in it, on a line of their own under the title (owner,
    // 2026-12-15: "make the phone/sdcard > .... path below the Files"): the button names the storage and chooses
    // another when the phone has a card or a drive in
    readonly Button place;
    readonly TextBlock where = Ui.Text("", TextKind.Muted);
    string whereText = "";
    readonly CheckBox hidden = Ui.Switch("Hidden files");
    // a press on a chosen row: "only this one" waits for the release, a drag of the choice may follow
    FileEntry? pressed;
    Point pressAt;
    bool chooseOnRelease;

    public FilesPage(IPageHost host) : base(host, "Files")
    {
        up = Ui.RoundButton(Ui.GUp, "Up a folder", (_, _) => Go(ParentFolder(folder)));
        up.Margin = new Thickness(0, 0, 8, 0);
        HeadLeft.Children.Insert(0, up);
        HeadLeft.Children.Remove(Count);
        Head.Margin = new Thickness(Head.Margin.Left, Head.Margin.Top, Head.Margin.Right, 2);
        place = Ui.Button("Phone", Ui.GPhone, ButtonKind.Flat, (_, _) => PlaceMenu());
        place.ToolTip = "Phone storage or memory card";
        Ui.AutomationName(place, "Phone storage or memory card");
        place.VerticalAlignment = VerticalAlignment.Center;
        where.VerticalAlignment = VerticalAlignment.Center;
        where.Margin = new Thickness(6, 0, 0, 0);
        where.TextTrimming = TextTrimming.CharacterEllipsis;
        where.SizeChanged += (_, _) => FitWhere();
        var line = new Grid { Margin = new Thickness(14, 0, 24, 8) };   // the flat button's padding lines its icon up with Up
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.Children.Add(place);
        Grid.SetColumn(where, 1);
        line.Children.Add(where);

        var hiddenRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var hiddenWords = Ui.Text("Hidden files");
        hiddenWords.VerticalAlignment = VerticalAlignment.Center;
        hiddenWords.Margin = new Thickness(0, 0, 8, 0);
        hiddenRow.Children.Add(hiddenWords);
        hiddenRow.Children.Add(hidden);
        hidden.Checked += (_, _) => Fill();
        hidden.Unchecked += (_, _) => Fill();
        HeadRight.Children.Add(hiddenRow);
        HeadRight.Children.Add(Ui.Button("New folder", Ui.GNewFolder, ButtonKind.Flat, (_, _) => NewFolder()));
        var send = Ui.Button("Send here...", Ui.GSend, click: (_, _) => ChooseAndSend());
        send.Margin = new Thickness(6, 0, 0, 0);
        HeadRight.Children.Add(send);

        list.SetResourceReference(StyleProperty, "KiteBareList");
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "KiteRowItem");
        list.ItemTemplate = Ui.TemplateOf<FileRowView>();
        list.ItemsSource = shown;
        list.Padding = new Thickness(18, 0, 18, 16);
        Ui.AutomationName(list, "Files on the phone");
        list.PreviewMouseLeftButtonDown += OnPress;
        list.PreviewMouseMove += OnMove;
        list.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (pressed is not null && chooseOnRelease)
            {
                list.SelectedItems.Clear();
                list.SelectedItem = pressed;
            }
            pressed = null;
            chooseOnRelease = false;
        };
        list.MouseDoubleClick += (_, e) =>
        {
            if (EntryAt(e.OriginalSource) is { } fe) Activate(fe.File);
        };
        list.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (EntryAt(e.OriginalSource) is not { } fe) return;
            Menu(fe, list);
            e.Handled = true;
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && list.SelectedItem is FileEntry fe) Activate(fe.File);
            else if (e.Key == Key.Back && up.IsEnabled) Go(ParentFolder(folder));
            else if (e.Key == Key.Delete && list.SelectedItem is FileEntry de) Delete(de.File);
            else if (e.Key == Key.F2 && list.SelectedItem is FileEntry re) Rename(re.File);
            else return;
            e.Handled = true;
        };
        Build(list, under: line);
        Reset();
    }

    static FileEntry? EntryAt(object source) =>
        Ui.Ancestor<ListBoxItem>(source as DependencyObject)?.DataContext as FileEntry;

    /// <summary>KiteOS library.phone_path_ok: under /sdcard or /storage, no "..".</summary>
    static bool PathOk(string path) =>
        !string.IsNullOrEmpty(path) && !path.Split('/').Contains("..") &&
        Roots.Any(r => path == r || path.StartsWith(r + "/", StringComparison.Ordinal));

    /// <summary>The folder above (Up stops at the top of the phone's storage or of a card).</summary>
    static string ParentFolder(string path)
    {
        int i = path.TrimEnd('/').LastIndexOf('/');
        return i > 0 ? path[..i] : path;
    }

    /// <summary>KiteOS FilesPage.place_info: the storage FOLDER is on (its top folder, name and icon), or null.</summary>
    (string Root, string Name, string Glyph)? PlaceOf(string path)
    {
        string norm = path.TrimEnd('/');
        var all = new List<(string Root, string Name, string Glyph)> { (Home, "Phone", Ui.GPhone) };
        all.AddRange(places.Select(v => (v.Path, v.Name, v.Card ? Ui.GSdCard : Ui.GUsb)));
        foreach (var at in all)
            if (norm == at.Root || norm.StartsWith(at.Root + "/", StringComparison.Ordinal))
                return at;
        return null;
    }

    // ------------------------------------------------------------ reading
    protected override void Reset()
    {
        folder = Home;
        entries = [];
        places = [];
        shown.Clear();
        ShowWhere();
        up.IsEnabled = false;
        ShowEmpty(PhoneId is null ? "The phone is not connected. Its files show here when it is." : "");
    }

    protected override void Load()
    {
        if (entries.Count > 0) return;
        _ = ReadPlaces();
        Go(folder);
    }

    protected override async void Rescan()
    {
        int gen = Generation;
        await ReadPlaces();
        if (gen != Generation) return;
        // the card it showed was taken out: back to the phone's storage
        Go(PlaceOf(folder) is null ? Home : folder, again: true);
    }

    /// <summary>KiteOS FilesPage.read_places: which memory cards and USB drives the phone has.</summary>
    async Task ReadPlaces()
    {
        string? id = PhoneId;
        if (id is null) return;
        int gen = Generation;
        IReadOnlyList<PhoneVolume> got;
        try { got = await Lib.VolumesAsync(id, Cancel); }
        catch (Exception) { got = []; }
        if (gen != Generation) return;
        places = got;
        if (entries.Count > 0) ShowWhere();
    }

    /// <summary>The storage button's menu: Phone storage and each card or drive, the one shown ticked.</summary>
    void PlaceMenu()
    {
        string? root = PlaceOf(folder)?.Root;
        var menu = new ContextMenu { PlacementTarget = place, Placement = PlacementMode.Bottom };
        void Add(string name, string path)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = root == path };
            item.Click += (_, _) => { if (root != path) Go(path); else item.IsChecked = true; };
            menu.Items.Add(item);
        }
        Add("Phone storage", Home);
        foreach (var v in places) Add(v.Name, v.Path);
        menu.IsOpen = true;
    }

    /// <summary>KiteOS FilesPage.go: show FOLDER; AGAIN: the same folder read again, the list changed only if
    /// what is in it did, the scroll kept.</summary>
    async void Go(string to, bool again = false)
    {
        string? id = PhoneId;
        if (id is null || !PathOk(to)) return;
        int gen = Generation;
        Busy(true);
        IReadOnlyList<PhoneFile>? got;
        try { got = await Lib.ListAsync(id, to, true, Cancel); }
        catch (Exception) { got = null; }
        if (gen != Generation) return;
        Busy(false);
        if (got is null)
        {
            Note($"{to} could not be opened on the phone.", "error");
            return;
        }
        bool same = to == folder;
        if (same && shown.Count > 0 && got.SequenceEqual(entries)) return;
        folder = to;
        entries = got;
        Fill();
        if (!(again && same) && shown.Count > 0) list.ScrollIntoView(shown[0]);
    }

    void Fill()
    {
        var keep = list.SelectedItems.Cast<FileEntry>().Select(e => e.File.Path).ToHashSet();
        shown.Clear();
        bool all = hidden.IsChecked == true;
        // folders first, then by name (as Explorer)
        foreach (var e in entries.Where(e => all || !e.Name.StartsWith('.'))
                     .OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            shown.Add(new FileEntry(e, this));
        foreach (var e in shown.Where(e => keep.Contains(e.File.Path))) list.SelectedItems.Add(e);
        ShowWhere();
        // Up stops at the top of the phone's storage or of a card
        up.IsEnabled = PlaceOf(folder) is { } at && folder.TrimEnd('/') != at.Root;
        ShowEmpty(shown.Count > 0 ? "" : "This folder is empty.");
    }

    /// <summary>KiteOS FilesPage.fill's line: the storage's icon and name on the button, then the folder in it as
    /// "›  DCIM   ›  100IMAGE".</summary>
    void ShowWhere()
    {
        var at = PlaceOf(folder) ?? (Home, "Phone", Ui.GPhone);
        Ui.SetButtonText(place, at.Name);
        Ui.SetButtonGlyph(place, at.Glyph);
        string inside = folder.TrimEnd('/').Length > at.Root.Length ? folder.TrimEnd('/')[at.Root.Length..] : "";
        whereText = string.Join("   ", inside.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => "›  " + p));
        FitWhere();
    }

    /// <summary>A path too long for its room loses its start (KiteOS: the start of a long path goes first).</summary>
    void FitWhere()
    {
        double room = where.ActualWidth;
        string text = whereText;
        if (room > 0 && text.Length > 0)
        {
            double dip = VisualTreeHelper.GetDpi(where).PixelsPerDip;
            var face = new Typeface(where.FontFamily, where.FontStyle, where.FontWeight, where.FontStretch);
            double Measure(string t) => new FormattedText(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, where.FontSize, Brushes.Black, dip).WidthIncludingTrailingWhitespace;
            for (int cut = 1; Measure(text) > room && cut < whereText.Length; cut++)
                text = "…" + whereText[cut..];
        }
        where.Text = text;
        where.ToolTip = whereText.Length > 0 ? whereText : null;
    }

    // ------------------------------------------------------------ choosing and dragging
    void OnPress(object sender, MouseButtonEventArgs e)
    {
        pressed = null;
        chooseOnRelease = false;
        if (EntryAt(e.OriginalSource) is not { } fe || Ui.Ancestor<Button>(e.OriginalSource as DependencyObject) is not null) return;
        pressed = fe;
        pressAt = e.GetPosition(this);
        // a press on a chosen row keeps the choice for a drag; "only this one" comes on the release
        if (e.ClickCount == 1 && list.SelectedItems.Contains(fe) && list.SelectedItems.Count > 1 && !Ctrl && !Shift)
        {
            chooseOnRelease = true;
            e.Handled = true;
            Ui.Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.Focus();
        }
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (pressed is null || e.LeftButton != MouseButtonState.Pressed || TouchScroll.FromTouch(e)) return;
        var d = e.GetPosition(this) - pressAt;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var fe = pressed;
        pressed = null;
        chooseOnRelease = false;
        DragEntries(Chosen(fe));
    }

    /// <summary>KiteOS FilesPage.chosen: the selection when ROW is in it, else ROW alone (now chosen).</summary>
    List<PhoneFile> Chosen(FileEntry? row)
    {
        if (row is null || list.SelectedItems.Contains(row))
            return list.SelectedItems.Cast<FileEntry>().Select(x => x.File).ToList();
        list.SelectedItems.Clear();
        list.SelectedItem = row;
        return [row.File];
    }

    /// <summary>KiteOS FilesPage.local_copy: the file or folder in the cache here (for opening and dragging).</summary>
    async Task<IReadOnlyList<string>> LocalCopy(string id, PhoneFile e, IProgress<double>? progress)
    {
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(e.Path)))[..16].ToLowerInvariant();
        string to = CacheFolder(true, "browse", id, hash);
        Directory.CreateDirectory(to);
        return await Lib.PullAsync(id, [e.Path], to, progress, Cancel);
    }

    void DragEntries(List<PhoneFile> chosen)
    {
        string? id = PhoneId;
        if (id is null || chosen.Count == 0) return;
        DragOut(async () =>
        {
            // several: the bar at the foot counts them; one: the strip under the head
            bool many = chosen.Count > 1;
            var step = CopyProgress("Copying from the phone", chosen.Count);
            var progress = many ? null : BeginWork("Copying from the phone");
            var got = new List<string>();
            try
            {
                foreach (var e in chosen)
                {
                    try { got.AddRange(await LocalCopy(id, e, progress)); }
                    catch (Exception) { }
                    step();                     // a copy that fails counts as ended too
                }
            }
            finally { if (!many) EndWork(); }
            return got;
        }, "It could not be copied from the phone.");
    }

    // ------------------------------------------------------------ the menu and its actions
    void Menu(FileEntry fe, FrameworkElement on)
    {
        Chosen(fe);
        var e = fe.File;
        var menu = new ContextMenu { PlacementTarget = on };
        menu.Items.Add(PhotosPage.MenuItem("Open", Ui.GOpen, () => Activate(e)));
        menu.Items.Add(PhotosPage.MenuItem("Save to Downloads", Ui.GDownload, () => Save(e)));
        menu.Items.Add(PhotosPage.MenuItem("Rename...", Ui.GRename, () => Rename(e)));
        menu.Items.Add(new Separator());
        menu.Items.Add(PhotosPage.MenuItem("Delete...", Ui.GDelete, () => Delete(e)));
        menu.IsOpen = true;
    }

    internal void MoreMenu(FileEntry fe, FrameworkElement button) => Menu(fe, button);

    void Activate(PhoneFile e)
    {
        if (e.IsFolder) Go(e.Path);
        else Open(e);
    }

    async void Open(PhoneFile e)
    {
        string? id = PhoneId;
        if (id is null) return;
        try { await Lib.OpenAsync(id, e.Path); }
        catch (Exception err) { Note($"{e.Name} could not be opened: {Why(err)}.", "error"); }
    }

    async void Save(PhoneFile e)
    {
        string? id = PhoneId;
        if (id is null) return;
        string downloads = KnownFolders.Downloads();
        Note($"Copying {e.Name} from the phone...");
        var progress = BeginWork($"Copying {e.Name}");
        IReadOnlyList<string> got;
        try { got = await Lib.PullAsync(id, [e.Path], downloads, progress, Cancel); }
        catch (Exception) { got = []; }
        finally { EndWork(); }
        if (got.Count > 0) Note($"Saved {Path.GetFileName(got[0].TrimEnd('\\'))} in Downloads.");
        else Note($"{e.Name} could not be copied from the phone.", "error");
    }

    async void Rename(PhoneFile e)
    {
        string? id = PhoneId;
        string? name = Dialog.AskText(Host.Owner, "Rename", e.Name, "Rename");
        if (id is null || string.IsNullOrEmpty(name) || name == e.Name) return;
        try
        {
            await Lib.RenameAsync(id, e.Path, name);
            Go(folder, again: true);
        }
        catch (Exception) { Note($"{e.Name} could not be renamed (is the name taken?).", "error"); }
    }

    async void Delete(PhoneFile e)
    {
        string? id = PhoneId;
        string what = e.IsFolder ? $"the folder {e.Name} and everything in it" : e.Name;
        if (id is null || !Dialog.Confirm(Host.Owner, $"Delete {e.Name}?", $"It is deleted from the phone for good: {what}.",
                "Delete", destructive: true))
            return;
        try
        {
            await Lib.DeleteAsync(id, [e.Path]);
            Go(folder, again: true);
        }
        catch (Exception) { Note($"{e.Name} could not be deleted.", "error"); }
    }

    async void NewFolder()
    {
        string? id = PhoneId;
        string? name = Dialog.AskText(Host.Owner, "New folder", "New folder", "Create");
        if (id is null || string.IsNullOrEmpty(name)) return;
        try
        {
            await Lib.NewFolderAsync(id, folder, name);
            Go(folder, again: true);
        }
        catch (Exception) { Note("The folder could not be made.", "error"); }
    }

    void ChooseAndSend()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Send to the phone", Multiselect = true };
        if (dialog.ShowDialog(Host.Owner) == true) Send(dialog.FileNames);
    }

    protected override void Dropped(string[] paths) => Send(paths);

    /// <summary>KiteOS FilesPage.send: files and folders into the folder shown.</summary>
    async void Send(string[] paths)
    {
        string? id = PhoneId;
        string to = folder;
        if (id is null || paths.Length == 0) return;
        Note(paths.Length > 1 ? $"Sending {paths.Length} to the phone..."
            : $"Sending {Path.GetFileName(paths[0].TrimEnd('\\', '/'))} to the phone...");
        // several: the bar at the foot counts them; one: the strip under the head
        bool many = paths.Length > 1;
        var step = CopyProgress("Sending to the phone", paths.Length);
        var progress = many ? null : BeginWork("Sending to the phone");
        int n = 0, gen = Generation;
        try
        {
            foreach (var p in paths)
            {
                try { await Lib.PushAsync(id, [p], to, progress, Cancel); n++; }
                catch (Exception) { }
                step();
                if (gen != Generation) return;
            }
        }
        finally { if (!many) EndWork(); }
        string name = to.TrimEnd('/');
        name = name[(name.LastIndexOf('/') + 1)..];
        if (n == paths.Length) Note($"Sent to {(string.IsNullOrEmpty(name) ? "the phone" : name)} on the phone.");
        else Note($"{paths.Length - n} of {paths.Length} could not be sent.", "error");
        if (folder == to) Go(to, again: true);
    }
}

/// <summary>One row of the Files list (KiteOS FilesPage.row): icon, name, size and date, the ... menu.</summary>
internal sealed class FileRowView : Grid
{
    readonly TextBlock icon = Ui.Glyph(Ui.GFile, 20);
    readonly TextBlock name = Ui.Text("");
    readonly TextBlock sub = Ui.Text("", TextKind.Caption);
    readonly Button more;

    public FileRowView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Ui.Px(36)) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(icon);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(name);
        words.Children.Add(sub);
        SetColumn(words, 1);
        Children.Add(words);
        more = Ui.RoundButton(Ui.GMore, "More", (_, _) =>
        {
            if (DataContext is FileEntry fe) fe.Page.MoreMenu(fe, more!);
        });
        SetColumn(more, 2);
        Children.Add(more);
        DataContextChanged += (_, _) => Show();
    }

    void Show()
    {
        if (DataContext is not FileEntry fe) return;
        var e = fe.File;
        name.Text = e.Name;
        icon.Text = e.IsFolder ? Ui.GFolder : GlyphFor(e.Name);
        icon.SetResourceReference(TextBlock.ForegroundProperty, e.IsFolder ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush");
        string size = e.IsFolder ? "" : Words.Size(e.Size);
        sub.Text = string.Join(" · ", new[] { size, Ui.When(e.Modified, shortMonth: true) }.Where(x => x.Length > 0));
        Ui.AutomationName(this, e.Name);
    }

    /// <summary>KiteOS: Gio.content_type_guess + its icon; here by extension.</summary>
    static string GlyphFor(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" or ".heif" or ".bmp" or ".dng" => Ui.GPicture,
        ".mp4" or ".mkv" or ".webm" or ".3gp" or ".mov" or ".avi" => Ui.GVideo,
        ".mp3" or ".m4a" or ".ogg" or ".opus" or ".flac" or ".wav" or ".aac" or ".amr" => Ui.GMusic,
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => Ui.GZip,
        ".apk" or ".apks" or ".xapk" => Ui.GPackage,
        _ => Ui.GFile,
    };
}
