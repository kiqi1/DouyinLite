# Changelog / 更新日志

## v3.4.0 (2026-12-27)

### 中文
#### 新增
- **静默后台自动更新（SHA-256 校验）**：
  - 启动 15 秒后及运行期间每 6 小时静默检查 `kiqih420/DouyinLite` 最新 GitHub Release；
  - 发现新版本后在后台下载 `DouyinLite.exe` 与 `SHA256SUMS.txt`（严格校验仓库来源前缀、PE `MZ` 文件头与 SHA-256 哈希，任一不符立即放弃并清理）；
  - 全程零弹窗、零打断，验证通过的版本会在下次关闭软件时由隐藏辅助脚本原子替换（含 `.bak` 回滚保护），再次打开即为最新版；
  - 可在 `%LOCALAPPDATA%\DouyinLite\settings.json` 中将 `"AutoUpdateEnabled"` 设为 `false` 关闭自动更新。

### English
#### Added
- **Silent background auto-updater (SHA-256 verified)**:
  - Quietly checks `kiqih420/DouyinLite` latest GitHub Release 15s after launch and every 6 hours while active;
  - Downloads both `DouyinLite.exe` and `SHA256SUMS.txt`, strictly verifying repository origin prefix, PE `MZ` header, and SHA-256 checksum before staging;
  - Zero popups and zero mid-session interruptions — swaps the binary atomically on exit (with `.bak` rollback safety) so the next launch is automatically updated;
  - Set `"AutoUpdateEnabled": false` in `%LOCALAPPDATA%\DouyinLite\settings.json` to opt out.

---

## v3.3.0 (2026-12-27)

### 中文
#### 新增
- **零额外内存「私信」按钮**：顶部栏新增私信图标，复用同一个 WebView2 实例直接唤起抖音官方右侧 `356px` 滑出式私信抽屉（通过唤醒 `<pace-island>` 两级 `onMouseEnter` 懒加载并触发 React `onClick`），不新增进程、不泄漏原版顶栏。
- **深度休眠提示层 (`SleepOverlay`)**：手动点击内存徽章或进入深度休眠时展示“已进入深度休眠 · 点击任意处秒速恢复”，消除纯黑屏困惑；再次点击内存徽章或提示层即可直接唤醒。

#### 修复
- **屏蔽直播间悬浮窗与直播流推送**：
  - 网络层拦截 `/webcast/web/feed/`、`/webcast/room/`、`/webcast/im/`（返回空 JSON，避免前端报错），并拦截 `*.douyinliving.com`、`pull-*.douyincdn.com` 直播拉流（返回 `204`），保留 `storage-bridge` 以维持登录态；
  - `FrameNavigationStarting` 阻断非 `storage-bridge` 的 `live.douyin.com` 子框架导航；
  - CSS/JS 屏蔽悬浮迷你直播小窗（`mini-live`、`live-pip`、`webcast-float` 等）并暂停其视频。
- **收到私信时头像串成对方头像**：`RefreshUserAvatarAsync` 改为严格匹配本人头像节点（`a[href*="/user/self"] img`、`[data-e2e="user-avatar"] img`、`[data-e2e="douyin-header-avatar"] img`），排除消息/通知/弹窗容器，兜底改为取最右侧头像；同时补充 `登录/注册` 退登检测、请求头 `User-Agent`/`Referer`、防重入锁及 `MemoryStream` 释放。
- **界面清理与对齐**：
  - 彻底隐藏真实弹幕栏（`[data-e2e="danmaku-container"]`、`.danmakuContainer`、`.danmakuInputContainer`）和左下角「识别画面」按钮，解决底部进度条与控件拥挤问题；
  - 隐藏右侧上下切换箭头（`^ v`）并强制将 `[data-e2e="slideList"]` 的 `padding-right`/`padding-left` 归零，消除右侧 `60px` 黑边（实测 `rightGap=0px`）；
  - 隐藏搜索页顶栏「直播」标签，为「选看」/「搜索」页增加 `12px` 顶部留白，并固定作者头像容器最小尺寸（`42x42`）防止红色 `+` 塌陷贴到点赞心形上。
- **窗口缩放与流畅度**：
  - 为 `WebView2` 四周增加 `4px` 无缝纯黑缩放边距并将 `ResizeBorderThickness` 调至 `8`，四边四角均可拖拽拉长/缩放（最大化时自动归零）；
  - `WndProc` 仅在实际缩放（`WM_SIZING`）时暂停 Acrylic 重模糊与 DOM 清理，拖动标题栏不再闪烁；松手（`WM_EXITSIZEMOVE`）自动恢复并补跑一次清理；移窗/拖动时自动收起搜索历史弹窗。
