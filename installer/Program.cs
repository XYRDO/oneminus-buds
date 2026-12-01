using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OneMinusBudsSetup;

internal sealed record ExistingInstallInfo(
    bool Found,
    string InstalledVersion,
    string InstallPath,
    bool IsLegacy);

internal sealed record InstallOptions(
    string InstallDir,
    bool CreateStartMenu,
    bool CreateDesktop,
    bool LaunchAfter);

internal static class Program
{
    public const string AppName = "OneMinus + Buds";
    public const string AppVersion = "1.2.1";
    private const string RegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OneMinusBuds";
    private const string LegacyRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NordBudsStudio";

    [STAThread]
    private static int Main(string[] args)
    {
        bool silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase) || a.Equals("-S", StringComparison.OrdinalIgnoreCase));
        bool noLaunch = args.Any(a => a.Equals("--no-launch", StringComparison.OrdinalIgnoreCase));
        bool noDesktop = args.Any(a => a.Equals("--no-desktop", StringComparison.OrdinalIgnoreCase));
        string? customDir = args.FirstOrDefault(a => a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))?.Substring(6).Trim('"');

        var existing = DetectExistingInstallation();

        string defaultDir;
        if (!string.IsNullOrWhiteSpace(customDir))
            defaultDir = Path.GetFullPath(customDir);
        else if (existing.Found && !existing.IsLegacy && !string.IsNullOrWhiteSpace(existing.InstallPath))
            defaultDir = existing.InstallPath;
        else
            defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OneMinusBuds");

        if (silent)
        {
            try
            {
                RunInstallCore(
                    new InstallOptions(defaultDir, true, !noDesktop, !noLaunch),
                    (_, _) => { });
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupWizardForm(defaultDir, existing));
        return 0;
    }

    internal static ExistingInstallInfo DetectExistingInstallation()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegSubKey);
            if (key != null)
            {
                string ver = (key.GetValue("DisplayVersion") as string) ?? "1.0.0";
                string loc = (key.GetValue("InstallLocation") as string) ?? "";
                if (!string.IsNullOrWhiteSpace(loc))
                    return new ExistingInstallInfo(true, ver, loc, false);
            }
        }
        catch { }

        try
        {
            using var legacyKey = Registry.CurrentUser.OpenSubKey(LegacyRegSubKey);
            if (legacyKey != null)
            {
                string ver = (legacyKey.GetValue("DisplayVersion") as string) ?? "1.0.0";
                string loc = (legacyKey.GetValue("InstallLocation") as string) ?? "";
                return new ExistingInstallInfo(true, ver, loc, true);
            }
        }
        catch { }

        string defaultNew = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OneMinusBuds", "OneMinusBuds.exe");
        if (File.Exists(defaultNew))
        {
            var fvi = FileVersionInfo.GetVersionInfo(defaultNew);
            return new ExistingInstallInfo(true, fvi.FileVersion ?? "1.0.0", Path.GetDirectoryName(defaultNew)!, false);
        }

        string defaultOld = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NordBudsStudio", "NordBudsStudio.exe");
        if (File.Exists(defaultOld))
        {
            return new ExistingInstallInfo(true, "1.0.0", Path.GetDirectoryName(defaultOld)!, true);
        }

        return new ExistingInstallInfo(false, "", "", false);
    }

    internal static void RunInstallCore(InstallOptions opts, Action<int, string> onProgress)
    {
        string targetDir = Path.GetFullPath(opts.InstallDir);
        string fullPrefix = targetDir.EndsWith(Path.DirectorySeparatorChar) ? targetDir : targetDir + Path.DirectorySeparatorChar;

        onProgress(5, "Checking running background instances...");
        foreach (var procName in new[] { "OneMinusBuds", "NordBudsStudio" })
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                try { proc.Kill(true); proc.WaitForExit(2000); } catch { }
                finally { proc.Dispose(); }
            }
        }

        // Clean up legacy previous version installation if migrating
        CleanupLegacyInstall(targetDir);

        Directory.CreateDirectory(targetDir);

        // Remove stale loose assemblies from older non-single-file versions
        foreach (string pattern in new[] { "*.dll", "*.pdb", "*.deps.json", "*.runtimeconfig.json" })
        {
            foreach (string stale in Directory.GetFiles(targetDir, pattern, SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(stale); } catch { }
            }
        }

        onProgress(10, "Extracting OneMinus + Buds v" + AppVersion + " components...");
        using Stream? resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OneMinusBuds.payload.zip")
            ?? throw new InvalidOperationException("Embedded installer payload is missing.");
        using var zip = new ZipArchive(resStream, ZipArchiveMode.Read);

        int totalEntries = Math.Max(1, zip.Entries.Count);
        int done = 0;
        long totalBytes = 0;

        foreach (var entry in zip.Entries)
        {
            done++;
            string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
            if (!destPath.StartsWith(fullPrefix, StringComparison.OrdinalIgnoreCase) &&
                !destPath.Equals(targetDir, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Unsafe archive path blocked: {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
                totalBytes += entry.Length;
            }

            if (done == totalEntries || done % 8 == 0)
            {
                int pct = 10 + (int)(done * 75.0 / totalEntries);
                onProgress(pct, $"Installing components ({done}/{totalEntries})...");
            }
        }

        string mainExe = Path.Combine(targetDir, "OneMinusBuds.exe");
        string iconFile = Path.Combine(targetDir, "Assets", "app.ico");
        if (!File.Exists(iconFile)) iconFile = mainExe;

        onProgress(88, "Creating Windows shortcuts...");
        if (opts.CreateStartMenu)
        {
            string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
            Directory.CreateDirectory(startDir);
            CreateShortcut(
                Path.Combine(startDir, $"{AppName}.lnk"),
                mainExe,
                "",
                targetDir,
                iconFile,
                "Open-source clean-room Bluetooth RFCOMM control center & 3D Studio");
            CreateShortcut(
                Path.Combine(startDir, $"Uninstall {AppName}.lnk"),
                mainExe,
                "--uninstall",
                targetDir,
                iconFile,
                $"Remove {AppName} cleanly from this computer");
        }

        if (opts.CreateDesktop)
        {
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateShortcut(
                Path.Combine(desktopDir, $"{AppName}.lnk"),
                mainExe,
                "",
                targetDir,
                iconFile,
                "Open OneMinus + Buds");
        }

        onProgress(95, "Registering in Windows Installed Apps...");
        using var key = Registry.CurrentUser.CreateSubKey(RegSubKey);
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", "OneMinus + Buds Contributors (MIT Open Source)");
        key.SetValue("DisplayIcon", iconFile);
        key.SetValue("InstallLocation", targetDir);
        key.SetValue("UninstallString", $"\"{mainExe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{mainExe}\" --uninstall --silent");
        key.SetValue("URLInfoAbout", "https://github.com/XYRDO/oneminus-buds");
        key.SetValue("EstimatedSize", (int)Math.Max(1024, totalBytes / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

        onProgress(100, "Installation complete.");

        if (opts.LaunchAfter && File.Exists(mainExe))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = mainExe,
                WorkingDirectory = targetDir,
                UseShellExecute = true
            });
        }
    }

    private static void CleanupLegacyInstall(string currentTargetDir)
    {
        try
        {
            using var legacyKey = Registry.CurrentUser.OpenSubKey(LegacyRegSubKey);
            string? oldDir = legacyKey?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(oldDir) &&
                !Path.GetFullPath(oldDir).Equals(currentTargetDir, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(oldDir))
            {
                try { Directory.Delete(oldDir, true); } catch { }
            }
        }
        catch { }

        try { Registry.CurrentUser.DeleteSubKeyTree(LegacyRegSubKey, throwOnMissingSubKey: false); } catch { }
        try
        {
            string oldDesktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Nord Buds 3 Pro Studio.lnk");
            if (File.Exists(oldDesktop)) File.Delete(oldDesktop);
        }
        catch { }
        try
        {
            string oldStart = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Nord Buds Studio");
            if (Directory.Exists(oldStart)) Directory.Delete(oldStart, true);
        }
        catch { }
    }

    private static void CreateShortcut(string lnkPath, string targetPath, string arguments, string workDir, string iconPath, string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return;
        object? shell = Activator.CreateInstance(shellType);
        if (shell == null) return;

        try
        {
            object? shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (shortcut == null) return;
            Type scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
            scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workDir });
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { $"{iconPath},0" });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}

