# ⚡ APEX VIDEO TRANSLATOR (VideoConverter)

<p align="center">
  <strong>基于 .NET 10 + Avalonia UI 的跨平台智能视频转码工作台</strong><br/>
  一套代码同时覆盖 <b>Windows 桌面端（本机引擎 + 远程服务器双模式）</b>、<b>Android 原生 App</b>、<b>Windows 系统服务</b> 与 <b>Linux Docker + WebAssembly (WASM) 网页端</b>，支持硬件加速自动探测、FFmpeg 自动下载、多服务器 Samba 挂载及重启断点续传。
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Avalonia%20UI-12.1.6-8B5CF6" alt="Avalonia 12" />
  <img src="https://img.shields.io/badge/Android-API%2024~35-3DDC84?logo=android" alt="Android" />
  <img src="https://img.shields.io/badge/WebAssembly-Avalonia.Browser-0284C7" alt="WASM" />
  <img src="https://img.shields.io/badge/Docker-Linux%20x64%2Farm64-2496ED?logo=docker" alt="Docker" />
  <img src="https://img.shields.io/badge/Samba-SMB2%2F3%20Client-10B981" alt="SMBLibrary" />
</p>

---

## 📖 目录

- [项目简介](#-项目简介)
- [核心特性](#-核心特性)
- [系统架构](#-系统架构)
- [目录结构](#-目录结构)
- [快速部署与运行](#-快速部署与运行)
  - [最新发布包 v1.0.2](#最新发布包-v102)
  - [方式一：Docker Hub 镜像一键安装（推荐）](#方式一docker-hub-镜像一键安装推荐)
  - [方式二：本地源码构建 Docker 镜像](#方式二本地源码构建-docker-镜像)
  - [方式三：Windows 桌面 GUI 客户端（本机 + 远程双模式）](#方式三windows-桌面-gui-客户端本机--远程双模式)
  - [方式四：注册为 Windows 系统服务（开机自启后台运行）](#方式四注册为-windows-系统服务开机自启后台运行)
  - [方式五：Android 原生 App 打包与安装](#方式五android-原生-app-打包与安装)
  - [方式六：Linux / macOS 桌面单文件程序](#方式六linux--macos-桌面单文件程序)
  - [方式七：本地调试运行 Web WASM 版本](#方式七本地调试运行-web-wasm-版本)
- [操作说明](#-操作说明)
  - [1. 参数配置面板说明](#1-参数配置面板说明)
  - [2. 三种视频导入方式（Mode C + Samba）](#2-三种视频导入方式mode-c--samba)
  - [3. 多服务器管理与切换（桌面端 / 安卓端）](#3-多服务器管理与切换桌面端--安卓端)
  - [4. 多服务器 Samba (SMB) 挂载使用指南](#4-多服务器-samba-smb-挂载使用指南)
  - [5. 后台运行、列表定位与重启断点恢复](#5-后台运行列表定位与重启断点恢复)
- [环境变量与目录映射说明](#-环境变量与目录映射说明)
- [测试与开发](#-测试与开发)
- [常见问题 (FAQ)](#-常见问题-faq)

---

## 🎯 项目简介

**APEX VIDEO TRANSLATOR** 旨在为个人工作站与家庭媒体服务器（如飞牛OS / Unraid / Synology / Windows 主机）提供高颜值、开箱即用的视频批量压缩与转码方案：

- **一套 UI，多端运行**：基于 `Avalonia 12` + `Semi.Avalonia` 构建统一界面层（`VideoConverter.UI`），支持 **跨平台桌面版（同一个 `VideoConverter.Desktop` 项目按 RID 发布 Windows / Linux / macOS）**、**Android 原生 APK**、**WebAssembly 网页端** 与 **Docker/Web 服务端**，桌面版更可随时在「本机转码」与「远程服务器遥控 UI」之间一键切换。
- **算力留在服务端，重启不丢任务**：Web / Android / 远程桌面模式下，后台通过 `ASP.NET Core + SignalR` 实时推送进度；服务或 Docker 容器更新重启时自动持久化队列与总进度，重启后自动恢复列表并续跑未完成任务。
- **开箱即用，零繁琐依赖**：自动识别所在操作系统与 CPU 架构，自动下载对应平台的 FFmpeg 转码核心及所需动态链接库（Windows `.dll` / Linux `lib/*.so*`）。

---

## ✨ 核心特性

### 1. 智能硬件加速与安全回退
- **Windows**：通过 WMI 与系统运行库检测，支持 **NVIDIA NVENC**（`nvencodeapi64.dll`）、**AMD AMF**（`amfrt64.dll` + D3D11VA，含 10-bit HDR 色彩参数防死锁优化）、**Intel QSV**，以及多线程 CPU 软编。
- **Linux / Docker**：检测 `/dev/nvidia*`（NVENC）与 `/dev/dri/renderD128`（Intel QSV/VAAPI、AMD VAAPI）。
- **自动回退机制**：当硬件编码器因驱动、权限或源片格式不兼容失败时，自动切换至 **CPU 多核软编（`libx264` / `libx265`）** 重试，确保任务队列不中断。

### 2. 按系统自动下载核心与链接库
- 启动时自动探测本地环境与 `PATH` 中的 FFmpeg；若未检测到，自动匹配当前系统与架构（`win-x64`、`win-arm64`、`linux-x64`、`linux-arm64`、`osx-x64`、`osx-arm64`）：
  - **Windows**：自动拉取官方发行包并提取 `ffmpeg.exe`、`ffprobe.exe` 及相关 `.dll`。
  - **Linux**：自动拉取 `tar.xz` 构建包，提取 `ffmpeg`、`ffprobe` 及 `lib/*.so*` 动态链接库，自动恢复 `.so` 版本符号链接并赋予 `0755` 可执行权限；启动子进程时自动注入 `LD_LIBRARY_PATH`，若宿主机缺少系统依赖库则自动回退到静态 GPL 构建。
- **应用新版本检测**：Windows / Linux / macOS 桌面端与 Android 端启动时自动检查 GitHub Releases，发现新版本后显示提示横幅，可一键打开对应平台的安装包下载地址（6 小时内只检查一次，网络异常静默忽略）。

### 3. 精细化画质、码率控制与智能跳过
- **编码与封装**：支持 `HEVC (H.265)` / `H.264` 编码与 `MP4`（自动 `-movflags +faststart` + `hvc1` 标签）/ `MKV` 封装；支持音频流无损直通复制（检测到 MP4 不兼容音频如 DTS/FLAC/TrueHD/PCM 时自动转 AAC 192k）。
- **最长边分辨率预设**：支持 `原始尺寸`、`4K (3840px)`、`2K (2560px)`、`1080P (1920px)`、`720P (1280px)` 以及自定义像素值，等比缩放、严格保证偶数宽高且**绝不放大低分辨率片源**。
- **低码率自动跳过**：开启后若目标预估码率高于原片码率，自动跳过转换并标记为「已跳过」，避免无意义的体积膨胀。
- **实时码率预估**：拖动 CRF 滑块（16~36）或一键预设档位（18/21/24/28/32）时，动态结合编码格式与目标分辨率估算输出码率。

### 4. 跨平台桌面双模式 + Android 原生 App + 响应式移动端网页
- **跨平台桌面宿主（[VideoConverter.Desktop](file:///d:/Projects/VideoConverter/src/VideoConverter.Desktop/VideoConverter.Desktop.csproj)）**：通过 `UsePlatformDetect()` 自动适配 Win32 / X11 / macOS 后端；既可直接调用本机 GPU/CPU 转码本地文件，也可以点击右上角服务器入口添加并切换多台远程服务器作为遥控客户端使用。
- **按 RID 发布单文件**：同一个项目使用 `dotnet publish -r win-x64` / `-r linux-x64` / `-r linux-arm64` / `-r osx-arm64` 即可生成各平台自包含单文件，无需为 Linux 单独维护项目。
- **Android 原生 App（[VideoConverter.Android](file:///d:/Projects/VideoConverter/src/VideoConverter.Android/VideoConverter.Android.csproj)）**：基于 `Avalonia.Android` 构建（支持 Android 7.0 ~ Android 15/ColorOS），秒开无需加载 WASM，支持多服务器地址保存、连通性测试与一键切换。
- **响应式与手势滚动**：整页支持纵向惯性滚动、配置卡片 `4×1 / 2×2 / 1×4` 自动断点换行、任务表横向平滑滑动；支持列表多选、反选、批量删除与按状态筛选，转换时列表自动滚动定位到当前任务行。

### 5. Mode C 全模式 Web + 多服务器 Samba + 重启队列恢复
- **Web Mode C**：支持浏览器选择本地视频上传转码并下载产物，以及直接浏览容器挂载的 `/media` 目录批量导入。
- **内置多服务器 Samba (SMB2/SMB3) 客户端**：基于纯托管 `SMBLibrary`，无需 Docker 特权模式或系统挂载，支持多台 NAS 添加保存、共享枚举、目录浏览及转换完成后自动回传源目录。
- **进程级暂停/恢复与断点持久化**：Windows 下调用 `NtSuspendProcess`/`NtResumeProcess`，Linux 下发送 `SIGSTOP`/`SIGCONT` 真正释放占用；服务或 Docker 重启时自动落盘 `queue_state.json`，重启后自动恢复任务列表、总体进度与未完成队列续跑。

---

## 🏗 系统架构

```mermaid
flowchart LR
    subgraph Clients["统一前端 (VideoConverter.UI)"]
        Desktop["跨平台桌面端<br/>(VideoConverter.Desktop)"]
        Android["Android 原生 App<br/>(VideoConverter.Android)"]
        Wasm["浏览器 WASM 前端<br/>(VideoConverter.Web.Client)"]
    end

    SharedCore["共享核心层<br/>(VideoConverter.Core)"]
    RemoteClient["公共远程客户端<br/>(VideoConverter.RemoteClient)"]

    subgraph Backend["执行引擎 (VideoConverter.Engine.Local)"]
        LocalQueue["LocalTranscodeBackend<br/>队列调度 / 断点持久化 / 回退"]
        FFmpeg["FFmpegService & UpdateService<br/>跨平台转码 + 核心/库自动下载"]
        Samba["SambaService (SMB2/3)<br/>多服务器浏览 / 拉取 / 回传"]
    end

    WebServer["ASP.NET Core + SignalR<br/>(VideoConverter.Web.Server / Windows服务 / Docker)"]

    Desktop --> SharedCore
    Desktop -->|本机模式| LocalQueue
    Desktop -->|远程模式| RemoteClient
    Android --> RemoteClient
    Wasm --> RemoteClient
    RemoteClient -->|HTTP REST + SignalR| WebServer
    WebServer --> LocalQueue
    LocalQueue --> FFmpeg
    LocalQueue --> Samba
```

---

## 📁 目录结构

```text
VideoConverter/
├── VideoConverter.slnx                     # .NET 10 多项目解决方案
├── Directory.Build.props                   # 全局版本配置 (当前 1.0.3)
├── Dockerfile                              # 多阶段构建 (WASM + ASP.NET Core Linux 运行时)
├── docker-compose.yml                      # Docker Compose 编排模板 (默认拉取 Docker Hub 镜像)
├── .github/workflows/docker-publish.yml    # 推送 main / v* 标签时自动构建并发布 Docker Hub 镜像
├── sample_test.mp4                         # 集成测试样例视频
├── scripts/
│   ├── install-windows-service.ps1/.bat    # 一键发布并注册为 Windows 系统服务
│   └── uninstall-windows-service.ps1/.bat  # 停止并卸载 Windows 系统服务
├── src/
│   ├── VideoConverter.Core/                # 跨平台 Models、DTO、接口抽象与 JSON 源生成上下文
│   ├── VideoConverter.RemoteClient/        # 共享 HTTP + SignalR 远程客户端 (Web 与 Android / Desktop 共用)
│   ├── VideoConverter.Engine.Local/        # FFmpeg 探测/转码/自动下载、硬件检测、进程挂起、SMB、队列持久化
│   ├── VideoConverter.UI/                  # 共享 Avalonia 界面 (MainView)、ViewModels、响应式布局与字体
│   ├── VideoConverter.Desktop/             # 跨平台桌面宿主 (UsePlatformDetect + RID 发布，本机/远程双模式)
│   ├── VideoConverter.Android/             # Android 原生客户端宿主 (APK 打包、多服务器管理)
│   ├── VideoConverter.Web.Server/          # Web/Windows 服务后端 (REST API、SignalR Hub、托管 WASM)
│   └── VideoConverter.Web.Client/          # Avalonia.Browser WebAssembly 前端宿主 (AOT 编译)
└── tests/
    └── VideoConverter.Tests/               # xUnit 单元测试与 Web.Server 集成测试
```

---

## 🚀 快速部署与运行

### 最新发布包 v1.0.2

GitHub Release：<https://github.com/wssfxtx/VideoConverter/releases/tag/v1.0.2>

| 平台 | 文件 | 说明 |
| --- | --- | --- |
| Windows x64 | `ApexVideoConverter-v1.0.2-win-x64.zip` | 单文件桌面程序，内含 `ffmpeg.exe` / `ffprobe.exe` |
| Android | `ApexVideoConverter-v1.0.2-android-debug.apk` | 调试签名 APK，仅用于测试安装 |
| Linux x64 | `ApexVideoConverter-v1.0.2-linux-x64.tar.gz` | 单文件自包含桌面程序，需系统 FFmpeg 或自动下载 |

Linux 桌面程序使用方式：

```bash
tar -xzf ApexVideoConverter-v1.0.2-linux-x64.tar.gz
chmod +x ApexVideoConverter
./ApexVideoConverter
```

---

### 方式一：Docker Hub 镜像一键安装（推荐）

> 前置要求：目标主机已安装 Docker 与 Docker Compose v2。无需克隆仓库或安装 .NET SDK。
> 镜像地址：`guyuefeng/videoconverter`（`latest` 跟随 `main` 分支，版本标签跟随 `v*` 标签）。

1. 在服务器上新建 `docker-compose.yml`：

```yaml
services:
  videoconverter:
    image: guyuefeng/videoconverter:latest
    container_name: apex-video-converter
    ports:
      - "8080:8080"
    environment:
      - ASPNETCORE_URLS=http://+:8080
      - VIDEOCONVERTER_MEDIA_ROOTS=/media
      - VIDEOCONVERTER_UPLOAD_DIR=/data/_uploads
      - VIDEOCONVERTER_CONFIG_DIR=/app/config
    volumes:
      - "/vol2/1000/media2/视频:/media"   # 替换为你的宿主机视频目录
      - "./uploads:/data/_uploads"        # 浏览器上传临时目录
      - "./config:/app/config"            # 持久化 settings.json、Samba 配置与断点队列 queue_state.json
      - "./ffmpeg:/app/ffmpeg"            # 持久化自动下载的 Linux FFmpeg 与链接库
    devices:
      - "/dev/dri:/dev/dri"               # 可选：透传 Intel / AMD 核显用于硬件加速
    restart: unless-stopped
```

2. 拉取镜像并后台启动：

```bash
mkdir -p uploads config ffmpeg
docker compose pull
docker compose up -d
```

3. 浏览器访问 `http://<服务器IP>:8080`。容器首次启动后会自动下载 FFmpeg 及 `lib/*.so*` 至 `./ffmpeg`。

也可不使用 Compose，直接运行：

```bash
docker run -d --name apex-video-converter -p 8080:8080 \
  -v "/vol2/1000/media2/视频:/media" \
  -v "$PWD/uploads:/data/_uploads" \
  -v "$PWD/config:/app/config" \
  -v "$PWD/ffmpeg:/app/ffmpeg" \
  --device /dev/dri:/dev/dri \
  --restart unless-stopped \
  guyuefeng/videoconverter:latest
```

> 固定版本可使用 `guyuefeng/videoconverter:v<版本号>` 这类标签（例如 `v1.0.2`，由推送 `v*` 标签触发发布），避免 `latest` 升级带来的意外变更。

---

### 方式二：本地源码构建 Docker 镜像

> 前置要求：目标主机已安装 Docker 与 Docker Compose v2。

1. 将项目文件上传至服务器目录（例如 `/vol2/1000/media2/docker/videoconverter`）。
2. 按需修改 `docker-compose.yml` 中的媒体目录挂载与端口映射：

```yaml
services:
  videoconverter:
    build:
      context: .
      dockerfile: Dockerfile
    container_name: apex-video-converter
    ports:
      - "8080:8080"
    environment:
      - ASPNETCORE_URLS=http://+:8080
      - VIDEOCONVERTER_MEDIA_ROOTS=/media
      - VIDEOCONVERTER_UPLOAD_DIR=/data/_uploads
      - VIDEOCONVERTER_CONFIG_DIR=/app/config
    volumes:
      - "/vol2/1000/media2/视频:/media"   # 替换为你的宿主机视频目录
      - "./uploads:/data/_uploads"        # 浏览器上传临时目录
      - "./config:/app/config"            # 持久化 settings.json、Samba 配置与断点队列 queue_state.json
      - "./ffmpeg:/app/ffmpeg"            # 持久化自动下载的 Linux FFmpeg 与链接库
    devices:
      - "/dev/dri:/dev/dri"               # 可选：透传 Intel / AMD 核显用于硬件加速
    restart: unless-stopped
```

3. 构建并后台启动：
```bash
docker compose up -d --build
```
4. 浏览器访问 `http://<服务器IP>:8080`。容器首次启动后会自动检测 `linux-x64` / `linux-arm64` 架构并下载 FFmpeg 及 `lib/*.so*` 至 `./ffmpeg`。

---

### 方式三：Windows 桌面 GUI 客户端（本机 + 远程双模式）

> 前置要求：[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（Windows x64 / arm64）。

- **直接运行**：
```powershell
dotnet run --project src/VideoConverter.Desktop/VideoConverter.Desktop.csproj
```
- **发布单文件独立可执行程序**：
```powershell
dotnet publish src/VideoConverter.Desktop/VideoConverter.Desktop.csproj -c Release -r win-x64 -o dist/desktop-win-x64
```
  > 桌面端默认以 **本机引擎** 运行；点击顶部标题栏右侧 **「本机引擎」** 按钮即可添加并切换多台远程服务器（如 `http://10.0.0.4:8080`），也可随时切回本机。

---

### 方式四：注册为 Windows 系统服务（开机自启后台运行）

适合把一台闲置 Windows 主机长期作为局域网转码服务器（提供 Web 页面及桌面/手机端远程连接）：

1. **右键以管理员身份运行** [install-windows-service.bat](file:///d:/Projects/VideoConverter/scripts/install-windows-service.bat)，或在管理员 PowerShell 中执行：
```powershell
.\scripts\install-windows-service.ps1 -InstallDir "D:\Services\ApexVideoConverter" -Port 8080
```
   - 脚本会自动发布 `Web.Client` + `Web.Server` 到目标目录、注册 `ApexVideoConverter` 自启动服务（异常自动重启）、配置 `config/` 持久化目录并放行防火墙端口 `8080`。
   - 可通过 `-MediaRoots "D:\Videos;E:\Movies"` 参数预设允许远程浏览的媒体根目录。
2. **卸载服务**：以管理员身份运行 [uninstall-windows-service.bat](file:///d:/Projects/VideoConverter/scripts/uninstall-windows-service.bat)（会保留 `config/` 配置与队列数据）。

---

### 方式五：Android 原生 App 打包与安装

> 前置要求：`dotnet workload install android`、JDK 17+ 与 Android SDK（已在 `VideoConverter.Android.csproj` 中兼容 `D:\Android\sdk` 与 `D:\Android\jdk`）。
>
> 注意：不要直接分发 `dotnet build` 生成的 Debug APK。Fast Deployment 模式不会把程序集完整打进 APK，安装到其它设备后会在启动时报 `No assemblies found ... Assuming this is part of Fast Deployment` 并闪退。项目已设置 `EmbedAssembliesIntoApk=true` 强制嵌入程序集，仍应优先使用下面的 `dotnet publish` Release 签名包。

1. **发布并签名 APK**（支持 Android 7.0 ~ Android 15+）：
```powershell
dotnet publish src/VideoConverter.Android/VideoConverter.Android.csproj -c Release -f net10.0-android `
  -p:AndroidPackageFormat=apk `
  -p:AndroidKeyStore=true `
  -p:AndroidSigningKeyStore="D:\Android\apex-release.keystore" `
  -p:AndroidSigningKeyAlias=apex `
  -p:AndroidSigningKeyPass="你的密码" `
  -p:AndroidSigningStorePass="你的密码"
```
2. **安装到手机**：将生成的 `*-Signed.apk` 发送至手机安装，或通过 ADB 安装：
```powershell
adb install -r dist\ApexVideoConverter-Android15-Signed.apk
```

---

### 方式六：Linux / macOS 桌面单文件程序

> 前置要求：目标平台桌面环境；推荐系统已安装 `ffmpeg`，否则程序会尝试自动下载。

- **本地发布（Linux x64）**：
```bash
dotnet publish src/VideoConverter.Desktop/VideoConverter.Desktop.csproj -c Release -r linux-x64 -o dist/desktop-linux-x64
chmod +x dist/desktop-linux-x64/VideoConverter.Desktop
./dist/desktop-linux-x64/VideoConverter.Desktop
```
- **其他架构**：将 `-r` 改为 `linux-arm64`、`osx-x64` 或 `osx-arm64` 即可，项目会在 `Program.cs` 中通过 `UsePlatformDetect()` 自动适配对应桌面后端。
- **产物位置**：`dist/desktop-linux-x64/VideoConverter.Desktop`（单文件自包含程序）
- **版本信息**：由根目录 `Directory.Build.props` 统一控制，当前为 `1.0.3`。

> Linux / macOS 与 Windows 共用同一个 `VideoConverter.Desktop` 项目，均支持本机引擎与远程服务器双模式，无需单独维护 Linux 桌面项目。

---

### 方式七：本地调试运行 Web WASM 版本

1. 安装 `.NET WebAssembly` 工作负载（仅首次需要）：
```powershell
dotnet workload install wasm-tools
```
2. 发布 WASM 前端并拷贝至 `Web.Server/wwwroot`，随后启动服务端：
```powershell
dotnet publish src/VideoConverter.Web.Client/VideoConverter.Web.Client.csproj -c Release -o dist/wasm-local
New-Item -ItemType Directory -Force -Path "src/VideoConverter.Web.Server/wwwroot" | Out-Null
Copy-Item -Recurse -Force "dist/wasm-local/wwwroot/*" "src/VideoConverter.Web.Server/wwwroot/"

$env:ASPNETCORE_URLS="http://localhost:5080"
$env:VIDEOCONVERTER_MEDIA_ROOTS="D:\Projects\VideoConverter"
dotnet run -c Release --project src/VideoConverter.Web.Server/VideoConverter.Web.Server.csproj -- --contentRoot "src/VideoConverter.Web.Server"
```
3. 打开浏览器访问 `http://localhost:5080`。

> `VideoConverter.Web.Client.csproj` 当前已启用 `RunAOTCompilation=true`。AOT 会增大 WASM 包体积，但可降低 UI 事件处理与 SignalR 消息消费时的托管代码开销；如需回退，移除该属性即可。

---

## 📘 操作说明

### 1. 参数配置面板说明
界面上方 4 张配置卡片用于全局设置转码参数（支持任务开始前随时调整）：
- **硬件加速引擎**：默认 `自动检测`，优先选择可用 GPU 加速；也可手动锁定 NVIDIA / Intel / AMD 或纯 CPU 软编。
- **目标编码与封装**：推荐 `HEVC` + `MP4`（体积小且兼容主流播放器与手机相册）。
- **最长边分辨率**：选择 `Original` 保持原分辨率，或限制最长边不超过 `4K / 2K / 1080P / 720P / 自定义`（低于目标分辨率的片源不放大）。
- **画质与码率控制**：
  - `CRF 18`（极高画质 / 视觉无损）
  - `CRF 21`（优质高保真）
  - `CRF 24`（平衡推荐黄金档，默认）
  - `CRF 28`（高效压缩）
  - `CRF 32`（极限微缩）
  - **低码率跳过**：原片码率低于目标预估码率时自动跳过，避免越转越大。
  - **音频流直通复制**：默认开启，无损复制音轨以节省大量编码时间。

### 2. 三种视频导入方式（Mode C + Samba）
- **Windows 桌面端（本机模式）**：
  - 直接将单个/多个视频文件或整个文件夹拖入窗口，或点击 **「添加单文件」** / **「导入文件夹 (递归遍历)」**。
- **Web 网页端 / Android App / 桌面端（远程模式）**：
  - **上传本地视频**：选择手机/电脑本地视频上传到服务器转码，完成后点击 **「下载」** 取回结果。
  - **浏览服务器目录**：浏览服务端配置的媒体目录（如 `/media`），勾选视频或直接点击 **「导入当前目录(递归)」**。
- **通用（全端支持）**：
  - **Samba 共享**：从局域网或远程多台 NAS 共享目录中挑选视频或整个文件夹进行转码。

### 3. 多服务器管理与切换（桌面端 / 安卓端）
1. 点击标题栏右上角的服务器入口按钮（桌面端默认显示 `本机引擎`，安卓端首次启动会自动弹出配置引导）。
2. 点击 **「新增」**，填写服务器备注名与地址（例如 `http://10.0.0.4:8080`）。
3. 可先点击 **「测试连接」** 查看远程服务器硬件与 FFmpeg 就绪状态，再点击 **「保存并连接」**。
4. 已保存的服务器会持久化记录，可在多台服务器（及桌面端的本机引擎）之间随时一键切换。

### 4. 多服务器 Samba (SMB) 挂载使用指南
1. 点击工具栏中的 **「Samba 共享」** 打开多服务器管理窗口。
2. 点击 **「新增」**，填写服务器别名、主机 IP/域名、共享名称（留空可自动枚举全部共享）及账号密码。
3. 点击 **「测试连接」** 确认无误后，点击 **「保存并连接」**。
4. 勾选视频或子文件夹后点击 **「添加所选条目」**，或直接 **「导入当前目录(递归)」**；勾选 **「保存到源文件所在目录」** 时成品会自动回传至 Samba 源目录。

### 5. 后台运行、列表定位与重启断点恢复
- 点击 **「开始转换」** 后，列表会自动滚动定位到当前正在转换的任务行，并支持多选、反选、批量删除以及按状态（全部 / 就绪 / 转换中 / 已完成 / 已跳过 / 失败 等）筛选。
- **后台运行与重启恢复**：关闭浏览器、手机 App 或重启服务/Docker 容器时，服务端会将任务队列、进度及运行状态实时保存至 `queue_state.json`。服务重启后会恢复原有列表与总进度，若重启前队列正在执行，待 FFmpeg 就绪后会自动续跑剩余待转任务。

---

## ⚙ 环境变量与目录映射说明

| 变量名 | 默认值（Docker） | 说明 |
| --- | --- | --- |
| `ASPNETCORE_URLS` | `http://+:8080` | Web 服务监听地址与端口 |
| `VIDEOCONVERTER_MEDIA_ROOTS` | `/media` | 允许在「浏览服务器目录」中访问的根目录列表（多目录用 `,` 或 `;` 分隔，含路径穿越拦截） |
| `VIDEOCONVERTER_UPLOAD_DIR` | `/data/_uploads` | 远程上传文件的临时存放目录 |
| `VIDEOCONVERTER_CONFIG_DIR` | `/app/config` | 持久化 `settings.json`、Samba 配置、运行日志与断点队列 `queue_state.json` 的目录 |

---

## 🧪 测试与开发

```powershell
# 编译核心、桌面与服务端解决方案
dotnet build VideoConverter.slnx

# 运行全套单元测试与 Web.Server 集成测试（当前共 65 项测试）
dotnet test tests/VideoConverter.Tests/VideoConverter.Tests.csproj
```

测试套件覆盖分辨率等比计算、文件发现规则、硬件探测、OS 特定 FFmpeg 包与链接库探测、端到端 HEVC/H.264 转码与硬件失败自动回退 CPU、重启队列与进度恢复、多服务器 Samba 持久化与拉取/回传/删源流程，以及 Web.Server REST API 集成测试。

镜像发布由 `.github/workflows/docker-publish.yml` 自动完成：推送到 `main` 分支会发布 `latest`，推送 `v*` 标签会发布对应版本标签。使用前需在 GitHub 仓库 **Settings → Secrets and variables → Actions** 中配置 `DOCKERHUB_USERNAME` 与 `DOCKERHUB_TOKEN`（Docker Hub Access Token）。

---

## ❓ 常见问题 (FAQ)

<details>
<summary><b>1. 首次打开 Web 版加载时间稍长？</b></summary>

Web 版基于 `Avalonia.Browser` WebAssembly 构建，并内嵌了精简版中文字体（`NotoSansSC-Compact.ttf`）以确保无方块乱码。首次访问需加载 WASM 资源（已启用 Brotli/Gzip 预压缩），之后会被浏览器缓存；在手机或局域网环境下也可以直接安装 **Android 原生 APK** 或使用 **桌面客户端远程模式** 获得秒开体验。
</details>

<details>
<summary><b>2. Docker 容器中硬件加速不可用怎么办？</b></summary>

1. Intel / AMD 核显需在 `docker-compose.yml` 中配置 `devices: - "/dev/dri:/dev/dri"`。
2. NVIDIA 显卡需在宿主机安装 NVIDIA Container Toolkit 并为容器启用 GPU 运行时。
3. 即使无 GPU 或驱动未就绪，程序也会自动安全回退至多线程 CPU 软编，不影响正常转码完成。
</details>

<details>
<summary><b>3. 更新镜像或重启容器/Windows 服务后任务和进度会丢失吗？</b></summary>

不会。只要按推荐配置挂载 `./config:/app/config`（Windows 服务默认保存在程序同级 `config/` 目录），所有 Samba 配置、已导入任务、已完成/已跳过记录与总进度都会在重启后自动恢复，且正在转换中的队列会在启动后自动续跑。
</details>
