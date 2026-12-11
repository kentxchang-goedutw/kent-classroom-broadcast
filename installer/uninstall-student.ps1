# 移除學生端（請以系統管理員身分執行）
#Requires -RunAsAdministrator
$name = "ClassroomBroadcastStudent"
if (Get-Service $name -ErrorAction SilentlyContinue) {
    Stop-Service $name -Force -ErrorAction SilentlyContinue   # 停止時會自動解除網路/USB 限制
    Start-Sleep 3
    sc.exe delete $name | Out-Null
}
Get-Process StudentAgent, StudentService -ErrorAction SilentlyContinue | Stop-Process -Force
Get-NetFirewallRule -DisplayName "ClassroomBroadcast*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Remove-Item (Join-Path $env:ProgramFiles "ClassroomBroadcast\Student") -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:ProgramData "ClassroomBroadcast") -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "學生端已移除。" -ForegroundColor Green
