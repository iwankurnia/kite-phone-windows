// What the Photos, Files and Manage pages share (KiteOS pages.Page, head_row, scanning, DragOut).
// Battery: nothing is read until a page is shown, and nothing runs while it is not; a drag copies only what it
// carries.
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Input;

namespace KitePhone.UI;

/// <summary>The Phone window, as the pages see it.</summary>
internal interface IPageHost
{
    IPhoneAgent Agent { get; }
    Window Owner { get; }
    /// <summary>KiteOS win.show_banner: the newest note at the top of the window.</summary>
    void Note(string text, string? kind = null);
    /// <summary>Opens an app of the phone in use in its own window.</summary>
    void Launch(string package);
}

internal abstract class LibraryPage : UserControl
{
    protected readonly IPageHost Host;
    protected ILibrary Lib => Host.Agent.Library;
    /// <summary>The phone shown (its id) while it is connected, else null (KiteOS Page.key / Page.lib).</summary>
    protected string? PhoneId { get; private set; }
    protected bool Shown { get; private set; }
    protected bool Loading { get; private set; }
    /// <summary>Changes whenever the phone changes: answers for an earlier one are dropped.</summary>
    protected int Generation { get; private set; }
    protected CancellationToken Cancel => cts.Token;
    CancellationTokenSource cts = new();