internal sealed class SetupWizardForm : Form
{
    private readonly ExistingInstallInfo _existing;
    private readonly TextBox _dirBox;
    private readonly CheckBox _chkStartMenu;
    private readonly CheckBox _chkDesktop;
    private readonly CheckBox _chkLaunch;
    private readonly ProgressBar _progress;
    private readonly Label _statusLabel;
    private readonly Button _btnInstall;
    private readonly Button _btnCancel;
    private readonly Button _btnBrowse;
    private bool _finished;

    public SetupWizardForm(string defaultDir, ExistingInstallInfo existing)
    {
        _existing = existing;
        Text = $"OneMinus + Buds v{Program.AppVersion} — Setup";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(592, 512);
        BackColor = Color.FromArgb(11, 14, 23);
        ForeColor = Color.FromArgb(243, 246, 252);
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

        using Stream? icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OneMinusBuds.app.ico");
        Icon? appIcon = icoStream != null ? new Icon(icoStream) : SystemIcons.Application;
        Icon = appIcon;

        var topAccent = new Panel { Dock = DockStyle.Top, Height = 4, BackColor = Color.FromArgb(235, 0, 40) };

        var headerPanel = new Panel
        {
            Location = new Point(22, 18),
            Size = new Size(548, 76),
            BackColor = Color.FromArgb(20, 25, 38)
        };

        var pic = new PictureBox
        {
            Location = new Point(16, 14),
            Size = new Size(48, 48),
            SizeMode = PictureBoxSizeMode.StretchImage,
            Image = appIcon.ToBitmap()
        };

        var title = new Label
        {
            Location = new Point(78, 13),
            AutoSize = true,
            Text = $"OneMinus + Buds  v{Program.AppVersion}",
            Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),
            ForeColor = Color.White
        };

