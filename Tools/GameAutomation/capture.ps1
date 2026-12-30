<#
  capture.ps1 - write a PNG of one process's window, for the offline
  image parser (dialog-detect.py). No screenshot is ever shown to a model:
  the parser reads pixel statistics from the file and the driver acts on
  its exit code.

    powershell -NoProfile -ExecutionPolicy Bypass -File capture.ps1 `
      -ProcessName "Disc Golf Masters" -Out C:\tmp\frame.png

  The capture is full-size (-MaxWidth 0) so the parser's fractions are
  measured on the real 1920x1080 window, not a downscaled copy.
  Prints the captured rectangle and the file it wrote.
#>
param(
    [string]$ProcessName = '',
    [string]$Out = "$env:TEMP\shot.png",
    [string]$TitleExcludes = 'BepInEx',
    [int]$MaxWidth = 0
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace Shot -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, System.IntPtr l);
public delegate bool EnumProc(System.IntPtr h, System.IntPtr l);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr h, out uint pid);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr h, out RECT r);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetClientRect(System.IntPtr h, out RECT r);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ClientToScreen(System.IntPtr h, ref POINT p);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int cmd);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr h);

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct RECT { public int left; public int top; public int right; public int bottom; }
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct POINT { public int x; public int y; }

static System.Collections.Generic.List<string> _wins;
static uint _pid;
static bool cb(System.IntPtr h, System.IntPtr l) {
    uint p;
    GetWindowThreadProcessId(h, out p);
    if (p != _pid || !IsWindowVisible(h)) return true;
    var sb = new System.Text.StringBuilder(256);
    GetWindowText(h, sb, sb.Capacity);
    _wins.Add(h.ToString() + "|" + sb.ToString());
    return true;
}
public static System.Collections.Generic.List<string> Windows(uint pid) {
    _pid = pid;
    _wins = new System.Collections.Generic.List<string>();
    EnumWindows(cb, System.IntPtr.Zero);
    return _wins;
}
public static System.IntPtr Handle(string processName, string excludes) {
    var p = System.Diagnostics.Process.GetProcessesByName(processName);
    if (p.Length == 0) throw new System.Exception("no process named " + processName);
    var wins = Windows((uint)p[0].Id);
    foreach (var w in wins) {
        var title = (w.Split('|'))[1];
        if (string.IsNullOrEmpty(excludes) || !System.Text.RegularExpressions.Regex.IsMatch(title, excludes))
            return new System.IntPtr(long.Parse(w.Split('|')[0]));
    }
    throw new System.Exception("no visible window for " + processName + " (titles: " + string.Join(" ; ", wins) + ")");
}
'@

$rect = New-Object "Shot.Win+RECT"
if ($ProcessName) {
    $hwnd = [Shot.Win]::Handle($ProcessName, $TitleExcludes)
    if ([Shot.Win]::IsIconic($hwnd)) { [void][Shot.Win]::ShowWindow($hwnd, 9) }
    $pt = New-Object "Shot.Win+POINT"
    [void][Shot.Win]::ClientToScreen($hwnd, [ref]$pt)
    $client = New-Object "Shot.Win+RECT"
    [void][Shot.Win]::GetClientRect($hwnd, [ref]$client)
    $x = $pt.x; $y = $pt.y; $w = $client.right; $h = $client.bottom
    Write-Host "window=$hwnd client=$w x $h at ($x, $y)"
}
else {
    $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $x = $b.X; $y = $b.Y; $w = $b.Width; $h = $b.Height
    Write-Host "screen=($x, $y) $w x $h"
}

$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($w, $h)))
$g.Dispose()

if ($MaxWidth -gt 0 -and $w -gt $MaxWidth) {
    $nw = $MaxWidth
    $nh = [int]([math]::Round($h * $MaxWidth / $w))
    $small = New-Object System.Drawing.Bitmap($nw, $nh)
    $gg = [System.Drawing.Graphics]::FromImage($small)
    $gg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gg.DrawImage($bmp, 0, 0, $nw, $nh)
    $gg.Dispose()
    $bmp.Dispose()
    $bmp = $small
    Write-Host "scaled to $nw x $nh (use -MaxWidth 0 for full size)"
}

New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host "saved $Out"
