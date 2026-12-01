using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OneMinusBuds.Services;

public sealed record UpdateStatus(
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    bool Checking,
    bool Downloading,
    string? ReleaseUrl,
    string? InstallerDownloadUrl,
    string? Notes,
    string? Error,
    string LastCheckedUtc);

/// <summary>
/// Checks public GitHub Releases for newer OneMinus + Buds versions without transmitting telemetry.
/// Download targets are strictly pinned to the official repository release namespace.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const string RepoOwner = "XYRDO";
    private const string RepoName = "oneminus-buds";
    private const string ApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    private const string TrustedReleasePrefix = $"https://github.com/{RepoOwner}/{RepoName}/releases/";

    private readonly HttpClient _http;
    private readonly object _lock = new();
    private UpdateStatus _status;

    public event Action<UpdateStatus>? StatusChanged;

    public static string CurrentAppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "1.1.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public UpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"OneMinusBuds/{CurrentAppVersion}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        _status = new UpdateStatus(
            CurrentAppVersion,
            null,
            false,
            false,
            false,
            $"https://github.com/{RepoOwner}/{RepoName}/releases",
            null,
            null,
            null,
            "");
    }

    public UpdateStatus GetStatus()
    {
        lock (_lock) return _status;
    }

    public async Task<UpdateStatus> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        Mutate(s => s with { Checking = true, Error = null });

        try
        {
            using var resp = await _http.GetAsync(ApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return Mutate(s => s with
                {
                    Checking = false,
                    Error = resp.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? "No releases published yet."
                        : $"Update check returned HTTP {(int)resp.StatusCode}.",
                    LastCheckedUtc = DateTime.UtcNow.ToString("O")
                });
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            string latestNorm = NormalizeVersion(tag);
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl)
                ? (urlEl.GetString() ?? $"https://github.com/{RepoOwner}/{RepoName}/releases")
                : $"https://github.com/{RepoOwner}/{RepoName}/releases";
            string body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";

            string? setupAssetUrl = null;
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assetsEl.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                    string dl = a.TryGetProperty("browser_download_url", out var d) ? (d.GetString() ?? "") : "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        dl.StartsWith(TrustedReleasePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        setupAssetUrl = dl;
                        break;
                    }
                }
            }

            bool newer = IsNewerVersion(CurrentAppVersion, latestNorm);
            return Mutate(s => s with
            {
                Checking = false,
                LatestVersion = latestNorm,
                UpdateAvailable = newer,
                ReleaseUrl = htmlUrl.StartsWith($"https://github.com/{RepoOwner}/", StringComparison.OrdinalIgnoreCase) ? htmlUrl : s.ReleaseUrl,
                InstallerDownloadUrl = setupAssetUrl,
                Notes = body.Length > 400 ? body.Substring(0, 400) + "..." : body,
                Error = null,
                LastCheckedUtc = DateTime.UtcNow.ToString("O")
            });
        }
        catch (Exception ex)
        {
            return Mutate(s => s with
            {
                Checking = false,
                Error = $"Offline or unreachable ({ex.Message})",
                LastCheckedUtc = DateTime.UtcNow.ToString("O")
            });
        }
    }

    public async Task<(bool Ok, string Message)> DownloadAndLaunchInstallerAsync(Action onReadyToExit, CancellationToken ct = default)
    {
        var snap = GetStatus();
        if (string.IsNullOrWhiteSpace(snap.InstallerDownloadUrl))
        {
            snap = await CheckForUpdatesAsync(ct);
        }

        string? dlUrl = snap.InstallerDownloadUrl;
        if (string.IsNullOrWhiteSpace(dlUrl) || !dlUrl.StartsWith(TrustedReleasePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "No verified Windows installer download URL found in the latest release.");
        }

        Mutate(s => s with { Downloading = true, Error = null });

        try
        {
            string tempExe = Path.Combine(Path.GetTempPath(), $"OneMinusBuds-Setup-{snap.LatestVersion ?? "latest"}.exe");
            using (var resp = await _http.GetAsync(dlUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = File.Create(tempExe);
                await netStream.CopyToAsync(fileStream, ct);
            }

            Mutate(s => s with { Downloading = false });

            Process.Start(new ProcessStartInfo
            {
                FileName = tempExe,
                UseShellExecute = true
            });

            _ = Task.Run(async () =>
            {
                await Task.Delay(500);
                onReadyToExit();
            });

            return (true, $"Launching installer for v{snap.LatestVersion}...");
        }
        catch (Exception ex)
        {
            Mutate(s => s with { Downloading = false, Error = ex.Message });
            return (false, $"Failed to download update: {ex.Message}");
        }
    }

    private UpdateStatus Mutate(Func<UpdateStatus, UpdateStatus> fn)
    {
        UpdateStatus next;
        lock (_lock)
        {
            _status = fn(_status);
            next = _status;
        }
        StatusChanged?.Invoke(next);
        return next;
    }

    public static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        string cleaned = raw.Trim().TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash >= 0) cleaned = cleaned.Substring(0, dash);
        return cleaned;
    }

    public static bool IsNewerVersion(string currentRaw, string latestRaw)
    {
        if (Version.TryParse(NormalizeVersion(currentRaw), out var cur) &&
            Version.TryParse(NormalizeVersion(latestRaw), out var lat))
        {
            return lat > cur;
        }
        return false;
    }

    public void Dispose() => _http.Dispose();
}
