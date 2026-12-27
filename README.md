# DouyinLite

> 极简、无打扰、带**智能两段式后台休眠**与**静默自动更新**的 Windows 抖音桌面客户端（WPF / .NET 10 + WebView2，MIT 开源）。
>
> A minimal, distraction-free Windows desktop client for Douyin with Windows 11 Acrylic glass, **Smart Two-Stage Eco-Suspend**, zero-extra-RAM DMs, live-popup blocking, and **SHA-256 verified silent auto-updates**.

---

## GitHub 简介 / Repository Description

> 极简无打扰的 Windows 抖音客户端（毛玻璃标题栏、滑动/选看双模式、页内私信、搜索记录、一键下载、屏蔽直播悬浮窗、智能后台冻结、静默自动更新）。 | Minimal Windows Douyin client with Acrylic glass, Swipe/Grid modes, in-page DMs, live-popup blocking, Eco-Suspend, and SHA-256 silent auto-updates.

---

## 界面预览 / Screenshots

### 播放与滑动模式 / Player & Swipe Mode
![DouyinLite Swipe Mode](docs/screenshots/swipe-mode.png)

### 选看模式 / Grid Mode (`选看`)
![DouyinLite Grid Mode](docs/screenshots/grid-mode.png)

### 搜索页面 / Search Mode（已去除「直播」标签）
![DouyinLite Search Mode](docs/screenshots/search-mode.png)

---

## 功能清单 / Features

### 核心体验
- **Windows 11 毛玻璃融合标题栏**
  - 原生 Acrylic 毛玻璃（`DWMWA_SYSTEMBACKDROP_TYPE=3`）与圆角窗口，无双层原生标题栏按钮。
  - 四边四角无缝缩放（`4px` 纯黑边距，`Maximize` 自动归零）；仅在实际拖拽缩放（`WM_SIZING`）时暂停模糊与 DOM 清理，松手瞬间恢复，移动标题栏不闪烁。
- **双模式极简浏览**
  - **`滑动`**：直达抖音推荐竖屏流（`?recommend=1&from_nav=1`），无右侧上下切换箭头、无右侧 `60px` 黑边；再次点击红色 `滑动` 胶囊或 `↻` 快速 SPA 刷新。
  - **`选看`**：干净的三列精选卡片网格（顶部 `12px` 留白），点击即看；再次点击红色 `选看` 或 `↻` 刷新。
- **零额外内存「私信」抽屉**
  - 顶部栏聊天气泡图标复用同一个 WebView2 实例，按需懒加载唤起抖音官方右侧 `356px` 滑出式私信抽屉——零额外进程、零原版顶栏泄漏、防重入连点保护；未登录时自动回退弹出登录框。
- **官方账号登录 & 本人头像菜单**
  - 官方登录弹窗（自动唤醒 `<pace-island>` 懒加载，关闭后可再次打开），登录态隔离保存在本地 WebView2 配置目录。
  - 严格锁定本人头像节点，排除私信/通知/弹窗中的发信人头像，收到私信不再串头像；支持 `登录/注册` 退登检测。
  - 点击圆形头像弹出菜单：`我的关注`、`我的主页`、`登录 / 切换账号`、`失焦自动暂停`、`立即深度休眠`、`打开下载目录`。
- **搜索 & 最近 3 条搜索记录**
  - 顶部毛玻璃搜索框，聚焦弹出最近 3 条持久化历史记录，支持一键重搜、单独删除；`Esc` 或拖动窗口自动收起。
  - 搜 `ai` 等关键词时不会误杀视频标签或邻近按钮；搜索页自动隐藏 `直播` 标签。
- **视频下载与流列表**
  - 一体化 `[下载 | ▾]` 分割按钮：按视频 ID 优先匹配当前播放的常规未加密 MP4 视频流，也可从 `▾` 下拉列表手动选择已捕获流（按 `Host + Path` 去重）。
  - 下载中显示进度且再点取消；完成后显示 `✓ 打开`，点击直接定位文件，超时自动重置文字与提示。
  - 统一保存到 `%USERPROFILE%\Downloads\DouyinLite`。

