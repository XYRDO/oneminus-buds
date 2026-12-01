using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using OneMinusBuds.Protocol;
using OneMinusBuds.Services;

namespace OneMinusBuds.Desktop;

/// <summary>
/// Manages single-instance Windows app startup, standalone Edge app-mode window launching,
/// system tray quick controls, update alerts, and clean self-uninstallation.
/// </summary>
public static class DesktopTrayApp
{
    public const string SingleInstanceMutexName = @"Local\OneMinusBuds_Instance_v1";
    public const string ActivateEventName = @"Local\OneMinusBuds_Activate_v1";
    public const string UninstallRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OneMinusBuds";
    public const string LegacyUninstallRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NordBudsStudio";

    public static int RunUninstall(bool silent)
    {
        if (!silent)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            var answer = MessageBox.Show(
                "Remove OneMinus + Buds and all shortcuts from this PC?",
                "Uninstall OneMinus + Buds",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return 0;
        }

        string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int selfPid = Environment.ProcessId;

        foreach (var procName in new[] { "OneMinusBuds", "NordBudsStudio" })
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                if (proc.Id == selfPid) continue;
                try { proc.Kill(true); proc.WaitForExit(1500); } catch { }
                finally { proc.Dispose(); }
            }
        }

        foreach (var shortcutName in new[] { "OneMinus + Buds.lnk", "Nord Buds 3 Pro Studio.lnk" })
        {
            try
            {
                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), shortcutName);
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);
            }
            catch { }
        }

        foreach (var folderName in new[] { "OneMinus + Buds", "Nord Buds Studio" })
        {
            try
            {
                string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), folderName);
                if (Directory.Exists(startDir)) Directory.Delete(startDir, true);
            }
            catch { }
        }

        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegSubKey, throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(LegacyUninstallRegSubKey, throwOnMissingSubKey: false); } catch { }

        try
        {
            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                string escaped = installDir.Replace("\"", "");
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c ping -n 2 127.0.0.1 >nul & rmdir /s /q \"{escaped}\"",
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
        }
        catch { }

        if (!silent)
        {
            MessageBox.Show(
                "OneMinus + Buds has been removed.",
                "Uninstall Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        return 0;
    }

    public static int ResolvePort(int preferred = 5188)
    {
        string? envPort = Environment.GetEnvironmentVariable("ONEMINUS_BUDS_PORT") ??
                          Environment.GetEnvironmentVariable("NORD_BUDS_PORT");
        if (int.TryParse(envPort, out int forced) && forced is >= 1024 and <= 65535)
            return forced;

        for (int p = preferred; p <= preferred + 50; p++)
        {
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, p);
                probe.Start();
                probe.Stop();
                return p;
            }
            catch (SocketException)
            {
                // Port occupied; try next free localhost port
            }
        }

        return preferred;
    }

    public static void LaunchDashboardWindow(string url)
    {
        string targetUrl = url.Contains('?') ? url : $"{url.TrimEnd('/')}/?v={UpdateService.CurrentAppVersion}";
        try
        {
            string? edgeExe = FindEdgeExecutable();
            if (!string.IsNullOrEmpty(edgeExe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = edgeExe,
                    Arguments = $"--app=\"{targetUrl}\" --window-size=1380,920",
                    UseShellExecute = false
                });
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = targetUrl, UseShellExecute = true });
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo { FileName = targetUrl, UseShellExecute = true }); } catch { }
        }
    }

    private static string? FindEdgeExecutable()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe")
        };
        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public static void RunTrayLoop(
        string dashboardUrl,
        BudsSessionService session,
        UpdateService updater,
        EventWaitHandle activateEvent,
        CancellationTokenSource shutdownCts,
        bool openImmediately)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Icon? appIcon = null;
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            try { appIcon = new Icon(iconPath); } catch { }
        }
        appIcon ??= SystemIcons.Application;

        var menu = new ContextMenuStrip();
        var statusItem = new ToolStripMenuItem($"OneMinus + Buds v{UpdateService.CurrentAppVersion}") { Enabled = false };
        var updateItem = new ToolStripMenuItem("Check for Updates...");
        var openItem = new ToolStripMenuItem("Open OneMinus + Buds");
        var reconnectItem = new ToolStripMenuItem("Reconnect Earbuds");
        var ancMenu = new ToolStripMenuItem("Noise Control (ANC)");
        var ancDeep = new ToolStripMenuItem("Noise Cancellation (Deep)");
        var ancTrans = new ToolStripMenuItem("Transparency Mode");
        var ancOff = new ToolStripMenuItem("Off");
        ancMenu.DropDownItems.AddRange(new ToolStripItem[] { ancDeep, ancTrans, ancOff });

        var findItem = new ToolStripMenuItem("Ring Find Buds");
        var exitItem = new ToolStripMenuItem("Quit OneMinus + Buds");

        menu.Items.Add(statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(openItem);
        menu.Items.Add(reconnectItem);
        menu.Items.Add(ancMenu);
        menu.Items.Add(findItem);
        menu.Items.Add(updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        using var notify = new NotifyIcon
        {
            Icon = appIcon,
            Text = "OneMinus + Buds",
            ContextMenuStrip = menu,
            Visible = true
        };

        using var hiddenForm = new Form
        {
            ShowInTaskbar = false,
            WindowState = FormWindowState.Minimized,
            Opacity = 0,
            Size = new Size(1, 1)
        };
        _ = hiddenForm.Handle;

        bool findActive = false;
        bool updateNotified = false;

        void RefreshStatusUi(BudsSnapshot snap)
        {
            findActive = snap.FindRingActive;
            string l = snap.Battery?.Left?.Level.ToString() ?? "--";
            string r = snap.Battery?.Right?.Level.ToString() ?? "--";
            int? caseLvl = snap.Battery?.Case?.Level ?? snap.LastKnownCasePercent;
            string c = caseLvl?.ToString() ?? "--";
            string summary = snap.Connected
                ? $"Connected · L {l}% · R {r}% · C {c}%"
                : (snap.Connecting ? "Connecting over Bluetooth..." : "Standby (Waiting for earbuds)");

            statusItem.Text = summary;
            findItem.Text = findActive ? "Stop Find Buds Chime" : "Ring Find Buds";

            string tip = snap.Connected
                ? $"OneMinus + Buds ({l}%/{r}% | Case {c}%)"
                : "OneMinus + Buds — Standby";
            notify.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        void RefreshUpdateUi(UpdateStatus up)
        {
            if (up.UpdateAvailable && !string.IsNullOrWhiteSpace(up.LatestVersion))
            {
                updateItem.Text = $"Update Available (v{up.LatestVersion}) — Install";
                if (!updateNotified)
                {
                    updateNotified = true;
                    notify.ShowBalloonTip(
                        5000,
                        $"OneMinus + Buds v{up.LatestVersion} Available",
                        "Click the tray icon or open the dashboard to update.",
                        ToolTipIcon.Info);
                }
            }
            else if (up.Checking)
            {
                updateItem.Text = "Checking for updates...";
            }
            else
            {
                updateItem.Text = $"Check for Updates (v{up.CurrentVersion})";
            }
        }

        session.StateChanged += snap =>
        {
            if (shutdownCts.IsCancellationRequested || hiddenForm.IsDisposed) return;
            try { hiddenForm.BeginInvoke(new Action(() => RefreshStatusUi(snap))); } catch { }
        };

        updater.StatusChanged += up =>
        {
            if (shutdownCts.IsCancellationRequested || hiddenForm.IsDisposed) return;
            try { hiddenForm.BeginInvoke(new Action(() => RefreshUpdateUi(up))); } catch { }
        };

        void TriggerShutdown()
        {
            notify.Visible = false;
            shutdownCts.Cancel();
            Application.ExitThread();
        }

        openItem.Click += (_, _) => LaunchDashboardWindow(dashboardUrl);
        notify.DoubleClick += (_, _) => LaunchDashboardWindow(dashboardUrl);
        reconnectItem.Click += (_, _) => session.RequestConnect();
        ancDeep.Click += (_, _) => _ = session.SetAncModeAsync("anc_deep");
        ancTrans.Click += (_, _) => _ = session.SetAncModeAsync("transparency");
        ancOff.Click += (_, _) => _ = session.SetAncModeAsync("off");
        findItem.Click += (_, _) => _ = session.FindBudsAsync(!findActive);
        updateItem.Click += async (_, _) =>
        {
            var cur = updater.GetStatus();
            if (cur.UpdateAvailable)
            {
                await updater.DownloadAndLaunchInstallerAsync(() =>
                {
                    try { hiddenForm.BeginInvoke(new Action(TriggerShutdown)); } catch { }
                });
            }
            else
            {
                var checkedStatus = await updater.CheckForUpdatesAsync();
                if (checkedStatus.UpdateAvailable)
                    LaunchDashboardWindow(dashboardUrl);
                else
                    notify.ShowBalloonTip(3500, "OneMinus + Buds", checkedStatus.Error ?? $"You are on the latest version (v{checkedStatus.CurrentVersion}).", ToolTipIcon.Info);
            }
        };

        exitItem.Click += (_, _) => TriggerShutdown();

        var activationWatcher = new Thread(() =>
        {
            var handles = new WaitHandle[] { activateEvent, shutdownCts.Token.WaitHandle };
            while (!shutdownCts.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0) LaunchDashboardWindow(dashboardUrl);
                else break;
            }
        })
        { IsBackground = true };
        activationWatcher.Start();

        RefreshStatusUi(session.GetSnapshot());
        RefreshUpdateUi(updater.GetStatus());

        if (openImmediately)
        {
            LaunchDashboardWindow(dashboardUrl);
        }

        Application.Run();
        notify.Visible = false;
    }
}
