param(
    [string]$ServiceName = "ApexVideoConverter"
)

$ErrorActionPreference = "Stop"

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "[错误] 请以管理员身份运行 PowerShell 或右键“以管理员身份运行”卸载脚本。" -ForegroundColor Red
    exit 1
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $existing) {
    Write-Host "未找到 Windows 服务 [$ServiceName]，无需卸载。" -ForegroundColor Yellow
    exit 0
}

if ($existing.Status -ne "Stopped") {
    Write-Host "正在停止服务 [$ServiceName]..." -ForegroundColor Cyan
    Stop-Service -Name $ServiceName -Force
    $existing.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(20))
}

& sc.exe delete $ServiceName
if ($LASTEXITCODE -ne 0) { throw "卸载服务失败" }

Write-Host "Windows 服务 [$ServiceName] 已成功停止并卸载（配置与队列数据文件已保留）。" -ForegroundColor Green
