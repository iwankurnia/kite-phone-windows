// scrcpy 5.0.1's protocol between our own client and scrcpy-server, byte for byte (the macOS edition's
// StreamProtocol.swift and ControlMessage.swift; scrcpy app/src/demuxer.c, control_msg.c, server.c):
//
//   video socket    dummy byte (tunnel forward) · device name (64) · codec id (4) · session header (12) · then
//                   packets: a 12-byte header and the payload, or another 12-byte session header (a new size)
//   control socket  our control messages out; device messages in (read and dropped: the companion carries the
//                   clipboard)
// Big-endian throughout.
using System.Text;

namespace KitePhone.Stream;

public static class StreamProtocol
{
    public const int DeviceNameLength = 64;
    public const int HeaderSize = 12;
    public const ulong FlagSession = 1UL << 63, FlagConfig = 1UL << 62, FlagKeyFrame = 1UL << 61;
    public const ulong PtsMask = FlagKeyFrame - 1;
    public const uint CodecH264 = 0x68323634, CodecH265 = 0x68323635, CodecAv1 = 0x00617631;

    public static uint BE32(ReadOnlySpan<byte> b, int i) => (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
    public static ulong BE64(ReadOnlySpan<byte> b, int i) => (ulong)BE32(b, i) << 32 | BE32(b, i + 4);

    /// <summary>The device name field: UTF-8 up to the first NUL.</summary>
    public static string DeviceName(ReadOnlySpan<byte> field)
    {
        var f = field[..Math.Min(field.Length, DeviceNameLength)];
        var end = f.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? f : f[..end]);
    }

    /// <summary>"h264" / "h265", "disabled" (0), "error" (1), else null (unsupported).</summary>
    public static string? CodecName(uint id) => id switch
    {
        0 => "disabled",
        1 => "error",
        CodecH264 => "h264",
        CodecH265 => "h265",
        _ => null,
    };

    /// <summary>A 12-byte header: a new session (size) or a media packet.</summary>
    public readonly record struct Header(bool Session, int Width, int Height, bool ClientResized,
        long Pts, bool Config, bool KeyFrame, int Size);

    public static Header ParseHeader(ReadOnlySpan<byte> b)
    {
        if ((b[0] & 0x80) != 0)
            return new Header(true, (int)BE32(b, 4), (int)BE32(b, 8), (b[3] & 1) != 0, 0, false, false, 0);
        var pf = BE64(b, 0);
        var config = (pf & FlagConfig) != 0;
        return new Header(false, 0, 0, false, config ? 0 : (long)(pf & PtsMask), config, (pf & FlagKeyFrame) != 0,
            (int)BE32(b, 8));
    }
}

/// <summary>Android's MotionEvent actions as scrcpy sends them.</summary>
public enum MotionAction : byte { Down = 0, Up = 1, Move = 2, HoverMove = 7 }

/// <summary>Android's KeyEvent actions.</summary>
public enum KeyAction : byte { Down = 0, Up = 1 }

/// <summary>scrcpy's control messages, client to server (sc_control_msg_serialize).</summary>
public static class ControlMessage
{
    public const byte InjectKeycode = 0, InjectText = 1, InjectTouch = 2, InjectScroll = 3, BackOrScreenOn = 4,
        ExpandNotificationPanel = 5, ExpandSettingsPanel = 6, CollapsePanels = 7, GetClipboard = 8, SetClipboard = 9,
        SetDisplayPower = 10, RotateDevice = 11, StartApp = 16, ResetVideo = 17, ResizeDisplay = 21;

    /// <summary>SC_POINTER_ID_MOUSE and SC_POINTER_ID_GENERIC_FINGER.</summary>
    public const ulong PointerMouse = ulong.MaxValue, PointerFinger = ulong.MaxValue - 1;
    /// <summary>AMOTION_EVENT_BUTTON_PRIMARY</summary>
    public const uint ButtonPrimary = 1;
    public const int TextMaxLength = 300;

