# Security Policy

## Design Principles

DouyinLite v2.0 is built to be minimal, auditable, and safe by default:

- **Zero browser engine**: No Chromium, Electron, or WebView2 runtime is embedded or launched.
- **Zero NuGet dependencies**: Built purely on the official .NET 10 Windows Desktop (WPF) runtime.
- **No command injection**: External tools (`yt-dlp`, `ffmpeg`, `ffprobe`, `explorer.exe`) are invoked strictly via `ProcessStartInfo.ArgumentList` with `UseShellExecute = false` and `--` end-of-options delimiters.
- **Strict URL validation**: Only `http://` and `https://` URLs are accepted for downloads and default-browser links.
- **Path sanitization**: Downloaded filenames are stripped to safe basename characters and confined to `%USERPROFILE%\Downloads\DouyinLite`.
- **No credential scraping**: The app never reads browser password or cookie databases. An optional Netscape `cookies.txt` file can be explicitly selected by the user per session and is passed only to `yt-dlp --cookies` in memory without persisting it.
- **No telemetry, ads, or background daemons**: Zero network requests are sent except user-initiated downloads.
- **No DRM/CAPTCHA/access-control bypass**: DouyinLite does not circumvent DRM, anti-bot gates, or platform access controls.

## Reporting a Vulnerability

If you find a security issue, please open a private security advisory in the GitHub repository's **Security** tab instead of posting sensitive exploit details publicly.
