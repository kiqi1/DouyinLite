using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace DouyinLite;

/// <summary>
/// Silent, integrity-verified background auto-updater.
/// Checks GitHub Releases API for a newer version, verifies SHA-256 against SHA256SUMS.txt,
/// stages the verified binary, and swaps it invisibly on app exit (zero interruption).
/// </summary>
internal static class AutoUpdater
{
    private const string RepoOwner = "kiqih420";
    private const string RepoName = "DouyinLite";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    private const string AllowedDownloadPrefix = $"https://github.com/{RepoOwner}/{RepoName}/";
    private const string ExeAssetName = "DouyinLite.exe";
    private const string SumsAssetName = "SHA256SUMS.txt";

    private static readonly string UpdateDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DouyinLite", "Updates");
    private static readonly string StagedExePath = Path.Combine(UpdateDir, "DouyinLite.exe.new");
    private static readonly string StagedVersionPath = Path.Combine(UpdateDir, "version.txt");

    private static int _checking;
    private static bool _hasStagedUpdate;

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    /// <summary>
    /// Cleans up stale staged binaries if the running app is already up-to-date.
    /// </summary>
    public static void CleanupStaleStage()
    {
        try
        {
            if (!File.Exists(StagedExePath) || !File.Exists(StagedVersionPath))
            {
                _hasStagedUpdate = false;
                return;
            }
            var stagedText = File.ReadAllText(StagedVersionPath).Trim();
            if (TryParseVersion(stagedText, out var stagedVer) && stagedVer > CurrentVersion)
            {
                _hasStagedUpdate = true;
                return;
            }
            DeleteFileQuiet(StagedExePath);
            DeleteFileQuiet(StagedVersionPath);
            _hasStagedUpdate = false;
        }
        catch { }
    }

    /// <summary>
    /// Checks GitHub Releases in the background and stages a verified update if newer.
    /// Silent on all network/parse/integrity errors.
    /// </summary>
    public static async Task CheckAndStageAsync(HttpClient http)
    {
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0) return;
        string? tmpExe = null;
        string? tmpSums = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            req.Headers.TryAddWithoutValidation("User-Agent", $"DouyinLite/{CurrentVersion.ToString(3)}");

            using var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return;
            if (root.TryGetProperty("prerelease", out var pr) && pr.GetBoolean()) return;
            if (!root.TryGetProperty("tag_name", out var tagEl)) return;

            var tag = tagEl.GetString() ?? "";
            if (!TryParseVersion(tag, out var remoteVer)) return;
            if (remoteVer <= CurrentVersion) return;

            // Already staged this exact or newer version
            if (_hasStagedUpdate && File.Exists(StagedVersionPath) &&
                TryParseVersion(File.ReadAllText(StagedVersionPath).Trim(), out var existingStaged) &&
                existingStaged >= remoteVer && File.Exists(StagedExePath))
            {
                return;
            }

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return;

