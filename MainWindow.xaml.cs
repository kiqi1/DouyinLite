using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DouyinLite;

public partial class MainWindow : Window
{
    private const string OfficialDouyinUrl = "https://www.douyin.com/";

    private readonly MediaService _media = new();
    private readonly ObservableCollection<VideoItem> _filteredItems = [];
    private List<VideoItem> _allItems = [];

    private readonly DispatcherTimer _ramTimer;
    private readonly DispatcherTimer _positionTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly CancellationTokenSource _cts = new();

    private int _currentIndex = -1;
    private bool _isPlaying;
    private bool _isDraggingSeek;
    private bool _isSwipeMode = true;
    private bool _isFullscreen;
    private bool _isDownloading;
    private string? _cookiesFilePath;
    private WindowStyle _prevStyle;
    private WindowState _prevState;
    private long _lastWheelTick;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        GridItems.ItemsSource = _filteredItems;

        _ramTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _ramTimer.Tick += (_, _) => UpdateRamReadout();

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _positionTimer.Tick += (_, _) => UpdatePlaybackPosition();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (!_isDownloading) BtnDownload.Content = "⬇ 下载";
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        EnableDarkTitleBar();
        UpdateEnvStatus();
        ReloadLibrary();
        UpdateRamReadout();
        _ramTimer.Start();
        _positionTimer.Start();
        Player.Volume = VolumeSlider.Value;
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _ramTimer.Stop();
        _positionTimer.Stop();
        _toastTimer.Stop();
        _cts.Cancel();
        Player.Close();
        _media.Dispose();
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    private void UpdateEnvStatus()
    {
        var ff = _media.FfmpegPath != null ? "✓ ffmpeg（缩略图已启用）" : "○ 未检测到 ffmpeg（可选，用于生成缩略图）";
        var yt = _media.YtDlpPath != null ? "✓ yt-dlp（支持解析分享链接）" : "○ 未检测到 yt-dlp（可选：winget install yt-dlp.yt-dlp）";
        TxtEnvStatus.Text = $"{ff}\n{yt}";
    }

    private void ReloadLibrary(string? selectFilePath = null)
    {
        _allItems = _media.ScanLibrary();
        ApplyFilter(selectFilePath);
        _ = LoadMetadataBackgroundAsync(_allItems);
    }

    private async Task LoadMetadataBackgroundAsync(List<VideoItem> items)
    {
        foreach (var item in items.ToList())
        {
            if (_cts.IsCancellationRequested) break;
            try
            {
                await _media.PopulateMetadataAsync(item, _cts.Token);
            }
            catch { }
        }
    }

