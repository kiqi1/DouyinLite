using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace DouyinLite;

/// <summary>
/// Safe, zero-browser media library, downloader, and thumbnail service.
/// Uses strict ArgumentList invocation (no shell injection), HTTPS/HTTP URI validation,
/// and never reads browser credential databases or bypasses DRM/CAPTCHA.
/// </summary>
public sealed class MediaService : IDisposable
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi", ".wmv"
    };

    private static readonly string[] DirectVideoExtensions = [".mp4", ".m4v", ".mov", ".webm", ".mkv"];

    private readonly HttpClient _http;
    public string LibraryDir { get; }
    public string CacheDir { get; }
    public string? FfmpegPath { get; }
    public string? FfprobePath { get; }
    public string? YtDlpPath { get; }

    public MediaService()
    {
        LibraryDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "DouyinLite");
        CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DouyinLite", "Thumbnails");

        Directory.CreateDirectory(LibraryDir);
        Directory.CreateDirectory(CacheDir);

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DouyinLite/2.0");

        FfmpegPath = FindExecutable("ffmpeg");
        FfprobePath = FindExecutable("ffprobe");
        YtDlpPath = FindExecutable("yt-dlp");
    }

    public List<VideoItem> ScanLibrary()
    {
        Directory.CreateDirectory(LibraryDir);
        var items = new List<VideoItem>();
        foreach (var file in Directory.EnumerateFiles(LibraryDir))
        {
            if (!SupportedExtensions.Contains(Path.GetExtension(file))) continue;
            var fi = new FileInfo(file);
            if (!fi.Exists || fi.Length == 0) continue;
            items.Add(new VideoItem
            {
                FilePath = fi.FullName,
                Title = CleanDisplayTitle(Path.GetFileNameWithoutExtension(fi.Name)),
                SizeBytes = fi.Length,
                AddedAt = fi.LastWriteTime
            });
        }
        return items.OrderByDescending(i => i.AddedAt).ToList();
    }

    public VideoItem? CreateItemFromFile(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        var ext = Path.GetExtension(filePath);
        if (!SupportedExtensions.Contains(ext)) return null;
        var fi = new FileInfo(filePath);
        return new VideoItem
        {
            FilePath = fi.FullName,
            Title = CleanDisplayTitle(Path.GetFileNameWithoutExtension(fi.Name)),
            SizeBytes = fi.Length,
            AddedAt = fi.LastWriteTime
        };
    }

    public static bool TryExtractHttpUrl(string input, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(input)) return false;

        // Allow pasting full Douyin share text like "7.12 复制打开抖音... https://v.douyin.com/xxxx/"
        var match = Regex.Match(input, @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);
        if (!match.Success) return false;

        var candidate = match.Value.TrimEnd('.', ',', '，', '。', '!', '！', ')', '）', ']');
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        uri = parsed;
        return true;
    }

    public static bool IsDirectVideoUrl(Uri uri) =>
        DirectVideoExtensions.Any(ext => uri.AbsolutePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    public async Task<(bool Ok, string Message, string? SavedPath)> DownloadAsync(
        Uri uri,
        string? optionalCookiesFile,
        IProgress<string> progress,
        CancellationToken ct)
    {
        if (IsDirectVideoUrl(uri))
            return await DownloadDirectFileAsync(uri, progress, ct);

        if (string.IsNullOrEmpty(YtDlpPath))
        {
            return (false,
                "解析网页分享链接需要可选开源工具 yt-dlp（未检测到）。\n\n" +
                "安装命令：\n  winget install yt-dlp.yt-dlp\n\n" +
                "说明：直接的 .mp4 / .webm 链接无需 yt-dlp，可直接下载。",
                null);
        }

        return await DownloadViaYtDlpAsync(uri, optionalCookiesFile, progress, ct);
    }

    private async Task<(bool Ok, string Message, string? SavedPath)> DownloadDirectFileAsync(
        Uri uri,
        IProgress<string> progress,
        CancellationToken ct)
    {
        var rawName = Path.GetFileName(uri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(rawName) || !rawName.Contains('.'))
            rawName = $"video_{DateTime.Now:yyyyMMdd_HHmmss}.mp4";
        var target = MakeUniquePath(Path.Combine(LibraryDir, SanitizeFileName(rawName)));

        try
        {
            progress.Report("0%");
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var total = resp.Content.Headers.ContentLength ?? -1;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var buffer = new byte[81920];
            long received = 0;
            var lastTick = Environment.TickCount64;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                var now = Environment.TickCount64;
                if (now - lastTick >= 150)
                {
                    lastTick = now;
                    progress.Report(total > 0
                        ? $"{(int)Math.Clamp(received * 100 / total, 0, 100)}%"
                        : $"{received / 1_048_576.0:F1}MB");
                }
            }

            return (true, $"已下载: {Path.GetFileName(target)}", target);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(target)) File.Delete(target); } catch { }
            return (false, $"下载失败: {ex.Message}", null);
        }
    }

    private async Task<(bool Ok, string Message, string? SavedPath)> DownloadViaYtDlpAsync(
        Uri uri,
        string? optionalCookiesFile,
        IProgress<string> progress,
        CancellationToken ct)
    {
        var before = new HashSet<string>(Directory.EnumerateFiles(LibraryDir), StringComparer.OrdinalIgnoreCase);

        var psi = new ProcessStartInfo
        {
            FileName = YtDlpPath!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Strict ArgumentList — completely immune to shell command injection
        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--newline");
        psi.ArgumentList.Add("--restrict-filenames");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("best[ext=mp4]/bestvideo[ext=mp4]+bestaudio[ext=m4a]/best");
        psi.ArgumentList.Add("--merge-output-format");
        psi.ArgumentList.Add("mp4");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(Path.Combine(LibraryDir, "%(title).50s_%(id)s.%(ext)s"));

        if (!string.IsNullOrWhiteSpace(optionalCookiesFile) && File.Exists(optionalCookiesFile))
        {
            psi.ArgumentList.Add("--cookies");
            psi.ArgumentList.Add(optionalCookiesFile);
        }

        // End of options delimiter prevents a crafted URL starting with '-' from acting as a CLI flag
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(uri.AbsoluteUri);

        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "无法启动 yt-dlp 进程。", null);

            var stderr = new StringBuilder();
            var pctRegex = new Regex(@"(\d{1,3}(?:\.\d+)?)%");

            var outTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync(ct)) != null)
                {
                    var m = pctRegex.Match(line);
                    if (m.Success) progress.Report($"{m.Groups[1].Value}%");
                }
            }, ct);

            var errTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync(ct)) != null)
                {
                    if (stderr.Length < 4000) stderr.AppendLine(line);
                }
            }, ct);

            await proc.WaitForExitAsync(ct);
            await Task.WhenAll(outTask, errTask);

            if (proc.ExitCode != 0)
            {
                var errMsg = stderr.ToString().Trim();
                if (errMsg.Length > 400) errMsg = errMsg[..400] + "...";
                return (false,
                    $"yt-dlp 下载未成功（退出码 {proc.ExitCode}）。\n" +
                    $"如果平台要求登录态，可在设置中手动指定你导出的 cookies.txt（软件不会自动读取浏览器密码或 Cookie 库）。\n\n{errMsg}",
                    null);
            }

            var newFile = Directory.EnumerateFiles(LibraryDir)
                .Where(f => !before.Contains(f) && SupportedExtensions.Contains(Path.GetExtension(f)))
                .OrderByDescending(File.GetLastWriteTime)
                .FirstOrDefault();

            return newFile != null
                ? (true, $"已下载: {Path.GetFileName(newFile)}", newFile)
                : (true, "下载完成，已刷新视频列表。", null);
        }
        catch (Exception ex)
        {
            return (false, $"调用 yt-dlp 出错: {ex.Message}", null);
        }
    }

    public async Task PopulateMetadataAsync(VideoItem item, CancellationToken ct)
    {
        if (!File.Exists(item.FilePath)) return;

        // 1. Duration via ffprobe (fast, optional)
        if (!string.IsNullOrEmpty(FfprobePath) && string.IsNullOrEmpty(item.DurationText))
        {
            var dur = await GetDurationAsync(item.FilePath, ct);
            if (!string.IsNullOrEmpty(dur))
                item.DurationText = dur;
        }

        // 2. Thumbnail via ffmpeg (cached locally by path+mtime hash)
        if (!string.IsNullOrEmpty(FfmpegPath) && item.Thumbnail == null)
        {
            var thumbPath = GetThumbCachePath(item.FilePath);
            if (!File.Exists(thumbPath))
                await GenerateThumbnailAsync(item.FilePath, thumbPath, ct);

            if (File.Exists(thumbPath))
            {
                var bmp = LoadBitmapNoLock(thumbPath);
                if (bmp != null) item.Thumbnail = bmp;
            }
        }
    }

    private string GetThumbCachePath(string filePath)
    {
        var fi = new FileInfo(filePath);
        var key = $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(CacheDir, $"{hash}.jpg");
    }

    private async Task<string> GetDurationAsync(string filePath, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = FfprobePath!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-show_entries");
            psi.ArgumentList.Add("format=duration");
            psi.ArgumentList.Add("-of");
            psi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            psi.ArgumentList.Add(filePath);

            using var proc = Process.Start(psi);
            if (proc == null) return "";
            var output = (await proc.StandardOutput.ReadToEndAsync(ct)).Trim();
            await proc.WaitForExitAsync(ct);

            if (double.TryParse(output, System.Globalization.CultureInfo.InvariantCulture, out var secs) && secs > 0)
            {
                var ts = TimeSpan.FromSeconds(secs);
                return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");
            }
        }
        catch { }
        return "";
    }

    private async Task GenerateThumbnailAsync(string videoPath, string thumbPath, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = FfmpegPath!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add("00:00:01");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(videoPath);
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add("scale=480:-2");
            psi.ArgumentList.Add("-q:v");
            psi.ArgumentList.Add("5");
            psi.ArgumentList.Add(thumbPath);

            using var proc = Process.Start(psi);
            if (proc == null) return;
            await proc.WaitForExitAsync(ct);
        }
        catch { }
    }

    private static BitmapImage? LoadBitmapNoLock(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.DecodePixelWidth = 400;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string? FindExecutable(string name)
    {
        var candidates = new[] { name + ".exe", name };
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var exe in candidates)
            {
                try
                {
                    var full = Path.Combine(dir.Trim(), exe);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
        }
        return null;
    }

    private static string CleanDisplayTitle(string name) =>
        Regex.Replace(name.Replace('_', ' '), @"\s+", " ").Trim();

    private static string SanitizeFileName(string name)
    {
        var safe = Path.GetFileName(name);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(safe.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "video.mp4" : cleaned;
    }

    private static string MakeUniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; i < 9999; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}_{DateTime.Now:HHmmssfff}{ext}");
    }

    public void Dispose() => _http.Dispose();
}