            string? exeUrl = null;
            string? sumsUrl = null;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                if (!url.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                if (string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase)) exeUrl = url;
                else if (string.Equals(name, SumsAssetName, StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            }

            // Require BOTH binary and SHA256SUMS.txt — never install an unverified download
            if (string.IsNullOrEmpty(exeUrl) || string.IsNullOrEmpty(sumsUrl)) return;

            Directory.CreateDirectory(UpdateDir);
            tmpExe = Path.Combine(UpdateDir, $"DouyinLite_{remoteVer}.tmp");
            tmpSums = Path.Combine(UpdateDir, $"SHA256SUMS_{remoteVer}.tmp");

            if (!await DownloadFileAsync(http, sumsUrl, tmpSums, maxBytes: 64 * 1024)) return;
            var expectedHash = ParseExpectedSha256(await File.ReadAllTextAsync(tmpSums), ExeAssetName);
            if (string.IsNullOrEmpty(expectedHash)) return;

            if (!await DownloadFileAsync(http, exeUrl, tmpExe, maxBytes: 50 * 1024 * 1024)) return;
            if (!IsValidPeBinary(tmpExe)) return;

            var actualHash = ComputeSha256(tmpExe);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase)) return;

            // Atomically promote verified file into staged slot
            File.Move(tmpExe, StagedExePath, overwrite: true);
            tmpExe = null;
            await File.WriteAllTextAsync(StagedVersionPath, remoteVer.ToString(3));
            _hasStagedUpdate = true;
        }
        catch { }
        finally
        {
            DeleteFileQuiet(tmpExe);
            DeleteFileQuiet(tmpSums);
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    /// <summary>
    /// If a verified update is staged, spawns a hidden detached helper that waits for this process
    /// to exit and silently replaces the current executable on disk for the next launch.
    /// </summary>
    public static void ApplyStagedOnExit()
    {
        try
        {
            if (!_hasStagedUpdate || !File.Exists(StagedExePath)) return;
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe)) return;

            // Verify staged file integrity again right before scheduling replacement
            if (!IsValidPeBinary(StagedExePath)) return;

            var pid = Environment.ProcessId;
            var psExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe)) psExe = "powershell.exe";

            // Escape single quotes for PowerShell single-quoted literals
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            var bakPath = currentExe + ".bak";
            var script =
                $"$pidToWait={pid};" +
                $"$src={Q(StagedExePath)};" +
                $"$dst={Q(currentExe)};" +
                $"$bak={Q(bakPath)};" +
                $"$ver={Q(StagedVersionPath)};" +
                "for($i=0;$i -lt 40;$i++){if(-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)){break};Start-Sleep -Milliseconds 250};" +
                "Start-Sleep -Milliseconds 200;" +
                "try{" +
                "if(Test-Path -LiteralPath $bak){Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue};" +
                "Move-Item -LiteralPath $dst -Destination $bak -Force -ErrorAction Stop;" +
                "try{Move-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop;" +
                "Remove-Item -LiteralPath $bak,$ver -Force -ErrorAction SilentlyContinue}" +
                "catch{Move-Item -LiteralPath $bak -Destination $dst -Force -ErrorAction SilentlyContinue}" +
                "}catch{}";

            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo(psExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", encoded }
            };
            Process.Start(psi);
        }
        catch { }
    }

    internal static bool TryParseVersion(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().TrimStart('v', 'V');
        var dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        var parts = s.Split('.');
        if (parts.Length == 2) s += ".0";
        if (Version.TryParse(s, out var parsed) && parsed != null)
        {
            version = parsed.Build >= 0 ? new Version(parsed.Major, parsed.Minor, parsed.Build) : new Version(parsed.Major, parsed.Minor, 0);
            return true;
        }
        return false;
    }

    internal static string? ParseExpectedSha256(string sumsContent, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(sumsContent)) return null;
        foreach (var rawLine in sumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var hash = parts[0];
            var file = parts[^1].TrimStart('*');
            if (hash.Length == 64 &&
                hash.All(Uri.IsHexDigit) &&
                string.Equals(Path.GetFileName(file), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return hash;
            }
        }
        return null;
    }

    private static async Task<bool> DownloadFileAsync(HttpClient http, string url, string destPath, long maxBytes)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", $"DouyinLite/{CurrentVersion.ToString(3)}");
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) return false;
        if (resp.Content.Headers.ContentLength is long cl && cl > maxBytes) return false;

        await using var src = await resp.Content.ReadAsStreamAsync();
        await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = await src.ReadAsync(buf)) > 0)
        {
            total += n;
            if (total > maxBytes) return false;
            await dst.WriteAsync(buf.AsMemory(0, n));
        }
        return total > 0;
    }

    private static bool IsValidPeBinary(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 50_000) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> magic = stackalloc byte[2];
            return fs.Read(magic) == 2 && magic[0] == (byte)'M' && magic[1] == (byte)'Z';
        }
        catch { return false; }
    }

    private static string ComputeSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static void DeleteFileQuiet(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