    // the head (KiteOS head_row): title, count, buttons at the right, the rescan last
    // (Windows: when the buttons and the title do not fit side by side, as with large text, the buttons move
    // to a row of their own under the title, so the title is never cut)
    protected readonly Grid Head = new() { Margin = new Thickness(24, 16, 24, 10) };
    protected readonly TextBlock Count = Ui.Text("", TextKind.Muted);
    protected readonly StackPanel HeadRight = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    protected readonly StackPanel HeadLeft = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    protected readonly Button Again;
    protected readonly TextBlock Empty = Ui.Text("", TextKind.Muted, wrap: true);
    // progress of a long copy (Windows: shown under the head)
    readonly Grid progressRow = new() { Margin = new Thickness(24, 0, 24, 8), Visibility = Visibility.Collapsed };
    readonly ProgressBar progressBar = new() { Height = 4, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock progressText = Ui.Text("", TextKind.Caption);
    int works;
    // copies of several files (owner, 2026-12-15: "when copy many files, please show progress bar"; KiteOS
    // Page.copy_progress): a bar at the page's foot counting files as each ends; copies at once add up in one bar
    readonly StackPanel copyRow = new() { Margin = new Thickness(24, 8, 24, 14), Visibility = Visibility.Collapsed };
    readonly ProgressBar copyBar = new() { Height = 4, Minimum = 0, Maximum = 1 };
    readonly TextBlock copyText = Ui.Text("", TextKind.Caption);
    int copyTotal, copyDone, copyRound;
    string copyVerb = "";
    /// <summary>A drag out of this page is under way (its own drop is ignored).</summary>
    protected bool Dragging { get; private set; }

    protected LibraryPage(IPageHost host, string title)
    {
        Host = host;
        var name = Ui.Text(title, TextKind.Title);
        name.VerticalAlignment = VerticalAlignment.Center;
        Count.VerticalAlignment = VerticalAlignment.Bottom;
        Count.Margin = new Thickness(10, 0, 0, 3);
        HeadLeft.Children.Add(name);
        HeadLeft.Children.Add(Count);
        Again = Ui.RoundButton(Ui.GRefresh, "Read the phone again", (_, _) => Rescan());
        Again.Margin = new Thickness(6, 0, 0, 0);
        Head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Head.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Head.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Head.Children.Add(HeadLeft);
        Head.Children.Add(HeadRight);
        PlaceHeadRight(false);
        Head.SizeChanged += (_, _) => FitHead();
        HeadRight.SizeChanged += (_, _) => FitHead();
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressText.Margin = new Thickness(0, 0, 12, 0);
        progressRow.Children.Add(progressText);
        Grid.SetColumn(progressBar, 1);
        progressRow.Children.Add(progressBar);
        copyText.Margin = new Thickness(0, 0, 0, 6);
        copyRow.Children.Add(copyText);
        copyRow.Children.Add(copyBar);
        Empty.TextAlignment = TextAlignment.Center;
        Empty.HorizontalAlignment = HorizontalAlignment.Center;
        Empty.MaxWidth = 520;
        Empty.Margin = new Thickness(24, 24, 24, 0);
        Empty.Visibility = Visibility.Collapsed;
        AllowDrop = true;
        DragEnter += (_, e) => FileDrag.Over(e, Dragging);
        DragOver += (_, e) => FileDrag.Over(e, Dragging);
        Drop += (_, e) =>
        {
            if (Dragging) return;                       // dropped back on itself
            var paths = FileDrag.Dropped(e.Data);
            if (paths.Length > 0) Dropped(paths);
        };
    }

    bool headWrapped;

    void PlaceHeadRight(bool below)
    {
        headWrapped = below;
        Grid.SetRow(HeadRight, below ? 1 : 0);
        Grid.SetColumn(HeadRight, below ? 0 : 1);
        Grid.SetColumnSpan(HeadRight, below ? 2 : 1);
        HeadRight.HorizontalAlignment = below ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        HeadRight.Margin = new Thickness(below ? 0 : 16, below ? 8 : 0, 0, 0);
    }

    /// <summary>Puts the buttons beside the title when both fit, under it when not.</summary>
    void FitHead()
    {
        static double Want(Panel p) => p.Children.OfType<UIElement>().Where(c => c.Visibility != Visibility.Collapsed)
            .Sum(c => c.DesiredSize.Width);
        bool below = Want(HeadLeft) + 16 + Want(HeadRight) > Head.ActualWidth;
        if (below != headWrapped && Head.ActualWidth > 0) PlaceHeadRight(below);
    }

    /// <summary>Lays the page out: the head, UNDER (a line of its own under the head, if any), the progress strip,
    /// BAR (a search or filter row, if any), then BODY with the empty-state words over it (over the body only, never
    /// over the bar), and the bar of a copy of several files at the foot.</summary>
    protected void Build(UIElement body, UIElement? bar = null, UIElement? under = null)
    {
        HeadRight.Children.Add(Again);
        var g = new Grid();
        for (int i = 0; i < 4; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.Children.Add(Head);
        if (under is not null)
        {
            Grid.SetRow(under, 1);
            g.Children.Add(under);
        }
        Grid.SetRow(progressRow, 2);
        g.Children.Add(progressRow);
        if (bar is not null)
        {
            Grid.SetRow(bar, 3);
            g.Children.Add(bar);
        }
        Grid.SetRow(body, 4);
        g.Children.Add(body);
        Empty.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(Empty, 4);
        g.Children.Add(Empty);
        Grid.SetRow(copyRow, 5);
        g.Children.Add(copyRow);
        Content = g;
    }

    /// <summary>KiteOS Page.set_phone: the same phone (under another adb name) carries on as it is; another
    /// phone, or the phone gone, starts again.</summary>
    public void SetPhone(PhoneInfo? phone)
    {
        string? key = phone is { Connected: true } ? phone.Id : null;
        if (key == PhoneId) return;
        PhoneId = key;
        Generation++;
        cts.Cancel();
        cts.Dispose();
        cts = new CancellationTokenSource();
        Loading = false;
        Ui.Spin(SpinIcon, false);
        copyTotal = copyDone = 0;                       // the copies of the phone before are dropped
        copyRound++;
        ShowCopy();
        Reset();
        if (Shown && key is not null) Load();
    }

    public void ShowNow(bool on)
    {
        Shown = on;
        if (on && PhoneId is not null) Load();
    }

    protected FrameworkElement SpinIcon => (FrameworkElement)Again.Content;

    protected void Busy(bool on)
    {
        Loading = on;
        Ui.Spin(SpinIcon, on);                          // KiteOS pages.scanning
    }

    protected void ShowEmpty(string text)
    {
        Empty.Text = text;
        Empty.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    protected void Note(string text, string? kind = null) => Host.Note(text, kind);

    /// <summary>A long copy: the strip under the head shows how far it is.</summary>
    protected IProgress<double> BeginWork(string words)
    {
        works++;
        progressText.Text = words;
        progressBar.Value = 0;
        progressBar.IsIndeterminate = true;
        progressRow.Visibility = Visibility.Visible;
        return new Progress<double>(p =>
        {
            progressBar.IsIndeterminate = false;
            progressBar.Value = Math.Clamp(p, 0, 1);
        });
    }

    protected void EndWork()
    {
        works = Math.Max(0, works - 1);
        if (works == 0)
        {
            progressRow.Visibility = Visibility.Collapsed;
            progressBar.IsIndeterminate = false;            // no animation while hidden
        }
    }

    /// <summary>KiteOS Page.copy_progress: for a copy of N files (two or more) the bar at the foot shows; the step
    /// returned is called on the UI thread as each file ends, copied or not (one file: no bar, the banner says it).
    /// VERB: "Copying from the phone" or "Sending to the phone".</summary>
    protected Action CopyProgress(string verb, int n)
    {
        if (n < 2) return () => { };
        copyTotal += n;
        copyVerb = verb;
        int round = copyRound;
        ShowCopy();
        return () =>
        {
            if (round != copyRound) return;             // a copy for a phone no longer shown
            copyDone++;
            if (copyDone >= copyTotal) copyTotal = copyDone = 0;
            ShowCopy();
        };
    }

    void ShowCopy()
    {
        if (copyTotal == 0)
        {
            copyRow.Visibility = Visibility.Collapsed;
            return;
        }
        copyBar.Value = copyDone / (double)copyTotal;
        copyText.Text = $"{copyVerb}: {copyDone} of {copyTotal}";
        copyRow.Visibility = Visibility.Visible;
    }

    /// <summary>Drags files out (KiteOS DragOut): COPY starts now; the drop waits for it.</summary>
    protected void DragOut(Func<Task<IReadOnlyList<string>>> copy, string failed)
    {
        var task = copy();
        _ = task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || t.Result.Count == 0) Note(failed, "error");
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        Dragging = true;
        try { DragDrop.DoDragDrop(this, new DataObject(new FileDrag(task)), DragDropEffects.Copy); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        finally { Dragging = false; }
    }

    /// <summary>A cache folder (KiteOS library.cache_dir) for the phone in use, emptied first when FRESH.</summary>
    protected string CacheFolder(bool fresh, params string[] parts)
    {
        string folder = Path.Combine([Paths.CacheDir, .. parts]);
        if (fresh && Directory.Exists(folder))
        {
            try { Directory.Delete(folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return folder;
    }

    protected static string Why(Exception e) => e is PhoneError or IOException or InvalidOperationException
        ? e.Message.TrimEnd('.') : "the phone refused";

    /// <summary>Shift or Ctrl held (choosing more than one).</summary>
    protected static bool Ctrl => (Keyboard.Modifiers & ModifierKeys.Control) != 0;
    protected static bool Shift => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    protected abstract void Reset();
    protected abstract void Load();
    /// <summary>Read the phone again and change only what changed.</summary>
    protected virtual void Rescan() => Load();
    protected abstract void Dropped(string[] paths);
}
