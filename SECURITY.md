# Security Policy

## Design Principles

DouyinLite v3.0 is built to be transparent, safe, and auditable:

- **Official runtime & APIs only**: Uses Microsoft Edge WebView2 (`CoreWebView2.TrySuspendAsync`, `MemoryUsageTargetLevel`) and documented Win32 power-throttling APIs (`SetProcessInformation` with `ProcessPowerThrottling` / EcoQoS).
- **No credential scraping or exfiltration**: Official login runs strictly inside the isolated local WebView2 profile (`%LOCALAPPDATA%\DouyinLite\Profile`). Nothing is sent to third-party servers.
- **Strict URL & path validation**: Downloads only accept `http://` / `https://` URLs and sanitize target filenames within `%USERPROFILE%\Downloads\DouyinLite`.
- **Safe process launching**: External folder launches use `ProcessStartInfo.ArgumentList` with `UseShellExecute = false`.
- **No telemetry, ads, or background daemons**: Zero analytics, zero update checkers, zero guard/tray services.
- **No DRM, CAPTCHA, or access-control bypass**: Media capture applies only to standard unencrypted streams already loaded by the user's own session.

## Reporting a Vulnerability

Please report security issues privately through the GitHub repository's **Security** tab.