### 节能与净化
- **智能两段式后台休眠（Eco-Suspend）**
  - **前台活跃（绿点）**：`Normal` 缓存级别，关闭 EcoQoS，播放与滑动全速流畅。
  - **切出窗口 2 秒 → 软节能（黄点）**：记录并暂停视频、开启原生 Windows **EcoQoS 效率模式**。
  - **最小化 / 失焦 45 秒 / 点击内存徽章 → 深度冻结（蓝点）**：显示 **`SleepOverlay` 提示层**（避免纯黑屏困惑）+ `TrySuspendAsync()` + 全进程树 EcoQoS + `EmptyWorkingSet`；休眠期间跳过子进程内存轮询。
  - **瞬间唤醒**：点击 `SleepOverlay` 任意处、再点内存徽章或切回窗口即可秒醒并原地续播（`_ecoGeneration` 防竞态）。
  - 双屏用户可在头像菜单关闭 **`失焦自动暂停`**（最小化仍会强制深度冻结）。
- **三层直播间弹窗与广告净化**
  - **网络层**：拦截 `/webcast/web/feed/`、`/webcast/room/`、`/webcast/im/` 返回空 JSON（不报前端错），拦截 `*.douyinliving.com` / `pull-*.douyincdn.com` 直播拉流（`204`），保留 `storage-bridge` 以维持登录态。
  - **Iframe 层**：取消非 `storage-bridge` 的 `live.douyin.com` 子框架导航。
  - **CSS / DOM 层**：屏蔽悬浮迷你直播间小窗（`mini-live`、`live-pip`、`webcast-float` 等）、左侧导航栏、网页顶栏、横排分类条、真实弹幕栏（`danmaku-container` / `danmakuInputContainer`）、`识别画面`、`听抖音`、`AI抖音` 浮标与推广卡片；清理任务采用 **`220ms` 防抖**，播放时不掉帧。
  - 屏蔽纯上报/埋点域名（`mon.zijieapi.com`、`mcs.zijieapi.com`、`log.snssdk.com`、`toblog.ctobsnssdk.com` 等）。
  - 默认允许有声自动播放（`--autoplay-policy=no-user-gesture-required`）。

### 自动更新与系统集成
- **静默后台自动更新（v3.4.0+）**
  - 启动 15 秒后及活跃期间每 6 小时静默检查 `kiqih420/DouyinLite` 最新 GitHub Release。
  - 同时校验仓库来源前缀、PE `MZ` 文件头与 **`SHA256SUMS.txt` 哈希**，全程无弹窗、不打断看视频；下次关闭软件时通过隐藏脚本原子替换（含 `.bak` 失败回滚）。
  - 如需关闭，在 `%LOCALAPPDATA%\DouyinLite\settings.json` 中设置 `"AutoUpdateEnabled": false`。
- **单实例 & 偏好记忆**：`Mutex` + `EventWaitHandle` 防多开；自动记住窗口位置、大小、最大化状态、上次模式、双屏开关、自动更新开关与最近 3 条搜索记录。

---

## 已移除功能与客观限制 / Not Included & Limitations

- **已主动移除 / 屏蔽**：
  - 直播间悬浮窗、`live.douyin.com` 独立直播页、搜索页「直播」标签
  - 商城 / 团购 / 游戏中心 / 小游戏 / 放映厅 / 短剧 / 热点榜单 / 客户端下载页
  - `AI抖音` 浮标、`问问AI` 总结卡片、`识别画面`、`听抖音`、横排分类条
  - 弹幕显示与底部弹幕输入框、右侧上下切换箭头、壁纸、充钻石、投稿管理与广告弹窗