- **11 项代码审计修复**：
  - `MutationObserver` 改为 `220ms` 防抖，避免每帧全页扫描强制回流；
  - 移除对纯 `'AI'` 文本的误杀规则，防止搜索 `ai` 时误隐藏视频标签与邻近按钮；
  - 引入显式 `_activeTab` 字段修复「选看」内打开 `modal_id=` 后刷新按钮刷错页面的问题，并完善 `?recommend=1` / `/follow` / `/user/` 状态同步；
  - `F5` 改为快速 SPA 刷新；重置下载按钮提示文本；为私信按钮增加防重入锁并在找不到入口时回退打开登录框；`BtnLogin_Click` 优先限定在 `#douyin-header` 内并唤醒 `<pace-island>`；
  - 深度休眠期间跳过 `_ramTimer` 子进程轮询，统一 `using` 释放 `Process.GetCurrentProcess()`，修复 `App.OnExit` 后台监听线程退出竞态并解绑 `WndProc`；移除残留死类 `.dy-lite-switching-swipe`。

---

### English
#### Added
- **Zero-extra-RAM Direct Messages button**: Added a DM button in the top bar that lazy-hydrates Douyin's `<pace-island>` and invokes React `onClick` to toggle the native `356px` slide-in IM drawer inside the same WebView2 instance (no extra processes, no leaked native header).
- **Deep-sleep overlay (`SleepOverlay`)**: Displays a clear frosted status screen (`已进入深度休眠 · 点击任意处秒速恢复`) during DeepSleep; clicking either the overlay or the memory pill wakes instantly.

#### Fixed
- **Blocked floating live-room popups & live push streams**:
  - Intercepted `/webcast/web/feed/`, `/webcast/room/`, and `/webcast/im/` (returns empty JSON `200`) and `*.douyinliving.com` / `pull-*.douyincdn.com` streams (`204`), keeping `storage-bridge` intact for session cookies;
  - Cancelled non-`storage-bridge` `live.douyin.com` subframe navigations in `FrameNavigationStarting`;
  - Hidden floating mini live-room / PiP popups via CSS & JS and paused any video inside them.
- **Top-right avatar hijacked by DM sender**: Strictly targeted the signed-in user's own avatar and excluded IM/notice/popover containers (taking the rightmost match as fallback), plus added `登录/注册` logout detection, `User-Agent`/`Referer` headers, re-entrancy lock, and `MemoryStream` disposal.
- **UI cleanup & alignment**:
  - Hidden the real bottom danmaku bar (`[data-e2e="danmaku-container"]`, `.danmakuContainer`, `.danmakuInputContainer`) and the `识别画面` button;
  - Hidden the right-side up/down switch arrows and forced `padding-right: 0px` on `[data-e2e="slideList"]` (`rightGap=0px`);
  - Hidden the `直播` tab in search, added `12px` top padding to grid/search pages, and stabilized `[data-e2e="video-avatar"]` (`42x42` min-size).
- **Window resizing & performance**:
  - Added a `4px` seamless resize gutter around the `WebView2` `HwndHost` (`ResizeBorderThickness="8"`, zeroed when maximized) so all edges and corners resize smoothly;
  - Paused Acrylic blur & DOM cleaning only during active resize (`WM_SIZING`), restored + re-cleaned on `WM_EXITSIZEMOVE`, and dismissed the search history popup on move.
- **11 audited bugs resolved**: `220ms` `MutationObserver` debounce, removed bare `'AI'` false-positive rule, explicit `_activeTab` tracking + `SyncActiveTab` fixes, `F5` fast SPA refresh, IM/login re-entrancy & `<pace-island>` hydration, download tooltip reset, pause `_ramTimer` during deep sleep, `using` disposal for `Process.GetCurrentProcess()`, `App.OnExit` listener shutdown safety, `RemoveHook(WndProc)`, and removed dead `.dy-lite-switching-swipe` class toggles.

---

## v3.2.0 (2026-12-27)
- **Windows 11 Acrylic 毛玻璃融合标题栏**（`DWMWA_SYSTEMBACKDROP_TYPE=3`）与精简视觉层级；
- 修复 `WindowStyle="None"` + `DWMWA_WINDOW_CORNER_PREFERENCE=2` 消除双层原生标题栏按钮；
- 修复关闭登录弹窗后无法再次打开的问题（改用 `textContent` 替代 `visibility: hidden` 下返回空的 `innerText`）；
- 更新仓库地址为 `kiqih420/DouyinLite`。

## v3.1.3 (2026-12-27)
- 更换为 7 尺寸高清圆角青/粉播放键图标 `app.ico`。

## v3.1.2 (2026-12-25)
- 移除竖滑播放器圆角缝隙并保留原生布局内边距，避免底部溢出；
- 增加 GitHub Actions `SHA256SUMS.txt` 与构建来源证明（Build Provenance Attestation）；
- 完善中英文 README（支持/不支持功能说明）与仓库描述。

## v3.1.1 / v3.1.0 (2026-12-25)
- 修复搜索历史弹窗抢占焦点问题；
- 移除透明遮罩黑屏类并增加 `_ecoGeneration` 竞态保护，杜绝切回黑屏。
