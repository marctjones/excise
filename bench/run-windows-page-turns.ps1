# Page-turn timing on Windows with the EXCISE_TURN_PROBE=1 probe (#2517).
#
# Launches excise on one PDF, sends real Page Down key presses to its window
# (SendInput, so they arrive through the OS like a user's), and keeps the
# app's stdout, where the probe logs one "[probe] KEY" line per press followed
# by timed recompose / frame / batch lines. bench/summarize-turn-probe.py
# turns the log into medians.
#
#   pwsh bench/run-windows-page-turns.ps1 -Exe path\Excise.App.exe -Pdf doc.pdf -Out logs\irs.log
#
# Used by .github/workflows/windows-page-turns.yml; runs on a desktop too.
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Pdf,
    [Parameter(Mandatory)] [string] $Out,
    [int] $Presses = 20,
    [int] $IntervalMs = 1500,
    [int] $SettleSeconds = 10,
    [string] $Screenshot = ""
)
$ErrorActionPreference = 'Stop'
# On a runner the message becomes an annotation; on a desktop it is just printed.
trap { Write-Host "::error title=page turns::$_"; exit 1 }

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class TurnInput {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    const uint KEYUP = 2;
    public static void Key(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, KEYUP, UIntPtr.Zero); }
    // Windows refuses SetForegroundWindow to a process that did not get the
    // last input event; a synthetic Alt press counts as that input.
    public static bool Focus(IntPtr h) {
        if (GetForegroundWindow() == h) return true;
        Key(0x12);
        ShowWindow(h, 9);
        SetForegroundWindow(h);
        return GetForegroundWindow() == h;
    }
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        mouse_event(0x2, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x4, 0, 0, 0, UIntPtr.Zero);
    }
}
'@

$outDir = Split-Path -Parent $Out
if ($outDir) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
if (-not (Test-Path $Pdf)) { throw "no PDF at $Pdf" }

$env:EXCISE_TURN_PROBE = '1'
$p = Start-Process -FilePath $Exe -ArgumentList "`"$((Resolve-Path $Pdf).Path)`"" -PassThru `
       -RedirectStandardOutput $Out -RedirectStandardError "$Out.err"
try {
    $deadline = (Get-Date).AddSeconds(120)
    while ($p.MainWindowHandle -eq [IntPtr]::Zero) {
        if ($p.HasExited) { throw "excise exited ($($p.ExitCode)) before showing a window" }
        if ((Get-Date) -gt $deadline) { throw "excise showed no window within 120 s" }
        Start-Sleep -Milliseconds 250
        $p.Refresh()
    }
    $h = $p.MainWindowHandle
    Start-Sleep -Seconds $SettleSeconds

    if (-not [TurnInput]::Focus($h)) { throw "could not bring the excise window to the foreground" }
    # A click in the middle of the page gives the viewer keyboard focus, as a
    # user's first click does. The probe ignores pointer input.
    $r = New-Object TurnInput+RECT
    [void][TurnInput]::GetWindowRect($h, [ref]$r)
    [TurnInput]::Click([int](($r.Left + $r.Right) / 2), [int](($r.Top + $r.Bottom) / 2))
    Start-Sleep -Seconds 2

    for ($i = 1; $i -le $Presses; $i++) {
        if (-not [TurnInput]::Focus($h)) { throw "lost the foreground before press $i" }
        [TurnInput]::Key(0x22)   # VK_NEXT, Page Down
        Start-Sleep -Milliseconds $IntervalMs
    }
    Start-Sleep -Seconds 2

    if ($Screenshot) {
        Add-Type -AssemblyName System.Drawing
        $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
        $bmp = New-Object System.Drawing.Bitmap $w, $ht
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
        $bmp.Save($Screenshot, [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
    }
}
finally {
    if (-not $p.HasExited) {
        [void]$p.CloseMainWindow()
        if (-not $p.WaitForExit(10000)) { $p.Kill() }
    }
    # excise is single-instance (named pipe): the next launch must not find this one.
    $p.WaitForExit()
}

$keys = @(Select-String -Path $Out -Pattern '\[probe\] KEY PageDown').Count
Write-Host "$keys of $Presses Page Down presses reached excise ($Out)"
if ($keys -lt $Presses) { throw "only $keys of $Presses presses reached excise" }
