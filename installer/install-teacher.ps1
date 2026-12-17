# 安裝教師端（請以系統管理員身分執行）
# 用法：powershell -ExecutionPolicy Bypass -File install-teacher.ps1
#Requires -RunAsAdministrator
param([string]$Source = (Join-Path $PSScriptRoot "Teacher"))
$ErrorActionPreference = "Stop"
$dest = Join-Path $env:ProgramFiles "ClassroomBroadcast\Teacher"
$exe = Join-Path $dest "TeacherConsole.exe"
if (-not (Test-Path (Join-Path $Source "TeacherConsole.exe"))) { throw "找不到教師端程式：$Source" }

Get-Process TeacherConsole -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $Source "*") $dest -Recurse -Force

Write-Host "設定防火牆（控制埠 47800、檔案埠 47801、iPad 交作業 47803）…"
Get-NetFirewallRule -DisplayName "ClassroomBroadcast Teacher*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName "ClassroomBroadcast Teacher" -Direction Inbound -Program $exe -Protocol TCP -LocalPort 47800,47801,47803 -Action Allow -Profile Any | Out-Null

Write-Host "建立捷徑…"
$shell = New-Object -ComObject WScript.Shell
foreach ($dir in @([Environment]::GetFolderPath("CommonDesktopDirectory"), (Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"))) {
    $lnk = $shell.CreateShortcut((Join-Path $dir "電腦教室廣播（教師端）.lnk"))
    $lnk.TargetPath = $exe; $lnk.WorkingDirectory = $dest; $lnk.Save()
}
Write-Host "完成！請從桌面捷徑開啟「電腦教室廣播（教師端）」。" -ForegroundColor Green
Write-Host "學生端安裝後會自動出現在座位圖上，不需要配對金鑰（需要時可在「設定 → 系統設定」啟用）。"
