# Capture d'une fenêtre Windows via PrintWindow (fonctionne même si la fenêtre
# est recouverte par d'autres ; repli sur SetForegroundWindow + CopyFromScreen).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class WinCap {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
'@

function Get-AppWindow {
    $proc = Get-Process | Where-Object { $_.ProcessName -eq 'ZxDownloader.App' } | Select-Object -First 1
    if (-not $proc) { throw 'Application ZX Downloader non trouvée.' }
    return $proc.MainWindowHandle
}

function Capture-Window {
    param([string]$OutFile)
    $hwnd = Get-AppWindow

    # PrintWindow est noir sur les fenêtres compositées par DWM (WinUI/DirectX) et
    # SetForegroundWindow seul échoue si le verrou de premier plan est pris : on
    # minimise puis restaure la fenêtre (le restore l'active), puis on attache
    # les threads du premier plan et de la fenêtre avant SetForegroundWindow.
    [void][WinCap]::ShowWindow($hwnd, 6)   # SW_MINIMIZE
    Start-Sleep -Milliseconds 400
    [void][WinCap]::ShowWindow($hwnd, 9)   # SW_RESTORE (active la fenêtre)
    Start-Sleep -Milliseconds 500

    $fg = [WinCap]::GetForegroundWindow()
    $fgThread = [WinCap]::GetWindowThreadProcessId($fg, [IntPtr]::Zero)
    $appThread = [WinCap]::GetWindowThreadProcessId($hwnd, [IntPtr]::Zero)
    $myThread = [WinCap]::GetCurrentThreadId()
    [void][WinCap]::AttachThreadInput($myThread, $fgThread, $true)
    [void][WinCap]::AttachThreadInput($myThread, $appThread, $true)
    [void][WinCap]::SetForegroundWindow($hwnd)
    [void][WinCap]::AttachThreadInput($myThread, $fgThread, $false)
    [void][WinCap]::AttachThreadInput($myThread, $appThread, $false)
    Start-Sleep -Milliseconds 800

    $rect = New-Object WinCap+RECT
    [void][WinCap]::GetWindowRect($hwnd, [ref]$rect)
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    $img = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($img)
    $g.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $g.Dispose()

    $img.Save($OutFile)
    $img.Dispose()
    return $OutFile
}