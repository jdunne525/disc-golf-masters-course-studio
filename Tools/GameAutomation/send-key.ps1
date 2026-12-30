<#
  send-key.ps1 - send one key (or a modifier+key combo) to a window, with no
  mouse and no screenshot. This is the key-only half of the drive-game-from-
  screenshots skill's input.ps1, kept in the repo so game automation does not
  depend on a skill folder outside the checkout.

    powershell -NoProfile -ExecutionPolicy Bypass -File send-key.ps1 `
      -ProcessName "Disc Golf Masters" -Combo esc
    powershell -NoProfile -ExecutionPolicy Bypass -File send-key.ps1 `
      -ProcessName "Disc Golf Masters" -Combo f9 -HoldMs 1200

  Combos: a-z, 0-9, f1-f12, enter, esc, space, tab, back, up, down, left,
  right, del, home, end, pgup, pgdn, minus, equal, comma, period, slash,
  win, and ctrl/shift/alt prefixes (held anyway, though Unity reads injected
  modifiers as unpressed - prefer plain keys).

  Notes that cost time to rediscover:
    * The INPUT struct is 40 bytes on x64 and its union starts at offset 8;
      build it as type + 4 pad + a 32-byte union, or SendInput accepts the
      event and delivers nothing.
    * Unity's Input System keys off SCAN CODES, so keyboard events must carry
      MapVirtualKey(vk, 0) in the scan field - vk alone is ignored.
    * Arrow/Home/End/PgUp/PgDn/Insert/Delete are extended keys: without
      KEYEVENTF_EXTENDEDKEY the event is not that key at all.
    * The window must be foreground; a modal dialog in front of it eats the
      input. Callers therefore poll the app's own log instead of guessing.
#>
param(
    [string]$ProcessName = '',
    [string]$TitleExcludes = 'BepInEx',
    [string]$Combo = '',
    [int]$HoldMs = 0,
    [string]$Sequence = '',
    [int]$KeyGapMs = 100
)

$ErrorActionPreference = 'Stop'

Add-Type -Namespace Ui -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] i, int size);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint MapVirtualKey(uint vk, uint mapType);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int cmd);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, System.IntPtr l);
public delegate bool EnumProc(System.IntPtr h, System.IntPtr l);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr h, out uint pid);

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct KEYBDINPUT { public ushort vk; public ushort scan; public uint flags; public uint time; public System.IntPtr extra; public ulong pad1; }
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
public struct INPUTUNION {
    [System.Runtime.InteropServices.FieldOffset(0)] public KEYBDINPUT k;
}
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct INPUT { public uint type; public uint pad0; public INPUTUNION u; }

