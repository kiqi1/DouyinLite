$ErrorActionPreference = "Stop"

$installDir = Join-Path $env:LOCALAPPDATA "Programs\DouyinLite"
$exePath = Join-Path $installDir "DouyinLite.exe"
$desktopLnk = Join-Path ([Environment]::GetFolderPath("Desktop")) "DouyinLite.lnk"
$startMenuLnk = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\DouyinLite.lnk"
$regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DouyinLite"

Get-Process -Name "DouyinLite" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match "DouyinLite\\Profile" } | ForEach-Object {
  Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

Remove-Item -Path $desktopLnk -Force -ErrorAction SilentlyContinue
Remove-Item -Path $startMenuLnk -Force -ErrorAction SilentlyContinue
Remove-Item -Path $regPath -Force -ErrorAction SilentlyContinue
Remove-Item -Path $installDir -Recurse -Force -ErrorAction SilentlyContinue

Add-Type -AssemblyName System.Windows.Forms
[System.Windows.Forms.MessageBox]::Show("DouyinLite 已卸载完成。", "DouyinLite 卸载", "OK", "Information") | Out-Null