- **客观限制**：
  - **推荐流接口偶发直播预览卡**：服务端有时仍会在滑动流里下发带「进入直播间」的预览卡（无法从客户端改服务端推荐列表），但点击进入直播间和悬浮小窗均已被拦截，滑过即可。
  - **不绕过 DRM、验证码、风控或平台访问控制**；下载仅针对你正常登录会话中已加载的常规未加密媒体流。
  - **前台内存仍有 WebView2 下限**：要稳定兼容官方登录、推荐流、搜索与私信，底层必须使用系统 Edge WebView2 内核（前台 `WS` 约 `600 MB–1.1 GB`，后台深度冻结可压至约 `246 MB`）。
  - **仅支持 Windows 10 / 11 (x64)**，不支持 macOS / Linux。
  - 无系统托盘常驻服务（关闭窗口即完全退出释放全部内存；从 GitHub Actions 自动更新拉取的 `.exe` 不带本机自签名，但会严格校验 `SHA256SUMS.txt`）。

---

## 实测参考数据（本机 Windows）

| 状态 | Working Set (`WS`) | Private Bytes | 备注 |
|---|---:|---:|---|
| 官方抖音桌面端 (`8.8.1`) | 1,325.4 MB | 1,646.6 MB | 12 进程，安装体积 **1,201.36 MB** |
| **`DouyinLite` 前台活跃 (`●`)** | 1,127.0 MB | 1,095.8 MB | 单文件 **~2.0 MB** |
| **`DouyinLite` 最小化冻结 (`●`)** | **246.4 MB（↓ 78%）** | **792.8 MB（↓ 28%）** | 4 秒 CPU 增量 **0.54s**，唤醒 **35 ms** |

---

## 配置文件 / Settings

路径：`%LOCALAPPDATA%\DouyinLite\settings.json`

| 字段 | 默认值 | 说明 |
|---|---|---|
| `AutoPauseOnBlur` | `true` | 失焦自动暂停并定时深度休眠（双屏用户可设为 `false`） |
| `AutoUpdateEnabled` | `true` | 是否在后台静默检查并更新 GitHub Release |
| `LastSwipeMode` | `true` | 上次退出时所在的模式（`滑动` / `选看`） |
| `SearchHistory` | `[]` | 最近 3 条搜索记录 |
| `Width` / `Height` / `Left` / `Top` / `IsMaximized` | — | 记忆窗口尺寸、位置与最大化状态 |

---

## 快捷键 / Shortcuts

| 按键 | 功能 |
|---|---|
| `Ctrl+L` | 聚焦搜索框并弹出最近 3 条搜索记录 |
| `Ctrl+D` | 下载当前播放视频 |
| `F5` | 快速 SPA 刷新当前页面（选看 / 滑动） |
| `Esc` | 收起搜索历史弹窗 |

---

## 环境要求与编译 / Requirements & Build

- Windows 10 / 11 (x64)
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)（Windows 11 默认自带）
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（仅自行编译需要）

```powershell
dotnet publish -c Release -r win-x64 --no-self-contained -o ./publish
```

输出单文件：`./publish/DouyinLite.exe`。

推送 `v*` 标签（例如 `v3.4.0`）时，[`.github/workflows/release.yml`](.github/workflows/release.yml) 会自动编译并发布 `DouyinLite.exe`、`SHA256SUMS.txt` 与 GitHub **Build Provenance Attestation**：

```powershell
# 校验下载文件哈希
Get-FileHash .\DouyinLite.exe -Algorithm SHA256

# 校验 GitHub 云端构建溯源（需 GitHub CLI）
gh attestation verify .\DouyinLite.exe --repo kiqih420/DouyinLite
```

---

## 更新日志与安全 / Changelog & Security

- 更新日志：[CHANGELOG.md](CHANGELOG.md)
- 安全与隐私：[SECURITY.md](SECURITY.md)（无遥测、无广告、无第三方服务端，不上传任何 Cookie 或账号信息）

## License

[MIT License](LICENSE)
