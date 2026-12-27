# DouyinLite

> 极简、无打扰、带**智能两段式后台休眠**的 Windows 抖音桌面客户端（WPF / .NET 10 + WebView2，MIT 开源）。
>
> A minimal, distraction-free Windows desktop client for Douyin with **Smart Two-Stage Eco-Suspend**: full smoothness in the foreground, ultra-low CPU & trimmed RAM in the background, and instant zero-reload resume.

---

## GitHub 简介（建议直接填到 Repository Description）

> 极简无打扰的 Windows 抖音客户端（滑动/选看双模式、搜索记录、一键下载、智能后台冻结；去广告/AI/直播/侧边栏）。 | Minimal Windows Douyin client with Swipe & Grid views, search history, one-click download, and smart Eco-Suspend.

---

## 能用什么功能 / What Works

- **双模式极简浏览**
  - **`滑动`**：直达抖音推荐竖屏流（`?recommend=1&from_nav=1`），滚轮 / 方向键流畅刷视频；**再次点击红色 `滑动` 胶囊或 `↻` 即可快速刷新**。
  - **`选看`**：干净的三列精选卡片网格，点击任意视频即看；再次点击红色 `选看` 或 `↻` 刷新。
- **官方账号登录 & 头像菜单**
  - 使用官方抖音登录弹窗（隔离保存在本地 WebView2 配置目录，绝不窃取或上传任何凭证）。
  - 登录后右上角自动显示**圆形真实头像**，点击弹出菜单：`我的关注`、`我的主页`、`登录 / 切换账号`、`失焦自动暂停`、`立即深度休眠`、`打开下载目录`。
- **搜索 & 最近 3 条搜索记录**
  - 顶部搜索框支持关键词搜索，点击搜索框自动弹出**最近 3 条持久化历史记录**，支持一键重搜和单独删除（`Esc` 收起）。
- **视频下载与流列表**
  - 一体化 `[下载 | ▾]` 分割按钮：支持直接下载当前播放的常规未加密 MP4 视频流，也可从 `▾` 下拉列表选择已捕获视频（按 `Host + Path` 去重）。
  - 下载中显示进度且**再点一次即可取消**；完成后显示 `✓ 打开`，点击直接打开资源管理器并高亮定位文件。
  - 接管网页内触发的官方下载事件，统一保存到 `%USERPROFILE%\Downloads\DouyinLite`。
- **智能两段式后台休眠（核心特性）**
  - **前台活跃（绿点）**：`MemoryUsageTargetLevel = Normal`，关闭 EcoQoS，视频与切换全速流畅。
  - **切出窗口 2 秒 → 软节能（黄点）**：自动记录并暂停视频、开启原生 Windows **EcoQoS 效率模式**、释放闲置缓存，切回零卡顿。
  - **最小化 / 失焦 45 秒 / 点击状态胶囊 → 深度冻结（蓝点）**：隐藏视图 + `CoreWebView2.TrySuspendAsync()` + 全进程树 EcoQoS + `EmptyWorkingSet`。
  - **切回窗口瞬间唤醒**：通过状态机版本号（`_ecoGeneration`）防竞态，解除 EcoQoS → `Resume()` → 恢复视图并原地续播，避免黑屏与重载。
  - 支持在头像菜单关闭 **`失焦自动暂停`**（方便双屏用户副屏常看；最小化时仍会强制深度冻结）。
- **界面净化 & 体验细节**
  - 自动隐藏左侧导航栏、网页顶栏（充钻石/壁纸/投稿/客户端）、横排分类条、推广/广告卡片、**`AI抖音`** 浮标、**`问问AI智能总结内容`** 横幅、弹幕入口、`听抖音`、`点击推荐`、`消息` 气泡与下载弹窗。
  - 默认允许有声自动播放（`--autoplay-policy=no-user-gesture-required`），避免首次启动默认静音。
  - 屏蔽纯上报/埋点域名（`mon.zijieapi.com`、`mcs.zijieapi.com`、`log.snssdk.com`、`toblog.ctobsnssdk.com` 等）。
  - **单实例防多开**（`Mutex` + `EventWaitHandle`），重复启动自动唤醒已有窗口。
  - **记忆偏好**：自动保存窗口位置、大小、最大化状态、上次模式、双屏开关与最近 3 条搜索记录（`%LOCALAPPDATA%\DouyinLite\settings.json`）。
  - 全局暗色 UI 主题（含 `ToolTip`、`ContextMenu`、`MenuItem`、分隔线、焦点描边与矢量图标）。