    /// <summary>A point in the frame's pixels and the frame's size (the server drops events for an older size).</summary>
    public readonly record struct Position(int X, int Y, int Width, int Height);

    sealed class Writer
    {
        readonly List<byte> b = new(32);
        public Writer U8(int v) { b.Add((byte)v); return this; }
        public Writer U16(int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); return this; }
        public Writer U32(uint v) { for (int s = 24; s >= 0; s -= 8) b.Add((byte)(v >> s)); return this; }
        public Writer U64(ulong v) { for (int s = 56; s >= 0; s -= 8) b.Add((byte)(v >> s)); return this; }
        public Writer Pos(Position p) => U32((uint)p.X).U32((uint)p.Y).U16(p.Width).U16(p.Height);
        public Writer Bytes(byte[] x) { b.AddRange(x); return this; }
        public byte[] Done() => [.. b];
    }

    public static byte[] Keycode(KeyAction action, uint keycode, uint repeat, uint metaState) =>
        new Writer().U8(InjectKeycode).U8((byte)action).U32(keycode).U32(repeat).U32(metaState).Done();

    public static byte[] Text(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var len = Utf8Truncation(bytes, TextMaxLength);
        return new Writer().U8(InjectText).U32((uint)len).Bytes(bytes[..len]).Done();
    }

    public static byte[] Touch(MotionAction action, ulong pointer, Position p, float pressure, uint actionButton, uint buttons) =>
        new Writer().U8(InjectTouch).U8((byte)action).U64(pointer).Pos(p).U16(U16Fixed(pressure)).U32(actionButton)
            .U32(buttons).Done();

    /// <summary>H and V in notches, clamped to [-16, 16].</summary>
    public static byte[] Scroll(Position p, float h, float v, uint buttons) =>
        new Writer().U8(InjectScroll).Pos(p).U16((ushort)I16Fixed(Math.Clamp(h / 16, -1, 1)))
            .U16((ushort)I16Fixed(Math.Clamp(v / 16, -1, 1))).U32(buttons).Done();

    public static byte[] BackOrScreenOnMsg(KeyAction action) => [BackOrScreenOn, (byte)action];
    public static byte[] ExpandNotifications() => [ExpandNotificationPanel];
    public static byte[] DisplayPower(bool on) => [SetDisplayPower, (byte)(on ? 1 : 0)];
    public static byte[] Reset() => [ResetVideo];
    public static byte[] Resize(int w, int h) => new Writer().U8(ResizeDisplay).U16(w).U16(h).Done();

    public static byte[] Start(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        var len = Utf8Truncation(bytes, 255);
        return new Writer().U8(StartApp).U8(len).Bytes(bytes[..len]).Done();
    }

    /// <summary>Touch moves and scrolls may be dropped when the socket is busy (sc_control_msg_is_droppable).</summary>
    public static bool Droppable(byte[] m) =>
        m.Length > 1 && (m[0] == InjectScroll || (m[0] == InjectTouch && m[1] is (byte)MotionAction.Move or (byte)MotionAction.HoverMove));

    /// <summary>sc_float_to_u16fp</summary>
    public static ushort U16Fixed(float f)
    {
        var u = (uint)(Math.Clamp(f, 0, 1) * 65536);
        return u >= 0xffff ? (ushort)0xffff : (ushort)u;
    }

    /// <summary>sc_float_to_i16fp</summary>
    public static short I16Fixed(float f)
    {
        var i = (int)(Math.Clamp(f, -1, 1) * 32768);
        return i >= 0x7fff ? (short)0x7fff : (short)i;
    }

    /// <summary>The longest prefix of at most MAX bytes that does not cut a UTF-8 character.</summary>
    public static int Utf8Truncation(byte[] bytes, int max)
    {
        if (bytes.Length <= max)
            return bytes.Length;
        var len = max;
        while (len > 0 && (bytes[len] & 0xC0) == 0x80)
            len--;
        return len;
    }
}
