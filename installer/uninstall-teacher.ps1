# 移除教師端（請以系統管理員身分執行；教師的設定與作業資料夾會保留）
#Requires -RunAsAdministrator
Get-Process TeacherConsole -ErrorAction SilentlyContinue | Stop-Process -Force
Get-NetFirewallRule -DisplayName "ClassroomBroadcast Teacher*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Remove-Item (Join-Path $env:ProgramFiles "ClassroomBroadcast\Teacher") -Recurse -Force -ErrorAction SilentlyContinue
foreach ($dir in @([Environment]::GetFolderPath("CommonDesktopDirectory"), (Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"))) {
    Remove-Item (Join-Path $dir "電腦教室廣播（教師端）.lnk") -ErrorAction SilentlyContinue
}
Write-Host "教師端已移除（設定保留在 %AppData%\ClassroomBroadcast）。" -ForegroundColor Green
