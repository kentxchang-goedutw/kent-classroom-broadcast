# 安裝學生端（請以系統管理員身分執行）
# 最簡單用法（不需任何參數，同一區網內自動找到教師機）：
#   powershell -ExecutionPolicy Bypass -File install-student.ps1
# 可選參數：
#   -Name     自訂電腦名稱（例如 A01），會顯示在教師端座位圖；之後老師也能在教師端修改
#   -Room     教室代碼，需與教師端相同（預設 ROOM1；同一區網有多間電腦教室時才需要區分）
#   -Teacher  教師機 IP；不填則自動尋找同教室代碼的教師機
#   -Key      配對金鑰；只有教師端有設定金鑰時才需要（預設不使用）
#Requires -RunAsAdministrator
param(
    [string]$Name = "",
    [string]$Room = "ROOM1",
    [string]$Teacher = "auto",
    [string]$Key = "",
    [string]$Source = (Join-Path $PSScriptRoot "Student")
)
$ErrorActionPreference = "Stop"
$name = "ClassroomBroadcastStudent"
$dest = Join-Path $env:ProgramFiles "ClassroomBroadcast\Student"
$exe = Join-Path $dest "StudentService.exe"

if (-not (Test-Path (Join-Path $Source "StudentService.exe"))) { throw "找不到學生端程式：$Source" }

Write-Host "停止舊版…"
if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
Get-Process StudentAgent, StudentService -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host "複製檔案到 $dest …"
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $Source "*") $dest -Recurse -Force

Write-Host "寫入設定…"
$cfgArgs = @("config", "--room", $Room, "--teacher", $Teacher, "--key", $(if ($Key) { $Key } else { "-" }))
if ($Name) { $cfgArgs += @("--name", $Name) }
& $exe @cfgArgs
if ($LASTEXITCODE -ne 0) { throw "寫入設定失敗" }

if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
    New-Service -Name $name -BinaryPathName "`"$exe`"" -DisplayName "電腦教室廣播（學生端）" -StartupType Automatic `
        -Description "電腦教室廣播管理系統學生端服務。Made by 阿剛老師" | Out-Null
}
# 服務被結束時自動重新啟動
sc.exe failure $name reset= 60 actions= restart/2000/restart/2000/restart/5000 | Out-Null

Write-Host "設定防火牆…"
Get-NetFirewallRule -DisplayName "ClassroomBroadcast Student*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName "ClassroomBroadcast Student Discovery" -Direction Inbound -Program $exe -Protocol UDP -LocalPort 47802 -Action Allow -Profile Any | Out-Null

Start-Service $name
Write-Host "完成！學生端服務已啟動（教室代碼 $Room）。" -ForegroundColor Green
Write-Host "提醒：學生請使用「標準使用者」帳號登入，才無法關閉學生端服務。"
