# DouyinLite v2.0

极简、零浏览器内核、安全可审计的 Windows 原生短视频播放器与下载工具（开源、MIT 协议）。

Ultra-lightweight, zero-browser, auditable native Windows (WPF / .NET 10) short-video player and link downloader.

---

## 为什么做 v2.0？ / Why v2.0?

任何套壳浏览器方案（Electron、CEF、WebView2）只要加载 `www.douyin.com`，底层 `renderer + gpu-process` 都会吃掉 **~800 MB – 1.3 GB** 内存。  
**DouyinLite v2.0 彻底移除 Chromium / Electron / WebView2**，纯 .NET 10 WPF + Windows Media Foundation 硬件解码实现：

| 指标 | 官方抖音桌面端 (`8.8.1`) | 旧 WebView2 套壳版 | **DouyinLite v2.0（纯原生）** |
|---|---:|---:|---:|
| **磁盘体积** | 1,201.36 MB | 1.98 MB（+166 MB 缓存） | **0.22 MB（221.2 KB）** |
| **进程数** | 12 | 8 | **1** |
| **Working Set（工作集）** | 1,325.4 MB | 954.8 MB | **118.0 MB** |
| **Private Bytes（真实提交）** | 1,646.6 MB | 1,359.0 MB | **67.9 MB（降低 95.9%）** |
| **第三方 NuGet 依赖** | — | WebView2 SDK | **0** |
| **后台守护/遥测进程** | guard / tray / widget | 无 | **无** |

> 以上数据在 Windows + .NET 10 实机启动状态下采集。

---

## 核心功能 / Features

- **仅保留两个核心视图**：
  - **`选看`**：简洁多列卡片网格（支持 `ffmpeg` 自动生成并缓存缩略图与时长）。
  - **`滑动`**：无黑边全屏竖屏播放器，支持 **滚轮 / `↑ ↓` 切换**、`Space` 播放/暂停、`← →` 快退快进、`M` 静音、`F` 全屏。
- **即时搜索与链接下载**：
  - 输入关键词：毫秒级过滤本地视频库。
  - 粘贴 `.mp4` / `.webm` 等直链：内置 `HttpClient` 流式下载并显示进度。
  - 粘贴抖音分享链接（如 `https://v.douyin.com/...`）：调用用户本地安装的可选开源工具 **`yt-dlp`** 下载（不内置任何第三方二进制）。
- **本地导入与拖拽**：支持多选导入或直接把视频文件拖进窗口。
- **安全打开官网**：`官网` 按钮直接调用系统默认浏览器访问 `https://www.douyin.com/`，不在本软件内嵌或存储任何账号密码。

---

## 安全与隐私 / Security & Privacy

详见 [SECURITY.md](SECURITY.md)。核心承诺：

- **零 NuGet 依赖**、**零内嵌浏览器**、**零遥测上报**、**零后台常驻进程**。
- 所有外部工具调用严格使用 `ProcessStartInfo.ArgumentList` + `UseShellExecute = false` + `--` 参数终止符，杜绝命令注入。
- 严格校验 `http://` / `https://` 协议与文件名清洗，防止路径穿越。
- **绝不读取浏览器密码或 Cookie 数据库**；如需解析登录态链接，可点击 `🔑` 手动临时选择一次 Netscape 格式 `cookies.txt`，仅在内存中传给 `yt-dlp --cookies`，关闭软件即丢弃。
- **不绕过 DRM、验证码或平台访问控制**。

---

## 环境要求与编译 / Requirements & Build

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（运行时需 `Microsoft.WindowsDesktop.App 10.0`）
- 可选工具（按需通过 winget 安装）：
  ```powershell
  winget install yt-dlp.yt-dlp     # 解析网页/分享链接
  winget install Gyan.FFmpeg       # 自动生成缩略图与视频时长
  ```

### 从源码编译

```powershell
dotnet publish -c Release -r win-x64 --no-self-contained -o ./publish
```

输出文件：`./publish/DouyinLite.exe`（约 **221 KB** 独立单文件，无需附带 DLL）。

---

## 快捷键 / Shortcuts

| 按键 | 功能 |
|---|---|
| `滚轮` / `↑` `↓` | 切换上一个 / 下一个视频（滑动模式） |
| `Space` | 播放 / 暂停 |
| `←` `→` | 快退 / 快进 5 秒 |
| `M` | 静音切换 |
| `F` / `Esc` | 全屏切换 / 退出全屏 |
| `Ctrl+L` | 聚焦顶部搜索 / 链接输入框 |

---

## 上传到 GitHub / Publishing to GitHub

本仓库已包含 `.gitignore`（排除 `bin/`、`obj/`、`publish/`、`*.exe`、`cookies.txt`）、`LICENSE`（MIT）和 `SECURITY.md`。创建好空 GitHub 仓库后执行：

```powershell
git remote add origin https://github.com/<你的用户名>/<仓库名>.git
git branch -M main
git push -u origin main
```

## License

[MIT License](LICENSE)