    private void ApplyFilter(string? selectFilePath = null)
    {
        var raw = TxtInput.Text.Trim();
        var isUrl = MediaService.TryExtractHttpUrl(raw, out _);
        var query = isUrl ? "" : raw;

        var matched = string.IsNullOrEmpty(query)
            ? _allItems
            : _allItems.Where(i =>
                i.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        _filteredItems.Clear();
        foreach (var item in matched)
            _filteredItems.Add(item);

        UpdateViewVisibility();

        if (_filteredItems.Count == 0)
        {
            StopPlayer();
            _currentIndex = -1;
            return;
        }

        if (!string.IsNullOrEmpty(selectFilePath))
        {
            var idx = _filteredItems.ToList().FindIndex(i =>
                string.Equals(i.FilePath, selectFilePath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                PlayAtIndex(idx);
                return;
            }
        }

        if (_isSwipeMode && _currentIndex < 0)
            PlayAtIndex(0);
    }

    private void UpdateViewVisibility()
    {
        if (_filteredItems.Count == 0)
        {
            EmptyState.Visibility = Visibility.Visible;
            GridView.Visibility = Visibility.Collapsed;
            SwipeView.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyState.Visibility = Visibility.Collapsed;
        GridView.Visibility = _isSwipeMode ? Visibility.Collapsed : Visibility.Visible;
        SwipeView.Visibility = _isSwipeMode ? Visibility.Visible : Visibility.Collapsed;

        var accent = (System.Windows.Media.Brush)FindResource("Accent");
        var idle = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 39, 56));
        BtnSwipe.Background = _isSwipeMode ? accent : idle;
        BtnGrid.Background = _isSwipeMode ? idle : accent;
    }

    private void PlayAtIndex(int index)
    {
        if (_filteredItems.Count == 0) return;
        index = ((index % _filteredItems.Count) + _filteredItems.Count) % _filteredItems.Count;
        _currentIndex = index;

        var item = _filteredItems[index];
        TxtVideoTitle.Text = item.Title;
        TxtIndex.Text = $"{index + 1} / {_filteredItems.Count}";
        Title = $"{item.Title} — DouyinLite";

        Player.Source = new Uri(item.FilePath, UriKind.Absolute);
        Player.Play();
        _isPlaying = true;
        BtnPlayPause.Content = "⏸";
    }

    private void StopPlayer()
    {
        try
        {
            Player.Stop();
            Player.Source = null;
        }
        catch { }
        _isPlaying = false;
        TxtVideoTitle.Text = "";
        TxtIndex.Text = "";
        TxtTime.Text = "00:00 / 00:00";
        Title = "DouyinLite";
    }

    private void SwitchMode(bool swipe)
    {
        _isSwipeMode = swipe;
        UpdateViewVisibility();
        if (!swipe)
        {
            Player.Pause();
            _isPlaying = false;
            BtnPlayPause.Content = "▶";
        }
        else if (_filteredItems.Count > 0)
        {
            if (_currentIndex < 0)
                PlayAtIndex(0);
            else
            {
                Player.Play();
                _isPlaying = true;
                BtnPlayPause.Content = "⏸";
            }
        }
    }

    private void TogglePlayPause()
    {
        if (_filteredItems.Count == 0 || _currentIndex < 0) return;
        if (_isPlaying)
        {
            Player.Pause();
            _isPlaying = false;
            BtnPlayPause.Content = "▶";
        }
        else
        {
            Player.Play();
            _isPlaying = true;
            BtnPlayPause.Content = "⏸";
        }
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _prevStyle = WindowStyle;
            _prevState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            WindowStyle = _prevStyle;
            WindowState = _prevState;
            _isFullscreen = false;
        }
    }

    private void UpdateRamReadout()
    {
        try
        {
            var wsMb = Process.GetCurrentProcess().WorkingSet64 / 1_048_576.0;
            TxtRam.Text = $"{wsMb:F0} MB";
        }
        catch { }
    }

    private void UpdatePlaybackPosition()
    {
        if (_isDraggingSeek || !_isSwipeMode || Player.Source == null || !Player.NaturalDuration.HasTimeSpan)
            return;

        var dur = Player.NaturalDuration.TimeSpan;
        var pos = Player.Position;
        SeekSlider.Maximum = Math.Max(dur.TotalSeconds, 0.1);
        SeekSlider.Value = Math.Clamp(pos.TotalSeconds, 0, SeekSlider.Maximum);
        TxtTime.Text = $"{FormatTime(pos)} / {FormatTime(dur)}";
    }

    private static string FormatTime(TimeSpan ts) =>
        ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");

    private void FlashDownloadButton(string text, bool autoReset)
    {
        BtnDownload.Content = text;
        if (autoReset)
        {
            _toastTimer.Stop();
            _toastTimer.Start();
        }
    }

    // ---- UI Events ----

    private void BtnGrid_Click(object sender, RoutedEventArgs e) => SwitchMode(swipe: false);
    private void BtnSwipe_Click(object sender, RoutedEventArgs e) => SwitchMode(swipe: true);
    private void BtnPrev_Click(object sender, RoutedEventArgs e) => PlayAtIndex(_currentIndex - 1);
    private void BtnNext_Click(object sender, RoutedEventArgs e) => PlayAtIndex(_currentIndex + 1);
    private void BtnPlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
    private void BtnFullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void Player_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => TogglePlayPause();

