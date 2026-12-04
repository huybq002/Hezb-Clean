namespace HezbClean.App.Services;

using System.IO;
using System.Threading;
using System.Windows;
using HezbClean.App.Infrastructure;
using Microsoft.Win32;

/// <summary>
/// Keeps Hezb Cleaner running in the notification area so Boost can start by itself when a
/// game opens (the booster lives in this process). Also makes the app single-instance: with a
/// tray icon, a second copy would run a second booster next to the first.
/// </summary>
public sealed class BackgroundMode : IDisposable
{
    public const string TrayArgument = "--tray";
    // One instance per data folder: a sandbox or portable copy with its own HEZB_CLEAN_ROOT does not
    // collide with the normal install, while two copies on the same data still cannot both run.
    private static readonly string InstanceKey = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(HezbClean.Core.AppRoot.Root.ToLowerInvariant())))[..12];
    private static readonly string MutexName = @"Local\HezbCleaner.Main." + InstanceKey;
    private static readonly string ShowEventName = @"Local\HezbCleaner.Show." + InstanceKey;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "HezbCleaner";

    private static Mutex? _instanceMutex;

    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly Action _show;
    private readonly Action _quit;
    private readonly EventWaitHandle _showEvent;
    private readonly Thread _listener;
    private volatile bool _disposed;
    private bool _hintShown;
    private System.Windows.Threading.DispatcherTimer? _trimTimer;

    private BackgroundMode(Action show, Action quit, EventWaitHandle showEvent)
    {
        _show = show;
        _quit = quit;
        _showEvent = showEvent;

        _icon = new System.Windows.Forms.NotifyIcon
        {
            Text = LocalizationService.T("App.Name"),
            Icon = LoadIcon(),
            Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip(),
        };
        _icon.ContextMenuStrip.Items.Add(LocalizationService.T("Tray.Open"), null, (_, _) => _show());
        _icon.ContextMenuStrip.Items.Add(LocalizationService.T("Tray.Exit"), null, (_, _) => _quit());
        _icon.DoubleClick += (_, _) => _show();

        // A second launch (Start menu, desktop icon) only asks this copy to show its window.
        _listener = new Thread(() =>
        {
            while (!_disposed)
            {
                try
                {
                    if (_showEvent.WaitOne(500) && !_disposed)
                    {
                        Application.Current?.Dispatcher.BeginInvoke(_show);
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }) { IsBackground = true, Name = "HezbCleaner.ShowListener" };
        _listener.Start();
    }

    /// <summary>
    /// First copy: takes the instance lock and returns the tray. Another copy is running: asks it
    /// to show its window and returns null (the caller exits).
    /// </summary>
    public static BackgroundMode? Start(Action show, Action quit)
    {
        _instanceMutex = new Mutex(true, MutexName, out var createdNew);
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!createdNew)
        {
            showEvent.Set();
            showEvent.Dispose();
            _instanceMutex.Dispose();
            _instanceMutex = null;
            return null;
        }

        return new BackgroundMode(show, quit, showEvent);
    }

    /// <summary>Lets a new copy start (e.g. "Restart as admin" launches it before this one exits).</summary>
    public static void ReleaseInstanceLock()
    {
        try
        {
            _instanceMutex?.ReleaseMutex();
        }
        catch
        {
            // not owned by this thread any more
        }

        _instanceMutex?.Dispose();
        _instanceMutex = null;
    }

    /// <summary>
    /// The window is hidden to the tray: nothing is drawn, so hand back what the UI needed. A full
    /// collection plus an empty working set typically drops the app from ~100 MB to a few tens;
    /// pages come back by themselves when the window is shown again. Repeated while hidden,
    /// because the Boost watcher keeps allocating a little.
    /// </summary>
    public void WindowHidden()
    {
        TrimMemory();
        _trimTimer ??= new System.Windows.Threading.DispatcherTimer();
        // First again after 10 s and twice more at 30 s steps, then every 2 min.
        _trimTicks = 0;
        _trimTimer.Interval = TimeSpan.FromSeconds(10);
        _trimTimer.Tick -= OnTrimTick;
        _trimTimer.Tick += OnTrimTick;
        _trimTimer.Start();
    }

    public void WindowShown() => _trimTimer?.Stop();

    private int _trimTicks;

    private void OnTrimTick(object? sender, EventArgs e)
    {
        TrimMemory();

        // Start-up work (Boost scan, game search) may still be allocating: look again soon, then relax.
        if (_trimTimer is not null)
        {
            _trimTimer.Interval = ++_trimTicks < 3 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(2);
        }
    }

    internal static void TrimMemory()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
        }
        catch
        {
            // trimming is only an optimization
        }
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    /// <summary>First time the window is hidden: tell the user the app keeps running.</summary>
    public void NotifyHidden()
    {
        if (_hintShown)
        {
            return;
        }

        _hintShown = true;
        _icon.ShowBalloonTip(
            5000,
            LocalizationService.T("Tray.HiddenTitle"),
            LocalizationService.T("Tray.HiddenBody"),
            System.Windows.Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _disposed = true;
        _trimTimer?.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        _showEvent.Dispose();
    }

    /// <summary>Adds or removes the "start with Windows" entry (current user, starts in the tray).</summary>
    public static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled && Environment.ProcessPath is { } exe)
            {
                key.SetValue(RunValue, $"\"{exe}\" {TrayArgument}");
            }
            else
            {
                key.DeleteValue(RunValue, throwOnMissingValue: false);
            }
        }
        catch
        {
            // registry locked by policy: the setting simply has no effect
        }
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "Assets", "hezb.ico");
            if (File.Exists(file))
            {
                return new System.Drawing.Icon(file, 16, 16);
            }

            if (Environment.ProcessPath is { } exe && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } icon)
            {
                return icon;
            }
        }
        catch
        {
            // fall through
        }

        return System.Drawing.SystemIcons.Application;
    }
}
