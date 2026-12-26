# DouyinLite v3.1

**能正常登录刷抖音 + 切后台极致省电休眠 + 切回来 35ms 秒开零卡顿** 的轻量级 Windows 桌面客户端（开源、MIT 协议）。

Lightweight Windows (WPF / .NET 10 + WebView2) Douyin client with **Smart Two-Stage Eco-Suspend**: full native smoothness while watching, near-zero CPU and dramatically reduced memory in the background, and instant zero-reload resume.

---

## 实测性能（本机采集） / Benchmarks

| 场景 / State | Working Set (`WS`) | Private Bytes | CPU 行为 | 恢复延迟 |
|---|---:|---:|---|---:|
| **官方抖音桌面端 (`8.8.1`)** | 1,325.4 MB | 1,646.6 MB | 12 进程，含 guard/tray/widget | — |
| **`DouyinLite v3.0` 前台活跃 (`Active`)** | 1,127.0 MB | 1,095.8 MB | 全速硬件加速（EcoQoS 关闭） | — |
| **`DouyinLite v3.0` 最小化休眠 (`Deep Sleep`)** | **246.4 MB（↓ 78%）** | **792.8 MB** | **0.54s / 4s（较修复前 ↓ 93%）** | — |
| **`DouyinLite v3.0` 切回前台 (`Wake`)** | — | — | 无重载，原地续播视频 | **35 ms** |

- 可执行文件体积：**1.99 MB** 独立单文件（官方 **1,201.36 MB**，小 **600 倍**）。
- 进程数：**8 个**（复用系统 Edge WebView2 运行时，无 `douyin_guard` / `douyin_tray` / `douyin_widget`）。

---

## 核心特性 / Features

### 智能两段式后台休眠（核心亮点）
- **前台活跃（`●`）**：`MemoryUsageTargetLevel = Normal`、关闭 Windows EcoQoS，保证 60fps 视频播放与页内 SPA 秒切，**绝不卡顿**。
- **切出窗口 2 秒 → 软节能（`◐ 节能`）**：自动记录并暂停正在播放的视频、开启原生 **Windows Efficiency Mode (`EcoQoS`)**、提示 WebView2 回收闲置缓存，同时保留热 DOM/JS 在内存中，**切回来几乎 0ms**。
- **最小化 / 失焦 45 秒 / 点 `☾` → 深度冻结（`☾ 冻结`）**：隐藏 WebView2 视图、调用官方 `CoreWebView2.TrySuspendAsync()` 冻结渲染器与定时器、开启 EcoQoS 并清理全进程树闲置工作集。
- **切回窗口瞬间唤醒**：先解除 EcoQoS → `core.Resume()` → 恢复视图与 `Normal` 缓存 → **原地续播刚才暂停的视频帧**（无刷新、无白屏）。

### 极简无干扰界面与体验细节
- 自适应 `Grid` 顶栏（`Auto | * | Auto`），窗口缩窄绝不重叠，**无底部黑边**，全矢量图标高分屏锐利。
- 一体化分段切换 **`选看`** / **`滑动`**，当前选中模式旁自动显示 **`↻` 刷新** 按键。
- 登录后右上角自动显示**圆形真实头像**；点击弹出简洁菜单：`我的关注` / `我的主页` / `登录 / 切换账号` / **`失焦自动暂停`（双屏党可关闭）** / `立即深度休眠` / `打开下载目录`。
- **单实例防多开**：重复启动自动唤醒已有窗口，绝不双倍吃内存。
- **记忆偏好**：自动保存窗口位置、大小、最大化状态、上次模式与双屏开关（`%LOCALAPPDATA%\DouyinLite\settings.json`）。
- **增强下载体验**：一体化 `[⬇ 下载 | ▾]` 分割按钮，按 `Host + Path` 智能去重；下载中点击即可**取消**，完成后点击 **`✓ 打开`** 直接定位到文件。
- 状态胶囊（`● 绿` 活跃 / `● 黄` 节能 / `● 蓝` 冻结）点击可手动立即深度冻结。
- 内置 GitHub Actions 工作流 [`.github/workflows/release.yml`](.github/workflows/release.yml)：推送 `v*` tag 自动云端编译并上传 `DouyinLite.exe` 至 Releases。

---

## 安全与隐私 / Security & Privacy

详见 [SECURITY.md](SECURITY.md)。

- 仅使用系统官方 **Microsoft Edge WebView2** 与公开文档化的 Win32 API（`SetProcessInformation` / `EmptyWorkingSet`）。
- 无遥测上报、无广告、无后台常驻守护进程、不上传任何 Cookie 或凭证。
- 下载仅针对用户自身登录会话内加载的常规未加密 MP4/媒体流及官方下载事件，不绕过 DRM 或验证码。

---

## 从源码编译 / Build

环境要求：Windows 10/11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)、系统自带 Microsoft Edge WebView2 Runtime。

```powershell
dotnet publish -c Release -r win-x64 --no-self-contained -o ./publish
```

## 快捷键 / Shortcuts

| 按键 | 功能 |
|---|---|
| `Ctrl+L` | 聚焦搜索框 |
| `Ctrl+D` | 下载当前播放视频 |
| `F5` | 刷新当前页面 |
| 窗口右上 `☾` | 立即进入深度冻结休眠 |

## License

[MIT License](LICENSE)