    private void BtnMute_Click(object sender, RoutedEventArgs e)
    {
        Player.IsMuted = !Player.IsMuted;
        BtnMute.Content = Player.IsMuted ? "🔇" : "🔊";
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Player == null) return;
        Player.Volume = e.NewValue;
        Player.IsMuted = e.NewValue <= 0.001;
        if (BtnMute != null)
            BtnMute.Content = Player.IsMuted ? "🔇" : "🔊";
    }

    private void SeekSlider_DragStart(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void SeekSlider_DragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        if (Player.NaturalDuration.HasTimeSpan)
            Player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek && Player.NaturalDuration.HasTimeSpan)
        {
            TxtTime.Text = $"{FormatTime(TimeSpan.FromSeconds(e.NewValue))} / {FormatTime(Player.NaturalDuration.TimeSpan)}";
        }
    }

    private void SwipeView_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_filteredItems.Count <= 1) return;
        var now = Environment.TickCount64;
        if (now - _lastWheelTick < 220) return;
        _lastWheelTick = now;
        PlayAtIndex(e.Delta < 0 ? _currentIndex + 1 : _currentIndex - 1);
    }

    private void SwipeView_MouseMove(object sender, MouseEventArgs e)
    {
        // Keep controls visible while interacting
        PlayerOverlay.Opacity = 1.0;
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (Player.NaturalDuration.HasTimeSpan)
            SeekSlider.Maximum = Math.Max(Player.NaturalDuration.TimeSpan.TotalSeconds, 0.1);
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        // Seamless loop or advance cleanly
        if (_filteredItems.Count > 1)
            PlayAtIndex(_currentIndex + 1);
        else
        {
            Player.Position = TimeSpan.Zero;
            Player.Play();
        }
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        MessageBox.Show(
            $"无法解码当前视频（Windows Media Foundation 不支持该编码）。\n\n{e.ErrorException.Message}",
            "DouyinLite",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void TxtInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(TxtInput.Text);
        TxtPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        BtnClearInput.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    private async void TxtInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (MediaService.TryExtractHttpUrl(TxtInput.Text, out _))
        {
            e.Handled = true;
            await StartDownloadFromInputAsync();
        }
    }

    private void BtnClearInput_Click(object sender, RoutedEventArgs e)
    {
        TxtInput.Text = "";
        TxtInput.Focus();
    }

    private async void BtnDownload_Click(object sender, RoutedEventArgs e) => await StartDownloadFromInputAsync();

    private async Task StartDownloadFromInputAsync()
    {
        if (_isDownloading) return;

        var raw = TxtInput.Text.Trim();
        if (!MediaService.TryExtractHttpUrl(raw, out var uri) || uri == null)
        {
            // Convenience: check clipboard if input box doesn't contain a URL
            if (Clipboard.ContainsText() && MediaService.TryExtractHttpUrl(Clipboard.GetText(), out var clipUri) && clipUri != null)
            {
                uri = clipUri;
                TxtInput.Text = clipUri.AbsoluteUri;
            }
            else
            {
                MessageBox.Show(
                    "请在顶部输入框粘贴视频直链（.mp4 / .webm）或抖音分享链接（https://v.douyin.com/...），再点击下载。",
                    "DouyinLite",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                TxtInput.Focus();
                return;
            }
        }

        _isDownloading = true;
        BtnDownload.IsEnabled = false;
        FlashDownloadButton("⬇ 0%", autoReset: false);

        var progress = new Progress<string>(p => BtnDownload.Content = $"⬇ {p}");
        var result = await _media.DownloadAsync(uri, _cookiesFilePath, progress, _cts.Token);

        _isDownloading = false;
        BtnDownload.IsEnabled = true;

        if (result.Ok)
        {
            FlashDownloadButton("✓ 已保存", autoReset: true);
            TxtInput.Text = "";
            ReloadLibrary(result.SavedPath);
            if (!string.IsNullOrEmpty(result.SavedPath))
                SwitchMode(swipe: true);
        }
        else
        {
            FlashDownloadButton("✗ 失败", autoReset: true);
            MessageBox.Show(result.Message, "DouyinLite 下载提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要导入的视频文件",
            Filter = "视频文件|*.mp4;*.m4v;*.mov;*.webm;*.mkv;*.avi;*.wmv|所有文件|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;
        ImportFiles(dlg.FileNames);
    }

    private void ImportFiles(IEnumerable<string> paths)
    {
        string? firstAdded = null;
        foreach (var path in paths)
        {
            var item = _media.CreateItemFromFile(path);
            if (item == null) continue;
            if (_allItems.Any(i => string.Equals(i.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase)))
            {
                firstAdded ??= item.FilePath;
                continue;
            }
            _allItems.Insert(0, item);
            firstAdded ??= item.FilePath;
            _ = _media.PopulateMetadataAsync(item, _cts.Token);
        }
        if (firstAdded != null)
        {
            ApplyFilter(firstAdded);
            SwitchMode(swipe: true);
        }
    }

    private void BtnOpenWebsite_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(OfficialDouyinUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开默认浏览器: {ex.Message}", "DouyinLite", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_media.LibraryDir);
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            UseShellExecute = false,
            ArgumentList = { _media.LibraryDir }
        });
    }

    private void BtnCookie_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "可选：手动选择 Netscape 格式 cookies.txt（仅传递给 yt-dlp，不会上传或读取浏览器数据库）",
            Filter = "Cookies 文本文件 (*.txt)|*.txt|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            _cookiesFilePath = dlg.FileName;
            BtnCookie.ToolTip = $"已指定 Cookies 文件: {Path.GetFileName(_cookiesFilePath)}（仅传递给 yt-dlp）";
            MessageBox.Show(
                $"已设置本次会话的 Cookies 文件：\n{_cookiesFilePath}\n\n仅在调用 yt-dlp 时通过 --cookies 参数传递，软件关闭后不持久化保存。",
                "DouyinLite",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: VideoItem item })
        {
            var idx = _filteredItems.IndexOf(item);
            if (idx >= 0)
            {
                _isSwipeMode = true;
                UpdateViewVisibility();
                PlayAtIndex(idx);
            }
        }
    }

    private void MenuPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: VideoItem item })
        {
            var idx = _filteredItems.IndexOf(item);
            if (idx >= 0) { SwitchMode(swipe: true); PlayAtIndex(idx); }
        }
    }

    private void MenuOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: VideoItem item } && File.Exists(item.FilePath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
                ArgumentList = { "/select,", item.FilePath }
            });
        }
    }

    private void MenuCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: VideoItem item })
            Clipboard.SetText(item.FilePath);
    }

    private void MenuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: VideoItem item }) return;
        var res = MessageBox.Show(
            $"确定永久删除文件？\n\n{item.FilePath}",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (res != MessageBoxResult.Yes) return;

        try
        {
            if (string.Equals(_currentIndex >= 0 && _currentIndex < _filteredItems.Count ? _filteredItems[_currentIndex].FilePath : "", item.FilePath, StringComparison.OrdinalIgnoreCase))
                StopPlayer();
            if (File.Exists(item.FilePath))
                File.Delete(item.FilePath);
            ReloadLibrary();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除失败: {ex.Message}", "DouyinLite", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            ImportFiles(files);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TxtInput.IsFocused) return;

        switch (e.Key)
        {
            case Key.Space:
                TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Down:
                if (_isSwipeMode && _filteredItems.Count > 0) { PlayAtIndex(_currentIndex + 1); e.Handled = true; }
                break;
            case Key.Up:
                if (_isSwipeMode && _filteredItems.Count > 0) { PlayAtIndex(_currentIndex - 1); e.Handled = true; }
                break;
            case Key.Left:
                if (_isSwipeMode && Player.NaturalDuration.HasTimeSpan)
                {
                    Player.Position = TimeSpan.FromSeconds(Math.Max(0, Player.Position.TotalSeconds - 5));
                    e.Handled = true;
                }
                break;
            case Key.Right:
                if (_isSwipeMode && Player.NaturalDuration.HasTimeSpan)
                {
                    Player.Position = TimeSpan.FromSeconds(Math.Min(Player.NaturalDuration.TimeSpan.TotalSeconds, Player.Position.TotalSeconds + 5));
                    e.Handled = true;
                }
                break;
            case Key.M:
                BtnMute_Click(sender, e);
                e.Handled = true;
                break;
            case Key.F:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Escape:
                if (_isFullscreen) { ToggleFullscreen(); e.Handled = true; }
                break;
            case Key.L when Keyboard.Modifiers == ModifierKeys.Control:
                TxtInput.Focus();
                TxtInput.SelectAll();
                e.Handled = true;
                break;
        }
    }
}
