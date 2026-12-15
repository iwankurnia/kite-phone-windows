// The agent's own bookkeeping (KiteOS agent.py: Session and the dicts of Agent.__init__).
namespace KitePhone.Agent;

/// <summary>A phone's connection as adb lists it: KiteOS live[id] = {serial, state, wifi}.</summary>
internal sealed record Live(string Serial, string State, bool Wifi);

/// <summary>One window: a phone app (or the phone's own screen) and its scrcpy (KiteOS agent.Session).</summary>
internal sealed class Session(string phoneId, string package, string label, string serial)
{
    public string PhoneId { get; } = phoneId;
    public string Package { get; } = package;
    public string Label { get; } = label;
    public string Serial { get; set; } = serial;
    public IChildProcess? Proc { get; set; }
    public double Started { get; set; }
    public bool Restarted { get; set; }
    /// <summary>Streaming.EncoderOptions (off when the phone refused them).</summary>
    public bool EncoderOptions { get; set; } = true;
    public bool Closing { get; set; }
    public string Log { get; set; } = "";
    public string? Codec { get; set; }
    public bool Audio { get; set; } = true;
    /// <summary>Closed to open again the other way (ToggleFit, a quality step).</summary>
    public bool Reopen { get; set; }
    /// <summary>Its picture quality in per cent (ServerArgs.QualitySteps); null until the frame opens
    /// (ServerArgs.QualityFor the screen). Kept when it reopens, never for the next time the app opens.</summary>
    public int? Quality { get; set; }
    /// <summary>While a protected video sends it to the phone's screen.</summary>
    public OnPhone? OnPhone { get; set; }
    public bool Handing { get; set; }
    public int? Fps { get; set; }
    public double FpsAt { get; set; }

    // ---- Windows: the frame it shows in ----
    public IAppFrame? Frame { get; set; }
    public IntPtr Window { get; set; }
    public long LookTimer { get; set; }
    public int ClientWidth { get; set; }
    public int ClientHeight { get; set; }
    /// <summary>The frame went away by the person's hand: it is not closed again.</summary>
    public bool FrameGone { get; set; }
    /// <summary>scrcpy's display on the phone ("New display: ... (id=N)"): where the app should show (the Back check).</summary>
    public int? DisplayId { get; set; }
    /// <summary>The one look after the last Back (Streaming.BackCheck), and whether it is asking the phone now.</summary>
    public long BackTimer { get; set; }
    public bool BackChecking { get; set; }
    /// <summary>scrcpy's --new-display value and, at the phone's own size, the window (KiteOS new_display).</summary>
    public string DisplayArg { get; set; } = "";
    public (int W, int H)? WindowArg { get; set; }
}

internal sealed record OnPhone(int Task, int Display, double Since);

/// <summary>A child kept per phone (sound, events stream, clipboard bridge, logcat).</summary>
internal sealed class Kept(IChildProcess proc, string serial, double started = 0)
{
    public IChildProcess Proc { get; } = proc;
    public string Serial { get; } = serial;
    public double Started { get; } = started;
    public bool Stopping { get; set; }
    public bool Ready { get; set; }
    public int Lines { get; set; }

    public void Stop()
    {
        Stopping = true;
        Proc.Stop();
    }
}

/// <summary>KiteOS self.pairing = {name, payload, status, error, guid, cancel}.</summary>
internal sealed class PairingRun(string name, string payload, string status)
{
    public string Name { get; } = name;
    public string Payload { get; } = payload;
    public string Status { get; set; } = status;
    public string Error { get; set; } = "";
    public string Guid { get; set; } = "";
    public CancellationTokenSource Cancel { get; } = new();
}

/// <summary>KiteOS self.status[id] = {phone, ms, time}.</summary>
internal sealed class StatusEntry
{
    public PhoneRead? Phone { get; set; }
    public int? Ms { get; set; }
    public double Time { get; set; } = double.NegativeInfinity;
}

/// <summary>A phone notification shown here (KiteOS note_info).</summary>
internal sealed record NoteInfo(string Phone, string Key, string Package, string? Picture);
