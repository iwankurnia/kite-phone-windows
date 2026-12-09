// Files on the phone dragged out to Explorer (KiteOS pages.DragOut): the copy from the phone starts when the
// drag starts; when the files are asked for (the drop) the window keeps drawing while it waits for the copy,
// at most DRAG_WAIT.
using System.Windows;
using System.Windows.Threading;

namespace KitePhone.UI;

internal sealed class FileDrag : IDataObject
{
    // KiteOS pages.DRAG_WAIT: a drop waits at most this long for the copy from the phone
    static readonly TimeSpan DragWait = TimeSpan.FromMinutes(30);
    const string PreferredDropEffect = "Preferred DropEffect";

    readonly Task<IReadOnlyList<string>> copy;
    string[]? paths;

    public FileDrag(Task<IReadOnlyList<string>> copy) => this.copy = copy;

    /// <summary>The files once copied ([] if the copy failed or took too long).</summary>
    string[] Wait()
    {
        if (paths is not null) return paths;
        if (!copy.IsCompleted)
        {
            // pump the window's messages until the copy is done (KiteOS: ctx.iteration(True))
            var frame = new DispatcherFrame();
            using var cts = new CancellationTokenSource(DragWait);
            using var reg = cts.Token.Register(() => frame.Continue = false);
            copy.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            if (!copy.IsCompleted)
            {
                try { Dispatcher.PushFrame(frame); }
                catch (InvalidOperationException) { return []; }      // the dispatcher may not pump here
            }
        }
        paths = copy.IsCompletedSuccessfully ? copy.Result.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray() : [];
        return paths;
    }

    public object? GetData(string format, bool autoConvert) => GetData(format);
    public object? GetData(Type format) => GetData(format.FullName ?? "");

    public object? GetData(string format)
    {
        if (format == DataFormats.FileDrop) return Wait();
        if (format == PreferredDropEffect) return new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy));
        return null;
    }

    public bool GetDataPresent(string format) => format == DataFormats.FileDrop || format == PreferredDropEffect;
    public bool GetDataPresent(string format, bool autoConvert) => GetDataPresent(format);
    public bool GetDataPresent(Type format) => false;
    public string[] GetFormats() => [DataFormats.FileDrop, PreferredDropEffect];
    public string[] GetFormats(bool autoConvert) => GetFormats();
    public void SetData(object data) { }
    public void SetData(string format, object data) { }
    public void SetData(Type format, object data) { }
    public void SetData(string format, object data, bool autoConvert) { }

    /// <summary>Files or folders dropped on a page (KiteOS pages.dropped_paths), or none.</summary>
    public static string[] Dropped(IDataObject data)
    {
        if (data is FileDrag || !data.GetDataPresent(DataFormats.FileDrop)) return [];
        return (data.GetData(DataFormats.FileDrop) as string[] ?? [])
            .Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
    }

    /// <summary>Shows the copy cursor for files from outside (not for the page's own drag).</summary>
    public static void Over(DragEventArgs e, bool ownDrag)
    {
        e.Effects = !ownDrag && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
}
