using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace DouyinLite;

internal sealed class CapturedVideo
{
    public required string Key { get; init; }
    public required string Url { get; init; }
    public long ContentLength { get; set; }
    public string PageUrl { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime CapturedAt { get; set; } = DateTime.Now;

    public string SizeLabel => ContentLength switch
    {
        >= 1_048_576 => $"{ContentLength / 1_048_576.0:F1} MB",
        >= 1_024 => $"{ContentLength / 1_024.0:F0} KB",
        _ => "未知大小"
    };

    public string MenuLabel
    {
        get
        {
            var t = string.IsNullOrWhiteSpace(Title) ? "抖音视频" : Title;
            if (t.Length > 26) t = t[..26] + "...";
            return $"[{CapturedAt:HH:mm:ss}] {t} ({SizeLabel})";
        }
    }
}

public partial class MainWindow : Window
{
    private const string GridUrl = "https://www.douyin.com/jingxuan?from_nav=1";
    private const string SwipeUrl = "https://www.douyin.com/?recommend=1&from_nav=1";
    private const string OriginUrl = "https://www.douyin.com/";

    private static readonly string[] BlockedHosts =
    [
        "mon.zijieapi.com",
        "mcs.zijieapi.com",
        "log.snssdk.com",
        "log-lq.snssdk.com",
        "toblog.ctobsnssdk.com",
        "i-lq.snssdk.com",
        "analytics.snssdk.com",
        "ad.toutiao.com",
        "click.oceanengine.com"
    ];

    private enum EcoState { Active, SoftBackground, DeepSleep }

    private readonly AppSettings _settings;
    private readonly string _profileDir;
    private readonly string _downloadDir;
    private readonly HttpClient _http;
    private readonly List<CapturedVideo> _captured = [];
    private readonly object _captureLock = new();

    private readonly DispatcherTimer _ramTimer;
    private readonly DispatcherTimer _softEcoTimer;
    private readonly DispatcherTimer _deepSleepTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _avatarTimer;
    private readonly DispatcherTimer _updateTimer;

    private CancellationTokenSource? _downloadCts;
    private HwndSource? _hwndSource;
    private string? _lastSavedFilePath;
    private EcoState _ecoState = EcoState.Active;
    private int _ecoGeneration;
    private bool _wantSwipeMode = true;
    private string _activeTab = "swipe";
    private bool _isDownloading;
    private bool _isSuspended;
    private bool _wasPlayingBeforeSleep;
    private bool _isResizing;
    private bool _isBackdropDisabled;
    private bool _isAvatarRefreshing;
    private bool _isTogglingMessage;
    private string _currentTitle = "";
    private string _lastAvatarUrl = "";

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        _wantSwipeMode = _settings.LastSwipeMode;
        ApplyWindowSettings();

