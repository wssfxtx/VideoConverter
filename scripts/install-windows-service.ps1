param(
    [string]$InstallDir = "D:\Services\ApexVideoConverter",
    [int]$Port = 8080,
    [string]$ServiceName = "ApexVideoConverter",
    [string]$DisplayName = "Apex VideoConverter Server",
    [string]$MediaRoots = ""
)

$ErrorActionPreference = "Stop"

# Verify Administrator privileges
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "[错误] 请以管理员身份运行 PowerShell 或右键“以管理员身份运行”安装脚本。" -ForegroundColor Red
    exit 1
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Write-Host "=== 1. 停止已有服务（如存在） ===" -ForegroundColor Cyan
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName -Force
        $existing.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(20))
    }
}

Write-Host "=== 2. 发布 Web.Client (WASM) 与 Web.Server 到 $InstallDir ===" -ForegroundColor Cyan
$wasmOut = Join-Path $env:TEMP "vc_wasm_publish"
if (Test-Path $wasmOut) { Remove-Item $wasmOut -Recurse -Force }
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null

dotnet publish (Join-Path $repoRoot "src\VideoConverter.Web.Client\VideoConverter.Web.Client.csproj") -c Release -o $wasmOut
if ($LASTEXITCODE -ne 0) { throw "Web.Client 发布失败" }

dotnet publish (Join-Path $repoRoot "src\VideoConverter.Web.Server\VideoConverter.Web.Server.csproj") -c Release -o $InstallDir
if ($LASTEXITCODE -ne 0) { throw "Web.Server 发布失败" }

$targetWww = Join-Path $InstallDir "wwwroot"
New-Item -ItemType Directory -Path $targetWww -Force | Out-Null
Copy-Item -Path (Join-Path $wasmOut "wwwroot\*") -Destination $targetWww -Recurse -Force
Remove-Item $wasmOut -Recurse -Force -ErrorAction SilentlyContinue

$configDir = Join-Path $InstallDir "config"
New-Item -ItemType Directory -Path $configDir -Force | Out-Null

if (-not [string]::IsNullOrWhiteSpace($MediaRoots)) {
    [Environment]::SetEnvironmentVariable("VIDEOCONVERTER_MEDIA_ROOTS", $MediaRoots, "Machine")
}

$exePath = Join-Path $InstallDir "VideoConverter.Web.Server.exe"
if (-not (Test-Path $exePath)) {
    throw "未找到可执行文件: $exePath"
}

Write-Host "=== 3. 注册 Windows 服务 [$ServiceName] ===" -ForegroundColor Cyan
if ($existing) {
    & sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

$binPathArg = "`"$exePath`" --urls http://0.0.0.0:$Port"
& sc.exe create $ServiceName binPath= $binPathArg start= auto DisplayName= $DisplayName
if ($LASTEXITCODE -ne 0) { throw "sc.exe create 失败" }

& sc.exe description $ServiceName "Apex VideoConverter 硬件加速视频转码 Web 服务端（支持重启断点/队列恢复）" | Out-Null
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/10000 | Out-Null

Write-Host "=== 4. 放行防火墙端口 $Port 并启动服务 ===" -ForegroundColor Cyan
$fwName = "ApexVideoConverter-$Port"
if (-not (Get-NetFirewallRule -DisplayName $fwName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName $fwName -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
}

Start-Service -Name $ServiceName
Start-Sleep -Seconds 2
Get-Service -Name $ServiceName | Format-Table Name, Status, StartType -AutoSize

Write-Host "安装并启动完成！访问地址: http://localhost:$Port （配置与队列持久化目录: $configDir）" -ForegroundColor Green
