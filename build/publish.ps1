# 發佈：產生可直接安裝的教師端與學生端（內含 .NET 執行環境，目標電腦不需另裝任何程式）
# 用法：powershell -ExecutionPolicy Bypass -File build\publish.ps1
param([string]$Out = (Join-Path $PSScriptRoot "..\dist"))
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
$common = @("-c", "Release", "-r", "win-x64", "--self-contained", "true", "-p:DebugType=None", "-p:DebugSymbols=false", "-nologo", "-v", "q")

Write-Host "發佈教師端…"
dotnet publish (Join-Path $root "src\Teacher.App") @common -o (Join-Path $Out "Teacher")
Write-Host "發佈學生端…"
dotnet publish (Join-Path $root "src\Student.Service") @common -o (Join-Path $Out "Student")
dotnet publish (Join-Path $root "src\Student.Agent") @common -o (Join-Path $Out "Student")

Copy-Item (Join-Path $root "LICENSE") (Join-Path $Out "Teacher")
Copy-Item (Join-Path $root "LICENSE") (Join-Path $Out "Student")
Copy-Item (Join-Path $root "installer\*.ps1") $Out
Copy-Item (Join-Path $root "README.md") $Out

# 雙擊安裝檔：先建置移除程式（Uninstall.exe）放進程式資料夾，再把整個資料夾包進安裝檔
Add-Type -AssemblyName System.IO.Compression.FileSystem
$setup = Join-Path $root "installer\Setup"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("cb-setup-" + [guid]::NewGuid().ToString("N"))
foreach ($r in @(@{ Role = "Teacher"; Name = "教師端" }, @{ Role = "Student"; Name = "學生端" })) {
    Write-Host "建置$($r.Name)安裝檔…"
    $role = $r.Role
    dotnet build $setup -c Release -nologo -v q "-p:Role=$role" "-p:AssemblyName=Uninstall" -o (Join-Path $tmp "uninst-$role")
    if ($LASTEXITCODE -ne 0) { throw "建置移除程式失敗" }
    Copy-Item (Join-Path $tmp "uninst-$role\Uninstall.exe") (Join-Path $Out $role)
    $zip = Join-Path $tmp "$role.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $Out $role), $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    dotnet build $setup -c Release -nologo -v q "-p:Role=$role" "-p:Payload=$zip" -o (Join-Path $tmp "setup-$role")
    if ($LASTEXITCODE -ne 0) { throw "建置安裝檔失敗" }
    Copy-Item (Join-Path $tmp "setup-$role\Setup$role.exe") (Join-Path $Out "電腦教室廣播-$($r.Name)安裝.exe")
}
Remove-Item $tmp -Recurse -Force

Compress-Archive -Path (Join-Path $Out "Student\*") -DestinationPath (Join-Path $Out "Student.zip")
Write-Host "完成：$((Resolve-Path $Out).Path)"
Write-Host "  電腦教室廣播-教師端安裝.exe   雙擊安裝教師端"
Write-Host "  電腦教室廣播-學生端安裝.exe   雙擊安裝學生端（每台學生電腦）"
Write-Host "  Teacher\ Student\ *.ps1       以腳本安裝（大量佈署用）"
Write-Host "  Student.zip                  自動更新用：教師端「設定 → 更新學生端程式」選這個檔案"
