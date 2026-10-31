param([string]$Screen = 'dashboard', [switch]$Attach)

$root = 'H:\Projects\HezbClean'
$exe = Join-Path $root 'src\HezbClean.App\bin\Debug\net8.0-windows\HezbClean.App.exe'
$out = Join-Path $root ("screenshots\" + $Screen + ".png")
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null

if ($Attach) {
    $p = Get-Process | Where-Object { $_.ProcessName -like '*HezbClean*' -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    if (-not $p) {
        Write-Output 'NO_WINDOW'
        exit 1
    }
} else {
    Get-Process | Where-Object { $_.ProcessName -like '*HezbClean*' } | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
    $p = Start-Process -FilePath $exe -ArgumentList "--screen=$Screen" -PassThru
    Start-Sleep -Seconds 4
}

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class NativeShot {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    public static IntPtr FindLargestWindow(int pid) {
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint wp;
            GetWindowThreadProcessId(h, out wp);
            if (wp == (uint)pid && IsWindowVisible(h)) {
                RECT r;
                GetWindowRect(h, out r);
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea) {
                    bestArea = area;
                    best = h;
                }
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }
}
"@

$h = [NativeShot]::FindLargestWindow($p.Id)
if ($h -eq [IntPtr]::Zero) {
    Start-Sleep -Seconds 3
    $h = [NativeShot]::FindLargestWindow($p.Id)
}

if ($h -eq [IntPtr]::Zero) {
    Write-Output 'NO_WINDOW'
    exit 1
}

[NativeShot]::ShowWindow($h, 9) | Out-Null
Start-Sleep -Milliseconds 700
[NativeShot]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 700

$r = New-Object NativeShot+RECT
[NativeShot]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.Right - $r.Left
$height = $r.Bottom - $r.Top

$bmp = New-Object System.Drawing.Bitmap($w, $height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [NativeShot]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

Write-Output ("saved=" + $out + " size=" + $w + "x" + $height + " printwindow=" + $ok)
