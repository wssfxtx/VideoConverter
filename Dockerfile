# Stage 1: Build WASM Client + ASP.NET Core Server
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Install .NET WebAssembly workload for Avalonia.Browser
RUN dotnet workload install wasm-tools

# Emscripten on Linux requires python in $PATH
RUN apt-get update && apt-get install -y --no-install-recommends python3 \
    && ln -sf /usr/bin/python3 /usr/bin/python \
    && rm -rf /var/lib/apt/lists/*

# Copy solution and project files for NuGet restore caching
COPY VideoConverter.slnx ./
COPY src/VideoConverter.Core/VideoConverter.Core.csproj src/VideoConverter.Core/
COPY src/VideoConverter.RemoteClient/VideoConverter.RemoteClient.csproj src/VideoConverter.RemoteClient/
COPY src/VideoConverter.Engine.Local/VideoConverter.Engine.Local.csproj src/VideoConverter.Engine.Local/
COPY src/VideoConverter.UI/VideoConverter.UI.csproj src/VideoConverter.UI/
COPY src/VideoConverter.Web.Server/VideoConverter.Web.Server.csproj src/VideoConverter.Web.Server/
COPY src/VideoConverter.Web.Client/VideoConverter.Web.Client.csproj src/VideoConverter.Web.Client/

RUN dotnet restore src/VideoConverter.Web.Client/VideoConverter.Web.Client.csproj
RUN dotnet restore src/VideoConverter.Web.Server/VideoConverter.Web.Server.csproj

# Copy full source
COPY src/ src/

# Publish Avalonia WASM frontend & ASP.NET Core backend
RUN dotnet publish src/VideoConverter.Web.Client/VideoConverter.Web.Client.csproj -c Release -o /app/wasm
RUN dotnet publish src/VideoConverter.Web.Server/VideoConverter.Web.Server.csproj -c Release -o /app/server
RUN mkdir -p /app/server/wwwroot && cp -r /app/wasm/wwwroot/* /app/server/wwwroot/

# Stage 2: Linux Runtime Image
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install CA certs, system ffmpeg (ABI-matched with distro libva), and Intel/AMD VAAPI drivers
RUN sed -i 's/Components: main universe/Components: main restricted universe multiverse/g' /etc/apt/sources.list.d/ubuntu.sources 2>/dev/null || true \
    && apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates \
    xz-utils \
    ffmpeg \
    libgomp1 \
    libdrm2 \
    libva2 \
    libva-drm2 \
    intel-media-va-driver-non-free \
    i965-va-driver \
    mesa-va-drivers \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/server ./

RUN mkdir -p /media /data /data/_uploads /app/ffmpeg /app/config /app/nvidia-libs

ENV ASPNETCORE_URLS=http://+:8080
ENV VIDEOCONVERTER_MEDIA_ROOTS=/media
ENV VIDEOCONVERTER_UPLOAD_DIR=/data/_uploads
ENV VIDEOCONVERTER_CONFIG_DIR=/app/config
ENV LD_LIBRARY_PATH=/app/nvidia-libs:/usr/lib/x86_64-linux-gnu

EXPOSE 8080

ENTRYPOINT ["dotnet", "VideoConverter.Web.Server.dll"]