        var sub = new Label
        {
            Location = new Point(80, 41),
            AutoSize = true,
            Text = "Open-Source Bluetooth RFCOMM Control Studio & Interactive 3D Workspace",
            Font = new Font("Segoe UI", 8.8f),
            ForeColor = Color.FromArgb(156, 170, 194)
        };

        headerPanel.Controls.AddRange(new Control[] { pic, title, sub });

        // Update Detection Banner if previous install found
        var updateBanner = new Panel
        {
            Location = new Point(22, 102),
            Size = new Size(548, existing.Found ? 42 : 0),
            BackColor = Color.FromArgb(16, 48, 42),
            Visible = existing.Found
        };
        if (existing.Found)
        {
            string tag = existing.IsLegacy ? $"Legacy v{existing.InstalledVersion}" : $"v{existing.InstalledVersion}";
            var updLbl = new Label
            {
                Location = new Point(12, 11),
                Size = new Size(524, 20),
                Text = $"Update Detected: Installed {tag} found — ready to update cleanly to v{Program.AppVersion}.",
                ForeColor = Color.FromArgb(110, 231, 183),
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold)
            };
            updateBanner.Controls.Add(updLbl);
        }

        int cardY = existing.Found ? 152 : 108;
        var card = new Panel
        {
            Location = new Point(22, cardY),
            Size = new Size(548, 240),
            BackColor = Color.FromArgb(18, 22, 34)
        };

        var dirLbl = new Label
        {
            Location = new Point(18, 14),
            AutoSize = true,
            Text = "Install Location (no administrator rights required):",
            ForeColor = Color.FromArgb(186, 198, 220)
        };

        _dirBox = new TextBox
        {
            Location = new Point(18, 38),
            Size = new Size(420, 27),
            Text = defaultDir,
            BackColor = Color.FromArgb(9, 12, 19),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };

        _btnBrowse = new Button
        {
            Location = new Point(446, 37),
            Size = new Size(84, 29),
            Text = "Browse...",
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(31, 38, 56),
            ForeColor = Color.White
        };
        _btnBrowse.FlatAppearance.BorderColor = Color.FromArgb(62, 74, 102);

        _chkStartMenu = new CheckBox
        {
            Location = new Point(18, 78),
            AutoSize = true,
            Checked = true,
            Text = "Add Start Menu shortcut & Windows Uninstaller entry",
            ForeColor = Color.FromArgb(228, 234, 245)
        };

        _chkDesktop = new CheckBox
        {
            Location = new Point(18, 106),
            AutoSize = true,
            Checked = true,
            Text = "Create Desktop shortcut",
            ForeColor = Color.FromArgb(228, 234, 245)
        };

        _chkLaunch = new CheckBox
        {
            Location = new Point(18, 134),
            AutoSize = true,
            Checked = true,
            Text = "Launch OneMinus + Buds when installation finishes",
            ForeColor = Color.FromArgb(228, 234, 245)
        };

        _statusLabel = new Label
        {
            Location = new Point(18, 170),
            Size = new Size(512, 22),
            Text = existing.Found
                ? $"Click Update Now to upgrade cleanly to v{Program.AppVersion} (settings preserved)."
                : "Offline MIT Open-Source package · Zero personal data or telemetry.",
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = Color.FromArgb(156, 170, 194)
        };

        _progress = new ProgressBar
        {
            Location = new Point(18, 198),
            Size = new Size(512, 18),
            Minimum = 0,
            Maximum = 100,
            Value = 0
        };

        card.Controls.AddRange(new Control[]
        {
            dirLbl, _dirBox, _btnBrowse, _chkStartMenu, _chkDesktop, _chkLaunch, _statusLabel, _progress
        });

        int legalY = cardY + 248;
        var legalNote = new Label
        {
            Location = new Point(22, legalY),
            Size = new Size(548, 44),
            Text = "Legal & Open-Source Notice: Unofficial MIT clean-room Bluetooth RFCOMM interoperability tool for user-owned hardware. Not affiliated with any OEM. Zero OEM binaries/assets; 0x03xx OTA blocked.",
            Font = new Font("Segoe UI", 7.8f),
            ForeColor = Color.FromArgb(136, 150, 174)
        };

        int btnY = legalY + 54;
        ClientSize = new Size(592, btnY + 54);

        _btnCancel = new Button
        {
            Location = new Point(352, btnY),
            Size = new Size(100, 36),
            Text = "Cancel",
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(26, 32, 46),
            ForeColor = Color.White
        };
        _btnCancel.FlatAppearance.BorderColor = Color.FromArgb(60, 72, 98);

        _btnInstall = new Button
        {
            Location = new Point(460, btnY),
            Size = new Size(110, 36),
            Text = existing.Found ? "Update Now" : "Install",
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(235, 0, 40),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };
        _btnInstall.FlatAppearance.BorderSize = 0;

        Controls.AddRange(new Control[] { topAccent, headerPanel, updateBanner, card, legalNote, _btnCancel, _btnInstall });

        _btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "Choose where to install OneMinus + Buds",
                SelectedPath = _dirBox.Text
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                string chosen = dlg.SelectedPath.TrimEnd('\\');
                if (!chosen.EndsWith("OneMinusBuds", StringComparison.OrdinalIgnoreCase))
                    chosen = Path.Combine(chosen, "OneMinusBuds");
                _dirBox.Text = chosen;
            }
        };

        _btnCancel.Click += (_, _) => Close();

        _btnInstall.Click += async (_, _) =>
        {
            if (_finished)
            {
                Close();
                return;
            }

            if (_existing.Found)
            {
                var confirm = MessageBox.Show(
                    $"Existing version ({_existing.InstalledVersion}) was found.\n\nUpdate cleanly to OneMinus + Buds v{Program.AppVersion}?",
                    "Confirm Update",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);
                if (confirm != DialogResult.Yes) return;
            }

            _btnInstall.Enabled = false;
            _btnBrowse.Enabled = false;
            _dirBox.Enabled = false;
            _chkStartMenu.Enabled = false;
            _chkDesktop.Enabled = false;
            _chkLaunch.Enabled = false;
            _btnCancel.Enabled = false;

            var opts = new InstallOptions(
                _dirBox.Text.Trim(),
                _chkStartMenu.Checked,
                _chkDesktop.Checked,
                _chkLaunch.Checked);

            try
            {
                await Task.Run(() => Program.RunInstallCore(opts, (pct, msg) =>
                {
                    if (IsDisposed) return;
                    BeginInvoke(new Action(() =>
                    {
                        _progress.Value = Math.Clamp(pct, 0, 100);
                        _statusLabel.Text = msg;
                    }));
                }));

                _finished = true;
                _statusLabel.ForeColor = Color.FromArgb(52, 211, 153);
                _btnInstall.Text = "Finish";
                _btnInstall.Enabled = true;
            }
            catch (Exception ex)
            {
                _statusLabel.ForeColor = Color.FromArgb(248, 113, 113);
                _statusLabel.Text = "Install failed: " + ex.Message;
                _btnCancel.Enabled = true;
                _btnInstall.Enabled = true;
            }
        };
    }
}
