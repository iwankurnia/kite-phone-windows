# Capture one window (by title) with PrintWindow, not the screen, so nothing else on the desktop is seen.
param([string]$Title, [string]$Out)
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class W3 {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Ri, B; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[void][W3]::SetProcessDPIAware()
$h = [W3]::FindWindow([NullString]::Value, $Title)
if ($h -eq [IntPtr]::Zero) { "no window '$Title'"; exit 1 }
$r = New-Object W3+R; [void][W3]::GetWindowRect($h, [ref]$r)
$b = New-Object System.Drawing.Bitmap ($r.Ri - $r.L), ($r.B - $r.T)
$g = [System.Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc()
[void][W3]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose()
$b.Save($Out); $b.Dispose(); "saved $Out"
