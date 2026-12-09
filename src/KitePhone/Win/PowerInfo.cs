// KiteOS /run/kite/power (sessions.power_mode: full | ac | balanced | saving, written by kite-power) from
// Windows' own state, told by events (no polling): Battery saver / Energy saver on → "saving"; on mains, or
// a computer without a battery → "ac"; on battery → "balanced". ("full" and "ac" give the same stream
// profile in KiteOS, so Windows' Best performance needs no mode of its own.)
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.System.Power;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

public sealed class PowerInfo : IPowerInfo, IDisposable
{
    readonly Dispatcher ui;
    bool disposed;

    public string Mode { get; private set; }
    public event Action? Changed;

    public PowerInfo()
    {
        ui = Dispatcher.CurrentDispatcher;
        Mode = Read();
        try { PowerManager.EnergySaverStatusChanged += OnWinRt; }
        catch (Exception e) { Trace.WriteLine("KiteOS Phone: energy saver events: " + e.Message); }
        SystemEvents.PowerModeChanged += OnPowerMode;
    }

    static string Read()
    {
        try
        {
            if (PowerManager.EnergySaverStatus == EnergySaverStatus.On)
                return "saving";
        }
        catch (Exception)
        {
            // older Windows without the WinRT power manager: the system status flag below
        }
        if (!GetSystemPowerStatus(out var s))
            return "balanced";
        if ((s.SystemStatusFlag & 1) != 0)        // battery saver on
            return "saving";
        if ((s.BatteryFlag & 128) != 0)           // no system battery: a desktop
            return "ac";
        return s.ACLineStatus == 1 ? "ac" : "balanced";
    }

    void OnWinRt(object? sender, object e) => ui.BeginInvoke(Update);

    void OnPowerMode(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange)
            ui.BeginInvoke(Update);
    }

    void Update()
    {
        if (disposed)
            return;
        var now = Read();
        if (now == Mode)
            return;
        Mode = now;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        SystemEvents.PowerModeChanged -= OnPowerMode;
        try { PowerManager.EnergySaverStatusChanged -= OnWinRt; }
        catch (Exception) { }
    }
}