---

## 不能用 / 已刻意移除的功能 / Not Included & Limitations

- **不支持 / 已主动移除**：
  - 直播（`live.douyin.com`）与直播中卡片
  - 商城 / 团购 / 游戏中心 / 小游戏 / 放映厅 / 短剧 / 热点榜单 / 客户端下载页
  - `AI抖音` 浮标、`问问AI` 搜索总结卡片
  - 横排分类筛选条（公开课/游戏/影视/音乐/二次元等）
  - 弹幕显示与发送入口、壁纸、充钻石、消息/通知角标、投稿管理后台
  - 广告推广卡片与客户端下载引导弹窗
- **技术与合规边界（客观局限）**：
  - **不绕过 DRM、验证码、风控或平台访问控制**；视频下载仅针对你本人正常登录会话中已加载的常规未加密 MP4/媒体流。
  - **前台活跃内存仍有 Chromium 内核下限**：因为必须通过系统 Edge WebView2 渲染 `www.douyin.com` 才能保证官方登录、实时推荐流与搜索稳定可用，前台渲染活跃时 `WS` 约 **600 MB–1.1 GB**（取决于页面缓存与视频分辨率）；但在**后台/最小化深度冻结**状态下可大幅降到约 **246 MB**（CPU 显著趋近静止）。
  - **无自动更新器、无常驻守护进程、无系统托盘后台服务**（关闭窗口即完全退出释放全部内存）。
  - **仅支持 Windows 10 / 11 (x64)**，不支持 macOS / Linux。

---

## 实测参考数据（本机 Windows 采集）

| 状态 | Working Set (`WS`) | Private Bytes | 备注 |
|---|---:|---:|---|
| 官方抖音桌面端 (`8.8.1`) | 1,325.4 MB | 1,646.6 MB | 12 进程，安装体积 **1,201.36 MB** |
| **`DouyinLite` 前台活跃 (`●`)** | 1,127.0 MB | 1,095.8 MB | 8 进程，单文件 **~2.0 MB** |
| **`DouyinLite` 最小化冻结 (`●`)** | **246.4 MB（↓ 78%）** | **792.8 MB（↓ 28%）** | 4 秒 CPU 增量 **0.54s**，唤醒 **35 ms** |

---

## 环境要求与编译 / Requirements & Build

- Windows 10 / 11 (x64)
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)（Windows 11 默认自带）
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（仅自行编译需要）

```powershell
dotnet publish -c Release -r win-x64 --no-self-contained -o ./publish
```

输出单文件：`./publish/DouyinLite.exe`（约 **2.0 MB**）。

仓库已配置 [`.github/workflows/release.yml`](.github/workflows/release.yml)：推送 `v*` 标签（例如 `v3.1.1`）时，GitHub Actions 会自动云端编译并上传 `DouyinLite.exe` 与 `SHA256SUMS.txt` 到 Releases，同时生成 GitHub 官方 **Build Provenance Attestation** 构建溯源证明：

```powershell
# 校验下载文件哈希
Get-FileHash .\DouyinLite.exe -Algorithm SHA256

# 校验 GitHub 云端构建溯源（需 GitHub CLI）
gh attestation verify .\DouyinLite.exe --repo kiqih420/DouyinLite
```

---

## 快捷键 / Shortcuts

| 按键 | 功能 |
|---|---|
| `Ctrl+L` | 聚焦搜索框并弹出最近 3 条搜索记录 |
| `Ctrl+D` | 下载当前播放视频 |
| `F5` | 刷新当前页面 |
| `Esc` | 收起搜索历史弹窗 |

---

## 安全与隐私 / Security & Privacy

详见 [SECURITY.md](SECURITY.md)。无遥测、无广告、无第三方服务端、不上传任何 Cookie 或账号信息，所有数据仅保存在本机。

## License

[MIT License](LICENSE)
