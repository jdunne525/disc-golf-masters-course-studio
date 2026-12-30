<#
  set-mouse.ps1 - put the Windows cursor at a known position, so a run
  does not depend on where the mouse happened to be before the game
  started. No click, no window focus change.

    # known position before launching (no game window yet): top-left corner
    powershell -NoProfile -ExecutionPolicy Bypass -File set-mouse.ps1 -TopLeft

    # centre of the game window, once it exists
    powershell -NoProfile -ExecutionPolicy Bypass -File set-mouse.ps1 `
      -ProcessName "Disc Golf Masters" -WindowCenter

    # an explicit screen coordinate
    powershell -NoProfile -ExecutionPolicy Bypass -File set-mouse.ps1 -X 960 -Y 540

  The move is an absolute SendInput move (MOUSEEVENTF_ABSOLUTE |
  MOUSEEVENTF_VIRTUALDESK), which moves the Windows cursor reliably.
  Unity's own pointer reads raw relative deltas and does not need this;
  this only makes the OS cursor start from a known place. The script
  prints the cursor position it actually landed on, so a caller can
  check the move worked instead of trusting it.
#>
param(
    [string]$ProcessName = '',
    [string]$TitleExcludes = 'BepInEx',
    [switch]$TopLeft,
    [switch]$ScreenCenter,
    [switch]$WindowCenter,
    [int]$X = -1,
    [int]$Y = -1
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace Mouse -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] i, int size);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, System.IntPtr l);
public delegate bool EnumProc(System.IntPtr h, System.IntPtr l);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr h, out uint pid);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetClientRect(System.IntPtr h, out RECT r);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ClientToScreen(System.IntPtr h, ref POINT p);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct RECT { public int left; public int top; public int right; public int bottom; }
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct POINT { public int x; public int y; }
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint flags; public uint time; public System.IntPtr extra; }
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
public struct INPUTUNION {
    [System.Runtime.InteropServices.FieldOffset(0)] public MOUSEINPUT m;
}
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct INPUT { public uint type; public uint pad0; public INPUTUNION u; }

const uint INPUT_MOUSE = 0;
const uint MOUSEEVENTF_MOVE = 1;
const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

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
public static void MoveAbsolute(int screenX, int screenY, int vx, int vy, int vw, int vh) {
    if (vw <= 1 || vh <= 1) throw new System.Exception("bogus virtual screen " + vw + "x" + vh);
    var arr = new INPUT[1];
    arr[0].type = INPUT_MOUSE;
    arr[0].pad0 = 0;
    arr[0].u.m.dx = (int)((long)(screenX - vx) * 65535 / (vw - 1));
    arr[0].u.m.dy = (int)((long)(screenY - vy) * 65535 / (vh - 1));
    arr[0].u.m.flags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
    arr[0].u.m.mouseData = 0;
    arr[0].u.m.time = 0;
    arr[0].u.m.extra = System.IntPtr.Zero;
    SendInput(1, arr, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
}
public static POINT Pos() { POINT p; GetCursorPos(out p); return p; }
'@

$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$targetX = $X; $targetY = $Y
if ($TopLeft) {
    $targetX = $vs.X
    $targetY = $vs.Y
}
elseif ($ScreenCenter) {
    $targetX = [int]($vs.X + $vs.Width / 2)
    $targetY = [int]($vs.Y + $vs.Height / 2)
}
elseif ($WindowCenter) {
    if (-not $ProcessName) { throw "-WindowCenter needs -ProcessName" }
    $hwnd = [Mouse.Win]::Handle($ProcessName, $TitleExcludes)
    $pt = New-Object "Mouse.Win+POINT"
    [void][Mouse.Win]::ClientToScreen($hwnd, [ref]$pt)
    $client = New-Object "Mouse.Win+RECT"
    [void][Mouse.Win]::GetClientRect($hwnd, [ref]$client)
    $targetX = $pt.x + [int]($client.right / 2)
    $targetY = $pt.y + [int]($client.bottom / 2)
}
if ($targetX -lt 0 -or $targetY -lt 0) { throw "no target: pass -TopLeft, -ScreenCenter, -WindowCenter, or -X/-Y" }

[Mouse.Win]::MoveAbsolute($targetX, $targetY, $vs.X, $vs.Y, $vs.Width, $vs.Height)
Start-Sleep -Milliseconds 120
$after = [Mouse.Win]::Pos()
Write-Host "mouse target=($targetX, $targetY) cursor=($($after.x), $($after.y)) left=$($targetX - $after.x),$($targetY - $after.y)"
