// KiteOS pages.PhotosPage: the phone's photos and videos, newest first, 120 at a time (more as the grid is
// scrolled to its end); thumbnails read in bundles and kept in the cache. Double-click opens one here;
// dragging one or a selection into Explorer copies them there; Save puts the selection in Pictures > Phone.
// Files dropped on the page go to the phone's Download folder.
//
// Windows: the grid is a virtualising list of rows (thousands of photos stay smooth), the thumbnails are
// decoded only for the rows on screen and a bounded number is kept.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KitePhone.UI;

internal sealed class PhotoTile(MediaItem item) : INotifyPropertyChanged
{
    public MediaItem Item { get; set; } = item;
    public string? ThumbPath { get; set; }
    /// <summary>How many tile views show it now (a decoded thumbnail is only let go when none does).</summary>
    public int Views { get; set; }
    public bool Queued { get; set; }

    ImageSource? thumb;
    bool selected;

    public ImageSource? Thumb { get => thumb; set { thumb = value; Changed(nameof(Thumb)); } }
    public bool IsSelected { get => selected; set { if (selected != value) { selected = value; Changed(nameof(IsSelected)); } } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class PhotoRow(PhotoTile[] tiles, PhotosPage page)
{
    public PhotoTile[] Tiles { get; } = tiles;
    public PhotosPage Page { get; } = page;
}

internal sealed class PhotosPage : LibraryPage
{
    public const int PageSize = 120;    // KiteOS PhotosPage.PAGE
    public const int Tile = 132;        // KiteOS PhotosPage.TILE
    public const int Gap = 4;
    const int KeepDecoded = 400;        // thumbnails kept decoded (Windows: the memory bound)

    readonly List<PhotoTile> items = [];
    int total;
    readonly ObservableCollection<PhotoRow> rows = [];
    readonly ListBox list = new();
    ScrollViewer? scroller;
    int columns = 4;
    readonly Button saveButton;
    PhotoTile? anchor;
    // a press on a tile: where, and whether "only this one" waits for the release (a drag may follow)
    PhotoTile? pressed;
    Point pressAt;
    bool chooseOnRelease;
    // decoding: the newest asked first, one at a time off the UI thread
    readonly Stack<PhotoTile> decodeQueue = new();
    bool decoding;
    readonly LinkedList<PhotoTile> decoded = new();

    public PhotosPage(IPageHost host) : base(host, "Photos")
    {
        var send = Ui.Button("Send to phone...", Ui.GSend, ButtonKind.Flat, (_, _) => ChooseAndSend());
        saveButton = Ui.Button("Save to Pictures", Ui.GSave, click: (_, _) => SaveSelected());
        saveButton.IsEnabled = false;
        saveButton.Margin = new Thickness(6, 0, 0, 0);
        HeadRight.Children.Add(send);
        HeadRight.Children.Add(saveButton);

        list.SetResourceReference(StyleProperty, "KiteBareList");
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "KitePlainItem");
        list.ItemTemplate = Ui.TemplateOf<PhotoRowView>();
        list.ItemsSource = rows;
        list.Padding = new Thickness(20, 0, 0, 16);
        VirtualizingPanel.SetCacheLengthUnit(list, VirtualizationCacheLengthUnit.Page);
        VirtualizingPanel.SetCacheLength(list, new VirtualizationCacheLength(1, 1));
        Ui.AutomationName(list, "Photos and videos");
        list.Loaded += (_, _) =>
        {
            scroller ??= FindScroller(list);
            if (scroller is not null) scroller.ScrollChanged += (_, e) => OnScrolled(e);
        };
        list.SizeChanged += (_, _) => Relayout();
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // a press on no tile: nothing chosen
            if (Ui.Ancestor<TileView>(e.OriginalSource as DependencyObject) is null && !Ctrl && !Shift
                && Ui.Ancestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) is null)
                ChooseOnly(null);
        };
        PreviewKeyDown += OnKey;
        Focusable = true;
        Build(list);
        Reset();
    }

    static ScrollViewer? FindScroller(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroller(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    // ------------------------------------------------------------ reading
    protected override void Reset()
    {
        items.Clear();
        total = 0;
        rows.Clear();
        decodeQueue.Clear();
        decoded.Clear();
        anchor = pressed = null;
        Count.Text = "";
        saveButton.IsEnabled = false;
        ShowEmpty(PhoneId is null ? "The phone is not connected. Its photos show here when it is." : "");
    }

    /// <summary>The next PAGE photos (the first when there are none yet).</summary>
    protected override async void Load()
    {
        string? id = PhoneId;
        if (id is null || Loading || (items.Count > 0 && items.Count >= total)) return;
        int gen = Generation;
        Busy(true);
        if (items.Count == 0) ShowEmpty("Reading the phone's photos...");
        MediaPage? res = null;
        try { res = await Lib.MediaAsync(id, items.Count, PageSize, Cancel); }
        catch (Exception) { res = null; }
        if (gen != Generation) return;
        Busy(false);
        if (res is null)
        {
            if (items.Count == 0)
                ShowEmpty("The phone's photos could not be read. They need the KiteOS Phone companion " +
                          "1.0.27 or later on the phone (it is updated when the phone connects).");
            return;
        }
        total = res.Total;
        var known = items.Select(x => x.Item.Id).ToHashSet();
        var fresh = res.Items.Where(it => known.Add(it.Id)).Select(it => new PhotoTile(it)).ToList();
        items.AddRange(fresh);
        if (items.Count == 0)
        {
            ShowEmpty("No photos or videos on the phone.");
            return;
        }
        ShowEmpty("");
        Count.Text = total.ToString();
        AppendRows();
        _ = ReadThumbs(id, gen, fresh);
        // a tall window may show the whole first page: read on until it scrolls
        _ = Dispatcher.BeginInvoke(() => { if (gen == Generation && scroller is { } s && s.ScrollableHeight <= 0) Load(); },
            System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>KiteOS PhotosPage.rescan: the newest photos again: new ones go in at the top, gone ones go; the
    /// rest stays where it is (no clearing, the scroll kept).</summary>
    protected override async void Rescan()
    {
        string? id = PhoneId;
        if (id is null || Loading) return;
        if (items.Count == 0) { Load(); return; }
        int gen = Generation;
        Busy(true);
        MediaPage? res = null;
        try { res = await Lib.MediaAsync(id, 0, Math.Max(PageSize, items.Count), Cancel); }
        catch (Exception) { res = null; }
        if (gen != Generation) return;
        Busy(false);
        if (res is null) return;
        var byId = items.ToDictionary(t => t.Item.Id);
        var keep = res.Items.Select(it => it.Id).ToHashSet();
        var fresh = new List<PhotoTile>();
        var next = new List<PhotoTile>();
        foreach (var it in res.Items)
        {
            if (byId.TryGetValue(it.Id, out var t)) { t.Item = it; next.Add(t); }
            else { var n = new PhotoTile(it); fresh.Add(n); next.Add(n); }
        }
        next.AddRange(items.Skip(res.Items.Count).Where(t => !keep.Contains(t.Item.Id)));
        items.Clear();
        items.AddRange(next);
        total = res.Total;
        Count.Text = total.ToString();
        ShowEmpty(items.Count > 0 ? "" : "No photos or videos on the phone.");
        RebuildRows(keepScroll: true);
        UpdateSave();
        if (fresh.Count > 0) _ = ReadThumbs(id, gen, fresh);
    }

    async Task ReadThumbs(string id, int gen, List<PhotoTile> tiles)
    {
        if (tiles.Count == 0) return;
        IReadOnlyDictionary<string, string>? paths;
        try { paths = await Lib.ThumbsAsync(id, tiles.Select(t => t.Item).ToList(), Cancel); }
        catch (Exception) { return; }
        if (gen != Generation) return;
        foreach (var t in tiles)
        {
            if (!paths.TryGetValue(t.Item.Key, out var p)) continue;
            t.ThumbPath = p;
            if (t.Views > 0) WantThumb(t);
        }
    }

    // ------------------------------------------------------------ the grid
    void Relayout()
    {
        double room = list.ActualWidth - list.Padding.Left - 24;    // the scroll bar's strip at the right
        int cols = Math.Max(2, (int)((room + Gap) / (Tile + Gap)));
        if (cols == columns && rows.Count > 0) return;
        columns = cols;
        RebuildRows(keepScroll: true);
    }

    void RebuildRows(bool keepScroll)
    {
        int firstItem = 0;
        double rowHeight = Tile + Gap;
        if (keepScroll && scroller is not null && rows.Count > 0)
            firstItem = (int)(scroller.VerticalOffset / rowHeight) * (rows[0].Tiles.Length);
        rows.Clear();
        AppendRows();
        if (keepScroll && scroller is not null && columns > 0)
            scroller.ScrollToVerticalOffset(firstItem / columns * rowHeight);
    }

    /// <summary>Adds rows for the items not in a row yet (the last part-filled row is made again).</summary>
    void AppendRows()
    {
        int placed = rows.Sum(r => r.Tiles.Length);
        if (rows.Count > 0 && rows[^1].Tiles.Length < columns)
        {
            placed -= rows[^1].Tiles.Length;
            rows.RemoveAt(rows.Count - 1);
        }
        for (int i = placed; i < items.Count; i += columns)
            rows.Add(new PhotoRow(items.Skip(i).Take(columns).ToArray(), this));
    }

    void OnScrolled(ScrollChangedEventArgs e)
    {
        // KiteOS: edge-reached at the bottom reads the next page (here a little before it)
        if (e.VerticalChange > 0 || e.ExtentHeightChange != 0)
            if (scroller is { } s && s.VerticalOffset + s.ViewportHeight >= s.ExtentHeight - 2 * (Tile + Gap))
                Load();
    }

    // ------------------------------------------------------------ thumbnails
    internal void WantThumb(PhotoTile t)
    {
        if (t.Thumb is not null || t.ThumbPath is null || t.Queued) return;
        t.Queued = true;
        decodeQueue.Push(t);
        if (!decoding) _ = DecodeLoop();
    }

    async Task DecodeLoop()
    {
        decoding = true;
        int gen = Generation;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int px = (int)Math.Ceiling(Tile * Math.Max(1.0, scale));
        while (decodeQueue.Count > 0 && gen == Generation)
        {
            var t = decodeQueue.Pop();
            t.Queued = false;
            if (t.Views == 0 || t.Thumb is not null || t.ThumbPath is null) continue;
            string path = t.ThumbPath;
            // the short side fills the square tile (KiteOS kiteui.square_pixbuf)
            bool tall = t.Item.Height >= t.Item.Width;
            var img = await Task.Run(() => Images.Decode(path, px, shortSideIsWidth: tall));
            if (gen != Generation) break;
            if (img is null) continue;
            t.Thumb = img;
            decoded.AddLast(t);
            // keep a bounded number: let go of the oldest that no view shows
            var node = decoded.First;
            while (decoded.Count > KeepDecoded && node is not null)
            {
                var nextNode = node.Next;
                if (node.Value.Views == 0)
                {
                    node.Value.Thumb = null;
                    decoded.Remove(node);
                }
                node = nextNode;
            }
        }
        decoding = false;
    }

    // ------------------------------------------------------------ choosing
    IEnumerable<PhotoTile> Selected => items.Where(t => t.IsSelected);

    void UpdateSave() => saveButton.IsEnabled = items.Any(t => t.IsSelected);

    void ChooseOnly(PhotoTile? t)
    {
        foreach (var x in items) x.IsSelected = x == t;
        anchor = t;
        UpdateSave();
    }

    internal void TileDown(PhotoTile t, MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2)
        {
            ChooseOnly(t);
            OpenItem(t.Item);
            e.Handled = true;
            return;
        }
        pressed = t;
        pressAt = e.GetPosition(this);
        chooseOnRelease = false;
        if (Ctrl)
        {
            t.IsSelected = !t.IsSelected;
            anchor = t;
        }
        else if (Shift && anchor is not null)
        {
            int a = items.IndexOf(anchor), b = items.IndexOf(t);
            if (a < 0) a = b;
            for (int i = 0; i < items.Count; i++) items[i].IsSelected = i >= Math.Min(a, b) && i <= Math.Max(a, b);
        }
        else if (t.IsSelected) chooseOnRelease = true;      // a drag of the whole choice may follow
        else ChooseOnly(t);
        UpdateSave();
        e.Handled = true;
    }

    internal void TileMove(PhotoTile t, MouseEventArgs e)
    {
        if (pressed != t || e.LeftButton != MouseButtonState.Pressed || TouchScroll.FromTouch(e)) return;
        var d = e.GetPosition(this) - pressAt;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressed = null;
        chooseOnRelease = false;
        if (!t.IsSelected) ChooseOnly(t);
        DragItems(Selected.Select(x => x.Item).ToList());
    }

    internal void TileUp(PhotoTile t)
    {
        if (pressed == t && chooseOnRelease) ChooseOnly(t);
        pressed = null;
        chooseOnRelease = false;
    }

    /// <summary>A right-click: Open, Save to Pictures, Delete (KiteOS PhotosPage.on_press).</summary>
    internal void TileMenu(PhotoTile t, FrameworkElement on)
    {
        if (!t.IsSelected) ChooseOnly(t);
        var chosen = Selected.Select(x => x.Item).ToList();
        bool one = chosen.Count == 1;
        var menu = new ContextMenu { PlacementTarget = on };
        menu.Items.Add(MenuItem("Open", Ui.GOpen, () => OpenItem(chosen[0]), one));
        menu.Items.Add(MenuItem("Save to Pictures", Ui.GSave, SaveSelected));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(one ? "Delete..." : $"Delete {chosen.Count}...", Ui.GDelete, () => DeleteItems(chosen)));
        menu.IsOpen = true;
    }

    internal static MenuItem MenuItem(string text, string glyph, Action act, bool enabled = true)
    {
        var mi = new MenuItem { Header = text, IsEnabled = enabled, Icon = Ui.Glyph(glyph, 14) };
        mi.Click += (_, _) => act();
        return mi;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (e.Key == Key.A && Ctrl)
        {
            foreach (var t in items) t.IsSelected = true;
            UpdateSave();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Selected.Any())
        {
            DeleteItems(Selected.Select(x => x.Item).ToList());
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Selected.Count() == 1)
        {
            OpenItem(Selected.First().Item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ChooseOnly(null);
        }
    }

    // ------------------------------------------------------------ acting
    async void OpenItem(MediaItem item)
    {
        string? id = PhoneId;
        if (id is null) return;
        try { await Lib.OpenAsync(id, item.Path); }
        catch (Exception e) { Note($"{item.Name} could not be opened: {Why(e)}.", "error"); }
    }

    async void SaveSelected()
    {
        string? id = PhoneId;
        var chosen = Selected.Select(x => x.Item).ToList();
        if (id is null || chosen.Count == 0) return;
        string folder = KnownFolders.PicturesPhone();
        saveButton.IsEnabled = false;
        // several: the bar at the foot counts them; one: the strip under the head
        bool many = chosen.Count > 1, made;
        try { Directory.CreateDirectory(folder); made = true; }
        catch (Exception) { made = false; }
        int n = 0, gen = Generation;
        if (made)
        {
            var step = CopyProgress("Copying from the phone", chosen.Count);
            var progress = many ? null : BeginWork("Saving to Pictures > Phone");
            try
            {
                foreach (var it in chosen)
                {
                    try { n += (await Lib.PullAsync(id, [it.Path], folder, progress, Cancel)).Count; }
                    catch (Exception) { }
                    step();
                    if (gen != Generation) break;
                }
            }
            finally { if (!many) EndWork(); }
        }
        UpdateSave();
        if (n == chosen.Count)
            Note(n > 1 ? $"Saved {n} to Pictures > Phone." : "Saved to Pictures > Phone.");
        else
            Note($"{chosen.Count - n} of {chosen.Count} could not be copied from the phone.", "error");
    }

    async void DeleteItems(List<MediaItem> chosen)
    {
        string? id = PhoneId;
        if (id is null || chosen.Count == 0) return;
        string what = chosen.Count == 1 ? chosen[0].Name : $"{chosen.Count} photos and videos";
        if (!Dialog.Confirm(Host.Owner, $"Delete {what}?",
                chosen.Count > 1 ? "They are deleted from the phone." : "It is deleted from the phone.",
                "Delete", destructive: true))
            return;
        int gen = Generation, n = 0;
        foreach (var it in chosen)
        {
            try { await Lib.DeleteAsync(id, [it.Path]); n++; }
            catch (Exception) { }
            if (gen != Generation) return;
        }
        if (n < chosen.Count) Note($"{chosen.Count - n} of {chosen.Count} could not be deleted.", "error");
        Rescan();
    }

    /// <summary>KiteOS PhotosPage.on_drag_begin: copied into the cache as the drag starts (library.cached).</summary>
    void DragItems(List<MediaItem> chosen)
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
                foreach (var it in chosen)
                {
                    try
                    {
                        string folder = CacheFolder(false, "files", id, it.Id.ToString());
                        // already in the cache (opened or dragged before)
                        var have = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
                        if (have.Length == 1 && new FileInfo(have[0]).Length == it.Size) { got.Add(have[0]); continue; }
                        Directory.CreateDirectory(folder);
                        got.AddRange(await Lib.PullAsync(id, [it.Path], folder, progress, Cancel));
                    }
                    catch (Exception) { }
                    finally { step(); }         // a copy that fails counts as ended too
                }
            }
            finally { if (!many) EndWork(); }
            if (got.Count < chosen.Count && got.Count > 0)
                Note($"{chosen.Count - got.Count} could not be copied from the phone.", "error");
            return got;
        }, $"{chosen.Count} could not be copied from the phone.");
    }

    // ------------------------------------------------------------ to the phone
    void ChooseAndSend()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Send to the phone", Multiselect = true };
        if (dialog.ShowDialog(Host.Owner) == true) Send(dialog.FileNames);
    }

    protected override void Dropped(string[] paths) => Send(paths);

    async void Send(string[] paths)
    {
        var files = paths.Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            if (paths.Length > 0) Note("Only files can be sent to the phone, not folders.", "error");
            return;
        }
        string? id = PhoneId;
        if (id is null)
        {
            Note("The phone is not connected.", "error");
            return;
        }
        Note(files.Count > 1 ? $"Sending {files.Count} to the phone..." : $"Sending {Path.GetFileName(files[0])} to the phone...");
        // several: the bar at the foot counts them; one: the strip under the head
        bool many = files.Count > 1;
        var step = CopyProgress("Sending to the phone", files.Count);
        var progress = many ? null : BeginWork("Sending to the phone");
        int n = 0, gen = Generation;
        try
        {
            foreach (var f in files)
            {
                try { await Lib.PushAsync(id, [f], "/sdcard/Download", progress, Cancel); n++; }
                catch (Exception) { }
                step();
                if (gen != Generation) return;
            }
        }
        finally { if (!many) EndWork(); }
        if (n == files.Count)
        {
            Note("Sent to the phone's Download folder.");
            if (Shown) Rescan();                     // a photo sent comes in at the top
        }
        else Note($"{files.Count - n} of {files.Count} could not be sent.", "error");
    }
}

