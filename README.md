# ⚡ APEX VIDEO TRANSLATOR (VideoConverter)

<p align="center">
  <strong>基于 .NET 10 + Avalonia UI 的跨平台智能视频转码工作台</strong><br/>
  一套代码同时支持 <b>Windows 原生桌面 GUI</b> 与 <b>Linux Docker + WebAssembly (WASM) 网页端</b>，支持硬件加速自动探测、按系统自动下载 FFmpeg 核心与动态链接库，以及多服务器 Samba (SMB2/SMB3) 共享目录直接转码。
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Avalonia%20UI-12.1.6-8B5CF6" alt="Avalonia 12" />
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
  - [方式一：Docker Compose 一键部署（推荐 NAS / 飞牛OS / Linux 服务器）](#方式一docker-compose-一键部署推荐-nas--飞牛os--linux-服务器)
  - [方式二：Windows 桌面 GUI 客户端](#方式二windows-桌面-gui-客户端)
  - [方式三：本地调试运行 Web WASM 版本](#方式三本地调试运行-web-wasm-版本)
- [操作说明](#-操作说明)
  - [1. 参数配置面板说明](#1-参数配置面板说明)
  - [2. 三种视频导入方式（Mode C + Samba）](#2-三种视频导入方式mode-c--samba)
  - [3. 多服务器 Samba (SMB) 挂载使用指南](#3-多服务器-samba-smb-挂载使用指南)
  - [4. 后台运行与进度控制](#4-后台运行与进度控制)
- [环境变量与目录映射说明](#-环境变量与目录映射说明)
- [测试与开发](#-测试与开发)
- [常见问题 (FAQ)](#-常见问题-faq)

---

## 🎯 项目简介

**APEX VIDEO TRANSLATOR** 旨在为个人工作站与家庭媒体服务器（如飞牛OS / Unraid / Synology / 通用 Linux 主机）提供高颜值、开箱即用的视频批量压缩与转码方案：

- **一套 UI，多端运行**：使用 `Avalonia 12` + `Semi.Avalonia` 构建统一界面层（`VideoConverter.UI`），既可以编译为 Windows 无边框桌面应用，也可以编译为 WebAssembly 运行在现代浏览器中。
- **算力留在服务端**：Web 版采用 **Avalonia WASM 前端 + ASP.NET Core (Linux Docker) 转码后端** 架构，通过 SignalR 实时推送进度。点下「开始转换」后**可直接关闭浏览器或关闭个人电脑**，转码任务会在服务端后台持续完成。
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

### 3. 精细化画质、码率与分辨率控制
- **编码与封装**：支持 `HEVC (H.265)` / `H.264` 编码与 `MP4`（自动 `-movflags +faststart` + `hvc1` 标签）/ `MKV` 封装；支持音频流无损直通复制（检测到 MP4 不兼容音频如 DTS/FLAC/TrueHD/PCM 时自动转 AAC 192k）。
- **最长边分辨率预设**：支持 `原始尺寸`、`4K (3840px)`、`2K (2560px)`、`1080P (1920px)`、`720P (1280px)` 以及自定义像素值，等比缩放、严格保证偶数宽高且绝不放大低分辨率片源。
- **实时码率预估**：拖动 CRF 滑块（16~36）或一键预设档位（18/21/24/28/32）时，动态结合编码格式与目标分辨率估算输出码率与画质档位建议。

### 4. Mode C 全模式 Web + 多服务器 Samba 支持
- **Web Mode C（浏览器上传下载 + 服务端挂载目录浏览）**：
  - 支持从浏览器选择本地视频流式上传至服务器转码并下载产物。
  - 支持直接浏览 Docker 容器挂载的宿主机媒体目录（如 `/media`），递归批量导入，原地或指定目录输出。
- **内置多服务器 Samba (SMB2/SMB3) 客户端**：
  - 基于纯托管 `SMBLibrary`，无需 Docker 容器特权模式或系统 `mount -t cifs`，即可同时添加、编辑、测试并保存多台 NAS / Samba 服务器。
  - 支持留空共享名自动列出全部共享目录、浏览文件夹、单选或递归导入整目录，转码完成后自动将产物回传至 Samba 源目录。

### 5. 进程级暂停/恢复与安全防护
- **真·进程级挂起与恢复**：Windows 下调用 `NtSuspendProcess`/`NtResumeProcess`，Linux/macOS 下发送 `SIGSTOP`/`SIGCONT` 信号暂停与恢复 FFmpeg 进程，真正释放 CPU/GPU 占用。
- **删源安全守卫**：勾选「转换后删除原文件」时，严格校验输出路径非同路径、输出文件存在且大小 `> 0`，才会删除本地或 Samba 远端源文件。
- **双主题与内嵌中文字体**：支持亮色/深色（Dark Mode）无缝切换；内置开源 `Noto Sans SC` 字体与矢量 `PathIcon` 图标，确保 WASM 浏览器与无桌面字体的 Linux 容器下界面清晰无乱码。

---

## 🏗 系统架构

```mermaid
flowchart LR
    subgraph Clients["统一前端 (VideoConverter.UI)"]
        Desktop["Windows GUI<br/>(VideoConverter.Desktop)"]
        Wasm["浏览器 WASM 前端<br/>(VideoConverter.Web.Client)"]
    end

    SharedCore["共享核心层<br/>(VideoConverter.Core)"]

    subgraph Backend["执行引擎 (VideoConverter.Engine.Local)"]
        LocalQueue["LocalTranscodeBackend<br/>任务队列 / 回退 / 进度"]
        FFmpeg["FFmpegService & UpdateService<br/>跨平台转码 + 核心/库自动下载"]
        Samba["SambaService (SMB2/3)<br/>多服务器浏览 / 拉取 / 回传"]
    end

    WebServer["ASP.NET Core + SignalR<br/>(VideoConverter.Web.Server)"]

    Desktop --> SharedCore
    Wasm -->|HTTP REST + SignalR| WebServer
    WebServer --> LocalQueue
    Desktop --> LocalQueue
    LocalQueue --> FFmpeg
    LocalQueue --> Samba
```

---

## 📁 目录结构

```text
VideoConverter/
├── VideoConverter.slnx                     # .NET 10 多项目解决方案
├── Dockerfile                              # 多阶段构建 (WASM + ASP.NET Core Linux 运行时)
├── docker-compose.yml                      # Docker Compose 编排模板
├── sample_test.mp4                         # 集成测试样例视频
├── src/
│   ├── VideoConverter.Core/                # 跨平台 Models、DTO、接口抽象与 JSON 源生成上下文
│   ├── VideoConverter.Engine.Local/        # FFmpeg 探测/转码/自动下载、硬件检测、进程挂起、SMB 客户端
│   ├── VideoConverter.UI/                  # 共享 Avalonia 界面 (MainView)、ViewModels、样式与 NotoSansSC 字体
│   ├── VideoConverter.Desktop/             # Windows 桌面 GUI 宿主 (无边框窗口、拖拽、本地文件选择器)
│   ├── VideoConverter.Web.Server/          # Linux Docker Web 后端 (REST API、SignalR Hub、托管 WASM)
│   └── VideoConverter.Web.Client/          # Avalonia.Browser WebAssembly 前端宿主
└── tests/
    └── VideoConverter.Tests/               # xUnit 单元测试与 Web.Server 集成测试
```

---

## 🚀 快速部署与运行

### 方式一：Docker Compose 一键部署（推荐 NAS / 飞牛OS / Linux 服务器）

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
      - "./config:/app/config"            # 持久化 Samba 配置与偏好设置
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

### 方式二：Windows 桌面 GUI 客户端

> 前置要求：[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（Windows x64 / arm64）。

- **直接运行**：
```powershell
dotnet run --project src/VideoConverter.Desktop/VideoConverter.Desktop.csproj
```
- **发布单文件独立可执行程序**：
```powershell
dotnet publish src/VideoConverter.Desktop/VideoConverter.Desktop.csproj -c Release -o dist/desktop
```
  > 若未预先放置 `ffmpeg/win-x64/ffmpeg.exe`，程序启动后会自动下载并配置到程序目录。

---

### 方式三：本地调试运行 Web WASM 版本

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

---

## 📘 操作说明

### 1. 参数配置面板说明
界面上方 4 张配置卡片用于全局设置转码参数（支持任务开始前随时调整）：
- **硬件加速引擎**：默认 `自动检测`，优先选择可用 GPU 加速；也可手动锁定 NVIDIA / Intel / AMD 或纯 CPU 软编。
- **目标编码与封装**：推荐 `HEVC` + `MP4`（体积小且兼容主流播放器与手机相册）。
- **最长边分辨率**：选择 `Original` 保持原分辨率，或限制最长边不超过 `4K / 2K / 1080P / 720P / 自定义`。
- **画质与码率控制**：
  - `CRF 18`（极高画质 / 视觉无损）
  - `CRF 21`（优质高保真）
  - `CRF 24`（平衡推荐黄金档，默认）
  - `CRF 28`（高效压缩）
  - `CRF 32`（极限微缩）
  - **音频流直通复制**：默认开启，无损复制音轨以节省大量编码时间。

### 2. 三种视频导入方式（Mode C + Samba）
- **Windows 桌面端**：
  - 直接将单个/多个视频文件或整个文件夹拖入窗口，或点击 **「添加单文件」** / **「导入文件夹 (递归遍历)」**。
- **Web 网页端**：
  - **上传本地视频**：从电脑/手机浏览器选择视频上传到服务器转码，完成后点击任务卡片上的 **「下载」** 取回结果。
  - **浏览服务器目录**：浏览容器挂载的 `/media` 目录（即宿主机的视频目录），勾选视频或直接点击 **「导入当前目录(递归)」**。
- **通用（桌面 + Web）**：
  - **Samba 共享**：从局域网或远程多台 NAS 共享目录中挑选视频或整个文件夹进行转码。

### 3. 多服务器 Samba (SMB) 挂载使用指南
1. 点击工具栏中的 **「Samba 共享」** 打开多服务器管理窗口。
2. 点击左侧 **「新增」**，填写服务器信息：
   - **服务器别名**：例如 `客厅 NAS`、`下载机`。
   - **主机 IP / 域名**：例如 `10.0.0.4` 或 `192.168.1.100`。
   - **共享名称**：填写具体共享目录名（如 `movies`）；**若留空，连接后会自动列出该服务器上的全部共享目录**。
   - **用户名 / 密码 / 域**：按需填写（支持匿名访问留空）。
3. 点击 **「测试连接」** 确认无误后，点击 **「保存并连接」**（配置会持久化保存在 `settings.json` 中，可反复添加多台服务器自由切换）。
4. 在右侧目录树中浏览文件，勾选单个/多个视频或子文件夹后点击 **「添加所选条目」**，或点击 **「导入当前目录(递归)」**。
5. 若勾选了 **「保存到源文件所在目录」**，转码完成后程序会自动将输出文件回传至该 Samba 源目录。

### 4. 后台运行与进度控制
- 点击 **「开始转换」** 启动队列，支持单个任务或全局 **「全部暂停」**、**「全部恢复」**、**「终止」**。
- **Web 端关闭浏览器说明**：点击「开始转换」后（若为本地上传需先等待上传进度达 100% 并进入队列），**可以随时关闭浏览器或电脑**，任务会在 Docker 容器后台继续运行，重新打开网页即可自动恢复实时进度显示。

---

## ⚙ 环境变量与目录映射说明

| 变量名 | 默认值（Docker） | 说明 |
| --- | --- | --- |
| `ASPNETCORE_URLS` | `http://+:8080` | Web 服务监听地址与端口 |
| `VIDEOCONVERTER_MEDIA_ROOTS` | `/media` | 允许在 Web「浏览服务器目录」中访问的根目录列表（多目录用 `,` 或 `;` 分隔，含路径穿越拦截） |
| `VIDEOCONVERTER_UPLOAD_DIR` | `/data/_uploads` | 浏览器上传文件的临时存放目录 |
| `VIDEOCONVERTER_CONFIG_DIR` | `/app/config` | 持久化 `settings.json`（主题、输出选项、多服务器 Samba 列表）的目录 |

---

## 🧪 测试与开发

```powershell
# 编译整个解决方案 (Core, Engine.Local, UI, Desktop, Web.Server, Web.Client, Tests)
dotnet build VideoConverter.slnx

# 运行全套单元测试与 Web.Server 集成测试
dotnet test tests/VideoConverter.Tests/VideoConverter.Tests.csproj
```

测试套件覆盖分辨率等比计算、文件发现规则、硬件探测、OS 特定 FFmpeg 包与链接库探测、端到端 HEVC/H.264 转码与硬件失败自动回退 CPU、多服务器 Samba 持久化与拉取/回传/删源流程，以及 Web.Server REST API 集成测试。

---

## ❓ 常见问题 (FAQ)

<details>
<summary><b>1. 首次打开 Web 版加载时间稍长？</b></summary>

Web 版基于 `Avalonia.Browser` WebAssembly 构建，并内嵌了完整的中文字体（`NotoSansSC-VF.ttf`）以确保任何操作系统与无中文字体环境下不出现方块乱码。首次访问需加载约 10~30MB 资源（开启 Brotli/Gzip 后更小），之后会被浏览器缓存。
</details>

<details>
<summary><b>2. Docker 容器中硬件加速不可用怎么办？</b></summary>

1. Intel / AMD 核显需在 `docker-compose.yml` 中配置 `devices: - "/dev/dri:/dev/dri"`。
2. NVIDIA 显卡需在宿主机安装 NVIDIA Container Toolkit 并为容器启用 GPU 运行时。
3. 即使无 GPU 或驱动未就绪，程序也会自动安全回退至多线程 CPU 软编，不影响正常转码完成。
</details>

<details>
<summary><b>3. 容器重建后 Samba 服务器配置和 FFmpeg 会丢失吗？</b></summary>

不会。只要按照 `docker-compose.yml` 将 `./config` 挂载到 `/app/config`、将 `./ffmpeg` 挂载到 `/app/ffmpeg`，重建或升级镜像后所有配置和已下载的 FFmpeg 核心均会自动保留。
</details>