        _profileDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DouyinLite", "Profile");
        _downloadDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "DouyinLite");
        Directory.CreateDirectory(_profileDir);
        Directory.CreateDirectory(_downloadDir);

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };

        _ramTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _ramTimer.Tick += (_, _) =>
        {
            if (_ecoState != EcoState.DeepSleep)
                UpdateEcoBadge();
        };

        // Stage 1: Enter soft EcoQoS background 2s after losing focus (keeps DOM warm for 0ms resume!)
        _softEcoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _softEcoTimer.Tick += async (_, _) =>
        {
            _softEcoTimer.Stop();
            if (!IsActive && !_isDownloading)
                await EnterSoftBackgroundAsync();
        };

        // Stage 2: Enter deep sleep (TrySuspend + working-set trim) after 45s unfocused (when AutoPauseOnBlur is on)
        _deepSleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _deepSleepTimer.Tick += async (_, _) =>
        {
            _deepSleepTimer.Stop();
            if (!IsActive && !_isDownloading && _settings.AutoPauseOnBlur)
                await EnterDeepSleepAsync();
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (!_isDownloading)
            {
                _lastSavedFilePath = null;
                TxtDownloadLabel.Text = "下载";
                BtnDownload.ToolTip = "下载当前播放视频 (Ctrl+D)";
            }
        };

        _avatarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _avatarTimer.Tick += async (_, _) =>
        {
            if (_ecoState == EcoState.Active)
                await RefreshUserAvatarAsync();
        };

        // Silent background auto-update check: first run 15s after launch, then every 6 hours while active
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(6);
            if (_settings.AutoUpdateEnabled && _ecoState == EcoState.Active)
                await AutoUpdater.CheckAndStageAsync(_http);
        };
    }

    private void ApplyWindowSettings()
    {
        if (_settings.Width >= MinWidth && _settings.Width <= SystemParameters.VirtualScreenWidth + 50)
            Width = _settings.Width;
        if (_settings.Height >= MinHeight && _settings.Height <= SystemParameters.VirtualScreenHeight + 50)
            Height = _settings.Height;

        if (_settings.Left.HasValue && _settings.Top.HasValue)
        {
            var left = _settings.Left.Value;
            var top = _settings.Top.Value;
            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vRight = vLeft + SystemParameters.VirtualScreenWidth;
            var vBottom = vTop + SystemParameters.VirtualScreenHeight;
            if (left >= vLeft - 100 && left < vRight - 100 && top >= vTop - 20 && top < vBottom - 80)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }

        if (_settings.IsMaximized)
            WindowState = WindowState.Maximized;

        SetActiveTab(_wantSwipeMode ? "swipe" : "grid");
    }

    private void SaveWindowSettings()
    {
        _settings.IsMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            _settings.Width = Width;
            _settings.Height = Height;
            _settings.Left = Left;
            _settings.Top = Top;
        }
        else if (RestoreBounds.Width >= MinWidth && RestoreBounds.Height >= MinHeight)
        {
            _settings.Width = RestoreBounds.Width;
            _settings.Height = RestoreBounds.Height;
            _settings.Left = RestoreBounds.Left;
            _settings.Top = RestoreBounds.Top;
        }
        _settings.LastSwipeMode = _wantSwipeMode;
        _settings.Save();
    }

    public async void BringToFrontAndWake()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = _settings.IsMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        if (_ecoState != EcoState.Active)
            await WakeToActiveAsync();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        EnableDarkTitleBar();
        UpdateMaximizedPadding();
        AutoUpdater.CleanupStaleStage();
        if (_settings.AutoUpdateEnabled)
            _updateTimer.Start();
        await InitWebViewAsync();
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowSettings();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _ramTimer.Stop();
        _softEcoTimer.Stop();
        _deepSleepTimer.Stop();
        _toastTimer.Stop();
        _avatarTimer.Stop();
        _updateTimer.Stop();
        _http.Dispose();
        if (_settings.AutoUpdateEnabled)
            AutoUpdater.ApplyStagedOnExit();
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            // Keep native Windows 11 rounded corners (DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2)
            int round = 2;
            _ = DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

            SetBackdropEnabled(hwnd, true);

            // Hook WM_SIZING / WM_MOVE / WM_EXITSIZEMOVE so only actual resize pauses Acrylic blur & JS DOM clean
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        }
        catch { }
    }

    private static void SetBackdropEnabled(IntPtr hwnd, bool enabled)
    {
        try
        {
            if (enabled)
            {
                int acrylic = 3; // DWMSBT_TRANSIENTWINDOW (Acrylic)
                int hr = DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int));
                if (hr != 0)
                {
                    int mica = 2;
                    _ = DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int));
                }
            }
            else
            {
                int none = 1; // DWMSBT_NONE during live drag-resize so DWM doesn't re-blur every 1px
                _ = DwmSetWindowAttribute(hwnd, 38, ref none, sizeof(int));
            }
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOVE = 0x0003;
        const int WM_SIZING = 0x0214;
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;

        if (msg == WM_ENTERSIZEMOVE || msg == WM_MOVE)
        {
            if (SearchHistoryPopup.IsOpen)
                SearchHistoryPopup.IsOpen = false;
        }
        else if (msg == WM_SIZING)
        {
            if (!_isResizing)
            {
                _isResizing = true;
                _isBackdropDisabled = true;
                SetBackdropEnabled(hwnd, false);
                _ = Web.CoreWebView2?.ExecuteScriptAsync("window.__dyLiteResizing = true;");
            }
        }
        else if (msg == WM_EXITSIZEMOVE)
        {
            if (_isBackdropDisabled)
            {
                _isBackdropDisabled = false;
                SetBackdropEnabled(hwnd, true);
            }
            if (_isResizing)
            {
                _isResizing = false;
                _ = Web.CoreWebView2?.ExecuteScriptAsync("window.__dyLiteResizing = false; window.__dyLiteClean && window.__dyLiteClean();");
            }
        }
        return IntPtr.Zero;
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateMaximizedPadding()
    {
        // Prevent borderless WindowChrome from clipping ~7px outside the monitor when maximized
        var isMax = WindowState == WindowState.Maximized;
        RootFrame.Margin = isMax ? new Thickness(7) : new Thickness(0);
        if (WebHostBorder != null)
            WebHostBorder.Padding = isMax ? new Thickness(0) : new Thickness(4, 0, 4, 4);
        if (MaxGlyph != null)
        {
            MaxGlyph.Data = isMax
                ? Geometry.Parse("M2,0 L9,0 L9,7 M0,2 L7,2 L7,9 L0,9 Z")
                : Geometry.Parse("M0,0 L9,0 L9,9 L0,9 Z");
        }
    }

    // =========================================================================
    // Smart Two-Stage Eco Lifecycle: Extreme low background + instant wake!
    // =========================================================================

    private async void Window_Activated(object sender, EventArgs e)
    {
        _softEcoTimer.Stop();
        _deepSleepTimer.Stop();
        if (_ecoState != EcoState.Active)
            await WakeToActiveAsync();
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        SearchHistoryPopup.IsOpen = false;
        if (_isDownloading || Web.CoreWebView2 == null) return;
        _softEcoTimer.Stop();
        _softEcoTimer.Start();
        if (_settings.AutoPauseOnBlur)
        {
            _deepSleepTimer.Stop();
            _deepSleepTimer.Start();
        }
    }

    private async void Window_StateChanged(object sender, EventArgs e)
    {
        UpdateMaximizedPadding();
        if (Web.CoreWebView2 == null) return;
        if (WindowState == WindowState.Minimized)
        {
            _softEcoTimer.Stop();
            _deepSleepTimer.Stop();
            if (!_isDownloading)
                await EnterDeepSleepAsync();
        }
        else if (IsActive && _ecoState != EcoState.Active)
        {
            await WakeToActiveAsync();
        }
    }

    private async Task EnterSoftBackgroundAsync()
    {
        var core = Web.CoreWebView2;
        if (core == null || _ecoState != EcoState.Active || IsActive) return;
        var gen = ++_ecoGeneration;
        _ecoState = EcoState.SoftBackground;

        if (_settings.AutoPauseOnBlur)
        {
            try
            {
                var res = await core.ExecuteScriptAsync("""
                    (() => {
                      const active = Array.from(document.querySelectorAll('video')).find(v => !v.paused && v.readyState >= 2);
                      if (active) {
                        active.dataset.dyResume = '1';
                        active.pause();
                        return 'paused';
                      }
                      return 'idle';
                    })();
                    """);
                if (gen != _ecoGeneration || IsActive) return;
                _wasPlayingBeforeSleep = res.Contains("paused");
            }
            catch { }
        }
        else
        {
            _wasPlayingBeforeSleep = false;
        }

        if (gen != _ecoGeneration || IsActive) return;
        core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        EcoController.SetEfficiencyMode(true, core);
        UpdateEcoBadge();
    }

    private async Task EnterDeepSleepAsync()
    {
        var core = Web.CoreWebView2;
        if (core == null || _ecoState == EcoState.DeepSleep) return;

        // If user clicked the eco pill manually while active, allow sleep even while IsActive;
        // otherwise never sleep if the window just regained focus!
        var manualSleep = IsActive && WindowState != WindowState.Minimized;

        if (_ecoState == EcoState.Active)
        {
            _ecoState = EcoState.SoftBackground;
            if (_settings.AutoPauseOnBlur || manualSleep)
            {
                try
                {
                    var res = await core.ExecuteScriptAsync("""
                        (() => {
                          const active = Array.from(document.querySelectorAll('video')).find(v => !v.paused && v.readyState >= 2);
                          if (active) { active.dataset.dyResume = '1'; active.pause(); return 'paused'; }
                          return 'idle';
                        })();
                        """);
                    _wasPlayingBeforeSleep = res.Contains("paused");
                }
                catch { }
            }
        }

        if (!manualSleep && IsActive && WindowState != WindowState.Minimized)
        {
            _ecoState = EcoState.Active;
            UpdateEcoBadge();
            return;
        }

        var gen = ++_ecoGeneration;
        _ecoState = EcoState.DeepSleep;

        // WebView2 requires Hidden before TrySuspendAsync() will freeze the renderer; show SleepOverlay so user never sees a blank black window
        SleepOverlay.Visibility = Visibility.Visible;
        Web.Visibility = Visibility.Hidden;
        try { await core.ExecuteScriptAsync("document.querySelectorAll('video').forEach(v => v.pause());"); } catch { }

        await Task.Delay(80);
        // Abort immediately if the user switched back while we were preparing to sleep!
        if (gen != _ecoGeneration || (!manualSleep && IsActive && WindowState != WindowState.Minimized))
        {
            SleepOverlay.Visibility = Visibility.Collapsed;
            Web.Visibility = Visibility.Visible;
            if (gen == _ecoGeneration) _ecoState = EcoState.Active;
            UpdateEcoBadge();
            return;
        }

        try
        {
            _isSuspended = await core.TrySuspendAsync();
            if (!_isSuspended && gen == _ecoGeneration && (manualSleep || !IsActive || WindowState == WindowState.Minimized))
            {
                await Task.Delay(120);
                if (gen != _ecoGeneration || (!manualSleep && IsActive && WindowState != WindowState.Minimized))
                {
                    SleepOverlay.Visibility = Visibility.Collapsed;
                    Web.Visibility = Visibility.Visible;
                    if (gen == _ecoGeneration) _ecoState = EcoState.Active;
                    UpdateEcoBadge();
                    return;
                }
                _isSuspended = await core.TrySuspendAsync();
            }
        }
        catch { }

        if (gen != _ecoGeneration || (!manualSleep && IsActive && WindowState != WindowState.Minimized))
        {
            if (_isSuspended) { try { core.Resume(); } catch { } _isSuspended = false; }
            SleepOverlay.Visibility = Visibility.Collapsed;
            Web.Visibility = Visibility.Visible;
            if (gen == _ecoGeneration) _ecoState = EcoState.Active;
            UpdateEcoBadge();
            return;
        }

        EcoController.SetEfficiencyMode(true, core);
        EcoController.TrimWorkingSetTree(core);
        UpdateEcoBadge();
    }

    private async Task WakeToActiveAsync()
    {
        var core = Web.CoreWebView2;
        if (core == null) return;

        // Cancel any in-flight EnterSoftBackgroundAsync / EnterDeepSleepAsync immediately!
        ++_ecoGeneration;
        _ecoState = EcoState.Active;

        // 1. Lift Windows EcoQoS FIRST for 100% full CPU priority
        EcoController.SetEfficiencyMode(false, core);

        // 2. Always resume Chromium renderer and guarantee WebView2 is visible (prevents black screen!)
        try { core.Resume(); } catch { }
        _isSuspended = false;
        SleepOverlay.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;

        // 3. Switch Chromium back to Normal cache budget
        core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;

        // 4. Resume video frame seamlessly
        if (_wasPlayingBeforeSleep)
        {
            _wasPlayingBeforeSleep = false;
            try
            {
                await core.ExecuteScriptAsync("(() => { const v = document.querySelector('video[data-dy-resume=\"1\"]'); if (v) { delete v.dataset.dyResume; v.play().catch(() => {}); } })();");
            }
            catch { }
        }

        UpdateEcoBadge();
    }

    private async void EcoPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (Web.CoreWebView2 == null || _isDownloading) return;
        if (_ecoState == EcoState.DeepSleep)
            await WakeToActiveAsync();
        else
            await EnterDeepSleepAsync();
    }

    private async void SleepOverlay_Click(object sender, MouseButtonEventArgs e)
    {
        if (Web.CoreWebView2 != null)
            await WakeToActiveAsync();
    }

    private void UpdateEcoBadge()
    {
        var (mb, _) = EcoController.GetTotalWorkingSet(Web.CoreWebView2);
        switch (_ecoState)
        {
            case EcoState.Active:
                TxtEcoBadge.Text = $"{mb:F0}MB";
                TxtEcoBadge.Foreground = new SolidColorBrush(Color.FromArgb(145, 230, 236, 248));
                EcoDot.Fill = new SolidColorBrush(Color.FromArgb(165, 124, 224, 160));
                break;
            case EcoState.SoftBackground:
                TxtEcoBadge.Text = $"节能 {mb:F0}MB";
                TxtEcoBadge.Foreground = new SolidColorBrush(Color.FromRgb(245, 200, 100));
                EcoDot.Fill = new SolidColorBrush(Color.FromRgb(245, 200, 100));
                break;
            case EcoState.DeepSleep:
                TxtEcoBadge.Text = _isSuspended ? $"冻结 {mb:F0}MB" : $"休眠 {mb:F0}MB";
                TxtEcoBadge.Foreground = new SolidColorBrush(Color.FromRgb(135, 190, 255));
                EcoDot.Fill = new SolidColorBrush(Color.FromRgb(135, 190, 255));
                break;
        }
    }

    // =========================================================================
    // WebView2 initialization & null-safe MutationObserver cleaner
    // =========================================================================

    private async Task InitWebViewAsync()
    {
        try
        {
            var args = string.Join(" ",
                "--autoplay-policy=no-user-gesture-required",
                "--renderer-process-limit=1",
                "--disk-cache-size=67108864",
                "--media-cache-size=33554432",
                "--disable-crash-reporter",
                "--disable-extensions",
                "--disable-sync",
                "--disable-component-update",
                "--disable-background-networking",
                "--disable-default-apps",
                "--disable-breakpad",
                "--disable-features=Translate,msSmartScreenProtection,MediaRouter,CalculateNativeWinOcclusion,AudioServiceOutOfProcess,OptimizationHints,AutofillServerCommunication,HeavyAdIntervention",
                "--js-flags=--max-old-space-size=256"
            );

            var options = new CoreWebView2EnvironmentOptions(args);
            var env = await CoreWebView2Environment.CreateAsync(null, _profileDir, options);
            await Web.EnsureCoreWebView2Async(env);

            var core = Web.CoreWebView2;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            core.Settings.IsGeneralAutofillEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = true;

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                try
                {
                    if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u))
                    {
                        var host = u.Host;
                        var path = u.AbsolutePath;

                        foreach (var blocked in BlockedHosts)
                        {
                            if (host.Equals(blocked, StringComparison.OrdinalIgnoreCase) ||
                                host.EndsWith("." + blocked, StringComparison.OrdinalIgnoreCase))
                            {
                                e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No Content", "");
                                return;
                            }
                        }

                        // Block live-room follow popup feeds & live video streams so floating live popups never appear
                        // (Keep live.douyin.com/ucenter/security/storage-bridge untouched for session cookies.)
                        if (path.StartsWith("/webcast/web/feed/", StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith("/webcast/room/", StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith("/webcast/im/", StringComparison.OrdinalIgnoreCase))
                        {
                            var empty = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"data\":[],\"extra\":{\"now\":0},\"status_code\":0}"));
                            e.Response = core.Environment.CreateWebResourceResponse(empty, 200, "OK", "Content-Type: application/json; charset=utf-8");
                            return;
                        }

                        if (host.EndsWith(".douyinliving.com", StringComparison.OrdinalIgnoreCase) ||
                            (host.StartsWith("pull-", StringComparison.OrdinalIgnoreCase) && host.Contains("douyincdn.com", StringComparison.OrdinalIgnoreCase)))
                        {
                            e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No Content", "");
                            return;
                        }
                    }
                }
                catch { }
            };

            const string appScript = """
                (() => {
                  const CAT_KW = ['公开课', '游戏', '影视', '音乐', '二次元', '知识', '体育', '美食', '汽车', '小剧场', '生活vlog', '旅行', '三农', '动物'];
                  const CSS_ID = '__dy_lite_css__';

                  window.__dyLiteGo = (mode) => {
                    try {
                      if (mode === 'grid') {
                        window.__dyLiteWantSwipe = false;
                        const closeBtn = document.querySelector('[data-e2e="feed-close-icon"], .xgplayer-close, div[class*="closeIcon"], button[aria-label="关闭"]');
                        if (closeBtn && location.search.includes('modal_id=')) { closeBtn.click(); return 'closed_modal'; }
                        if (location.pathname.includes('/jingxuan') && !location.search.includes('modal_id=')) return 'already_grid';
                        const jx = document.querySelector('#douyin-navigation a[href*="/jingxuan"], a[href*="/jingxuan"]');
                        if (jx) { jx.click(); return 'spa_grid'; }
                        return 'fallback';
                      }
                      if (mode === 'swipe') {
                        window.__dyLiteWantSwipe = true;
                        const hasVerticalPlayer = () => {
                          if (location.search.includes('modal_id=') || location.pathname.includes('/video/')) return true;
                          const vids = document.querySelectorAll('video');
                          for (const v of vids) {
                            const r = v.getBoundingClientRect();
                            if (r.height > window.innerHeight * 0.5 && r.width > window.innerWidth * 0.25) return true;
                          }
                          return false;
                        };
                        if (hasVerticalPlayer()) return 'already_swipe';

                        // 1. Always click the exact "推荐" sidebar anchor (?recommend=1&from_nav=1)
                        const navLinks = Array.from(document.querySelectorAll('a[href*="recommend=1"], a[href*="from_nav=1"]'));
                        const rec = navLinks.find(a => (a.textContent || '').trim() === '推荐');
                        if (rec) {
                          if (!location.search.includes('from_nav=1') || location.pathname.includes('/jingxuan')) {
                            rec.click();
                            return 'spa_recommend';
                          }
                        }

                        // 2. Fallback: click first real visible video card in the grid to enter full-screen swipe player
                        const cards = Array.from(document.querySelectorAll('a[href*="/video/"], [data-e2e="scroll-list"] li, li[class*="card"]'));
                        const first = cards.find(el => {
                          if (el.dataset.dyCut === '1') return false;
                          const r = el.getBoundingClientRect();
                          return r.width > 120 && r.height > 80 && r.top >= -50;
                        });
                        if (first) { first.click(); return 'opened_card'; }

                        // 3. Structural fallback for hashed CSS-module grid cards (contains img + duration MM:SS)
                        const imgs = Array.from(document.querySelectorAll('img'));
                        for (const img of imgs) {
                          const r = img.getBoundingClientRect();
                          if (r.width > 180 && r.height > 100 && r.top > 0 && r.top < window.innerHeight) {
                            const card = img.closest('a, li, div');
                            if (card && card.dataset.dyCut !== '1') {
                              card.click();
                              return 'opened_img_card';
                            }
                          }
                        }
                        return 'pending';
                      }
                    } catch (e) {}
                    return 'fallback';
                  };

                  window.__dyLiteRefreshFeed = (mode) => {
                    try {
                      if (mode === 'swipe') {
                        window.__dyLiteWantSwipe = true;
                        // Fast SPA refresh: click hidden 推荐 tab (avoids slow full browser reload!)
                        const navLinks = Array.from(document.querySelectorAll('a[href*="recommend=1"], a[href*="from_nav=1"]'));
                        const rec = navLinks.find(a => (a.textContent || '').trim() === '推荐');
                        if (rec) {
                          // If already in modal player, close & re-enter or click recommend directly
                          const closeBtn = document.querySelector('[data-e2e="feed-close-icon"], .xgplayer-close, div[class*="closeIcon"]');
                          if (closeBtn && location.search.includes('modal_id=')) { closeBtn.click(); }
                          rec.click();
                          return 'spa_refresh';
                        }
                      } else {
                        const jx = document.querySelector('#douyin-navigation a[href*="/jingxuan"], a[href*="/jingxuan"]');
                        if (jx) { jx.click(); return 'spa_refresh'; }
                      }
                    } catch (e) {}
                    return 'fallback';
                  };

                  window.__dyLiteSearch = (kw) => {
                    try {
                      const input = document.querySelector('input[data-e2e="searchbar-input"], #douyin-header input[type="text"], #douyin-header input');
                      const btn = document.querySelector('button[data-e2e="searchbar-button"], #douyin-header button[type="button"]');
                      if (input && btn) {
                        const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
                        setter.call(input, kw);
                        input.dispatchEvent(new Event('input', { bubbles: true }));
                        input.dispatchEvent(new Event('change', { bubbles: true }));
                        btn.click();
                        return 'ok';
                      }
                    } catch (e) {}
                    return 'miss';
                  };

                  const injectCSS = () => {
                    try {
                      if (document.getElementById(CSS_ID)) return true;
                      const root = document.head || document.documentElement;
                      if (!root) return false;
                      const s = document.createElement('style');
                      s.id = CSS_ID;
                      s.textContent = `
                        :root { --header-height: 0px !important; --navigation-width: 0px !important; }
                        html, body, #root, #douyin-right-container, main {
                          background: #000 !important;
                          margin: 0 !important;
                          padding: 0 !important;
                          overflow-x: hidden !important;
                        }
                        #douyin-navigation, [data-e2e="douyin-navigation"], #douyin-sidebar,
                        .dy-lite-offscreen {
                          position: fixed !important;
                          top: -9999px !important;
                          left: -9999px !important;
                          width: 0 !important;
                          height: 0 !important;
                          min-width: 0 !important;
                          max-height: 0 !important;
                          overflow: hidden !important;
                          opacity: 0 !important;
                          visibility: hidden !important;
                          clip-path: inset(100%) !important;
                          pointer-events: none !important;
                        }
                        /* Keep #douyin-header in-viewport (invisible behind content) so Douyin's <pace-island> ALWAYS hydrates React handlers for 私信/登录/头像! */
                        #douyin-header, [data-e2e="douyin-header"], header#douyin-header {
                          position: fixed !important;
                          top: 0 !important;
                          left: 0 !important;
                          right: 0 !important;
                          width: 100vw !important;
                          height: 56px !important;
                          opacity: 0 !important;
                          pointer-events: none !important;
                          z-index: -1 !important;
                        }
                        #douyin-header * {
                          pointer-events: none !important;
                        }
                        /* Hide right-side up/down video switch arrows (^ v) AND remove the 60px right-side black gutter reserved for them! */
                        .xgplayer-playswitch, .recommend-out-switch-btn,
                        [data-e2e="video-switch-prev-arrow"], [data-e2e="video-switch-next-arrow"] {
                          display: none !important;
                        }
                        #slidelist [data-e2e="slideList"], #douyin-right-container [data-e2e="slideList"],
                        [data-e2e="slideList"], .dy-quick-player-content {
                          padding-right: 0px !important;
                          padding-left: 0px !important;
                        }
                        #douyin-right-container, #root > div > div > main, main {
                          margin: 0 !important;
                          padding: 0 !important;
                          width: 100vw !important;
                          max-width: 100vw !important;
                          height: 100vh !important;
                          box-sizing: border-box !important;
                        }
                        /* Remove only rounded corners & background gap around vertical swipe player (never collapse padding/height!) */
                        #slidelist, [data-e2e="feed-active-video"], .slider-video,
                        div[class*="playerContainer"], div[class*="video-player-container"],
                        div[class*="short-video-player"], div[class*="page-recommend-container"],
                        div[class*="slide-list"], .xgplayer, .xgplayer-video,
                        [data-e2e="feed-video"] {
                          border-radius: 0 !important;
                          border: none !important;
                        }
                        #douyin-right-container {
                          background: #000 !important;
                        }
                        /* Ensure captions & controls never clip at bottom edge */
                        [data-e2e="video-info-wrap"], .video-info-detail {
                          padding-bottom: 14px !important;
                        }
                        /* Keep author avatar box solidly sized so the red "+" follow badge never collapses onto the heart icon */
                        [data-e2e="video-avatar"] {
                          display: inline-block !important;
                          min-width: 42px !important;
                          min-height: 42px !important;
                        }
                        [data-e2e="video-avatar"] .semi-avatar {
                          background-color: rgba(255, 255, 255, 0.14) !important;
                        }
                        /* Hide danmaku overlay AND real bottom danmaku input bar ("弹 弹 发一条友好的弹幕吧 发送") */
                        footer, [data-e2e="bottom-bar"], [data-e2e="download-app"],
                        [data-e2e="danmaku"], [data-e2e="danmaku-container"],
                        .danmakuContainer, .danmakuInputContainer, .danmaku-container, .xgplayer-danmu, xg-danmu,
                        [class*="danmakuSwitch"], [class*="danmaku-switch"],
                        [data-e2e*="ai-entry"], [data-e2e*="ai_douyin"], [data-e2e*="aiDouyin"],
                        .danmaku-container, .xgplayer-danmu,
                        [class*="DownloadGuide"], [class*="download-guide"], [class*="client-guide"],
                        [class*="floating-panel"], [class*="floating-ball"], [class*="bottom-tip"],
                        [class*="semi-notification"], [class*="related-search-card"], [class*="side-tool"],
                        [class*="listen-douyin"], [class*="ai-search"], [class*="ai-douyin"], [class*="aiDouyin"],
                        [class*="ai-entry"], [class*="aiEntry"], [class*="ai-float"], [class*="aiFloat"],
                        [aria-label*="AI抖音"], [title*="AI抖音"],
                        /* Hide floating mini live-room popups / PiP windows (never hide .live-detail-portal-anchor-wrapper or [data-e2e="live-avatar"]!) */
                        [class*="mini-live"], [class*="miniLive"], [class*="liveMini"], [class*="live-player-mini"],
                        [class*="live-float"], [class*="liveFloat"], [class*="live-pip"], [class*="livePip"],
                        [class*="webcast-float"], [class*="webcastFloat"], [class*="webcast-pop"], [class*="webcastPop"],
                        [data-e2e*="live-float"], [data-e2e*="live-mini"], [data-e2e*="live-pip"],
                        iframe[src*="live.douyin.com/"]:not([src*="storage-bridge"]),
                        a[href*="live.douyin.com"], a[href*="oceanengine.com"],
                        a[href*="ad.toutiao.com"], a[href*="game.douyin.com"], a[href*="ai.douyin.com"] {
                          display: none !important;
                        }
                        *, *::before, *::after {
                          backdrop-filter: none !important;
                          -webkit-backdrop-filter: none !important;
                        }
                        /* Removed body opacity blackout so SPA navigation can never leave a permanent black screen */
                        video { will-change: auto !important; }
                      `;
                      root.appendChild(s);
                      return true;
                    } catch (e) { return false; }
                  };

                  const hideJunkOnce = () => {
                    try {
                      if (!document.body || window.__dyLiteResizing) return;
                      injectCSS();

                      // 1. Auto-close right-hand drawer (评论 | AI | TA的作品 | 相关推荐) on narrow viewports so video never gets squished
                      if (window.innerWidth < 1050) {
                        const drawerTabs = document.querySelectorAll('div, span');
                        for (const el of drawerTabs) {
                          if (el.offsetWidth > 0 && el.offsetWidth < 460 && el.textContent && el.textContent.includes('TA的作品') && el.textContent.includes('相关推荐')) {
                            const closeBtn = el.closest('div[id], aside, section')?.querySelector('button[aria-label="关闭"], [class*="close"], svg');
                            if (closeBtn && closeBtn.parentElement && closeBtn.parentElement.tagName === 'BUTTON') {
                              closeBtn.parentElement.click();
                              break;
                            }
                          }
                        }
                      }

                      // 2. Sidebar & Header text fallbacks
                      const blocks = document.querySelectorAll('nav, aside, header, div');
                      for (const el of blocks) {
                        if (el.dataset.dyCut === '1' || el.classList.contains('dy-lite-offscreen')) continue;
                        const w = el.offsetWidth, h = el.offsetHeight;
                        if (w >= 48 && w <= 220 && h > 300) {
                          const t = el.textContent || '';
                          if (t.length < 180 && t.includes('精选') && t.includes('推荐') && t.includes('朋友') && t.includes('直播')) {
                            el.classList.add('dy-lite-offscreen'); el.dataset.dyCut = '1'; continue;
                          }
                        }
                        if (h >= 36 && h <= 96 && w > 400) {
                          if (el.closest('#douyin-header, [data-e2e="douyin-header"]')) continue;
                          const t = el.textContent || '';
                          if (t.length < 180 && t.includes('充钻石') && t.includes('客户端') && t.includes('壁纸') && t.includes('投稿')) {
                            el.classList.add('dy-lite-offscreen'); el.dataset.dyCut = '1'; continue;
                          }
                        }
                        // Horizontal category strip
                        if (h > 0 && h <= 110) {
                          const t = el.textContent || '';
                          if (t.length >= 15 && t.length <= 260) {
                            let hits = 0;
                            for (let i = 0; i < CAT_KW.length; i++) {
                              if (t.indexOf(CAT_KW[i]) !== -1 && ++hits >= 4) break;
                            }
                            if (hits >= 4) {
                              let target = el;
                              for (let k = 0; k < 2; k++) {
                                const p = target.parentElement;
                                if (!p || p.id === 'douyin-right-container' || p.tagName === 'MAIN' || p.tagName === 'BODY') break;
                                if (p.offsetHeight <= 115 && (p.textContent || '').trim().length <= t.trim().length + 12) target = p;
                                else break;
                              }
                              target.style.setProperty('display', 'none', 'important');
                              target.dataset.dyCut = '1';
                            }
                          }
                        }
                      }

                      // 3. Remove small junk controls: 听抖音 / 点击推荐 / 识别画面 / AI抖音 / ad & promo cards
                      //    (Never match bare "AI" text so searching "ai" won't hide video tags/results!)
                      const items = document.querySelectorAll('button, span, a, div, p');
                      for (const el of items) {
                        if (el.childElementCount > 1 || el.dataset.dyCut === '1') continue;
                        const txt = (el.textContent || '').trim();
                        if (!txt || txt.length > 24) continue;
                        if (txt === '听抖音' || txt === '点击推荐' || txt === '识别画面' || txt === 'AI抖音' || txt === '问问AI' || txt === '抖音AI') {
                          const box = el.closest('[class*="item"], [class*="float"], [class*="entry"], [class*="btn"], button, a') || el;
                          if (box.offsetHeight < 110 && box.offsetWidth < 220) {
                            box.style.setProperty('display', 'none', 'important');
                            box.dataset.dyCut = '1';
                          }
                          // Only hide sibling floating AI icon button if it is explicitly near the right edge
                          const next = box.nextElementSibling, prev = box.previousElementSibling;
                          for (const sib of [next, prev]) {
                            if (sib && sib.offsetWidth > 0 && sib.offsetWidth <= 70 && sib.offsetHeight <= 70 && sib.querySelector('svg')) {
                              const sr = sib.getBoundingClientRect();
                              if (sr.right >= window.innerWidth - 90 && (sib.innerHTML || '').includes('ai')) {
                                sib.style.setProperty('display', 'none', 'important');
                                sib.dataset.dyCut = '1';
                              }
                            }
                          }
                        } else if (txt === '综合' && location.pathname.startsWith('/search/')) {
                          // Hide the entire search sub-header bar ("综合 视频 用户 | 多列 单列 筛选") for a pure grid
                          const r = el.getBoundingClientRect();
                          if (r.top >= 0 && r.top < 80 && r.width < 90) {
                            let hdr = el;
                            for (let k = 0; k < 6; k++) {
                              const p = hdr.parentElement;
                              if (!p || p.tagName === 'BODY' || p.tagName === 'MAIN' || p.id === 'douyin-right-container') break;
                              if (p.offsetHeight <= 120 && p.offsetWidth >= 300) hdr = p;
                              else break;
                            }
                            if (hdr !== el && hdr.offsetHeight <= 120 && hdr.offsetWidth >= 300) {
                              hdr.style.setProperty('display', 'none', 'important');
                              hdr.dataset.dyCut = '1';
                            }
                          }
                        } else if (txt === '直播' && location.pathname.startsWith('/search/')) {
                          const r = el.getBoundingClientRect();
                          if (r.top >= 0 && r.top < 70 && r.width < 80) {
                            const tab = el.closest('span, li, div, a, button') || el;
                            tab.style.setProperty('display', 'none', 'important');
                            tab.dataset.dyCut = '1';
                          }
                        } else if (txt === '全部' && location.pathname.startsWith('/search/')) {
                          // Hide the horizontal search sub-tag pill bar ("全部 壁纸 视频 图片 ...")
                          const r = el.getBoundingClientRect();
                          if (r.top > 35 && r.top < 160 && r.height > 14 && r.height <= 44 && r.width < 90) {
                            let row = el;
                            for (let k = 0; k < 4; k++) {
                              const p = row.parentElement;
                              if (!p || p.tagName === 'BODY' || p.tagName === 'MAIN' || p.id === 'douyin-right-container') break;
                              if (p.offsetHeight <= 48 && p.offsetWidth >= 200) row = p;
                              else break;
                            }
                            if (row !== el && row.offsetWidth >= 200) {
                              row.style.setProperty('display', 'none', 'important');
                              row.dataset.dyCut = '1';
                            }
                          }
                        } else if (txt === '相关搜索' && location.pathname.startsWith('/search/')) {
                          // Hide "相关搜索" card (rendered as <p> inside .search-result-card)
                          const card = el.closest('.search-result-card') || el.parentElement?.parentElement;
                          if (card && card.tagName !== 'BODY' && card.tagName !== 'MAIN' && card.offsetWidth <= 450) {
                            card.style.setProperty('display', 'none', 'important');
                            card.dataset.dyCut = '1';
                          }
                        } else if (txt.includes('为你找到以下结果') || txt.includes('问问AI智能总结内容')) {
                          let row = el;
                          for (let k = 0; k < 4; k++) {
                            const p = row.parentElement;
                            if (!p || p.tagName === 'BODY' || p.tagName === 'MAIN' || p.id === 'douyin-right-container') break;
                            if (p.offsetHeight <= 110 && (p.textContent || '').trim().length < 80) row = p;
                            else break;
                          }
                          row.style.setProperty('display', 'none', 'important');
                          row.dataset.dyCut = '1';
                        } else if (txt === '广告' || txt === '直播中' || /^点击登录领|^下载即领|^立即下载客户端|^立即体验游戏/.test(txt)) {
                          let card = el.closest('li, [data-e2e="scroll-list"] > div, [class*="card-item"], [class*="video-card"], [class*="FeedCard"]');
                          if (!card) {
                            let cur = el.parentElement;
                            while (cur && cur.tagName !== 'BODY' && cur.offsetWidth > 0 && cur.offsetWidth < 560 && cur.offsetHeight < 560) {
                              card = cur; cur = cur.parentElement;
                            }
                          }
                          if (card && card.tagName !== 'BODY' && card.tagName !== 'MAIN' && card.offsetWidth < 700 && card.offsetHeight < 700) {
                            card.style.setProperty('display', 'none', 'important');
                            card.dataset.dyCut = '1';
                          }
                        }
                      }

                      // 5. Kill floating fixed AI抖音 / AI cloud icon buttons (even when tooltip text isn't mounted yet)
                      document.querySelectorAll('div, button, a').forEach(el => {
                        if (el.dataset.dyCut === '1') return;
                        const r = el.getBoundingClientRect();
                        if (r.width >= 28 && r.width <= 72 && r.height >= 28 && r.height <= 72 && r.right >= window.innerWidth - 90) {
                          const cs = getComputedStyle(el);
                          if (cs.position === 'fixed' || cs.position === 'absolute') {
                            const html = el.innerHTML || '';
                            const lbl = (el.getAttribute('aria-label') || '') + (el.getAttribute('title') || '') + (el.textContent || '');
                            if (lbl.includes('AI') || html.includes('ai_douyin') || html.includes('AI抖音') || />AI</.test(html)) {
                              el.style.setProperty('display', 'none', 'important');
                              el.dataset.dyCut = '1';
                            }
                          }
                        }
                      });

                      // 6. Remove 60px right black bar on [data-e2e="slideList"] & strip rounded corners on immediate <video> wrapper chain
                      //    Also add subtle top breathing room on Grid/Search pages (0px on full-bleed swipe player).
                      const rc = document.getElementById('douyin-right-container');
                      if (rc) {
                        const isFeedList = location.pathname.includes('/jingxuan') || location.pathname.startsWith('/search/');
                        rc.style.setProperty('padding-top', isFeedList ? '12px' : '0px', 'important');
                      }
                      document.querySelectorAll('[data-e2e="slideList"], .dy-quick-player-content').forEach(sl => {
                        sl.style.setProperty('padding-right', '0px', 'important');
                        sl.style.setProperty('padding-left', '0px', 'important');
                      });
                      document.querySelectorAll('video').forEach(v => {
                        const r = v.getBoundingClientRect();
                        if (r.height > window.innerHeight * 0.55 && r.width > window.innerWidth * 0.35) {
                          v.style.setProperty('border-radius', '0px', 'important');
                          let el = v.parentElement;
                          for (let i = 0; i < 4 && el && el !== document.body; i++) {
                            el.style.setProperty('border-radius', '0px', 'important');
                            el = el.parentElement;
                          }
                        }
                      });

                      // 4. Hide non-login promo dialogs AND any floating mini live-room popup window (keep login modal & IM drawer untouched)
                      //    Query only dialogs, modals, body-level portals, and live/pip/float/mini candidates to avoid full-DOM getComputedStyle churn.
                      document.querySelectorAll('[role="dialog"], [class*="modal"], body > div, .semi-portal > div, [class*="live" i], [class*="webcast" i], [class*="pip" i], [class*="mini" i], [class*="float" i]').forEach(m => {
                        if (m.dataset.dyCut === '1' || m.id === 'douyin-right-container' || m.id === 'slidelist' || m.id === 'root') return;
                        if (m.classList.contains('live-detail-portal-anchor-wrapper')) return;
                        if (m.closest('#douyin-header, .JOMNV4X6, [class*="ooDIsmJk"]')) return;
                        const cs = getComputedStyle(m);
                        const isFloating = cs.position === 'fixed' || cs.position === 'absolute';
                        const isDialog = m.getAttribute('role') === 'dialog' || /modal/i.test((m.className || '').toString());
                        if (!isFloating && !isDialog) return;

                        const r = m.getBoundingClientRect();
                        // Kill floating mini live-room card/PiP popups (rounded box hovering over the video)
                        if (isFloating && r.width >= 160 && r.width <= 960 && r.height >= 100 && r.height <= 640 && parseInt(cs.zIndex || '0', 10) >= 10) {
                          const html = m.innerHTML || '';
                          const isLivePopup = !m.querySelector('#slidelist') &&
                            !/登录|扫码|验证码|手机号|私信|消息列表/.test((m.textContent || '').slice(0, 140)) &&
                            (
                              /live\.douyin\.com|douyinliving\.com|pull-(?:flv|hls|fmp4|ts)-|webcast\/room|live-room|mini-live|liveMini/i.test(html) ||
                              (m.querySelector('video') && !m.closest('[data-e2e="feed-active-video"]') && (m.textContent || '').includes('直播'))
                            );
                          if (isLivePopup) {
                            m.querySelectorAll('video').forEach(v => { try { v.pause(); v.src = ''; } catch (e) {} });
                            m.style.setProperty('display', 'none', 'important');
                            m.dataset.dyCut = '1';
                            return;
                          }
                        }

                        if (!isDialog) return;
                        const txt = (m.textContent || '').slice(0, 140);
                        if (/登录|扫码|验证码|手机号/.test(txt)) return;
                        if (/下载抖音客户端|桌面端|壁纸|立即体验|打开客户端|青年模式|进入直播间/.test(txt)) {
                          m.style.setProperty('display', 'none', 'important');
                          m.dataset.dyCut = '1';
                        }
                      });
                    } catch (e) {}
                  };

                  window.__dyLiteClean = hideJunkOnce;

                  // Debounced clean scheduler (220ms) prevents full-DOM layout thrashing on every playback frame!
                  let cleanTimer = null;
                  const scheduleClean = () => {
                    if (cleanTimer || window.__dyLiteResizing) return;
                    cleanTimer = setTimeout(() => {
                      cleanTimer = null;
                      requestAnimationFrame(hideJunkOnce);
                    }, 220);
                  };

                  let started = false;
                  const boot = () => {
                    if (started) return;
                    if (!document.documentElement) { setTimeout(boot, 10); return; }
                    started = true;
                    injectCSS();
                    scheduleClean();
                    try { new MutationObserver(scheduleClean).observe(document.documentElement, { childList: true, subtree: true }); } catch (e) {}
                  };
                  boot();
                  // Allow unmuted playback on first video if Douyin fell back to muted due to prior autoplay block
                  let autoUnmuted = false;
                  const tryAutoUnmute = () => {
                    if (autoUnmuted) return;
                    const v = document.querySelector('video');
                    if (v) {
                      autoUnmuted = true;
                      if (v.muted || v.volume === 0) {
                        v.muted = false;
                        if (v.volume === 0) v.volume = 0.7;
                      }
                    }
                  };
                  setTimeout(tryAutoUnmute, 600);
                  setTimeout(tryAutoUnmute, 1800);
                  // Fast startup loop: jump to vertical swipe player the exact millisecond DOM is ready
                  const fastSwipeEnter = (tries) => {
                    if (!window.__dyLiteWantSwipe) return;
                    const res = window.__dyLiteGo('swipe');
                    if (res === 'already_swipe' || res === 'spa_recommend' || res === 'opened_card' || res === 'opened_img_card') return;
                    if (tries < 35) setTimeout(() => fastSwipeEnter(tries + 1), 90);
                  };
                  window.__dyLiteFastSwipe = () => fastSwipeEnter(0);

                  document.addEventListener('DOMContentLoaded', () => { injectCSS(); scheduleClean(); }, { once: true });
                  window.addEventListener('load', () => { injectCSS(); hideJunkOnce(); }, { once: true });
                })();
                """;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(appScript);

            core.NavigationStarting += (_, e) =>
            {
                if (IsDisallowedSection(e.Uri)) e.Cancel = true;
            };
            core.FrameNavigationStarting += (_, e) =>
            {
                if (e.Uri.Contains("live.douyin.com", StringComparison.OrdinalIgnoreCase) &&
                    !e.Uri.Contains("storage-bridge", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            };
            core.NavigationCompleted += async (_, e) =>
            {
                SyncActiveTab(core.Source);
                if (!e.IsSuccess) return;
                try { await core.ExecuteScriptAsync("window.__dyLiteClean && window.__dyLiteClean()"); } catch { }
                if (_wantSwipeMode)
                {
                    // Immediately trigger fast internal retry loop (no artificial 500ms sleep!)
                    try { await core.ExecuteScriptAsync("window.__dyLiteFastSwipe && window.__dyLiteFastSwipe()"); } catch { }
                }
                else
                {
                    try { await core.ExecuteScriptAsync("window.__dyLiteWantSwipe = false;"); } catch { }
                }
                await RefreshUserAvatarAsync();
            };
            core.SourceChanged += (_, _) => SyncActiveTab(core.Source);
            core.DocumentTitleChanged += (_, _) =>
            {
                _currentTitle = core.DocumentTitle ?? "";
                Title = string.IsNullOrWhiteSpace(_currentTitle) ? "DouyinLite" : $"{CleanTitle(_currentTitle)} — DouyinLite";
            };
            core.NewWindowRequested += (_, e) =>
            {
                if (e.Uri.Contains("passport", StringComparison.OrdinalIgnoreCase)) return;
                e.Handled = true;
                if (!IsDisallowedSection(e.Uri) && e.Uri.Contains("douyin.com", StringComparison.OrdinalIgnoreCase))
                    core.Navigate(e.Uri);
            };
            core.DownloadStarting += (_, e) =>
            {
                var fn = Path.GetFileName(e.ResultFilePath);
                if (string.IsNullOrWhiteSpace(fn)) fn = $"douyin_{DateTime.Now:yyyyMMdd_HHmmss}.mp4";
                var target = MakeUniquePath(Path.Combine(_downloadDir, SanitizeFileName(fn)));
                e.ResultFilePath = target;
                e.Handled = true;
                FlashDownload("下载中", false);
                e.DownloadOperation.StateChanged += (op, _) =>
                {
                    if (op is CoreWebView2DownloadOperation d)
                    {
                        if (d.State == CoreWebView2DownloadState.Completed)
                            Dispatcher.Invoke(() => FlashDownload("✓ 已保存", true));
                        else if (d.State == CoreWebView2DownloadState.Interrupted)
                            Dispatcher.Invoke(() => FlashDownload("✗ 中断", true));
                    }
                };
            };
            core.WebResourceResponseReceived += OnMediaResponse;

            core.Navigate(_wantSwipeMode ? SwipeUrl : GridUrl);
            _ramTimer.Start();
            _avatarTimer.Start();
            UpdateEcoBadge();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法初始化 Microsoft Edge WebView2 运行时：\n\n{ex.Message}", "DouyinLite", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // =========================================================================
    // Navigation, Search, Login, Download
    // =========================================================================

    private async void BtnGrid_Click(object sender, RoutedEventArgs e) => await SwitchModeAsync(false);
    private async void BtnSwipe_Click(object sender, RoutedEventArgs e) => await SwitchModeAsync(true);

    private async Task RefreshActiveFeedAsync()
    {
        if (_ecoState != EcoState.Active || Web.Visibility != Visibility.Visible) await WakeToActiveAsync();
        var core = Web.CoreWebView2;
        if (core == null) return;
        var mode = _activeTab == "grid" ? "grid" : "swipe";
        _wantSwipeMode = mode == "swipe";
        SetActiveTab(mode);
        try
        {
            var res = JsonSerializer.Deserialize<string>(
                await core.ExecuteScriptAsync($"window.__dyLiteRefreshFeed ? window.__dyLiteRefreshFeed('{mode}') : 'fallback'"));
            if (res == "spa_refresh")
            {
                if (_wantSwipeMode)
                    await core.ExecuteScriptAsync("window.__dyLiteFastSwipe && window.__dyLiteFastSwipe()");
                return;
            }
        }
        catch { }
        core.Navigate(_wantSwipeMode ? SwipeUrl : GridUrl);
    }

    private async Task SwitchModeAsync(bool swipe)
    {
        if (_ecoState != EcoState.Active) await WakeToActiveAsync();
        var core = Web.CoreWebView2;
        var targetTab = swipe ? "swipe" : "grid";

        // Clicking the already-active red pill refreshes instantly via SPA route (falls back to Navigate)
        if (_activeTab == targetTab && core != null)
        {
            await RefreshActiveFeedAsync();
            return;
        }

        _wantSwipeMode = swipe;
        SetActiveTab(targetTab);
        if (core == null) return;
        try
        {
            var res = JsonSerializer.Deserialize<string>(
                await core.ExecuteScriptAsync($"window.__dyLiteGo ? window.__dyLiteGo('{(swipe ? "swipe" : "grid")}') : 'miss'"));
            if (res is null or "miss" or "fallback" or "pending")
                core.Navigate(swipe ? SwipeUrl : GridUrl);
        }
        catch { core.Navigate(swipe ? SwipeUrl : GridUrl); }
    }

    private async void BtnRefreshActive_Click(object sender, RoutedEventArgs e) =>
        await RefreshActiveFeedAsync();

    private void SearchBoxBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!TxtSearch.IsKeyboardFocused)
            TxtSearch.Focus();
    }

    private void TxtSearch_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, ShowSearchHistoryPopup);
    }

    private void TxtSearch_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Delay slightly so clicking a history row or delete button fires before closing
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!TxtSearch.IsKeyboardFocused && !SearchHistoryPopup.IsMouseOver)
                SearchHistoryPopup.IsOpen = false;
        });
    }

    private void ShowSearchHistoryPopup()
    {
        if (_settings.SearchHistory.Count == 0)
        {
            SearchHistoryPopup.IsOpen = false;
            return;
        }

        SearchHistoryList.Children.Clear();
        foreach (var entry in _settings.SearchHistory.Take(3).ToList())
        {
            var row = new Grid { Height = 30, Cursor = Cursors.Hand };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M13 3a9 9 0 0 0-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42A8.954 8.954 0 0 0 13 21a9 9 0 0 0 0-18zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z"),
                Fill = new SolidColorBrush(Color.FromRgb(120, 128, 154)),
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            Grid.SetColumn(icon, 0);

            var label = new TextBlock
            {
                Text = entry,
                Foreground = new SolidColorBrush(Color.FromRgb(235, 238, 246)),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 1);

            var removeBtn = new Button
            {
                Style = (Style)FindResource("GhostIconBtn"),
                Width = 22,
                Height = 22,
                Margin = new Thickness(4, 0, 4, 0),
                ToolTip = "删除此记录",
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z"),
                    Fill = new SolidColorBrush(Color.FromRgb(142, 149, 172)),
                    Width = 9,
                    Height = 9,
                    Stretch = Stretch.Uniform
                }
            };
            removeBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                _settings.SearchHistory.Remove(entry);
                _settings.Save();
                ShowSearchHistoryPopup();
            };
            Grid.SetColumn(removeBtn, 2);

            row.Children.Add(icon);
            row.Children.Add(label);
            row.Children.Add(removeBtn);

            var wrap = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Child = row
            };
            wrap.MouseEnter += (_, _) => wrap.Background = new SolidColorBrush(Color.FromRgb(44, 48, 70));
            wrap.MouseLeave += (_, _) => wrap.Background = Brushes.Transparent;
            wrap.MouseLeftButtonUp += async (_, _) =>
            {
                SearchHistoryPopup.IsOpen = false;
                TxtSearch.Text = entry;
                TxtSearch.CaretIndex = entry.Length;
                await PerformSearchAsync();
            };

            SearchHistoryList.Children.Add(wrap);
        }

        SearchHistoryPopup.IsOpen = true;
    }

    private void RecordSearchHistory(string keyword)
    {
        _settings.SearchHistory.RemoveAll(h => string.Equals(h, keyword, StringComparison.OrdinalIgnoreCase));
        _settings.SearchHistory.Insert(0, keyword);
        if (_settings.SearchHistory.Count > 3)
            _settings.SearchHistory.RemoveRange(3, _settings.SearchHistory.Count - 3);
        _settings.Save();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(TxtSearch.Text);
        TxtPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        BtnClearSearch.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
    {
        TxtSearch.Text = "";
        TxtSearch.Focus();
        ShowSearchHistoryPopup();
    }

    private async void TxtSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SearchHistoryPopup.IsOpen = false;
            await PerformSearchAsync();
        }
        else if (e.Key == Key.Escape)
        {
            SearchHistoryPopup.IsOpen = false;
        }
    }

    private async void BtnSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchHistoryPopup.IsOpen = false;
        await PerformSearchAsync();
    }

    private async Task PerformSearchAsync()
    {
        var kw = TxtSearch.Text.Trim();
        if (string.IsNullOrEmpty(kw)) { TxtSearch.Focus(); return; }
        RecordSearchHistory(kw);
        SearchHistoryPopup.IsOpen = false;
        if (_ecoState != EcoState.Active) await WakeToActiveAsync();
        _wantSwipeMode = false;
        SetActiveTab("search");
        var core = Web.CoreWebView2;
        if (core == null) return;
        try
        {
            var res = JsonSerializer.Deserialize<string>(
                await core.ExecuteScriptAsync($"window.__dyLiteSearch ? window.__dyLiteSearch({JsonSerializer.Serialize(kw)}) : 'miss'"));
            if (res == "ok") return;
        }
        catch { }
        core.Navigate($"https://www.douyin.com/search/{Uri.EscapeDataString(kw)}?type=general");
    }

    private void AvatarWrap_Click(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var miFollow = new MenuItem { Header = "我的关注" };
        miFollow.Click += async (_, _) =>
        {
            if (_ecoState != EcoState.Active) await WakeToActiveAsync();
            _wantSwipeMode = false;
            SetActiveTab("other");
            Web.CoreWebView2?.Navigate("https://www.douyin.com/follow");
        };

        var miProfile = new MenuItem { Header = "我的主页" };
        miProfile.Click += async (_, _) =>
        {
            if (_ecoState != EcoState.Active) await WakeToActiveAsync();
            _wantSwipeMode = false;
            SetActiveTab("other");
            Web.CoreWebView2?.Navigate("https://www.douyin.com/user/self");
        };

        var miSwitch = new MenuItem { Header = "登录 / 切换账号" };
        miSwitch.Click += (s, args) => BtnLogin_Click(s, args);

        var miAutoPause = new MenuItem
        {
            Header = "失焦自动暂停（双屏用户可关闭）",
            IsCheckable = true,
            IsChecked = _settings.AutoPauseOnBlur
        };
        miAutoPause.Click += (_, _) =>
        {
            _settings.AutoPauseOnBlur = miAutoPause.IsChecked;
            _settings.Save();
        };

        var miSleep = new MenuItem { Header = "立即深度休眠" };
        miSleep.Click += async (_, _) =>
        {
            if (Web.CoreWebView2 != null && !_isDownloading)
                await EnterDeepSleepAsync();
        };

        var miFolder = new MenuItem { Header = "打开下载目录" };
        miFolder.Click += (s, args) => BtnOpenFolder_Click(s, args);

        menu.Items.Add(miFollow);
        menu.Items.Add(miProfile);
        menu.Items.Add(miSwitch);
        menu.Items.Add(new Separator());
        menu.Items.Add(miAutoPause);
        menu.Items.Add(miSleep);
        menu.Items.Add(miFolder);

        menu.PlacementTarget = AvatarWrap;
        menu.IsOpen = true;
    }

    private async void BtnLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_ecoState != EcoState.Active) await WakeToActiveAsync();
        if (Web.CoreWebView2 == null) return;
        const string js = """
            (async () => {
              const isLoginText = (t) => t === '登录' || t === '立即登录' || t === '登录/注册' || t === '登录 / 注册';
              const header = document.querySelector('#douyin-header, [data-e2e="douyin-header"], header#douyin-header');

              // Wake lazy <pace-island> toolbar if login button hasn't hydrated yet on cold start
              const findBtn = () => {
                if (header) {
                  let b = header.querySelector('[data-e2e="login-button"], [id*="login-button"], button[class*="login"], div[class*="login-button"]');
                  if (!b) {
                    const els = Array.from(header.querySelectorAll('button, a, div[role="button"], span, div'));
                    b = els.find(el => el.childElementCount <= 1 && isLoginText((el.textContent || '').trim()));
                  }
                  if (b) return b;
                }
                return document.querySelector('[data-e2e="login-button"], [id*="login-button"]');
              };

              let btn = findBtn();
              if (!btn && header) {
                for (let i = 0; i < 12 && !btn; i++) {
                  header.querySelectorAll('div').forEach(d => {
                    const pk = Object.keys(d).find(k => k.startsWith('__reactProps'));
                    if (pk && typeof d[pk]?.onMouseEnter === 'function') {
                      try { d[pk].onMouseEnter({ target: d, currentTarget: d, type: 'mouseenter', persist() {} }); } catch (e) {}
                    }
                  });
                  await new Promise(r => setTimeout(r, 80));
                  btn = findBtn();
                }
              }

              if (btn) {
                const clickable = btn.closest('button, a, [role="button"]') || btn;
                if (typeof clickable.click === 'function') clickable.click();
                else clickable.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, view: window }));
                return 'clicked';
              }
              return 'not_found';
            })();
            """;
        try
        {
            var res = JsonSerializer.Deserialize<string>(await Web.CoreWebView2.ExecuteScriptAsync(js));
            if (res == "not_found")
                Web.CoreWebView2.Navigate("https://www.douyin.com/user/self");
        }
        catch { }
    }

    private async void BtnMessage_Click(object sender, RoutedEventArgs e)
    {
        if (_isTogglingMessage) return;
        _isTogglingMessage = true;
        try
        {
            if (_ecoState != EcoState.Active || Web.Visibility != Visibility.Visible)
                await WakeToActiveAsync();
            var core = Web.CoreWebView2;
            if (core == null) return;

            // Toggle Douyin's native right-side slide-in 私信 drawer inside the SAME WebView2 (0 extra processes / 0 extra RAM).
            // Douyin lazy-mounts [data-e2e="im-entry"] on two nested onMouseEnter handlers (header toolbar -> 消息 UL),
            // then invoking React onClick on [data-e2e="something-button"] slides open/closed the native 356px IM drawer.
            const string dmJs = """
                (async () => {
                  const header = document.querySelector('#douyin-header, [data-e2e="douyin-header"], header#douyin-header');
                  if (!header) return 'not_found';

                  const fireReactEnter = (el) => {
                    if (!el) return;
                    const pk = Object.keys(el).find(k => k.startsWith('__reactProps'));
                    if (pk && typeof el[pk]?.onMouseEnter === 'function') {
                      try { el[pk].onMouseEnter({ target: el, currentTarget: el, type: 'mouseenter', persist() {} }); } catch (e) {}
                    }
                    el.dispatchEvent(new MouseEvent('mouseover', { bubbles: true, view: window }));
                    el.dispatchEvent(new MouseEvent('mouseenter', { bubbles: true, view: window }));
                  };

                  let entry = header.querySelector('[data-e2e="im-entry"]');

                  // Lazy-hydrate <pace-island> & mount [data-e2e="im-entry"] on first click (instant on subsequent clicks)
                  if (!entry) {
                    for (let i = 0; i < 40 && !entry; i++) {
                      const wakeBoxes = Array.from(header.querySelectorAll('div')).filter(d => {
                        const pk = Object.keys(d).find(k => k.startsWith('__reactProps'));
                        return pk && typeof d[pk]?.onMouseEnter === 'function' && /消息|私信/.test(d.textContent || '');
                      });
                      wakeBoxes.forEach(fireReactEnter);

                      const msgUls = Array.from(header.querySelectorAll('ul, li')).filter(u => {
                        const t = (u.textContent || '').replace(/\s+/g, '');
                        return /^\d*\+?(?:消息|私信)\d*\+?$/.test(t);
                      });
                      for (const u of msgUls) {
                        fireReactEnter(u);
                        if (u.firstElementChild) fireReactEnter(u.firstElementChild);
                      }

                      entry = header.querySelector('[data-e2e="im-entry"]');
                      if (entry) break;
                      await new Promise(r => setTimeout(r, 100));
                    }
                  }

                  if (!entry) return 'not_found';

                  const nodes = [entry.querySelector('[data-e2e="something-button"]'), entry, ...entry.querySelectorAll('*')].filter(Boolean);
                  const clickNode = nodes.find(el => {
                    const pk = Object.keys(el).find(k => k.startsWith('__reactProps'));
                    return pk && typeof el[pk]?.onClick === 'function';
                  });

                  if (clickNode) {
                    const pk = Object.keys(clickNode).find(k => k.startsWith('__reactProps'));
                    clickNode[pk].onClick({ target: clickNode, currentTarget: clickNode, type: 'click', stopPropagation() {}, preventDefault() {}, persist() {} });
                    return 'toggled';
                  }

                  const fallback = entry.querySelector('[data-e2e="something-button"]') || entry;
                  if (typeof fallback.click === 'function') fallback.click();
                  return 'toggled';
                })();
                """;
            var res = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(dmJs));
            if (res == "not_found")
                BtnLogin_Click(sender, e);
        }
        catch { }
        finally
        {
            _isTogglingMessage = false;
        }
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_downloadDir);
        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { _downloadDir } });
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5) { e.Handled = true; await RefreshActiveFeedAsync(); }
        else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { TxtSearch.Focus(); TxtSearch.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await DownloadCurrentVideoAsync(); }
    }

    private void SetActiveTab(string tab)
    {
        _activeTab = tab;
        var accent = (Brush)FindResource("AccentGrad");
        var muted = (Brush)FindResource("TextMuted");
        var isGrid = tab == "grid";
        var isSwipe = tab == "swipe";

        GridTabWrap.Background = isGrid ? accent : Brushes.Transparent;
        BtnGrid.Foreground = isGrid ? Brushes.White : muted;
        BtnGrid.FontWeight = isGrid ? FontWeights.SemiBold : FontWeights.Medium;
        BtnRefreshGrid.Visibility = isGrid ? Visibility.Visible : Visibility.Collapsed;

        SwipeTabWrap.Background = isSwipe ? accent : Brushes.Transparent;
        BtnSwipe.Foreground = isSwipe ? Brushes.White : muted;
        BtnSwipe.FontWeight = isSwipe ? FontWeights.SemiBold : FontWeights.Medium;
        BtnRefreshSwipe.Visibility = isSwipe ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshUserAvatarAsync()
    {
        if (_isAvatarRefreshing) return;
        var core = Web.CoreWebView2;
        if (core == null) return;
        _isAvatarRefreshing = true;

        // Strictly detect ONLY the signed-in user's own profile avatar (never DM sender avatars!)
        const string avatarJs = """
            (() => {
              try {
                const header = document.querySelector('#douyin-header, [data-e2e="douyin-header"]');
                if (!header) return JSON.stringify({ loggedIn: false, url: '' });

                // 1. Direct match on user-self profile link or explicit user-avatar container
                let avatar = header.querySelector('a[href*="/user/self"] img, [data-e2e="user-avatar"] img, [data-e2e="douyin-header-avatar"] img');

                // 2. Fallback: find avatar img in header EXCLUDING any IM / DM / message / notice / popup containers, taking the LAST (far-right) one
                if (!avatar) {
                  const imgs = Array.from(header.querySelectorAll('img')).filter(img => {
                    const src = img.currentSrc || img.src || '';
                    if (!src.startsWith('http')) return false;
                    if (img.closest('[data-e2e*="im"], [data-e2e*="notice"], [data-e2e*="message"], [class*="im-"], [class*="chat"], [class*="message"], [class*="notice"], [class*="popover"], [role="dialog"], [role="tooltip"]')) {
                      return false;
                    }
                    return /aweme\/100x100|aweme\/200x200|avatar/i.test(src);
                  });
                  if (imgs.length > 0) avatar = imgs[imgs.length - 1];
                }

                if (avatar) {
                  return JSON.stringify({ loggedIn: true, url: avatar.currentSrc || avatar.src || '' });
                }

                const btns = Array.from(header.querySelectorAll('button, a, div, span'));
                const hasLoginBtn = btns.some(b => {
                  if (b.childElementCount > 1) return false;
                  const t = (b.textContent || '').trim();
                  return t === '登录' || t === '立即登录' || t === '登录/注册' || t === '登录 / 注册';
                });
                return JSON.stringify({ loggedIn: false, hasLoginBtn, url: '' });
              } catch (e) {
                return JSON.stringify({ loggedIn: false, url: '' });
              }
            })();
            """;
        try
        {
            var raw = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(avatarJs));
            if (string.IsNullOrEmpty(raw)) return;
            using var doc = JsonDocument.Parse(raw);
            var loggedIn = doc.RootElement.GetProperty("loggedIn").GetBoolean();
            var url = doc.RootElement.GetProperty("url").GetString() ?? "";

            if (loggedIn && !string.IsNullOrEmpty(url))
            {
                if (string.Equals(url, _lastAvatarUrl, StringComparison.Ordinal)) return;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;

                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Referrer = new Uri(OriginUrl);
                var ua = core.Settings.UserAgent;
                if (!string.IsNullOrWhiteSpace(ua)) req.Headers.TryAddWithoutValidation("User-Agent", ua);

                using var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return;
                var bytes = await resp.Content.ReadAsByteArrayAsync();
                if (bytes.Length < 100 || bytes.Length > 2_000_000) return;

                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();

                _lastAvatarUrl = url;
                AvatarBrush.ImageSource = bmp;
                AvatarWrap.Visibility = Visibility.Visible;
                BtnLogin.Visibility = Visibility.Collapsed;
            }
            else if (!loggedIn && doc.RootElement.TryGetProperty("hasLoginBtn", out var hl) && hl.GetBoolean())
            {
                _lastAvatarUrl = "";
                AvatarWrap.Visibility = Visibility.Collapsed;
                BtnLogin.Visibility = Visibility.Visible;
            }
        }
        catch { }
        finally
        {
            _isAvatarRefreshing = false;
        }
    }

    private void SyncActiveTab(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (url.Contains("/search/", StringComparison.OrdinalIgnoreCase)) SetActiveTab("search");
        else if (url.Contains("/follow", StringComparison.OrdinalIgnoreCase) || url.Contains("/user/", StringComparison.OrdinalIgnoreCase)) SetActiveTab("other");
        else if (url.Contains("modal_id=", StringComparison.OrdinalIgnoreCase) || url.Contains("/video/", StringComparison.OrdinalIgnoreCase) || url.Contains("recommend=1", StringComparison.OrdinalIgnoreCase)) SetActiveTab("swipe");
        else if (url.Contains("/jingxuan", StringComparison.OrdinalIgnoreCase)) SetActiveTab("grid");
    }

    private static bool IsDisallowedSection(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri) || !uri.Contains("douyin.com", StringComparison.OrdinalIgnoreCase)) return false;
        if (uri.Contains("passport", StringComparison.OrdinalIgnoreCase)) return false;
        string[] blocked = ["live.douyin.com", "/channel/", "/vs", "/series", "/hot", "/game", "/mall", "/downloadpage"];
        return blocked.Any(b => uri.Contains(b, StringComparison.OrdinalIgnoreCase));
    }

    private void OnMediaResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        try
        {
            var uri = e.Request.Uri;
            if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            if (e.Response.StatusCode is not (200 or 206)) return;

            var headers = e.Response.Headers;
            var ct = headers.Contains("Content-Type") ? headers.GetHeader("Content-Type") : "";
            var isVideo = ct.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
            var isCdn = uri.Contains("douyinvod.com", StringComparison.OrdinalIgnoreCase) ||
                        uri.Contains("bytevcloudcdn.com", StringComparison.OrdinalIgnoreCase) ||
                        uri.Contains("zjcdn.com", StringComparison.OrdinalIgnoreCase);
            var isMp4 = uri.Contains(".mp4", StringComparison.OrdinalIgnoreCase) ||
                        uri.Contains("mime_type=video_mp4", StringComparison.OrdinalIgnoreCase);
            if (!isVideo && !(isCdn && (isMp4 || ct.Contains("octet-stream", StringComparison.OrdinalIgnoreCase)))) return;
            if (uri.Contains("mime_type=audio", StringComparison.OrdinalIgnoreCase)) return;

            long len = 0;
            if (headers.Contains("Content-Range"))
            {
                var r = headers.GetHeader("Content-Range");
                var sl = r.LastIndexOf('/');
                if (sl >= 0) long.TryParse(r[(sl + 1)..], out len);
            }
            if (len == 0 && headers.Contains("Content-Length"))
                long.TryParse(headers.GetHeader("Content-Length"), out len);
            if (len > 0 && len < 150_000) return;

            var pageUrl = Web.CoreWebView2?.Source ?? "";
            var title = CleanTitle(_currentTitle);
            var key = BuildMediaKey(uri);
            lock (_captureLock)
            {
                var existing = _captured.FirstOrDefault(v => string.Equals(v.Key, key, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    if (len > existing.ContentLength) existing.ContentLength = len;
                    existing.CapturedAt = DateTime.Now;
                    return;
                }
                _captured.Insert(0, new CapturedVideo { Key = key, Url = uri, ContentLength = len, PageUrl = pageUrl, Title = title });
                if (_captured.Count > 30) _captured.RemoveRange(30, _captured.Count - 30);
            }
        }
        catch { }
    }

    private async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        // Click while downloading cancels cleanly
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }
        // Click right after completion reveals the downloaded file in Explorer
        if (!string.IsNullOrEmpty(_lastSavedFilePath) && File.Exists(_lastSavedFilePath))
        {
            var reveal = _lastSavedFilePath;
            _lastSavedFilePath = null;
            TxtDownloadLabel.Text = "下载";
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { "/select,", reveal } });
            return;
        }
        await DownloadCurrentVideoAsync();
    }

    private void BtnStreams_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        List<CapturedVideo> snap;
        lock (_captureLock) snap = [.. _captured];
        if (snap.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "暂无捕获视频（请先播放）", IsEnabled = false });
        }
        else
        {
            foreach (var v in snap)
            {
                var mi = new MenuItem { Header = v.MenuLabel };
                mi.Click += async (_, _) =>
                {
                    var name = string.IsNullOrWhiteSpace(v.Title) ? "douyin_video" : v.Title;
                    var vid = ExtractVideoId(v.PageUrl);
                    if (!string.IsNullOrEmpty(vid)) name = $"{name}_{vid}";
                    await DownloadToFileAsync(v.Url, MakeUniquePath(Path.Combine(_downloadDir, SanitizeFileName(name) + ".mp4")));
                };
                menu.Items.Add(mi);
            }
            menu.Items.Add(new Separator());
            var clr = new MenuItem { Header = "清空捕获列表" };
            clr.Click += (_, _) => { lock (_captureLock) _captured.Clear(); };
            menu.Items.Add(clr);
        }
        menu.PlacementTarget = BtnStreams;
        menu.IsOpen = true;
    }

    private async Task DownloadCurrentVideoAsync()
    {
        if (_isDownloading || Web.CoreWebView2 == null) return;
        const string probeJs = """
            (() => {
              const vs = Array.from(document.querySelectorAll('video'));
              const vh = window.innerHeight || 800;
              let best = null, score = -1;
              for (const v of vs) {
                const r = v.getBoundingClientRect();
                const s = ((!v.paused && v.readyState >= 2) ? 1e7 : 0) + Math.max(0, Math.min(r.bottom, vh) - Math.max(r.top, 0)) * Math.max(0, r.width);
                if (s > score) { score = s; best = v; }
              }
              let src = best ? (best.currentSrc || best.src || '') : '';
              const h1 = document.querySelector('h1, [data-e2e="video-desc"], .video-info-detail');
              return JSON.stringify({ src, url: location.href, title: h1 ? (h1.innerText || '').trim().slice(0, 60) : (document.title || '') });
            })();
            """;

        string? url = null;
        string title = CleanTitle(_currentTitle);
        string pageUrl = Web.CoreWebView2.Source ?? "";
        try
        {
            var inner = JsonSerializer.Deserialize<string>(await Web.CoreWebView2.ExecuteScriptAsync(probeJs));
            if (!string.IsNullOrEmpty(inner))
            {
                using var doc = JsonDocument.Parse(inner);
                var src = doc.RootElement.GetProperty("src").GetString() ?? "";
                var domTitle = doc.RootElement.GetProperty("title").GetString() ?? "";
                pageUrl = doc.RootElement.GetProperty("url").GetString() ?? pageUrl;
                if (!string.IsNullOrWhiteSpace(domTitle)) title = CleanTitle(domTitle);
                if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    url = src;
            }
        }
        catch { }

        var vid = ExtractVideoId(pageUrl);
        if (string.IsNullOrEmpty(url))
        {
            lock (_captureLock)
            {
                var m = _captured
                    .OrderByDescending(v => !string.IsNullOrEmpty(vid) && ExtractVideoId(v.PageUrl) == vid)
                    .ThenByDescending(v => !string.IsNullOrEmpty(pageUrl) && v.PageUrl == pageUrl)
                    .ThenByDescending(v => v.CapturedAt)
                    .ThenByDescending(v => v.ContentLength)
                    .FirstOrDefault();
                if (m != null) { url = m.Url; if (title == "抖音视频") title = m.Title; }
            }
        }

        if (string.IsNullOrEmpty(url)) { FlashDownload("未捕获", true); return; }
        var baseName = string.IsNullOrEmpty(vid) ? title : $"{title}_{vid}";
        await DownloadToFileAsync(url, MakeUniquePath(Path.Combine(_downloadDir, SanitizeFileName(baseName) + ".mp4")));
    }

    private async Task DownloadToFileAsync(string url, string path)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        _isDownloading = true;
        _lastSavedFilePath = null;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        BtnDownload.ToolTip = "点击取消当前下载";
        DownloadWrap.Background = (Brush)FindResource("AccentGrad");
        FlashDownload("0% ✕", false);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Referrer = new Uri(OriginUrl);
            var ua = Web.CoreWebView2?.Settings.UserAgent;
            if (!string.IsNullOrWhiteSpace(ua)) req.Headers.TryAddWithoutValidation("User-Agent", ua);

            if (Web.CoreWebView2?.CookieManager != null)
            {
                var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync(url);
                if (cookies.Count > 0)
                    req.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}")));
            }

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? -1;

            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buf = new byte[81920];
            long rec = 0;
            var tick = Environment.TickCount64;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                rec += n;
                var now = Environment.TickCount64;
                if (now - tick >= 150)
                {
                    tick = now;
                    TxtDownloadLabel.Text = total > 0 ? $"{(int)Math.Clamp(rec * 100 / total, 0, 100)}% ✕" : $"{rec / 1_048_576.0:F1}MB ✕";
                }
            }
            _lastSavedFilePath = path;
            BtnDownload.ToolTip = "点击定位刚下载的视频文件";
            FlashDownload("✓ 打开", true);
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            FlashDownload("已取消", true);
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            FlashDownload("✗ 失败", true);
        }
        finally
        {
            _isDownloading = false;
            DownloadWrap.Background = (Brush)FindResource("GlassControl");
            if (string.IsNullOrEmpty(_lastSavedFilePath))
                BtnDownload.ToolTip = "下载当前播放视频 (Ctrl+D)";
        }
    }

    private static string BuildMediaKey(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
            ? $"{u.Host}{u.AbsolutePath}"
            : url;

    private void FlashDownload(string text, bool autoReset)
    {
        TxtDownloadLabel.Text = text;
        if (autoReset) { _toastTimer.Stop(); _toastTimer.Start(); }
    }

    private static string ExtractVideoId(string url)
    {
        var m = Regex.Match(url, @"(?:/video/|modal_id=)(\d{10,25})");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static string CleanTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "抖音视频";
        title = title.Replace(" - 抖音", "").Replace("— 抖音", "").Replace("抖音-记录美好生活", "").Trim();
        title = Regex.Replace(title, @"\s+", " ");
        if (title.Length > 50) title = title[..50];
        return string.IsNullOrWhiteSpace(title) ? "抖音视频" : title;
    }

    private static string SanitizeFileName(string name)
    {
        var safe = Path.GetFileName(name);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(safe.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "douyin_video" : cleaned;
    }

    private static string MakeUniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; i < 9999; i++)
        {
            var c = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(c)) return c;
        }
        return Path.Combine(dir, $"{stem}_{DateTime.Now:HHmmssfff}{ext}");
    }
}