/// <summary>One row of the photo grid: its tiles, reused as the list recycles rows.</summary>
internal sealed class PhotoRowView : StackPanel
{
    public PhotoRowView()
    {
        Orientation = Orientation.Horizontal;
        DataContextChanged += (_, _) => Fill();
    }

    void Fill()
    {
        var tiles = (DataContext as PhotoRow)?.Tiles ?? [];
        while (Children.Count > tiles.Length) Children.RemoveAt(Children.Count - 1);
        while (Children.Count < tiles.Length) Children.Add(new TileView());
        for (int i = 0; i < tiles.Length; i++) ((TileView)Children[i]).Show(tiles[i], ((PhotoRow)DataContext!).Page);
    }
}

/// <summary>A photo or video tile (KiteOS PhotosPage.tile): the thumbnail, a video badge with its length,
/// the accent ring and tick when chosen.</summary>
internal sealed class TileView : Grid
{
    readonly Image image = new() { Stretch = Stretch.UniformToFill };
    readonly Border ring = new() { BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(4), Visibility = Visibility.Collapsed };
    readonly Border tick = new()
    {
        Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
    };
    readonly Border badge = new()
    {
        Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)),
    };
    readonly TextBlock badgeText = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    PhotoTile? tile;
    PhotosPage? page;

    public TileView()
    {
        Width = PhotosPage.Tile;
        Height = PhotosPage.Tile;
        Margin = new Thickness(0, 0, PhotosPage.Gap, PhotosPage.Gap);
        var back = new Border { CornerRadius = new CornerRadius(4) };
        back.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        Children.Add(back);
        var holder = new Border
        {
            Child = image, ClipToBounds = true,
            Clip = new RectangleGeometry(new Rect(0, 0, PhotosPage.Tile, PhotosPage.Tile), 4, 4),
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        Children.Add(holder);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = Ui.GPlay, FontFamily = Ui.IconFont, FontSize = 10, Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
        });
        badgeText.FontSize = Ui.Px(11);
        row.Children.Add(badgeText);
        badge.Child = row;
        PillRadius.Keep(badge);
        Children.Add(badge);
        ring.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        Children.Add(ring);
        tick.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        tick.Child = new TextBlock
        {
            Text = Ui.GCheck, FontFamily = Ui.IconFont, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ((TextBlock)tick.Child).SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        Children.Add(tick);
        Background = Brushes.Transparent;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        MouseLeftButtonDown += (_, e) => { if (tile is not null) page?.TileDown(tile, e); };
        MouseMove += (_, e) => { if (tile is not null) page?.TileMove(tile, e); };
        MouseLeftButtonUp += (_, _) => { if (tile is not null) page?.TileUp(tile); };
        MouseRightButtonUp += (_, e) => { if (tile is not null) { page?.TileMenu(tile, this); e.Handled = true; } };
    }

    bool attached;

    public void Show(PhotoTile t, PhotosPage owner)
    {
        if (tile == t) return;
        Detach();
        tile = t;
        page = owner;
        var it = t.Item;
        bool video = it.Kind == "video";
        badge.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        if (video)
        {
            long secs = it.Duration / 1000;
            badgeText.Text = $"{secs / 60}:{secs % 60:00}";
        }
        string when = it.Taken > 0 ? Ui.When(it.Taken / 1000, shortMonth: false) : "";
        ToolTip = string.Join("\n", new[] { it.Name, when, Words.Size(it.Size) }.Where(x => !string.IsNullOrEmpty(x)));
        Ui.AutomationName(this, it.Name);
        if (IsLoaded) Attach();
    }

    void Attach()
    {
        if (attached || tile is null) return;
        attached = true;
        tile.Views++;
        tile.PropertyChanged += OnTile;
        image.Source = tile.Thumb;
        ShowChosen();
        if (tile.Thumb is null) page?.WantThumb(tile);
    }

    void Detach()
    {
        if (!attached || tile is null) return;
        attached = false;
        tile.Views--;
        tile.PropertyChanged -= OnTile;
    }

    void OnTile(object? sender, PropertyChangedEventArgs e)
    {
        if (tile is null) return;
        if (e.PropertyName == nameof(PhotoTile.Thumb)) image.Source = tile.Thumb;
        else ShowChosen();
    }

    void ShowChosen()
    {
        bool on = tile?.IsSelected == true;
        ring.Visibility = tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        image.Opacity = on ? 0.85 : 1.0;
    }
}