const uint INPUT_KEYBOARD = 1;
const uint KEYEVENTF_EXTENDEDKEY = 1;
const uint KEYEVENTF_KEYUP = 2;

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
public static void Activate(System.IntPtr h) {
    if (IsIconic(h)) ShowWindow(h, 9);   // SW_RESTORE
    SetForegroundWindow(h);
}
public static int InputSize() { return System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)); }
public static bool Extended(ushort vk) {
    if (vk >= 0x25 && vk <= 0x28) return true;        // left, up, right, down
    if (vk == 0x24 || vk == 0x29 || vk == 0x2A || vk == 0x2C || vk == 0x2D || vk == 0x2E) return true; // home, pgup, pgdn, end, insert, delete
    if (vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA5 || vk == 0x2F) return true;              // right ctrl/alt, right shift, divide
    if (vk == 0x90 || vk == 0x6F || vk == 0x71 || vk == 0x72 || vk == 0x73 || vk == 0x74) return true; // numlock, keypad divide/1/2/3/4
    return false;
}
public static void Key(ushort vk, bool up) {
    var arr = new INPUT[1];
    arr[0].type = INPUT_KEYBOARD;
    arr[0].pad0 = 0;
    arr[0].u.k.vk = vk;
    arr[0].u.k.scan = (ushort)MapVirtualKey(vk, 0);
    arr[0].u.k.flags = (up ? KEYEVENTF_KEYUP : 0) | (Extended(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
    arr[0].u.k.time = 0;
    arr[0].u.k.extra = System.IntPtr.Zero;
    arr[0].u.k.pad1 = 0;
    SendInput(1, arr, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
}
'@

if (-not $ProcessName) { throw "-ProcessName is required" }
if (-not $Combo -and -not $Sequence) { throw "-Combo or -Sequence is required" }

$hwnd = [Ui.Win]::Handle($ProcessName, $TitleExcludes)
[Ui.Win]::Activate($hwnd)
Start-Sleep -Milliseconds 100

function Send-Combo {
    param([string]$ComboText, [int]$HoldMsValue)
    $mods = @(); $keys = @()
    foreach ($part in $ComboText.ToLower().Split('+')) {
    switch ($part) {
        'ctrl'  { $mods += [uint16]0x11 }
        'shift' { $mods += [uint16]0x10 }
        'alt'   { $mods += [uint16]0x12 }
        'enter' { $keys += [uint16]0x0D }
        'esc'   { $keys += [uint16]0x1B }
        'space' { $keys += [uint16]0x20 }
        'tab'   { $keys += [uint16]0x09 }
        'back'  { $keys += [uint16]0x08 }
        'up'    { $keys += [uint16]0x26 }
        'down'  { $keys += [uint16]0x28 }
        'left'  { $keys += [uint16]0x25 }
        'right' { $keys += [uint16]0x27 }
        'f1'    { $keys += [uint16]0x70 }
        'f2'    { $keys += [uint16]0x71 }
        'f3'    { $keys += [uint16]0x72 }
        'f4'    { $keys += [uint16]0x73 }
        'f5'    { $keys += [uint16]0x74 }
        'f6'    { $keys += [uint16]0x75 }
        'f7'    { $keys += [uint16]0x76 }
        'f8'    { $keys += [uint16]0x77 }
        'f9'    { $keys += [uint16]0x78 }
        'f10'   { $keys += [uint16]0x79 }
        'f11'   { $keys += [uint16]0x7A }
        'f12'   { $keys += [uint16]0x7B }
        'del'   { $keys += [uint16]0x2E }
        'home'  { $keys += [uint16]0x24 }
        'end'   { $keys += [uint16]0x23 }
        'pgup'  { $keys += [uint16]0x21 }
        'pgdn'  { $keys += [uint16]0x22 }
        'minus' { $keys += [uint16]0xBD }
        'equal' { $keys += [uint16]0xBB }
        'comma' { $keys += [uint16]0xBC }
        'period'{ $keys += [uint16]0xBE }
        'slash' { $keys += [uint16]0xBF }
        'win'   { $keys += [uint16]0x5B }
        default {
            if ($part.Length -ne 1) { throw "unknown key '$part'" }
            $code = [int][char]$part[0]
            if ($code -ge 97 -and $code -le 122) { $keys += [uint16](0x41 + ($code - 97)) }
            elseif ($code -ge 48 -and $code -le 57) { $keys += [uint16](0x30 + ($code - 48)) }
            else { throw "unknown key '$part'" }
        }
    }
}
    foreach ($m in $mods) { [Ui.Win]::Key($m, $false) }
    Start-Sleep -Milliseconds 50
    foreach ($k in $keys) {
        [Ui.Win]::Key($k, $false)
        if ($HoldMsValue -gt 0) { Start-Sleep -Milliseconds $HoldMsValue }
        else { Start-Sleep -Milliseconds 60 }
        [Ui.Win]::Key($k, $true)
    }
    Start-Sleep -Milliseconds 50
    for ($i = $mods.Count - 1; $i -ge 0; $i--) { [Ui.Win]::Key($mods[$i], $true) }
}

if ($Sequence) {
    foreach ($keyText in $Sequence.Split(',')) {
        $keyText = $keyText.Trim()
        if ($keyText) {
            Send-Combo $keyText 0
            Start-Sleep -Milliseconds $KeyGapMs
        }
    }
    Write-Host "sizeof(INPUT)=$([Ui.Win]::InputSize()) sequence '$Sequence' gapMs=$KeyGapMs done"
} else {
    Send-Combo $Combo $HoldMs
    Write-Host "sizeof(INPUT)=$([Ui.Win]::InputSize()) sent '$Combo' holdMs=$HoldMs done"
}
