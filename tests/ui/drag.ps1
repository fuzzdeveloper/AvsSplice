<#
.SYNOPSIS
    Drags the mouse in the AvsSplice window, for UI checks that UI Automation cannot do
    (timeline clips, overlays, text and audio are painted, not elements).

.DESCRIPTION
    Raises the target window first (SetForegroundWindow is refused for background callers),
    then sends LEFTDOWN, N intermediate SetCursorPos moves and LEFTUP. Absolute SendInput
    moves do nothing on a multi-monitor layout, hence SetCursorPos.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tests/ui/drag.ps1 1474 764 1354 764
    Drag 120 px left from a screen point (right edge of a clip at Zoom to fit).

.NOTES
    Coordinates are SCREEN pixels. Get the window origin from the TitleBar bounds minus 8,
    and frame-to-x from two clicks at Zoom to fit (see docs/ui-testing.md). Verify the result
    through the inspector, not pixels, and Ctrl+Z to undo.
#>
param(
  [int]$x1, [int]$y1, [int]$x2, [int]$y2,
  [int]$steps = 25,
  [int]$stepDelayMs = 10,
  [string]$ProcName = "AvsSplice.App"
)

Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll", SetLastError = true)]
public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
[DllImport("user32.dll")]
public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")]
public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")]
public static extern int GetSystemMetrics(int index);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
[DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
[DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
public struct POINT { public int X; public int Y; }

[StructLayout(LayoutKind.Sequential)]
public struct INPUT { public uint type; public MOUSEINPUT mi; }
[StructLayout(LayoutKind.Sequential)]
public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
'@ -ErrorAction Stop

[W.U]::SetProcessDPIAware() | Out-Null

$MOUSEEVENTF_MOVE = 0x0001
$MOUSEEVENTF_ABSOLUTE = 0x8000
$MOUSEEVENTF_LEFTDOWN = 0x0002
$MOUSEEVENTF_LEFTUP = 0x0004
$VIRTUALDESKX = [System.Windows.Forms.SystemInformation]::VirtualScreen.Width
$VIRTUALDESKX = [W.U]::GetSystemMetrics(78)  # SM_CXVIRTUALSCREEN
$VIRTUALDESKY = [W.U]::GetSystemMetrics(79)
$VIRTUALDESKLEFT = [W.U]::GetSystemMetrics(76)
$VIRTUALDESKTOP = [W.U]::GetSystemMetrics(77)

function AbsMove([int]$x, [int]$y) {
  [W.U]::SetCursorPos($x, $y) | Out-Null
}

function Btn([uint32]$flag) {
  [W.U]::mouse_event($flag, 0, 0, 0, [UIntPtr]::Zero)
}

# bring the target window to the foreground (background callers are refused by the OS)
$proc = Get-Process -Name $ProcName -ErrorAction SilentlyContinue | Select-Object -First 1
if ($proc) {
  $h = $proc.MainWindowHandle
  [W.U]::ShowWindow($h, 9) | Out-Null
  [W.U]::SetWindowPos($h, [IntPtr]::new(-1), 0, 0, 0, 0, 0x0001 -bor 0x0002) | Out-Null   # TOPMOST, NOSIZE|NOMOVE
  [W.U]::SetWindowPos($h, [IntPtr]::new(-2), 0, 0, 0, 0, 0x0001 -bor 0x0002) | Out-Null   # NOTOPMOST -> raises
  $fgPid = 0
  $fg = [W.U]::GetForegroundWindow()
  [W.U]::GetWindowThreadProcessId($fg, [ref]$fgPid) | Out-Null
  if ($fgPid -ne $proc.Id) {
    $t1 = [W.U]::GetCurrentThreadId()
    $t2 = [W.U]::GetWindowThreadProcessId($fg, [ref]$fgPid)
    [W.U]::AttachThreadInput($t1, $t2, $true) | Out-Null
    [W.U]::SetForegroundWindow($h) | Out-Null
    [W.U]::AttachThreadInput($t1, $t2, $false) | Out-Null
  }
  Start-Sleep -Milliseconds 150
  $fgPid = 0
  [W.U]::GetWindowThreadProcessId([W.U]::GetForegroundWindow(), [ref]$fgPid) | Out-Null
  "foreground pid=$fgPid target=$($proc.Id)"
} else { "process $ProcName not found" }

# position, press, glide, release
[W.U]::SetCursorPos($x1, $y1) | Out-Null
Start-Sleep -Milliseconds 80
AbsMove $x1 $y1
Start-Sleep -Milliseconds 80
Btn $MOUSEEVENTF_LEFTDOWN
Start-Sleep -Milliseconds $stepDelayMs
for ($i = 1; $i -le $steps; $i++) {
  $x = [int]($x1 + ($x2 - $x1) * $i / $steps)
  $y = [int]($y1 + ($y2 - $y1) * $i / $steps)
  AbsMove $x $y
  Start-Sleep -Milliseconds $stepDelayMs
}
Start-Sleep -Milliseconds 60
Btn $MOUSEEVENTF_LEFTUP
Start-Sleep -Milliseconds 120
$cp = New-Object W.U+POINT
[W.U]::GetCursorPos([ref]$cp) | Out-Null
"dragged $x1,$y1 -> $x2,$y2 in $steps steps; cursor now $($cp.X),$($cp.Y)"
